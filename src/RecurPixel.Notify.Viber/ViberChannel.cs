using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for the Viber Business Messages API.
/// Sends messages via POST https://chatapi.viber.com/pa/send_message.
/// </summary>
public sealed class ViberChannel : NotificationChannelBase
{
    private readonly ViberOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ViberChannel> _logger;

    private const string SendEndpoint = "https://chatapi.viber.com/pa/send_message";

    /// <inheritdoc />
    public override string ChannelName => "viber";

    /// <summary>
    /// Initialises a new instance of <see cref="ViberChannel"/>.
    /// </summary>
    public ViberChannel(
        IOptions<ViberOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<ViberChannel> logger)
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
            "Viber: sending message to user {UserId}",
            payload.To);

        try
        {
            var text = string.IsNullOrWhiteSpace(payload.Subject)
                ? payload.Body ?? string.Empty
                : $"{payload.Subject}\n\n{payload.Body}";

            if (string.IsNullOrWhiteSpace(text))
                return Fail(payload, "Message text cannot be empty.", FailureKind.InvalidPayload);

            var body = new ViberSendRequest
            {
                Receiver = payload.To,
                Sender = new ViberSender
                {
                    Name = _options.SenderName,
                    Avatar = _options.SenderAvatarUrl
                },
                Type = "text",
                Text = text
            };

            var http = _httpClientFactory.CreateClient("viber:default");
            using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint);
            request.Headers.Add("X-Viber-Auth-Token", _options.BotAuthToken);
            request.Content = JsonContent.Create(body, options: JsonOptions);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var statusCode = (int)response.StatusCode;
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);

            if (!response.IsSuccessStatusCode)
            {
                var redactedRaw = HttpDeliveryHelper.RedactSecret(raw, _options.BotAuthToken);
                _logger.LogDebug(
                    "Viber: send failed for user {UserId}. Status {Status}. Body {Body}",
                    payload.To, statusCode, redactedRaw);

                return Fail(
                    payload,
                    $"HTTP {statusCode}: {redactedRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    statusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = JsonSerializer.Deserialize<ViberSendResponse>(raw, JsonOptions);

            // Viber status 0 = success. Non-zero = failure even on HTTP 200.
            if (result?.Status != 0)
            {
                var errorMessage = HttpDeliveryHelper.RedactSecret(
                    $"Viber status {result?.Status}: {result?.StatusMessage}",
                    _options.BotAuthToken);

                _logger.LogDebug(
                    "Viber: API error for user {UserId}. {Error}",
                    payload.To, errorMessage);

                return Fail(payload, errorMessage, FailureKind.Terminal, statusCode);
            }

            var messageToken = result.MessageToken?.ToString();

            _logger.LogDebug(
                "Viber: message sent to user {UserId}. MessageToken {MessageToken}",
                payload.To, messageToken);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "viber",
                ProviderId = messageToken,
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
                "Viber: exception sending to user {UserId}",
                payload.To);

            return Fail(
                payload,
                HttpDeliveryHelper.RedactSecret(ex.Message, _options.BotAuthToken),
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
        Provider = "viber",
        Recipient = payload.To,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };
}

// ── internal request / response shapes ──────────────────────────────────────

internal sealed class ViberSendRequest
{
    [JsonPropertyName("receiver")]
    public string Receiver { get; set; } = string.Empty;

    [JsonPropertyName("sender")]
    public ViberSender Sender { get; set; } = new();

    [JsonPropertyName("type")]
    public string Type { get; set; } = "text";

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

internal sealed class ViberSender
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("avatar")]
    public string? Avatar { get; set; }
}

internal sealed class ViberSendResponse
{
    [JsonPropertyName("status")]
    public int Status { get; set; }

    [JsonPropertyName("status_message")]
    public string? StatusMessage { get; set; }

    [JsonPropertyName("message_token")]
    public long? MessageToken { get; set; }
}
