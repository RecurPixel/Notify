using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Telegram Bot API.
/// Sends messages via POST https://api.telegram.org/bot{token}/sendMessage
/// with optional per-call dynamic overrides.
/// </summary>
public sealed class TelegramChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string ClientName = "telegram:default";

    private static readonly Regex StrictBotTokenPattern = new(
        @"\A\d+:[A-Za-z0-9_-]+\z",
        RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private readonly TelegramOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<TelegramChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "telegram";

    /// <summary>
    /// Initialises a new instance of <see cref="TelegramChannel"/>.
    /// </summary>
    public TelegramChannel(
        IOptions<TelegramOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<TelegramChannel> logger)
    {
        _options = options.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public override Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
        => SendCoreAsync(payload, channelOverride: null, ct);

    /// <inheritdoc />
    public Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        NotificationChannelOverride channelOverride,
        CancellationToken ct = default)
    {
        if (channelOverride is null)
            return Task.FromResult(Fail(payload, payload.To, "NotificationChannelOverride cannot be null.", FailureKind.InvalidPayload));

        return SendCoreAsync(payload, channelOverride, ct);
    }

    private async Task<NotifyResult> SendCoreAsync(
        NotificationPayload payload,
        NotificationChannelOverride? channelOverride,
        CancellationToken ct)
    {
        var isDynamic = channelOverride is not null;

        var chatId = !string.IsNullOrWhiteSpace(channelOverride?.Destination)
            ? channelOverride!.Destination
            : !string.IsNullOrEmpty(payload.To)
                ? payload.To
                : _options.ChatId;

        var recipient = !string.IsNullOrEmpty(payload.To) ? payload.To : (chatId ?? string.Empty);

        if (string.IsNullOrWhiteSpace(chatId))
        {
            return Fail(
                payload,
                recipient,
                "No ChatId provided. Set NotificationChannelOverride.Destination, payload.To, or configure a default ChatId in TelegramOptions.",
                FailureKind.InvalidPayload);
        }

        var hasDynamicCredential = !string.IsNullOrWhiteSpace(channelOverride?.Credential);
        var botToken = hasDynamicCredential ? channelOverride!.Credential! : _options.BotToken;

        if (string.IsNullOrWhiteSpace(botToken))
        {
            return Fail(
                payload,
                recipient,
                "No Telegram BotToken provided. Configure TelegramOptions.BotToken or supply NotificationChannelOverride.Credential.",
                FailureKind.Terminal);
        }

        if (!IsSafeBotToken(botToken, requireStrictFormat: hasDynamicCredential))
        {
            return Fail(
                payload,
                recipient,
                "Invalid Telegram BotToken format.",
                FailureKind.InvalidPayload);
        }

        var parseMode = ResolveProperty(channelOverride?.Properties, "parse_mode") ?? _options.ParseMode;

        _logger.LogDebug(
            "Telegram: sending message to chat_id {ChatId} Dynamic: {Dynamic}",
            chatId, isDynamic);

        try
        {
            var url = $"https://api.telegram.org/bot{botToken}/sendMessage";

            var body = new TelegramSendMessageRequest
            {
                ChatId = chatId,
                Text = string.IsNullOrWhiteSpace(payload.Subject)
                    ? payload.Body
                    : $"{payload.Subject}\n\n{payload.Body}",
                ParseMode = string.IsNullOrWhiteSpace(parseMode) ? null : parseMode
            };

            var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions);
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new ByteArrayContent(bodyBytes)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
            {
                CharSet = Encoding.UTF8.WebName
            };

            var http = _httpClientFactory.CreateClient(ClientName);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var statusCode = (int)response.StatusCode;
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);

            if (!response.IsSuccessStatusCode)
            {
                var failureKind = ClassifyTelegramError(response.StatusCode, raw);
                var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response) ?? TryParseTelegramRetryAfter(raw);

                _logger.LogDebug(
                    "Telegram: send failed for chat_id {ChatId}. Status {Status}. FailureKind {FailureKind}",
                    chatId, statusCode, failureKind);

                return Fail(
                    payload,
                    recipient,
                    HttpDeliveryHelper.RedactSecret($"HTTP {statusCode}: {raw}", botToken),
                    failureKind,
                    statusCode,
                    retryAfter);
            }

            TelegramApiResponse? parsed = null;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    parsed = JsonSerializer.Deserialize<TelegramApiResponse>(raw, JsonOptions);
                }
                catch (JsonException)
                {
                    parsed = null;
                }
            }

            if (parsed is not null && !parsed.Ok)
            {
                var description = parsed.Description ?? raw;
                var failureKind = ClassifyTelegramDescription(description);
                var retryAfter = parsed.Parameters?.RetryAfter is > 0
                    ? TimeSpan.FromSeconds(parsed.Parameters.RetryAfter.Value)
                    : (TimeSpan?)null;

                return Fail(
                    payload,
                    recipient,
                    HttpDeliveryHelper.RedactSecret($"Telegram API returned ok=false: {description}", botToken),
                    failureKind,
                    statusCode,
                    retryAfter);
            }

            var messageId = parsed?.Result?.MessageId.ToString();

            _logger.LogDebug(
                "Telegram: message sent to chat_id {ChatId}. MessageId {MessageId}",
                chatId, messageId);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "telegram",
                ProviderId = messageId,
                Recipient = recipient,
                StatusCode = statusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var sanitized = HttpDeliveryHelper.RedactSecret(ex.Message, botToken);
            var failureKind = HttpDeliveryHelper.ClassifyException(ex, ct);
            _logger.LogDebug(
                "Telegram: exception {ExceptionType} ({FailureKind}) sending to chat_id {ChatId}",
                ex.GetType().Name, failureKind, chatId);

            return Fail(payload, recipient, sanitized, failureKind);
        }
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private static bool IsSafeBotToken(string token, bool requireStrictFormat)
    {
        if (requireStrictFormat)
            return StrictBotTokenPattern.IsMatch(token);

        if (token.Contains("..", StringComparison.Ordinal))
            return false;

        for (var i = 0; i < token.Length; i++)
        {
            var c = token[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c is '/' or '\\' or '?' or '#' or '@')
                return false;
        }

        return true;
    }

    private static FailureKind ClassifyTelegramError(HttpStatusCode statusCode, string rawBody)
    {
        if (statusCode == HttpStatusCode.BadRequest &&
            rawBody.Contains("chat not found", StringComparison.OrdinalIgnoreCase))
        {
            return FailureKind.Terminal;
        }

        return HttpDeliveryHelper.ClassifyStatusCode(statusCode);
    }

    private static FailureKind ClassifyTelegramDescription(string description)
    {
        if (description.Contains("chat not found", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("bot was blocked", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("user is deactivated", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
        {
            return FailureKind.Terminal;
        }

        if (description.Contains("too many requests", StringComparison.OrdinalIgnoreCase))
            return FailureKind.RateLimited;

        return FailureKind.InvalidPayload;
    }

    private static TimeSpan? TryParseTelegramRetryAfter(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
            return null;

        try
        {
            var api = JsonSerializer.Deserialize<TelegramApiResponse>(rawBody, JsonOptions);
            if (api?.Parameters?.RetryAfter is > 0)
                return TimeSpan.FromSeconds(api.Parameters.RetryAfter.Value);
        }
        catch
        {
            // Ignore non-JSON bodies
        }

        return null;
    }

    private static string? ResolveProperty(IReadOnlyDictionary<string, string>? properties, string key)
    {
        if (properties is null)
            return null;

        foreach (var kvp in properties)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
                return kvp.Value;
        }

        return null;
    }

    private NotifyResult Fail(
        NotificationPayload payload,
        string recipient,
        string error,
        FailureKind failureKind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "telegram",
        Recipient = recipient,
        Error = error,
        FailureKind = failureKind,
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

internal sealed class TelegramSendMessageRequest
{
    [JsonPropertyName("chat_id")]
    public string ChatId { get; set; } = string.Empty;

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    /// <summary>Optional: "HTML" or "MarkdownV2". Null = plain text.</summary>
    [JsonPropertyName("parse_mode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ParseMode { get; set; }
}

internal sealed class TelegramApiResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("result")]
    public TelegramMessageResult? Result { get; set; }

    [JsonPropertyName("parameters")]
    public TelegramResponseParameters? Parameters { get; set; }
}

internal sealed class TelegramMessageResult
{
    [JsonPropertyName("message_id")]
    public long MessageId { get; set; }
}

internal sealed class TelegramResponseParameters
{
    [JsonPropertyName("retry_after")]
    public int? RetryAfter { get; set; }
}
