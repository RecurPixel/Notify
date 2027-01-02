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
/// Notification channel adapter for the LINE Messaging API.
/// Sends push messages via POST https://api.line.me/v2/bot/message/push.
/// </summary>
public sealed class LineChannel : NotificationChannelBase
{
    private readonly LineOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<LineChannel> _logger;

    private const string PushEndpoint = "https://api.line.me/v2/bot/message/push";

    /// <inheritdoc />
    public override string ChannelName => "line";

    /// <summary>
    /// Initialises a new instance of <see cref="LineChannel"/>.
    /// </summary>
    public LineChannel(
        IOptions<LineOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<LineChannel> logger)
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
        _logger.LogDebug(
            "LINE: sending message to user {UserId}",
            payload.To);

        try
        {
            var text = string.IsNullOrWhiteSpace(payload.Subject)
                ? payload.Body ?? string.Empty
                : $"{payload.Subject}\n\n{payload.Body}";

            if (string.IsNullOrWhiteSpace(text))
                return Fail(payload, "Message text cannot be empty.", FailureKind.InvalidPayload);

            var body = new LinePushRequest
            {
                To = payload.To,
                Messages = new[]
                {
                    new LineTextMessage
                    {
                        Text = text
                    }
                }
            };

            var http = _httpClientFactory.CreateClient("line:default");
            using var request = new HttpRequestMessage(HttpMethod.Post, PushEndpoint);
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _options.ChannelAccessToken);
            request.Content = JsonContent.Create(body, options: JsonOptions);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var statusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);
                var redactedRaw = HttpDeliveryHelper.RedactSecret(raw, _options.ChannelAccessToken);
                _logger.LogDebug(
                    "LINE: send failed for user {UserId}. Status {Status}. Body {Body}",
                    payload.To, statusCode, redactedRaw);

                return Fail(
                    payload,
                    $"HTTP {statusCode}: {redactedRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    statusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            // LINE returns the request ID in the X-Line-Request-Id response header
            response.Headers.TryGetValues("X-Line-Request-Id", out var values);
            var requestId = values is not null
                ? string.Join(",", values)
                : null;

            _logger.LogDebug(
                "LINE: message sent to user {UserId}. RequestId {RequestId}",
                payload.To, requestId);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "line",
                ProviderId = requestId,
                Recipient = payload.To,
                StatusCode = statusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "LINE: exception sending to user {UserId}",
                payload.To);

            return Fail(
                payload,
                HttpDeliveryHelper.RedactSecret(ex.Message, _options.ChannelAccessToken),
                HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private NotifyResult Fail(
        NotificationPayload payload,
        string error,
        FailureKind kind = FailureKind.Unknown,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "line",
        Recipient = payload.To,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };
}

// ── internal request / response shapes ──────────────────────────────────────

internal sealed class LinePushRequest
{
    [JsonPropertyName("to")]
    public string To { get; set; } = string.Empty;

    [JsonPropertyName("messages")]
    public LineTextMessage[] Messages { get; set; } = Array.Empty<LineTextMessage>();
}

internal sealed class LineTextMessage
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "text";

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}
