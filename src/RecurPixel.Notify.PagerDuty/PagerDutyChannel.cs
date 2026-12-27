using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for PagerDuty Events API v2.
/// Sends alert events (<c>trigger</c>, <c>acknowledge</c>, <c>resolve</c>) to US or EU
/// PagerDuty enqueue endpoints with optional per-call dynamic overrides.
/// </summary>
public sealed class PagerDutyChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string StaticClientName = "pagerduty:default";
    internal const string DynamicClientName = "pagerduty:dynamic";
    internal const string UsEnqueueUrl = "https://events.pagerduty.com/v2/enqueue";
    internal const string EuEnqueueUrl = "https://events.eu.pagerduty.com/v2/enqueue";

    private static readonly HashSet<string> ValidActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "trigger",
        "acknowledge",
        "resolve"
    };

    private static readonly HashSet<string> ValidSeverities = new(StringComparer.OrdinalIgnoreCase)
    {
        "critical",
        "error",
        "warning",
        "info"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };

    private readonly PagerDutyOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PagerDutyChannel> _logger;

    /// <inheritdoc/>
    public override string ChannelName => "pagerduty";

    /// <summary>
    /// Initialises a new instance of <see cref="PagerDutyChannel"/>.
    /// </summary>
    public PagerDutyChannel(
        IOptions<PagerDutyOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<PagerDutyChannel> logger)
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

        if (!TryResolveEndpoint(channelOverride, properties, out var targetUri, out var useDynamicClient, out var isCustomOrigin, out var endpointError, out var endpointKind))
        {
            return Fail(payload, endpointError!, endpointKind);
        }

        // Prevent exfiltrating static routing_key to a different dynamic endpoint origin.
        var routingKey = !string.IsNullOrWhiteSpace(channelOverride?.Credential)
            ? channelOverride!.Credential!
            : !isCustomOrigin
                ? _options.RoutingKey
                : null;

        if (string.IsNullOrWhiteSpace(routingKey))
        {
            var msg = isCustomOrigin
                ? "Custom PagerDuty endpoint override requires NotificationChannelOverride.Credential (static RoutingKey is not sent to custom origins)."
                : "No PagerDuty routing_key provided. Configure PagerDutyOptions.RoutingKey or supply NotificationChannelOverride.Credential.";
            return Fail(payload, msg, isCustomOrigin ? FailureKind.InvalidPayload : FailureKind.Terminal);
        }

        var eventAction = (ResolveProperty(properties, "event_action") ?? "trigger").Trim().ToLowerInvariant();
        if (!ValidActions.Contains(eventAction))
        {
            return Fail(
                payload,
                $"Invalid PagerDuty event_action '{eventAction}'. Use 'trigger', 'acknowledge', or 'resolve'.",
                FailureKind.InvalidPayload);
        }

        var dedupKey = ResolveProperty(properties, "dedup_key")
            ?? ResolveProperty(properties, "delivery_id")
            ?? ResolveMetadataString(payload.Metadata, "dedup_key")
            ?? ResolveMetadataString(payload.Metadata, "delivery_id");

        if (!string.IsNullOrEmpty(dedupKey) && dedupKey.Length > 255)
        {
            return Fail(
                payload,
                "PagerDuty dedup_key must not exceed 255 characters.",
                FailureKind.InvalidPayload);
        }

        if (eventAction is "acknowledge" or "resolve" && string.IsNullOrWhiteSpace(dedupKey))
        {
            return Fail(
                payload,
                $"PagerDuty event_action '{eventAction}' requires a dedup_key (via Properties[\"dedup_key\"] or Properties[\"delivery_id\"]).",
                FailureKind.InvalidPayload);
        }

        PagerDutyEventPayload? eventPayload = null;
        if (eventAction == "trigger")
        {
            var severity = (ResolveProperty(properties, "severity") ?? _options.DefaultSeverity ?? "error").Trim().ToLowerInvariant();
            if (!ValidSeverities.Contains(severity))
            {
                return Fail(
                    payload,
                    $"Invalid PagerDuty severity '{severity}'. Use 'critical', 'error', 'warning', or 'info'.",
                    FailureKind.InvalidPayload);
            }

            var rawSummary = !string.IsNullOrWhiteSpace(payload.Subject) ? payload.Subject! : payload.Body;
            if (string.IsNullOrWhiteSpace(rawSummary))
            {
                return Fail(
                    payload,
                    "PagerDuty trigger events require a non-empty Subject or Body for payload.summary.",
                    FailureKind.InvalidPayload);
            }

            var summary = rawSummary.Length > 1024 ? rawSummary.Substring(0, 1024) : rawSummary;

            var sourceFromDestination = channelOverride?.Destination is not null &&
                !IsUrlOrRegion(channelOverride.Destination)
                ? channelOverride.Destination
                : null;

            var source = ResolveProperty(properties, "source")
                ?? sourceFromDestination
                ?? (!string.IsNullOrWhiteSpace(payload.To) ? payload.To : null)
                ?? (!string.IsNullOrWhiteSpace(_options.DefaultSource) ? _options.DefaultSource : "RecurPixel.Notify");

            Dictionary<string, object>? customDetails = null;
            if (!string.IsNullOrWhiteSpace(payload.Subject) && !string.IsNullOrWhiteSpace(payload.Body))
            {
                customDetails = new Dictionary<string, object> { ["body"] = payload.Body };
            }

            eventPayload = new PagerDutyEventPayload
            {
                Summary = summary,
                Severity = severity,
                Source = source,
                Timestamp = DateTimeOffset.UtcNow.ToString("O"),
                Component = ResolveProperty(properties, "component"),
                Group = ResolveProperty(properties, "group"),
                Class = ResolveProperty(properties, "class"),
                CustomDetails = customDetails
            };
        }

        var requestDto = new PagerDutyEnqueueRequest
        {
            RoutingKey = routingKey,
            EventAction = eventAction,
            DedupKey = string.IsNullOrWhiteSpace(dedupKey) ? null : dedupKey,
            Payload = eventPayload
        };

        _logger.LogDebug(
            "PagerDuty send attempt. Action: {Action} Endpoint: {Host} Dynamic: {Dynamic}",
            eventAction, targetUri!.IdnHost, channelOverride is not null);

        try
        {
            var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(requestDto, JsonOptions);
            using var request = new HttpRequestMessage(HttpMethod.Post, targetUri)
            {
                Content = new ByteArrayContent(bodyBytes)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
            {
                CharSet = Encoding.UTF8.WebName
            };

            var client = _httpClientFactory.CreateClient(useDynamicClient ? DynamicClientName : StaticClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var statusCode = (int)response.StatusCode;
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);

            if (!response.IsSuccessStatusCode)
            {
                var failureKind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                var sanitized = RedactSensitive($"PagerDuty returned {statusCode}: {raw}", routingKey, targetUri!);

                _logger.LogDebug(
                    "PagerDuty send failed. StatusCode: {StatusCode} FailureKind: {FailureKind}",
                    statusCode, failureKind);

                return Fail(payload, sanitized, failureKind, statusCode, retryAfter);
            }

            var responseDedupKey = TryExtractDedupKey(raw) ?? dedupKey;

            _logger.LogDebug("PagerDuty send succeeded. StatusCode: {StatusCode} DedupKey: {DedupKey}", statusCode, responseDedupKey);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "pagerduty",
                ProviderId = responseDedupKey,
                Recipient = payload.To,
                StatusCode = statusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var sanitized = RedactSensitive(ex.Message, routingKey, targetUri!);
            var failureKind = HttpDeliveryHelper.ClassifyException(ex, ct);
            _logger.LogDebug("PagerDuty send threw {ExceptionType} ({FailureKind}).", ex.GetType().Name, failureKind);
            return Fail(payload, sanitized, failureKind);
        }
    }

    private static string RedactSensitive(string message, string routingKey, Uri targetUri)
    {
        var result = HttpDeliveryHelper.RedactSecret(message, routingKey);
        if (!string.IsNullOrEmpty(targetUri.Query))
        {
            result = HttpDeliveryHelper.RedactSecret(result, targetUri.AbsoluteUri);
            result = HttpDeliveryHelper.RedactSecret(result, targetUri.Query);
        }
        return result;
    }

    private bool TryResolveEndpoint(
        NotificationChannelOverride? channelOverride,
        IReadOnlyDictionary<string, string>? properties,
        out Uri? uri,
        out bool useDynamicClient,
        out bool isCustomOrigin,
        out string? error,
        out FailureKind errorKind)
    {
        uri = null;
        useDynamicClient = false;
        isCustomOrigin = false;
        error = null;
        errorKind = FailureKind.InvalidPayload;

        var staticEndpointStr = !string.IsNullOrWhiteSpace(_options.BaseUrl)
            ? _options.BaseUrl
            : string.Equals(_options.Region, "eu", StringComparison.OrdinalIgnoreCase)
                ? EuEnqueueUrl
                : UsEnqueueUrl;
        Uri.TryCreate(staticEndpointStr, UriKind.Absolute, out var staticUri);

        var customUrl = ResolveProperty(properties, "base_url");
        if (string.IsNullOrWhiteSpace(customUrl) &&
            channelOverride?.Destination is not null &&
            (channelOverride.Destination.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             channelOverride.Destination.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            customUrl = channelOverride.Destination;
        }

        if (!string.IsNullOrWhiteSpace(customUrl))
        {
            useDynamicClient = true;
            if (!SsrfGuard.TryValidateUrl(
                    customUrl,
                    _options.AllowPrivateNetworks,
                    allowHttp: false,
                    _options.AllowCloudMetadata,
                    out uri,
                    out var validationError))
            {
                error = validationError ?? "Invalid PagerDuty endpoint URL.";
                errorKind = validationError is not null && validationError.Contains("SSRF", StringComparison.OrdinalIgnoreCase)
                    ? FailureKind.Terminal
                    : FailureKind.InvalidPayload;
                return false;
            }
            isCustomOrigin = staticUri is null || !IsSameOrigin(uri!, staticUri);
            return true;
        }

        var regionProp = ResolveProperty(properties, "region");
        if (string.IsNullOrWhiteSpace(regionProp) &&
            channelOverride?.Destination is not null &&
            (string.Equals(channelOverride.Destination, "us", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(channelOverride.Destination, "eu", StringComparison.OrdinalIgnoreCase)))
        {
            regionProp = channelOverride.Destination;
        }

        if (!string.IsNullOrWhiteSpace(regionProp))
        {
            if (string.Equals(regionProp, "eu", StringComparison.OrdinalIgnoreCase))
            {
                uri = new Uri(EuEnqueueUrl);
                return true;
            }
            if (string.Equals(regionProp, "us", StringComparison.OrdinalIgnoreCase))
            {
                uri = new Uri(UsEnqueueUrl);
                return true;
            }

            error = $"Invalid PagerDuty region '{regionProp}'. Use 'us' or 'eu'.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_options.BaseUrl))
        {
            if (_options.EnableStaticSsrfGuard)
            {
                if (!SsrfGuard.TryValidateUrl(
                        _options.BaseUrl,
                        _options.AllowPrivateNetworks,
                        allowHttp: false,
                        _options.AllowCloudMetadata,
                        out uri,
                        out var validationError))
                {
                    error = validationError ?? "Invalid PagerDuty BaseUrl.";
                    errorKind = validationError is not null && validationError.Contains("SSRF", StringComparison.OrdinalIgnoreCase)
                        ? FailureKind.Terminal
                        : FailureKind.InvalidPayload;
                    return false;
                }
                return true;
            }

            if (!Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out uri))
            {
                error = "PagerDutyOptions.BaseUrl is not a valid absolute URI.";
                return false;
            }
            return true;
        }

        uri = string.Equals(_options.Region, "eu", StringComparison.OrdinalIgnoreCase)
            ? new Uri(EuEnqueueUrl)
            : new Uri(UsEnqueueUrl);
        return true;
    }

    private static bool IsSameOrigin(Uri a, Uri b)
        => string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase)
        && a.Port == b.Port;

    private static bool IsUrlOrRegion(string value)
        => value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "us", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "eu", StringComparison.OrdinalIgnoreCase);

    private static string? TryExtractDedupKey(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("dedup_key", out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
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

    private static string? ResolveMetadataString(Dictionary<string, object>? metadata, string key)
    {
        if (metadata is not null &&
            metadata.TryGetValue(key, out var val) &&
            val is string s &&
            !string.IsNullOrWhiteSpace(s))
        {
            return s;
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
        Provider = "pagerduty",
        Recipient = payload.To,
        Error = error,
        FailureKind = failureKind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class PagerDutyEnqueueRequest
{
    [JsonPropertyName("routing_key")]
    public string RoutingKey { get; set; } = string.Empty;

    [JsonPropertyName("event_action")]
    public string EventAction { get; set; } = "trigger";

    [JsonPropertyName("dedup_key")]
    public string? DedupKey { get; set; }

    [JsonPropertyName("payload")]
    public PagerDutyEventPayload? Payload { get; set; }
}

internal sealed class PagerDutyEventPayload
{
    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("severity")]
    public string Severity { get; set; } = "error";

    [JsonPropertyName("source")]
    public string Source { get; set; } = string.Empty;

    [JsonPropertyName("timestamp")]
    public string? Timestamp { get; set; }

    [JsonPropertyName("component")]
    public string? Component { get; set; }

    [JsonPropertyName("group")]
    public string? Group { get; set; }

    [JsonPropertyName("class")]
    public string? Class { get; set; }

    [JsonPropertyName("custom_details")]
    public Dictionary<string, object>? CustomDetails { get; set; }
}
