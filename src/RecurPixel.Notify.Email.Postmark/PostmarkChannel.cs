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
            var body = BuildMessage(payload);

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
        foreach (var chunk in payloads.Chunk(500))
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var messages = chunk.Select(BuildMessage).ToList();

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

                    foreach (var p in chunk)
                        allResults.Add(Fail(p.To, error, kind, (int)response.StatusCode, retryAfter));
                    continue;
                }

                var responses = string.IsNullOrWhiteSpace(raw)
                    ? new List<PostmarkSendResponse>()
                    : JsonSerializer.Deserialize<List<PostmarkSendResponse>>(raw, NotifyJsonOptions.CamelCase) ?? new List<PostmarkSendResponse>();

                for (var i = 0; i < chunk.Length; i++)
                {
                    var payload = chunk[i];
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
                foreach (var p in chunk)
                    allResults.Add(Fail(p.To, safeError, kind));
            }
        }

        return new BulkNotifyResult
        {
            Results = allResults,
            Channel = ChannelName,
            UsedNativeBatch = true
        };
    }

    private PostmarkMessage BuildMessage(NotificationPayload payload)
    {
        var isHtml = EmailContentHelper.IsHtml(payload);
        return new PostmarkMessage
        {
            From = EmailContentHelper.FormatFromAddress(_options.FromEmail, _options.FromName),
            To = payload.To,
            Subject = payload.Subject ?? string.Empty,
            HtmlBody = isHtml ? payload.Body : null,
            TextBody = isHtml ? null : payload.Body
        };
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

    [JsonPropertyName("Subject")]
    public string Subject { get; set; } = string.Empty;

    [JsonPropertyName("HtmlBody")]
    public string? HtmlBody { get; set; }

    [JsonPropertyName("TextBody")]
    public string? TextBody { get; set; }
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
