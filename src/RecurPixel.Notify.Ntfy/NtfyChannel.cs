using System;
using System.Collections.Generic;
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
/// Notification channel adapter for ntfy (<c>https://ntfy.sh</c> or self-hosted ntfy servers).
/// Publishes UTF-8 text payloads to <c>POST {BaseUrl}/{Topic}</c> with optional headers
/// (<c>Title</c>, <c>Priority</c>, <c>Tags</c>, <c>Click</c>, <c>Markdown</c>),
/// Bearer/Basic auth, dynamic overrides, and SSRF protection.
/// </summary>
public sealed class NtfyChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string StaticClientName = "ntfy:default";
    internal const string DynamicClientName = "ntfy:dynamic";
    internal const string DefaultBaseUrl = "https://ntfy.sh";

    private static readonly HashSet<string> ValidPriorities = new(StringComparer.OrdinalIgnoreCase)
    {
        "1", "2", "3", "4", "5",
        "min", "low", "default", "high", "max", "urgent"
    };

    private readonly NtfyOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<NtfyChannel> _logger;

    /// <inheritdoc/>
    public override string ChannelName => "ntfy";

    /// <summary>
    /// Initialises a new instance of <see cref="NtfyChannel"/>.
    /// </summary>
    public NtfyChannel(
        IOptions<NtfyOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<NtfyChannel> logger)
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
            return Task.FromResult(Fail(payload, string.Empty, "NotificationChannelOverride cannot be null.", FailureKind.InvalidPayload));

        return SendCoreAsync(payload, channelOverride, ct);
    }

    private async Task<NotifyResult> SendCoreAsync(
        NotificationPayload payload,
        NotificationChannelOverride? channelOverride,
        CancellationToken ct)
    {
        var isDynamic = channelOverride is not null;
        var properties = channelOverride?.Properties;

        if (!TryResolveTarget(payload, channelOverride, properties, out var targetUri, out var topic, out var useDynamicClient, out var isCustomServer, out var targetError, out var targetErrorKind))
        {
            return Fail(payload, topic ?? string.Empty, targetError!, targetErrorKind);
        }

        var title = ResolveProperty(properties, "title") ?? payload.Subject;
        var priority = ResolveProperty(properties, "priority") ?? _options.Priority;
        var tags = ResolveProperty(properties, "tags") ?? _options.Tags;
        var click = ResolveProperty(properties, "click") ?? _options.ClickUrl;
        var markdownProp = ResolveProperty(properties, "markdown");
        var useMarkdown = markdownProp is not null
            ? IsTruthy(markdownProp)
            : _options.Markdown;

        if (!string.IsNullOrWhiteSpace(priority) && !ValidPriorities.Contains(priority.Trim()))
        {
            return Fail(payload, topic!, $"Invalid ntfy Priority '{priority}'. Use 1-5 or min/low/default/high/max/urgent.", FailureKind.InvalidPayload);
        }

        if (!IsSafeHeaderValue(title) || !IsSafeHeaderValue(priority) || !IsSafeHeaderValue(tags) || !IsSafeHeaderValue(click))
        {
            return Fail(payload, topic!, "ntfy header value contains invalid control characters.", FailureKind.InvalidPayload);
        }

        if (!string.IsNullOrWhiteSpace(click) && !IsAscii(click))
        {
            return Fail(payload, topic!, "ntfy Click URL header must contain ASCII characters only.", FailureKind.InvalidPayload);
        }

        // Prevent exfiltrating static credentials to a different dynamic server origin.
        var (authHeader, secretsToRedact) = ResolveAuthorization(channelOverride?.Credential, allowStaticFallback: !isCustomServer);
        if (!IsSafeHeaderValue(authHeader))
        {
            return Fail(payload, topic!, "ntfy Authorization header contains invalid control characters.", FailureKind.InvalidPayload);
        }

        _logger.LogDebug(
            "Ntfy send attempt. Topic: {Topic} Host: {Host} Dynamic: {Dynamic}",
            topic, targetUri!.IdnHost, isDynamic);

        try
        {
            var bodyBytes = Encoding.UTF8.GetBytes(payload.Body ?? string.Empty);
            using var request = new HttpRequestMessage(HttpMethod.Post, targetUri)
            {
                Content = new ByteArrayContent(bodyBytes)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain")
            {
                CharSet = Encoding.UTF8.WebName
            };

            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            if (!string.IsNullOrWhiteSpace(title))
                request.Headers.TryAddWithoutValidation("Title", EncodeHeaderValueIfNonAscii(title));

            if (!string.IsNullOrWhiteSpace(priority))
                request.Headers.TryAddWithoutValidation("Priority", priority.Trim());

            if (!string.IsNullOrWhiteSpace(tags))
                request.Headers.TryAddWithoutValidation("Tags", EncodeHeaderValueIfNonAscii(tags));

            if (!string.IsNullOrWhiteSpace(click))
                request.Headers.TryAddWithoutValidation("Click", click);

            if (useMarkdown)
                request.Headers.TryAddWithoutValidation("Markdown", "yes");

            if (!string.IsNullOrWhiteSpace(authHeader))
                request.Headers.TryAddWithoutValidation("Authorization", authHeader);

            var client = _httpClientFactory.CreateClient(useDynamicClient ? DynamicClientName : StaticClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var statusCode = (int)response.StatusCode;
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);

            if (!response.IsSuccessStatusCode)
            {
                var failureKind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                var sanitized = RedactAll($"ntfy returned {statusCode}: {raw}", secretsToRedact);

                _logger.LogDebug(
                    "Ntfy send failed. StatusCode: {StatusCode} FailureKind: {FailureKind}",
                    statusCode, failureKind);

                return Fail(payload, topic!, sanitized, failureKind, statusCode, retryAfter);
            }

            var messageId = TryExtractMessageId(raw);

            _logger.LogDebug("Ntfy send succeeded. Topic: {Topic} MessageId: {MessageId}", topic, messageId);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "ntfy",
                ProviderId = messageId,
                Recipient = topic,
                StatusCode = statusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var sanitized = RedactAll(ex.Message, secretsToRedact);
            var failureKind = HttpDeliveryHelper.ClassifyException(ex, ct);
            _logger.LogDebug("Ntfy send threw {ExceptionType} ({FailureKind}). Topic: {Topic}", ex.GetType().Name, failureKind, topic);
            return Fail(payload, topic!, sanitized, failureKind);
        }
    }

    private bool TryResolveTarget(
        NotificationPayload payload,
        NotificationChannelOverride? channelOverride,
        IReadOnlyDictionary<string, string>? properties,
        out Uri? targetUri,
        out string? topic,
        out bool useDynamicClient,
        out bool isCustomServer,
        out string? error,
        out FailureKind errorKind)
    {
        targetUri = null;
        topic = null;
        useDynamicClient = false;
        isCustomServer = false;
        error = null;
        errorKind = FailureKind.InvalidPayload;

        var staticBaseStr = !string.IsNullOrWhiteSpace(_options.BaseUrl) ? _options.BaseUrl : DefaultBaseUrl;
        Uri.TryCreate(staticBaseStr, UriKind.Absolute, out var staticBaseUri);

        // Case 1: Full URL supplied in NotificationChannelOverride.Destination (e.g. https://ntfy.example.com/alerts)
        if (channelOverride?.Destination is not null &&
            (channelOverride.Destination.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             channelOverride.Destination.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            if (!SsrfGuard.TryValidateUrl(
                    channelOverride.Destination,
                    _options.AllowPrivateNetworks,
                    _options.AllowHttp,
                    _options.AllowCloudMetadata,
                    out var parsedFull,
                    out var validationError))
            {
                error = validationError ?? "Invalid ntfy destination URL.";
                errorKind = validationError is not null && validationError.Contains("SSRF", StringComparison.OrdinalIgnoreCase)
                    ? FailureKind.Terminal
                    : FailureKind.InvalidPayload;
                return false;
            }

            if (!string.IsNullOrEmpty(parsedFull!.Query))
            {
                error = "ntfy destination URL must not contain query parameters.";
                return false;
            }

            var rawPath = parsedFull.AbsolutePath.Trim('/');
            if (string.IsNullOrEmpty(rawPath) || rawPath.Contains("..", StringComparison.Ordinal))
            {
                error = "ntfy destination URL must include a valid topic path segment.";
                return false;
            }

            var lastSlash = rawPath.LastIndexOf('/');
            var extractedTopic = lastSlash >= 0 ? rawPath.Substring(lastSlash + 1) : rawPath;
            if (!IsValidTopic(extractedTopic))
            {
                error = "Invalid ntfy topic in destination URL.";
                return false;
            }

            targetUri = parsedFull;
            topic = extractedTopic;
            useDynamicClient = true;
            isCustomServer = staticBaseUri is null || !IsSameOrigin(parsedFull, staticBaseUri);
            return true;
        }

        // Case 2: BaseUrl + Topic
        var dynamicBaseUrl = ResolveProperty(properties, "base_url");
        var hasDynamicBaseUrl = !string.IsNullOrWhiteSpace(dynamicBaseUrl);
        var baseUrl = hasDynamicBaseUrl ? dynamicBaseUrl! : staticBaseStr;

        var resolvedTopic = !string.IsNullOrWhiteSpace(channelOverride?.Destination)
            ? channelOverride!.Destination
            : !string.IsNullOrWhiteSpace(payload.To)
                ? payload.To
                : _options.Topic;

        if (string.IsNullOrWhiteSpace(resolvedTopic))
        {
            error = "No ntfy topic provided. Set NotificationChannelOverride.Destination, payload.To, or NtfyOptions.Topic.";
            return false;
        }

        if (!IsValidTopic(resolvedTopic))
        {
            error = "Invalid ntfy topic. Topics must not contain '/', '\\', '..', '?', '#', '%', whitespace, or control characters.";
            return false;
        }

        Uri baseUri;
        if (hasDynamicBaseUrl || _options.EnableStaticSsrfGuard)
        {
            if (!SsrfGuard.TryValidateUrl(
                    baseUrl,
                    _options.AllowPrivateNetworks,
                    _options.AllowHttp,
                    _options.AllowCloudMetadata,
                    out var validatedBase,
                    out var validationError))
            {
                error = validationError ?? "Invalid ntfy BaseUrl.";
                errorKind = validationError is not null && validationError.Contains("SSRF", StringComparison.OrdinalIgnoreCase)
                    ? FailureKind.Terminal
                    : FailureKind.InvalidPayload;
                return false;
            }
            baseUri = validatedBase!;
        }
        else if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out baseUri!))
        {
            error = "NtfyOptions.BaseUrl is not a valid absolute URI.";
            return false;
        }

        if (!string.IsNullOrEmpty(baseUri.Query))
        {
            error = "ntfy BaseUrl must not contain query parameters.";
            return false;
        }

        targetUri = new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/" + resolvedTopic);
        topic = resolvedTopic;
        useDynamicClient = hasDynamicBaseUrl;
        isCustomServer = hasDynamicBaseUrl && (staticBaseUri is null || !IsSameOrigin(baseUri, staticBaseUri));
        return true;
    }

    private static bool IsSameOrigin(Uri a, Uri b)
        => string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase)
        && a.Port == b.Port;

    internal static bool IsValidTopic(string topic)
    {
        if (string.IsNullOrWhiteSpace(topic))
            return false;

        if (topic.Contains("..", StringComparison.Ordinal))
            return false;

        for (var i = 0; i < topic.Length; i++)
        {
            var c = topic[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c is '/' or '\\' or '?' or '#' or '%')
                return false;
        }

        return true;
    }

    private (string? authHeader, List<string> secrets) ResolveAuthorization(string? dynamicCredential, bool allowStaticFallback)
    {
        var secrets = new List<string>();

        if (!string.IsNullOrWhiteSpace(dynamicCredential))
        {
            secrets.Add(dynamicCredential);

            if (dynamicCredential.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
                dynamicCredential.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                var tokenPart = dynamicCredential.Substring(dynamicCredential.IndexOf(' ') + 1);
                if (!string.IsNullOrEmpty(tokenPart))
                    secrets.Add(tokenPart);
                return (dynamicCredential, secrets);
            }

            var colonIdx = dynamicCredential.IndexOf(':');
            if (colonIdx >= 0 && !dynamicCredential.StartsWith("tk_", StringComparison.OrdinalIgnoreCase))
            {
                var passwordPart = dynamicCredential.Substring(colonIdx + 1);
                if (!string.IsNullOrEmpty(passwordPart))
                    secrets.Add(passwordPart);
                var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(dynamicCredential));
                secrets.Add(encoded);
                return ($"Basic {encoded}", secrets);
            }

            return ($"Bearer {dynamicCredential}", secrets);
        }

        if (!allowStaticFallback)
            return (null, secrets);

        if (!string.IsNullOrWhiteSpace(_options.AccessToken))
        {
            secrets.Add(_options.AccessToken);
            return ($"Bearer {_options.AccessToken}", secrets);
        }

        if (!string.IsNullOrWhiteSpace(_options.Username))
        {
            var rawPair = $"{_options.Username}:{_options.Password ?? string.Empty}";
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawPair));
            secrets.Add(rawPair);
            if (!string.IsNullOrEmpty(_options.Password))
                secrets.Add(_options.Password);
            secrets.Add(encoded);
            return ($"Basic {encoded}", secrets);
        }

        return (null, secrets);
    }

    internal static string EncodeHeaderValueIfNonAscii(string value)
    {
        if (IsAscii(value))
            return value;

        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        return $"=?UTF-8?B?{encoded}?=";
    }

    private static bool IsAscii(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] >= 0x80)
                return false;
        }
        return true;
    }

    private static string RedactAll(string message, List<string> secrets)
    {
        var result = message;
        for (var i = 0; i < secrets.Count; i++)
            result = HttpDeliveryHelper.RedactSecret(result, secrets[i]);
        return result;
    }

    private static string? TryExtractMessageId(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("id", out var idProp) &&
                idProp.ValueKind == JsonValueKind.String)
            {
                return idProp.GetString();
            }
        }
        catch
        {
            // Ignore non-JSON bodies
        }

        return null;
    }

    private static bool IsTruthy(string value)
        => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "1", StringComparison.Ordinal);

    private static bool IsSafeHeaderValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return true;

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\r' || c == '\n' || c == '\0' || (char.IsControl(c) && c != '\t'))
                return false;
        }
        return true;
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
        Provider = "ntfy",
        Recipient = recipient,
        Error = error,
        FailureKind = failureKind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}
