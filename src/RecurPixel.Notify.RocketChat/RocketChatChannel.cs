using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Rocket.Chat incoming webhooks.
/// Sends messages via POST to the configured or dynamically supplied Rocket.Chat webhook URL.
/// Bulk is handled by the base class loop — Rocket.Chat webhooks are per-message.
/// </summary>
public sealed class RocketChatChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string StaticClientName = "rocketchat:default";
    internal const string DynamicClientName = "rocketchat:dynamic";

    private readonly RocketChatOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<RocketChatChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "rocketchat";

    /// <summary>
    /// Initialises a new instance of <see cref="RocketChatChannel"/>.
    /// </summary>
    public RocketChatChannel(
        IOptions<RocketChatOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<RocketChatChannel> logger)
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
            return Task.FromResult(Fail(payload.To, "NotificationChannelOverride cannot be null.", FailureKind.InvalidPayload));

        return SendCoreAsync(payload, channelOverride, ct);
    }

    private async Task<NotifyResult> SendCoreAsync(
        NotificationPayload payload,
        NotificationChannelOverride? channelOverride,
        CancellationToken ct)
    {
        var hasDynamicDestination = !string.IsNullOrWhiteSpace(channelOverride?.Destination);

        if (channelOverride is not null && !string.IsNullOrEmpty(channelOverride.Credential))
        {
            return Fail(
                payload.To,
                "Rocket.Chat dynamic overrides support incoming webhook URLs via Destination; Credential overrides are not supported.",
                FailureKind.InvalidPayload);
        }

        var webhookUrl = hasDynamicDestination
            ? channelOverride!.Destination!
            : _options.WebhookUrl;

        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            return Fail(
                payload.To,
                "No Rocket.Chat webhook URL provided. Configure RocketChatOptions.WebhookUrl or supply NotificationChannelOverride.Destination.",
                FailureKind.Terminal);
        }

        Uri targetUri;
        if (hasDynamicDestination || _options.EnableStaticSsrfGuard)
        {
            if (!SsrfGuard.TryValidateUrl(
                    webhookUrl,
                    _options.AllowPrivateNetworks,
                    _options.AllowHttp,
                    _options.AllowCloudMetadata,
                    out var validatedUri,
                    out var validationError))
            {
                var kind = validationError is not null && validationError.Contains("SSRF", StringComparison.OrdinalIgnoreCase)
                    ? FailureKind.Terminal
                    : FailureKind.InvalidPayload;
                return Fail(payload.To, HttpDeliveryHelper.RedactSecret(validationError ?? "Invalid Rocket.Chat webhook URL.", webhookUrl), kind);
            }
            targetUri = validatedUri!;
        }
        else if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out targetUri!))
        {
            return Fail(payload.To, "Rocket.Chat webhook URL is not a valid absolute URI.", FailureKind.InvalidPayload);
        }

        var text = string.IsNullOrWhiteSpace(payload.Subject)
            ? payload.Body ?? string.Empty
            : $"**{payload.Subject}**\n\n{payload.Body}";

        if (string.IsNullOrWhiteSpace(text))
            return Fail(payload.To, "Message text cannot be empty.", FailureKind.InvalidPayload);

        _logger.LogDebug("RocketChat: sending message to webhook (dynamic={Dynamic})", hasDynamicDestination);

        try
        {
            var body = new RocketChatWebhookRequest
            {
                Text = text,
                Username = _options.Username,
                Channel = _options.Channel
            };

            var clientName = hasDynamicDestination ? DynamicClientName : StaticClientName;
            var http = _httpClientFactory.CreateClient(clientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, targetUri)
            {
                Content = JsonContent.Create(body, options: JsonOptions)
            };

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var statusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);
                var redactedRaw = HttpDeliveryHelper.RedactSecret(raw, webhookUrl);
                _logger.LogDebug(
                    "RocketChat: send failed. Status {Status}. Body {Body}",
                    statusCode, redactedRaw);

                return Fail(
                    payload.To,
                    $"HTTP {statusCode}: {redactedRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    statusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            _logger.LogDebug("RocketChat: message sent successfully");

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "rocketchat",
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
            _logger.LogDebug(ex, "RocketChat: exception sending message");
            return Fail(
                payload.To,
                HttpDeliveryHelper.RedactSecret(ex.Message, webhookUrl),
                HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private NotifyResult Fail(
        string to,
        string error,
        FailureKind kind = FailureKind.Unknown,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "rocketchat",
        Recipient = to,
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

// ── internal request shape ───────────────────────────────────────────────────

internal sealed class RocketChatWebhookRequest
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("username")]
    public string? Username { get; set; }

    [JsonPropertyName("channel")]
    public string? Channel { get; set; }
}
