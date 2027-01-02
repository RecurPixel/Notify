using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Postmark email delivery.
/// Supports native batch sending via Postmark's batch messages endpoint.
/// </summary>
public sealed class PostmarkChannel : NotificationChannelBase
{
    private readonly PostmarkOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PostmarkChannel> _logger;

    private const string SingleEndpoint = "https://api.postmarkapp.com/email";
    private const string BatchEndpoint = "https://api.postmarkapp.com/email/batch";
    private const int MaxBatchResponseBytes = 512 * 1024;
    private const long MaxMessageBase64AttachmentBytes = 10L * 1024 * 1024;
    private const long MaxBatchBase64AttachmentBytes = 50L * 1024 * 1024;

    /// <inheritdoc />
    public override string ChannelName => "email";

    /// <summary>Initialises a new instance of <see cref="PostmarkChannel"/>.</summary>
    public PostmarkChannel(
        IOptions<PostmarkOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<PostmarkChannel> logger)
    {
        _options = options.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        _logger.LogDebug("Postmark: sending email to {To}", payload.To);

        try
        {
            if (!TryBuildMessage(payload, out var body, out _, out var validationError))
                return Fail(payload.To, validationError ?? "Invalid email payload.", FailureKind.InvalidPayload);

            var http = _httpClientFactory.CreateClient("email:postmark");
            using var request = new HttpRequestMessage(HttpMethod.Post, SingleEndpoint);
            AddHeaders(request);
            request.Content = JsonContent.Create(body, options: NotifyJsonOptions.CamelCase);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.ApiKey);
                return Fail(
                    payload.To,
                    $"HTTP {(int)response.StatusCode}: {safeRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    (int)response.StatusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = string.IsNullOrWhiteSpace(raw)
                ? null
                : JsonSerializer.Deserialize<PostmarkSendResponse>(raw, NotifyJsonOptions.CamelCase);

            if (result is not null && result.ErrorCode != 0)
            {
                return Fail(
                    payload.To,
                    $"Postmark error {result.ErrorCode}: {HttpDeliveryHelper.RedactSecret(result.Message ?? string.Empty, _options.ApiKey)}",
                    ClassifyPostmarkError(result.ErrorCode),
                    (int)response.StatusCode);
            }

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "postmark",
                ProviderId = result?.MessageId,
                StatusCode = (int)response.StatusCode,
                Recipient = payload.To,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(payload.To, HttpDeliveryHelper.RedactSecret(ex.Message, _options.ApiKey), HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    /// <inheritdoc />
    public override async Task<BulkNotifyResult> SendBulkAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct = default)
    {
        if (payloads is null) throw new ArgumentNullException(nameof(payloads));

        var allResults = new List<NotifyResult>(payloads.Count);
        var validItems = new List<(NotificationPayload Payload, PostmarkMessage Message, long Base64Bytes)>(payloads.Count);

        foreach (var p in payloads)
        {
            if (!TryBuildMessage(p, out var msg, out var base64Bytes, out var validationError))
            {
                allResults.Add(Fail(p.To, validationError ?? "Invalid email payload.", FailureKind.InvalidPayload));
                continue;
            }
            validItems.Add((p, msg!, base64Bytes));
        }

        // Enforce both Postmark's 500-message count limit and 50 MB post-Base64 batch limit.
        foreach (var chunk in ChunkByCountAndBase64Budget(validItems, 500, MaxBatchBase64AttachmentBytes))
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var messages = chunk.Select(item => item.Message).ToList();

                var http = _httpClientFactory.CreateClient("email:postmark");
                using var request = new HttpRequestMessage(HttpMethod.Post, BatchEndpoint);
                AddHeaders(request);
                request.Content = JsonContent.Create(messages, options: NotifyJsonOptions.CamelCase);

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, MaxBatchResponseBytes, ct: ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.ApiKey);
                    var kind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                    var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                    var error = $"HTTP {(int)response.StatusCode}: {safeRaw}";

                    foreach (var item in chunk)
                        allResults.Add(Fail(item.Payload.To, error, kind, (int)response.StatusCode, retryAfter));
                    continue;
                }

                var responses = string.IsNullOrWhiteSpace(raw)
                    ? new List<PostmarkSendResponse>()
                    : JsonSerializer.Deserialize<List<PostmarkSendResponse>>(raw, NotifyJsonOptions.CamelCase) ?? new List<PostmarkSendResponse>();

                for (var i = 0; i < chunk.Count; i++)
                {
                    var payload = chunk[i].Payload;
                    var r = i < responses.Count ? responses[i] : null;
                    if (r is not null && r.ErrorCode == 0)
                    {
                        allResults.Add(new NotifyResult
                        {
                            Success = true,
                            Channel = ChannelName,
                            Provider = "postmark",
                            ProviderId = r.MessageId,
                            StatusCode = (int)response.StatusCode,
                            Recipient = payload.To,
                            SentAt = DateTime.UtcNow
                        });
                    }
                    else if (r is null)
                    {
                        allResults.Add(Fail(payload.To, "Missing Postmark batch response entry.", FailureKind.Transient, (int)response.StatusCode));
                    }
                    else
                    {
                        allResults.Add(Fail(
                            payload.To,
                            $"Postmark error {r.ErrorCode}: {HttpDeliveryHelper.RedactSecret(r.Message ?? string.Empty, _options.ApiKey)}",
                            ClassifyPostmarkError(r.ErrorCode),
                            (int)response.StatusCode));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var safeError = HttpDeliveryHelper.RedactSecret(ex.Message, _options.ApiKey);
                var kind = HttpDeliveryHelper.ClassifyException(ex, ct);
                foreach (var item in chunk)
                    allResults.Add(Fail(item.Payload.To, safeError, kind));
            }
        }

        return new BulkNotifyResult
        {
            Results = allResults,
            Channel = ChannelName,
            UsedNativeBatch = validItems.Count > 0
        };
    }

