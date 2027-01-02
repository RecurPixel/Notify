using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Resend email delivery.
/// </summary>
public sealed class ResendChannel : NotificationChannelBase
{
    private readonly ResendOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ResendChannel> _logger;

    private const string SendEndpoint = "https://api.resend.com/emails";
    private const string BatchEndpoint = "https://api.resend.com/emails/batch";
    private const int MaxBatchResponseBytes = 512 * 1024;

    /// <inheritdoc />
    public override string ChannelName => "email";

    /// <summary>Initialises a new instance of <see cref="ResendChannel"/>.</summary>
    public ResendChannel(
        IOptions<ResendOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<ResendChannel> logger)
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
        _logger.LogDebug("Resend: sending email to {To}", payload.To);

        try
        {
            if (!TryBuildRequest(payload, out var body, out var validationError))
                return Fail(payload.To, validationError ?? "Invalid email payload.", FailureKind.InvalidPayload);

            var http = _httpClientFactory.CreateClient("email:resend");
            using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
            request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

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
                : JsonSerializer.Deserialize<ResendSendResponse>(raw, NotifyJsonOptions.SnakeCase);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "resend",
                ProviderId = result?.Id,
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

    /// <summary>
    /// Sends up to 100 emails per request via Resend's <c>POST /emails/batch</c> endpoint.
    /// Resend's batch API does not support attachments, so batches containing any attachment
    /// fall back to individual <c>POST /emails</c> sends via <see cref="NotificationChannelBase.SendBulkAsync"/>.
    /// </summary>
    public override async Task<BulkNotifyResult> SendBulkAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct = default)
    {
        if (payloads is null) throw new ArgumentNullException(nameof(payloads));
        if (payloads.Count == 0)
            return new BulkNotifyResult { Results = Array.Empty<NotifyResult>(), Channel = ChannelName, UsedNativeBatch = false };

        var anyAttachments = payloads.Any(p =>
            EmailPayloadReader.TryRead(p, out var data, out _) && data!.HasAttachments);

        if (anyAttachments)
            return await base.SendBulkAsync(payloads, ct).ConfigureAwait(false);

        var allResults = new List<NotifyResult>(payloads.Count);
        var validItems = new List<(NotificationPayload Payload, ResendSendRequest Request)>(payloads.Count);

        foreach (var p in payloads)
        {
            if (!TryBuildRequest(p, out var req, out var validationError))
            {
                allResults.Add(Fail(p.To, validationError ?? "Invalid email payload.", FailureKind.InvalidPayload));
                continue;
            }
            validItems.Add((p, req!));
        }

        foreach (var chunk in validItems.Chunk(100))
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var body = chunk.Select(item => item.Request).ToList();
                var http = _httpClientFactory.CreateClient("email:resend");
                using var request = new HttpRequestMessage(HttpMethod.Post, BatchEndpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
                request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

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

                var batchResponse = string.IsNullOrWhiteSpace(raw)
                    ? null
                    : JsonSerializer.Deserialize<ResendBatchResponse>(raw, NotifyJsonOptions.SnakeCase);
                var data = batchResponse?.Data;

                for (var i = 0; i < chunk.Length; i++)
                {
                    var payload = chunk[i].Payload;
                    var id = data is not null && i < data.Count ? data[i]?.Id : null;
                    allResults.Add(new NotifyResult
                    {
                        Success = true,
                        Channel = ChannelName,
                        Provider = "resend",
                        ProviderId = id,
                        StatusCode = (int)response.StatusCode,
                        Recipient = payload.To,
                        SentAt = DateTime.UtcNow
                    });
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

    private bool TryBuildRequest(
        NotificationPayload payload,
        out ResendSendRequest? request,
        out string? error)
    {
        request = null;

        if (!EmailPayloadReader.TryRead(payload, out var emailData, out error))
            return false;

        var isHtml = EmailContentHelper.IsHtml(payload);
        request = new ResendSendRequest
        {
            From = EmailContentHelper.FormatFromAddress(_options.FromEmail, _options.FromName),
            To = new[] { payload.To },
            Cc = emailData!.Cc.Count > 0 ? emailData.Cc.ToArray() : null,
            Bcc = emailData.Bcc.Count > 0 ? emailData.Bcc.ToArray() : null,
            ReplyTo = emailData.ReplyTo,
            Subject = payload.Subject ?? string.Empty,
            Html = isHtml ? payload.Body : null,
            Text = isHtml ? null : payload.Body,
            Attachments = emailData.HasAttachments
                ? emailData.Attachments.Select(att => new ResendAttachment
                {
                    Filename = att.FileName,
                    Content = Convert.ToBase64String(att.Content),
                    ContentType = att.ContentType,
                    ContentId = att.IsInline ? att.ContentId : null
                }).ToList()
                : null
        };
        return true;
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
        Provider = "resend",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class ResendSendRequest
{
    [JsonPropertyName("from")]
    public string From { get; set; } = string.Empty;

    [JsonPropertyName("to")]
    public string[] To { get; set; } = Array.Empty<string>();

    [JsonPropertyName("cc")]
    public string[]? Cc { get; set; }

    [JsonPropertyName("bcc")]
    public string[]? Bcc { get; set; }

    [JsonPropertyName("reply_to")]
    public string? ReplyTo { get; set; }

    [JsonPropertyName("subject")]
    public string Subject { get; set; } = string.Empty;

    [JsonPropertyName("html")]
    public string? Html { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }

    [JsonPropertyName("attachments")]
    public List<ResendAttachment>? Attachments { get; set; }
}

internal sealed class ResendAttachment
{
    [JsonPropertyName("filename")]
    public string Filename { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;

    [JsonPropertyName("content_type")]
    public string ContentType { get; set; } = string.Empty;

    [JsonPropertyName("content_id")]
    public string? ContentId { get; set; }
}

internal sealed class ResendBatchResponse
{
    [JsonPropertyName("data")]
    public List<ResendSendResponse>? Data { get; set; }
}

internal sealed class ResendSendResponse
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }
}
