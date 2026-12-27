using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Discord.
/// Delivers messages via Discord Incoming Webhooks with optional per-call dynamic overrides.
/// Subject is rendered as a bold header prepended to the message content.
/// </summary>
public sealed class DiscordChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string StaticClientName = "discord:default";
    internal const string DynamicClientName = "discord:dynamic";

    private readonly DiscordOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DiscordChannel> _logger;

    /// <inheritdoc/>
    public override string ChannelName => "discord";

    /// <summary>
    /// Initialises a new instance of <see cref="DiscordChannel"/>.
    /// </summary>
    public DiscordChannel(
        IOptions<DiscordOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<DiscordChannel> logger)
    {
        _options = options.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc/>
    public override Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
        => SendCoreAsync(payload, channelOverride: null, ct);

    /// <inheritdoc/>
    public Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        NotificationChannelOverride channelOverride,
        CancellationToken ct = default)
    {
        if (channelOverride is null)
            return Task.FromResult(Fail(payload, "NotificationChannelOverride cannot be null.", FailureKind.InvalidPayload));

        return SendCoreAsync(payload, channelOverride, ct);
    }

    private async Task<NotifyResult> SendCoreAsync(
        NotificationPayload payload,
        NotificationChannelOverride? channelOverride,
        CancellationToken ct)
    {
        var hasDynamicDestination = !string.IsNullOrWhiteSpace(channelOverride?.Destination);

        var webhookUrl = hasDynamicDestination
            ? channelOverride!.Destination!
            : _options.WebhookUrl;

        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            return Fail(
                payload,
                "No Discord webhook URL provided. Configure DiscordOptions.WebhookUrl or supply NotificationChannelOverride.Destination.",
                FailureKind.Terminal);
        }

        Uri targetUri;
        if (hasDynamicDestination || _options.EnableStaticSsrfGuard)
        {
            if (!SsrfGuard.TryValidateUrl(
                    webhookUrl,
                    _options.AllowPrivateNetworks,
                    allowHttp: false,
                    _options.AllowCloudMetadata,
                    out var validatedUri,
                    out var validationError))
            {
                var kind = validationError is not null && validationError.Contains("SSRF", StringComparison.OrdinalIgnoreCase)
                    ? FailureKind.Terminal
                    : FailureKind.InvalidPayload;
                return Fail(payload, validationError ?? "Invalid Discord webhook URL.", kind);
            }
            targetUri = validatedUri!;
        }
        else if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out targetUri!))
        {
            return Fail(payload, "Discord webhook URL is not a valid absolute URI.", FailureKind.InvalidPayload);
        }

        _logger.LogDebug(
            "Discord send attempt. To: {To} Subject: {Subject} Dynamic: {Dynamic}",
            payload.To, payload.Subject, hasDynamicDestination);

        try
        {
            var content = string.IsNullOrWhiteSpace(payload.Subject)
                ? payload.Body
                : $"**{payload.Subject}**\n{payload.Body}";

            var messageBody = new { content };
            var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(messageBody);

            using var request = new HttpRequestMessage(HttpMethod.Post, targetUri)
            {
                Content = new ByteArrayContent(bodyBytes)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
            {
                CharSet = Encoding.UTF8.WebName
            };

            var client = _httpClientFactory.CreateClient(hasDynamicDestination ? DynamicClientName : StaticClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                var errorSnippet = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);
                var failureKind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response) ?? TryParseDiscordRetryAfter(errorSnippet);
                var sanitized = HttpDeliveryHelper.RedactSecret($"Discord webhook returned {statusCode}: {errorSnippet}", webhookUrl);

                _logger.LogDebug(
                    "Discord send failed. StatusCode: {StatusCode} FailureKind: {FailureKind}",
                    statusCode, failureKind);

                return Fail(
                    payload,
                    sanitized,
                    failureKind,
                    statusCode,
                    retryAfter);
            }

            _logger.LogDebug("Discord send succeeded. To: {To}", payload.To);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "discord",
                Recipient = payload.To,
                StatusCode = (int)response.StatusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var sanitized = HttpDeliveryHelper.RedactSecret(ex.Message, webhookUrl);
            var failureKind = HttpDeliveryHelper.ClassifyException(ex, ct);
            _logger.LogDebug("Discord send threw {ExceptionType} ({FailureKind}). To: {To}", ex.GetType().Name, failureKind, payload.To);
            return Fail(payload, sanitized, failureKind);
        }
    }

    private static TimeSpan? TryParseDiscordRetryAfter(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("retry_after", out var prop) &&
                prop.TryGetDouble(out var seconds) &&
                !double.IsNaN(seconds) && !double.IsInfinity(seconds))
            {
                return HttpDeliveryHelper.ClampSecondsToTimeSpan(seconds);
            }
        }
        catch
        {
            // Ignore non-JSON error bodies
        }

        return null;
    }

    private NotifyResult Fail(
        NotificationPayload payload,
        string error,
        FailureKind failureKind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "discord",
        Recipient = payload.To,
        Error = error,
        FailureKind = failureKind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}
