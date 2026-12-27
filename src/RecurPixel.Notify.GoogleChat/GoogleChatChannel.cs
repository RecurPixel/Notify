using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Google Chat Incoming Webhooks.
/// Supports plain text, optional <c>cardsV2</c> JSON arrays, <c>threadKey</c> threading,
/// and per-call dynamic overrides with SSRF protection.
/// </summary>
public sealed class GoogleChatChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string StaticClientName = "googlechat:default";
    internal const string DynamicClientName = "googlechat:dynamic";

    private static readonly Regex QuerySecretPattern = new(
        @"([?&](?:key|token)=)[^&\s]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    private readonly GoogleChatOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<GoogleChatChannel> _logger;

    /// <inheritdoc/>
    public override string ChannelName => "googlechat";

    /// <summary>
    /// Initialises a new instance of <see cref="GoogleChatChannel"/>.
    /// </summary>
    public GoogleChatChannel(
        IOptions<GoogleChatOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<GoogleChatChannel> logger)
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
        var properties = channelOverride?.Properties;

        var webhookUrl = hasDynamicDestination
            ? channelOverride!.Destination!
            : _options.WebhookUrl;

        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            return Fail(
                payload,
                "No Google Chat webhook URL provided. Configure GoogleChatOptions.WebhookUrl or supply NotificationChannelOverride.Destination.",
                FailureKind.Terminal);
        }

        Uri baseUri;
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
                return Fail(payload, validationError ?? "Invalid Google Chat webhook URL.", kind);
            }
            baseUri = validatedUri!;
        }
        else if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out baseUri!))
        {
            return Fail(payload, "Google Chat webhook URL is not a valid absolute URI.", FailureKind.InvalidPayload);
        }

        var threadKey = ResolveProperty(properties, "threadKey") ?? ResolveProperty(properties, "thread_key");
        var replyOption = ResolveProperty(properties, "messageReplyOption") ?? ResolveProperty(properties, "message_reply_option");
        var targetUri = AppendThreadingQuery(baseUri, threadKey, replyOption);

        var cardsV2Json = ResolveProperty(properties, "cardsV2") ?? ResolveProperty(properties, "cards_v2");
        if (!TryBuildRequestBody(payload, threadKey, cardsV2Json, out var bodyBytes, out var bodyError))
        {
            return Fail(payload, bodyError!, FailureKind.InvalidPayload);
        }

        var safeRecipient = SanitizeRecipient(payload.To, webhookUrl);

        _logger.LogDebug(
            "GoogleChat send attempt. To: {To} Subject: {Subject} Dynamic: {Dynamic}",
            safeRecipient, payload.Subject, hasDynamicDestination);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, targetUri)
            {
                Content = new ByteArrayContent(bodyBytes!)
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
                var sanitizedError = RedactSecrets($"Google Chat webhook returned {statusCode}: {errorSnippet}", webhookUrl, targetUri);

                _logger.LogDebug(
                    "GoogleChat send failed. StatusCode: {StatusCode} FailureKind: {FailureKind}",
                    statusCode, failureKind);

                return Fail(payload, sanitizedError, failureKind, statusCode, retryAfter, safeRecipient);
            }

            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);
            var messageName = TryExtractMessageName(raw);

            _logger.LogDebug("GoogleChat send succeeded. MessageName: {MessageName}", messageName);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "googlechat",
                ProviderId = messageName,
                Recipient = safeRecipient,
                StatusCode = statusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var sanitized = RedactSecrets(ex.Message, webhookUrl, targetUri);
            var failureKind = HttpDeliveryHelper.ClassifyException(ex, ct);
            _logger.LogDebug("GoogleChat send threw {ExceptionType} ({FailureKind}).", ex.GetType().Name, failureKind);
            return Fail(payload, sanitized, failureKind, recipient: safeRecipient);
        }
    }

    private static Uri AppendThreadingQuery(Uri baseUri, string? threadKey, string? replyOption)
    {
        if (string.IsNullOrWhiteSpace(threadKey) && string.IsNullOrWhiteSpace(replyOption))
            return baseUri;

        var builder = new UriBuilder(baseUri);
        var query = builder.Query.TrimStart('?');
        var sep = string.IsNullOrEmpty(query) ? string.Empty : "&";
        var effectiveReplyOption = string.IsNullOrWhiteSpace(replyOption)
            ? "REPLY_MESSAGE_FALLBACK_TO_NEW_THREAD"
            : replyOption;

        builder.Query = $"{query}{sep}messageReplyOption={Uri.EscapeDataString(effectiveReplyOption)}";
        return builder.Uri;
    }

    private static bool TryBuildRequestBody(
        NotificationPayload payload,
        string? threadKey,
        string? cardsV2Json,
        out byte[]? bodyBytes,
        out string? error)
    {
        bodyBytes = null;
        error = null;

        var text = string.IsNullOrWhiteSpace(payload.Subject)
            ? payload.Body
            : string.IsNullOrWhiteSpace(payload.Body)
                ? $"*{payload.Subject}*"
                : $"*{payload.Subject}*\n{payload.Body}";

        var dict = new Dictionary<string, object>();

        if (!string.IsNullOrEmpty(text))
            dict["text"] = text;

        if (!string.IsNullOrWhiteSpace(threadKey))
            dict["thread"] = new { threadKey };

        if (!string.IsNullOrWhiteSpace(cardsV2Json))
        {
            try
            {
                using var doc = JsonDocument.Parse(cardsV2Json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    error = "Google Chat cardsV2 property must be a valid JSON array.";
                    return false;
                }
                dict["cardsV2"] = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                error = "Google Chat cardsV2 property contains invalid JSON.";
                return false;
            }
        }

        if (dict.Count == 0)
        {
            error = "Google Chat message requires non-empty text or cardsV2.";
            return false;
        }

        bodyBytes = JsonSerializer.SerializeToUtf8Bytes(dict);
        return true;
    }

    private static string? TryExtractMessageName(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("name", out var nameProp) &&
                nameProp.ValueKind == JsonValueKind.String)
            {
                return nameProp.GetString();
            }
        }
        catch
        {
            // Ignore non-JSON bodies
        }

        return null;
    }

    internal static string RedactSecrets(string message, string rawUrl, Uri? targetUri = null)
    {
        if (string.IsNullOrEmpty(message))
            return message;

        var result = HttpDeliveryHelper.RedactSecret(message, rawUrl);
        if (targetUri is not null)
        {
            result = HttpDeliveryHelper.RedactSecret(result, targetUri.AbsoluteUri);
            if (!string.IsNullOrEmpty(targetUri.Query))
                result = HttpDeliveryHelper.RedactSecret(result, targetUri.Query);
        }

        return QuerySecretPattern.Replace(result, "$1[REDACTED]");
    }

    private static string SanitizeRecipient(string? recipient, string rawUrl)
    {
        if (string.IsNullOrEmpty(recipient))
            return string.Empty;

        return RedactSecrets(recipient, rawUrl);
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
        string error,
        FailureKind failureKind,
        int? statusCode = null,
        TimeSpan? retryAfter = null,
        string? recipient = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "googlechat",
        Recipient = recipient ?? QuerySecretPattern.Replace(payload.To ?? string.Empty, "$1[REDACTED]"),
        Error = error,
        FailureKind = failureKind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}
