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
/// Notification channel adapter for Slack.
/// Delivers messages via Slack Incoming Webhooks with optional per-call dynamic overrides.
/// </summary>
public sealed class SlackChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string StaticClientName = "slack:default";
    internal const string DynamicClientName = "slack:dynamic";

    private readonly SlackOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<SlackChannel> _logger;

    /// <inheritdoc/>
    public override string ChannelName => "slack";

    /// <summary>
    /// Initialises a new instance of <see cref="SlackChannel"/>.
    /// </summary>
    public SlackChannel(
        IOptions<SlackOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<SlackChannel> logger)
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

        if (channelOverride is not null && !string.IsNullOrEmpty(channelOverride.Credential))
        {
            return Fail(
                payload,
                "Slack dynamic overrides support incoming webhook URLs via Destination; Credential overrides are not supported.",
                FailureKind.InvalidPayload);
        }

        var webhookUrl = hasDynamicDestination
            ? channelOverride!.Destination!
            : _options.WebhookUrl;

        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            return Fail(
                payload,
                "No Slack webhook URL provided. Configure SlackOptions.WebhookUrl or supply NotificationChannelOverride.Destination.",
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
                return Fail(payload, validationError ?? "Invalid Slack webhook URL.", kind);
            }
            targetUri = validatedUri!;
        }
        else if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out targetUri!))
        {
            return Fail(payload, "Slack webhook URL is not a valid absolute URI.", FailureKind.InvalidPayload);
        }

        _logger.LogDebug(
            "Slack send attempt. To: {To} Subject: {Subject} Dynamic: {Dynamic}",
            payload.To, payload.Subject, hasDynamicDestination);

        try
        {
            object messageBody;

            if (!string.IsNullOrWhiteSpace(payload.Subject))
            {
                messageBody = new
                {
                    text = string.IsNullOrWhiteSpace(payload.Body)
                        ? payload.Subject
                        : $"{payload.Subject}\n{payload.Body}",
                    blocks = new object[]
                    {
                        new
                        {
                            type = "header",
                            text = new { type = "plain_text", text = payload.Subject, emoji = true }
                        },
                        new
                        {
                            type = "section",
                            text = new { type = "mrkdwn", text = payload.Body }
                        }
                    }
                };
            }
            else
            {
                messageBody = new { text = payload.Body };
            }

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
                var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                var sanitized = HttpDeliveryHelper.RedactSecret($"Slack webhook returned {statusCode}: {errorSnippet}", webhookUrl);

                _logger.LogDebug(
                    "Slack send failed. StatusCode: {StatusCode} FailureKind: {FailureKind}",
                    statusCode, failureKind);

                return Fail(
                    payload,
                    sanitized,
                    failureKind,
                    statusCode,
                    retryAfter);
            }

            _logger.LogDebug("Slack send succeeded. To: {To}", payload.To);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "slack",
                Recipient = payload.To,
                StatusCode = (int)response.StatusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var sanitized = HttpDeliveryHelper.RedactSecret(ex.Message, webhookUrl);
            var failureKind = HttpDeliveryHelper.ClassifyException(ex, ct);
            _logger.LogDebug("Slack send threw {ExceptionType} ({FailureKind}). To: {To}", ex.GetType().Name, failureKind, payload.To);
            return Fail(payload, sanitized, failureKind);
        }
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
        Provider = "slack",
        Recipient = payload.To,
        Error = error,
        FailureKind = failureKind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}