    private bool TryBuildMessage(
        NotificationPayload payload,
        out PostmarkMessage? message,
        out long base64AttachmentBytes,
        out string? error)
    {
        message = null;
        base64AttachmentBytes = 0;

        if (!EmailPayloadReader.TryRead(payload, out var emailData, out error))
            return false;

        // Postmark enforces 10 MB per message measured AFTER Base64 encoding (~7.5 MB raw).
        if (emailData!.TotalBase64AttachmentBytes > MaxMessageBase64AttachmentBytes)
        {
            error = $"Total Base64-encoded attachment size ({emailData.TotalBase64AttachmentBytes} bytes) exceeds Postmark's 10 MB per-email limit.";
            return false;
        }

        base64AttachmentBytes = emailData.TotalBase64AttachmentBytes;
        var isHtml = EmailContentHelper.IsHtml(payload);

        message = new PostmarkMessage
        {
            From = EmailContentHelper.FormatFromAddress(_options.FromEmail, _options.FromName),
            To = payload.To,
            Cc = emailData.Cc.Count > 0 ? string.Join(",", emailData.Cc) : null,
            Bcc = emailData.Bcc.Count > 0 ? string.Join(",", emailData.Bcc) : null,
            ReplyTo = emailData.ReplyTo,
            Subject = payload.Subject ?? string.Empty,
            HtmlBody = isHtml ? payload.Body : null,
            TextBody = isHtml ? null : payload.Body,
            Attachments = emailData.HasAttachments
                ? emailData.Attachments.Select(att => new PostmarkAttachment
                {
                    Name = att.FileName,
                    Content = Convert.ToBase64String(att.Content),
                    ContentType = att.ContentType,
                    ContentID = att.IsInline ? $"cid:{att.ContentId}" : null
                }).ToList()
                : null
        };
        return true;
    }

    private static IEnumerable<List<(NotificationPayload Payload, PostmarkMessage Message, long Base64Bytes)>>
        ChunkByCountAndBase64Budget(
            List<(NotificationPayload Payload, PostmarkMessage Message, long Base64Bytes)> items,
            int maxCount,
            long maxBase64Bytes)
    {
        if (items.Count == 0)
            yield break;

        var current = new List<(NotificationPayload, PostmarkMessage, long)>();
        long currentBytes = 0;

        foreach (var item in items)
        {
            if (current.Count > 0 && (current.Count >= maxCount || currentBytes + item.Base64Bytes > maxBase64Bytes))
            {
                yield return current;
                current = new List<(NotificationPayload, PostmarkMessage, long)>();
                currentBytes = 0;
            }

            current.Add(item);
            currentBytes += item.Base64Bytes;
        }

        if (current.Count > 0)
            yield return current;
    }

    private static FailureKind ClassifyPostmarkError(int errorCode) =>
        errorCode switch
        {
            10 or 11 or 100 or 405 => FailureKind.Terminal,
            300 or 400 or 402 or 403 or 406 or 409 or 411 => FailureKind.InvalidPayload,
            429 => FailureKind.RateLimited,
            _ => FailureKind.Unknown
        };

    private void AddHeaders(HttpRequestMessage request)
    {
        request.Headers.Add("X-Postmark-Server-Token", _options.ApiKey);
        request.Headers.Add("Accept", "application/json");
    }

    private NotifyResult Fail(
        string to,
        string error,
        FailureKind kind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "postmark",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class PostmarkMessage
{
    [JsonPropertyName("From")]
    public string From { get; set; } = string.Empty;

    [JsonPropertyName("To")]
    public string To { get; set; } = string.Empty;

    [JsonPropertyName("Cc")]
    public string? Cc { get; set; }

    [JsonPropertyName("Bcc")]
    public string? Bcc { get; set; }

    [JsonPropertyName("ReplyTo")]
    public string? ReplyTo { get; set; }

    [JsonPropertyName("Subject")]
    public string Subject { get; set; } = string.Empty;

    [JsonPropertyName("HtmlBody")]
    public string? HtmlBody { get; set; }

    [JsonPropertyName("TextBody")]
    public string? TextBody { get; set; }

    [JsonPropertyName("Attachments")]
    public List<PostmarkAttachment>? Attachments { get; set; }
}

internal sealed class PostmarkAttachment
{
    [JsonPropertyName("Name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("Content")]
    public string Content { get; set; } = string.Empty;

    [JsonPropertyName("ContentType")]
    public string ContentType { get; set; } = string.Empty;

    [JsonPropertyName("ContentID")]
    public string? ContentID { get; set; }
}

internal sealed class PostmarkSendResponse
{
    [JsonPropertyName("MessageID")]
    public string? MessageId { get; set; }

    [JsonPropertyName("ErrorCode")]
    public int ErrorCode { get; set; }

    [JsonPropertyName("Message")]
    public string? Message { get; set; }
}
