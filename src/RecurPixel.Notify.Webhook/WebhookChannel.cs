using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Outbound webhook notification channel adapter.
/// Sends <see cref="NotificationPayload.Body"/> verbatim as UTF-8 bytes with optional
/// HMAC-SHA256 signing (<c>X-Notify-Timestamp</c>, <c>X-Notify-Signature</c>),
/// idempotent delivery ID (<c>X-Notify-Delivery-Id</c>), bounded 4 KB error snippets,
/// and DNS-resolved SSRF protection.
/// </summary>
public sealed class WebhookChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string ClientName = "webhook:default";
    internal const string TimestampHeaderName = "X-Notify-Timestamp";
    internal const string SignatureHeaderName = "X-Notify-Signature";

    private static readonly HashSet<string> RestrictedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host",
        "Content-Length",
        "Transfer-Encoding",
        "Connection",
        "Keep-Alive",
        "Proxy-Authenticate",
        "Proxy-Authorization",
        "TE",
        "Trailer",
        "Upgrade",
        "Cookie",
        TimestampHeaderName,
        SignatureHeaderName
    };

    private readonly WebhookOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<WebhookChannel> _logger;

    /// <inheritdoc/>
    public override string ChannelName => "webhook";

    /// <summary>
    /// Initialises a new instance of <see cref="WebhookChannel"/>.
    /// </summary>
    public WebhookChannel(
        IOptions<WebhookOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<WebhookChannel> logger)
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
        var properties = channelOverride?.Properties;

        var targetUrl = !string.IsNullOrWhiteSpace(channelOverride?.Destination)
            ? channelOverride!.Destination
            : _options.Url;

        if (string.IsNullOrWhiteSpace(targetUrl))
        {
            return Fail(
                payload,
                "No webhook URL provided. Configure WebhookOptions.Url or supply NotificationChannelOverride.Destination.",
                FailureKind.Terminal);
        }

        if (!SsrfGuard.TryValidateUrl(
                targetUrl,
                _options.AllowPrivateNetworks,
                _options.AllowHttp,
                _options.AllowCloudMetadata,
                out var targetUri,
                out var validationError))
        {
            var kind = validationError is not null && validationError.Contains("SSRF", StringComparison.OrdinalIgnoreCase)
                ? FailureKind.Terminal
                : FailureKind.InvalidPayload;
            return Fail(payload, validationError ?? "Invalid webhook URL.", kind);
        }

        var contentTypeRaw = ResolveProperty(properties, "content_type") ?? _options.ContentType;
        if (string.IsNullOrWhiteSpace(contentTypeRaw) || !MediaTypeHeaderValue.TryParse(contentTypeRaw, out var mediaType))
        {
            return Fail(payload, "Invalid webhook Content-Type header value.", FailureKind.InvalidPayload);
        }
        mediaType.CharSet ??= Encoding.UTF8.WebName;

        var deliveryIdHeaderName = ResolveProperty(properties, "delivery_id_header") ?? _options.DeliveryIdHeaderName;
        if (string.IsNullOrWhiteSpace(deliveryIdHeaderName) ||
            !IsSafeHeaderToken(deliveryIdHeaderName) ||
            RestrictedHeaders.Contains(deliveryIdHeaderName))
        {
            return Fail(payload, "Invalid webhook delivery ID header name.", FailureKind.InvalidPayload);
        }

        var deliveryId = ResolveDeliveryId(properties, payload.Metadata);
        if (!IsSafeHeaderValue(deliveryId))
        {
            return Fail(payload, "Invalid webhook delivery ID value.", FailureKind.InvalidPayload);
        }

        var hasDynamicDestination = !string.IsNullOrWhiteSpace(channelOverride?.Destination);
        var isCustomOrigin = false;
        if (hasDynamicDestination && Uri.TryCreate(_options.Url, UriKind.Absolute, out var staticUri))
        {
            isCustomOrigin = !string.Equals(targetUri!.Scheme, staticUri.Scheme, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(targetUri.IdnHost, staticUri.IdnHost, StringComparison.OrdinalIgnoreCase)
                || targetUri.Port != staticUri.Port;
        }
        else if (hasDynamicDestination && string.IsNullOrWhiteSpace(_options.Url))
        {
            isCustomOrigin = true;
        }

        var hasDynamicCredential = channelOverride?.Credential is not null;
        var signingSecret = hasDynamicCredential
            ? channelOverride!.Credential
            : !isCustomOrigin
                ? _options.SigningSecret
                : null;

        var previousSecret = ResolveProperty(properties, "previous_secret")
            ?? (!hasDynamicCredential && !isCustomOrigin ? _options.PreviousSigningSecret : null);

        var bodyBytes = Encoding.UTF8.GetBytes(payload.Body ?? string.Empty);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        _logger.LogDebug(
            "Webhook send attempt. To: {To} DeliveryId: {DeliveryId} Dynamic: {Dynamic}",
            payload.To, deliveryId, channelOverride is not null);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, targetUri!)
            {
                Content = new ByteArrayContent(bodyBytes)
            };
            request.Content.Headers.ContentType = mediaType;

            request.Headers.TryAddWithoutValidation(TimestampHeaderName, timestamp);
            request.Headers.TryAddWithoutValidation(deliveryIdHeaderName, deliveryId);

            if (!string.IsNullOrEmpty(signingSecret))
            {
                var signature = ComputeSignature(signingSecret, timestamp, bodyBytes);
                if (!string.IsNullOrEmpty(previousSecret))
                {
                    signature = $"{signature},{ComputeSignature(previousSecret, timestamp, bodyBytes)}";
                }
                request.Headers.TryAddWithoutValidation(SignatureHeaderName, signature);
            }

            if (properties is not null)
            {
                foreach (var kvp in properties)
                {
                    if (!kvp.Key.StartsWith("header:", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var headerName = kvp.Key.Substring(7);
                    if (string.IsNullOrWhiteSpace(headerName) ||
                        !IsSafeHeaderToken(headerName) ||
                        RestrictedHeaders.Contains(headerName) ||
                        string.Equals(headerName, deliveryIdHeaderName, StringComparison.OrdinalIgnoreCase))
                    {
                        return Fail(payload, $"Header '{headerName}' is not permitted on webhook requests.", FailureKind.InvalidPayload);
                    }

                    if (!IsSafeHeaderValue(kvp.Value))
                    {
                        return Fail(payload, $"Header '{headerName}' contains invalid control characters.", FailureKind.InvalidPayload);
                    }

                    request.Headers.TryAddWithoutValidation(headerName, kvp.Value);
                }
            }

            var client = _httpClientFactory.CreateClient(ClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var statusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                var errorSnippet = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);
                var failureKind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                var sanitized = HttpDeliveryHelper.RedactSecret($"Webhook returned {statusCode}: {errorSnippet}", targetUrl);
                sanitized = HttpDeliveryHelper.RedactSecret(sanitized, signingSecret);
                sanitized = HttpDeliveryHelper.RedactSecret(sanitized, previousSecret);

                _logger.LogDebug(
                    "Webhook send failed. StatusCode: {StatusCode} FailureKind: {FailureKind} DeliveryId: {DeliveryId}",
                    statusCode, failureKind, deliveryId);

                return Fail(
                    payload,
                    sanitized,
                    failureKind,
                    statusCode,
                    retryAfter);
            }

            _logger.LogDebug("Webhook send succeeded. DeliveryId: {DeliveryId}", deliveryId);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "webhook",
                ProviderId = deliveryId,
                Recipient = payload.To,
                StatusCode = statusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var sanitized = HttpDeliveryHelper.RedactSecret(ex.Message, targetUrl);
            sanitized = HttpDeliveryHelper.RedactSecret(sanitized, signingSecret);
            sanitized = HttpDeliveryHelper.RedactSecret(sanitized, previousSecret);
            var failureKind = HttpDeliveryHelper.ClassifyException(ex, ct);

            _logger.LogDebug(
                "Webhook send threw {ExceptionType} ({FailureKind}). DeliveryId: {DeliveryId}",
                ex.GetType().Name, failureKind, deliveryId);

            return Fail(payload, sanitized, failureKind);
        }
    }

    /// <summary>
    /// Computes <c>v1=&lt;64-lowercase-hex&gt;</c> HMAC-SHA256 over <c>{timestamp}.{bodyBytes}</c>.
    /// </summary>
    internal static string ComputeSignature(string secret, string timestamp, byte[] bodyBytes)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var prefixBytes = Encoding.ASCII.GetBytes(timestamp + ".");

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, keyBytes);
        hmac.AppendData(prefixBytes);
        hmac.AppendData(bodyBytes);
        var hash = hmac.GetHashAndReset();

        return "v1=" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string ResolveDeliveryId(
        IReadOnlyDictionary<string, string>? properties,
        Dictionary<string, object>? metadata)
    {
        var fromProps = ResolveProperty(properties, "delivery_id");
        if (!string.IsNullOrWhiteSpace(fromProps))
            return fromProps;

        if (metadata is not null &&
            metadata.TryGetValue("delivery_id", out var metaVal) &&
            metaVal is string metaStr &&
            !string.IsNullOrWhiteSpace(metaStr))
        {
            return metaStr;
        }

        return Guid.NewGuid().ToString("D");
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

    private static bool IsSafeHeaderToken(string name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c <= 0x20 || c >= 0x7F || c is '(' or ')' or '<' or '>' or '@' or ',' or ';' or ':' or '\\' or '"' or '/' or '[' or ']' or '?' or '=' or '{' or '}')
                return false;
        }
        return true;
    }

    private static bool IsSafeHeaderValue(string? value)
    {
        if (value is null)
            return false;

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\r' || c == '\n' || c == '\0' || (char.IsControl(c) && c != '\t'))
                return false;
        }
        return true;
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
        Provider = "webhook",
        Recipient = payload.To,
        Error = error,
        FailureKind = failureKind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}
