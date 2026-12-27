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
/// Notification channel adapter for Microsoft Teams.
/// Delivers messages via legacy Incoming Webhooks (MessageCard) or Power Automate Workflows (AdaptiveCard)
/// with optional per-call dynamic overrides.
/// </summary>
public sealed class TeamsChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string StaticClientName = "teams:default";
    internal const string DynamicClientName = "teams:dynamic";

    private static readonly Regex SigQueryPattern = new(
        @"([?&]sig=)[^&\s]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    private readonly TeamsOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<TeamsChannel> _logger;

    /// <inheritdoc/>
    public override string ChannelName => "teams";

    /// <summary>
    /// Initialises a new instance of <see cref="TeamsChannel"/>.
    /// </summary>
    public TeamsChannel(
        IOptions<TeamsOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<TeamsChannel> logger)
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
                "No Teams webhook URL provided. Configure TeamsOptions.WebhookUrl or supply NotificationChannelOverride.Destination.",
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
                return Fail(payload, validationError ?? "Invalid Teams webhook URL.", kind);
            }
            targetUri = validatedUri!;
        }
        else if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out targetUri!))
        {
            return Fail(payload, "Teams webhook URL is not a valid absolute URI.", FailureKind.InvalidPayload);
        }

        _logger.LogDebug(
            "Teams send attempt. To: {To} Subject: {Subject} Dynamic: {Dynamic}",
            payload.To, payload.Subject, hasDynamicDestination);

        try
        {
            var useAdaptiveCard = ShouldUseAdaptiveCard(targetUri, channelOverride?.Properties);
            byte[] bodyBytes = useAdaptiveCard
                ? BuildAdaptiveCardBytes(payload)
                : BuildMessageCardBytes(payload);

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
            var statusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                var errorSnippet = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);
                var failureKind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                var sanitizedError = RedactWebhookUrl($"Teams webhook returned {statusCode}: {errorSnippet}", webhookUrl, targetUri);

                _logger.LogDebug(
                    "Teams send failed. StatusCode: {StatusCode} FailureKind: {FailureKind}",
                    statusCode, failureKind);

                return Fail(
                    payload,
                    sanitizedError,
                    failureKind,
                    statusCode,
                    retryAfter);
            }

            // Legacy Teams O365 connectors return HTTP 200 OK with body "1" on success
            // and plain-text error messages (still HTTP 200) on payload rejection.
            if (response.StatusCode == HttpStatusCode.OK && !useAdaptiveCard)
            {
                var responseSnippet = (await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct)).Trim();
                if (!string.IsNullOrEmpty(responseSnippet) &&
                    !string.Equals(responseSnippet, "1", StringComparison.Ordinal) &&
                    !responseSnippet.StartsWith("{", StringComparison.Ordinal))
                {
                    _logger.LogDebug("Teams webhook returned HTTP 200 with error body.");
                    return Fail(
                        payload,
                        RedactWebhookUrl($"Teams webhook rejected payload (HTTP 200): {responseSnippet}", webhookUrl, targetUri),
                        FailureKind.InvalidPayload,
                        statusCode);
                }
            }

            _logger.LogDebug("Teams send succeeded. To: {To}", payload.To);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "teams",
                Recipient = payload.To,
                StatusCode = statusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var sanitized = RedactWebhookUrl(ex.Message, webhookUrl, targetUri);
            var failureKind = HttpDeliveryHelper.ClassifyException(ex, ct);
            _logger.LogDebug("Teams send threw {ExceptionType} ({FailureKind}). To: {To}", ex.GetType().Name, failureKind, payload.To);
            return Fail(payload, sanitized, failureKind);
        }
    }

    private static bool ShouldUseAdaptiveCard(Uri targetUri, IReadOnlyDictionary<string, string>? properties)
    {
        if (properties is not null)
        {
            foreach (var kvp in properties)
            {
                if (string.Equals(kvp.Key, "format", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(kvp.Value, "adaptive_card", StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (string.Equals(kvp.Value, "message_card", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
            }
        }

        var host = targetUri.IdnHost;
        return host.EndsWith(".logic.azure.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".api.powerplatform.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".powerplatform.microsoft.us", StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] BuildMessageCardBytes(NotificationPayload payload)
    {
        var card = new TeamsMessageCard
        {
            Type = "MessageCard",
            Context = "https://schema.org/extensions",
            ThemeColor = "0078D4",
            Summary = payload.Subject ?? payload.Body,
            Title = payload.Subject ?? string.Empty,
            Text = payload.Body
        };
        return JsonSerializer.SerializeToUtf8Bytes(card);
    }

    private static byte[] BuildAdaptiveCardBytes(NotificationPayload payload)
    {
        var bodyBlocks = new List<object>();
        if (!string.IsNullOrWhiteSpace(payload.Subject))
        {
            bodyBlocks.Add(new
            {
                type = "TextBlock",
                size = "Medium",
                weight = "Bolder",
                text = payload.Subject,
                wrap = true
            });
        }

        bodyBlocks.Add(new
        {
            type = "TextBlock",
            text = payload.Body,
            wrap = true
        });

        var envelope = new
        {
            type = "message",
            attachments = new object[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.adaptive",
                    contentUrl = (string?)null,
                    content = new TeamsAdaptiveCardContent
                    {
                        Body = bodyBlocks
                    }
                }
            }
        };

        return JsonSerializer.SerializeToUtf8Bytes(envelope);
    }

    private static string RedactWebhookUrl(string message, string rawUrl, Uri targetUri)
    {
        var redacted = HttpDeliveryHelper.RedactSecret(message, rawUrl);
        redacted = HttpDeliveryHelper.RedactSecret(redacted, targetUri.AbsoluteUri);
        if (!string.IsNullOrEmpty(targetUri.Query))
            redacted = HttpDeliveryHelper.RedactSecret(redacted, targetUri.Query);
        return SigQueryPattern.Replace(redacted, "$1[REDACTED]");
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
        Provider = "teams",
        Recipient = payload.To,
        Error = error,
        FailureKind = failureKind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class TeamsMessageCard
{
    [JsonPropertyName("@type")]
    public string Type { get; set; } = "MessageCard";

    [JsonPropertyName("@context")]
    public string Context { get; set; } = "https://schema.org/extensions";

    [JsonPropertyName("themeColor")]
    public string ThemeColor { get; set; } = "0078D4";

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

internal sealed class TeamsAdaptiveCardContent
{
    [JsonPropertyName("$schema")]
    public string Schema { get; set; } = "http://adaptivecards.io/schemas/adaptive-card.json";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "AdaptiveCard";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.4";

    [JsonPropertyName("body")]
    public List<object> Body { get; set; } = new();
}
