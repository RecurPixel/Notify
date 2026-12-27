using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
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
/// Notification channel adapter for the Pushover Messages API
/// (<c>POST https://api.pushover.net/1/messages.json</c>).
/// Supports priorities (<c>-2</c> to <c>2</c> with emergency <c>retry</c>/<c>expire</c>),
/// custom sounds, supplementary URLs, device targeting, and per-call dynamic overrides.
/// </summary>
public sealed class PushoverChannel : NotificationChannelBase, IDynamicNotificationChannel
{
    internal const string ClientName = "pushover:default";
    internal const string MessagesEndpoint = "https://api.pushover.net/1/messages.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly PushoverOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PushoverChannel> _logger;

    /// <inheritdoc/>
    public override string ChannelName => "pushover";

    /// <summary>
    /// Initialises a new instance of <see cref="PushoverChannel"/>.
    /// </summary>
    public PushoverChannel(
        IOptions<PushoverOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<PushoverChannel> logger)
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
        var properties = channelOverride?.Properties;

        var token = !string.IsNullOrWhiteSpace(channelOverride?.Credential)
            ? channelOverride!.Credential!
            : _options.Token;

        var user = !string.IsNullOrWhiteSpace(channelOverride?.Destination)
            ? channelOverride!.Destination!
            : !string.IsNullOrWhiteSpace(payload.To)
                ? payload.To
                : _options.UserKey;

        // Avoid copying a secret user key from options/override into Recipient.
        var recipient = !string.IsNullOrEmpty(payload.To) && !string.Equals(payload.To, user, StringComparison.Ordinal)
            ? payload.To
            : string.Empty;

        if (string.IsNullOrWhiteSpace(token))
        {
            return Fail(
                payload,
                recipient,
                "No Pushover application token provided. Configure PushoverOptions.Token or supply NotificationChannelOverride.Credential.",
                FailureKind.Terminal);
        }

        if (string.IsNullOrWhiteSpace(user))
        {
            return Fail(
                payload,
                recipient,
                "No Pushover user key provided. Set NotificationChannelOverride.Destination, payload.To, or PushoverOptions.UserKey.",
                FailureKind.InvalidPayload);
        }

        if (string.IsNullOrWhiteSpace(payload.Body))
        {
            return Fail(payload, recipient, "Pushover message body cannot be empty.", FailureKind.InvalidPayload);
        }

        int? priority = _options.Priority;
        var priorityProp = ResolveProperty(properties, "priority");
        if (!string.IsNullOrWhiteSpace(priorityProp))
        {
            if (!int.TryParse(priorityProp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPriority))
                return Fail(payload, recipient, $"Invalid Pushover priority '{priorityProp}'. Expected integer between -2 and 2.", FailureKind.InvalidPayload);
            priority = parsedPriority;
        }

        if (priority is < -2 or > 2)
        {
            return Fail(payload, recipient, $"Invalid Pushover priority '{priority}'. Must be between -2 and 2.", FailureKind.InvalidPayload);
        }

        int? retrySeconds = null;
        int? expireSeconds = null;
        if (priority == 2)
        {
            var retryProp = ResolveProperty(properties, "retry");
            if (!string.IsNullOrWhiteSpace(retryProp))
            {
                if (!int.TryParse(retryProp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r))
                    return Fail(payload, recipient, $"Invalid Pushover retry value '{retryProp}'.", FailureKind.InvalidPayload);
                retrySeconds = r;
            }
            else
            {
                retrySeconds = _options.RetrySeconds;
            }

            if (retrySeconds < 30)
                return Fail(payload, recipient, "Pushover emergency priority (2) requires retry >= 30 seconds.", FailureKind.InvalidPayload);

            var expireProp = ResolveProperty(properties, "expire");
            if (!string.IsNullOrWhiteSpace(expireProp))
            {
                if (!int.TryParse(expireProp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var e))
                    return Fail(payload, recipient, $"Invalid Pushover expire value '{expireProp}'.", FailureKind.InvalidPayload);
                expireSeconds = e;
            }
            else
            {
                expireSeconds = _options.ExpireSeconds;
            }

            if (expireSeconds is < 1 or > 10800)
                return Fail(payload, recipient, "Pushover emergency priority (2) requires expire between 1 and 10800 seconds.", FailureKind.InvalidPayload);
        }

        var formFields = new List<KeyValuePair<string, string>>
        {
            new("token", token),
            new("user", user),
            new("message", payload.Body)
        };

        var title = ResolveProperty(properties, "title") ?? payload.Subject;
        if (!string.IsNullOrWhiteSpace(title))
            formFields.Add(new("title", title));

        if (priority.HasValue)
            formFields.Add(new("priority", priority.Value.ToString(CultureInfo.InvariantCulture)));

        if (retrySeconds.HasValue)
            formFields.Add(new("retry", retrySeconds.Value.ToString(CultureInfo.InvariantCulture)));

        if (expireSeconds.HasValue)
            formFields.Add(new("expire", expireSeconds.Value.ToString(CultureInfo.InvariantCulture)));

        var sound = ResolveProperty(properties, "sound") ?? _options.Sound;
        if (!string.IsNullOrWhiteSpace(sound))
            formFields.Add(new("sound", sound));

        var url = ResolveProperty(properties, "url") ?? _options.Url;
        if (!string.IsNullOrWhiteSpace(url))
            formFields.Add(new("url", url));

        var urlTitle = ResolveProperty(properties, "url_title") ?? _options.UrlTitle;
        if (!string.IsNullOrWhiteSpace(urlTitle))
            formFields.Add(new("url_title", urlTitle));

        var device = ResolveProperty(properties, "device") ?? _options.Device;
        if (!string.IsNullOrWhiteSpace(device))
            formFields.Add(new("device", device));

        _logger.LogDebug(
            "Pushover send attempt. Priority: {Priority} Dynamic: {Dynamic}",
            priority ?? 0, channelOverride is not null);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, MessagesEndpoint)
            {
                Content = new FormUrlEncodedContent(formFields)
            };

            var client = _httpClientFactory.CreateClient(ClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var statusCode = (int)response.StatusCode;
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);

            PushoverApiResponse? parsed = null;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    parsed = JsonSerializer.Deserialize<PushoverApiResponse>(raw, JsonOptions);
                }
                catch (JsonException)
                {
                    parsed = null;
                }
            }

            if (!response.IsSuccessStatusCode)
            {
                var errorDetail = parsed?.Errors is { Length: > 0 }
                    ? string.Join("; ", parsed.Errors)
                    : raw;
                var failureKind = ClassifyPushoverFailure(response.StatusCode, errorDetail);
                var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response) ?? ExtractPushoverLimitReset(response);
                var sanitized = RedactCredentials($"Pushover returned {statusCode}: {errorDetail}", token, user);

                _logger.LogDebug(
                    "Pushover send failed. StatusCode: {StatusCode} FailureKind: {FailureKind}",
                    statusCode, failureKind);

                return Fail(payload, recipient, sanitized, failureKind, statusCode, retryAfter);
            }

            // Pushover may return HTTP 200 with status != 1 on API-level errors.
            if (parsed is null || parsed.Status != 1)
            {
                var errorDetail = parsed?.Errors is { Length: > 0 }
                    ? string.Join("; ", parsed.Errors)
                    : raw;
                var failureKind = ClassifyPushoverErrorText(errorDetail);
                var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response) ?? ExtractPushoverLimitReset(response);
                var sanitized = RedactCredentials($"Pushover API returned status={parsed?.Status ?? 0}: {errorDetail}", token, user);

                return Fail(payload, recipient, sanitized, failureKind, statusCode, retryAfter);
            }

            _logger.LogDebug("Pushover send succeeded. RequestId: {RequestId}", parsed.Request);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "pushover",
                ProviderId = parsed.Request,
                Recipient = recipient,
                StatusCode = statusCode,
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var sanitized = RedactCredentials(ex.Message, token, user);
            var failureKind = HttpDeliveryHelper.ClassifyException(ex, ct);
            _logger.LogDebug("Pushover send threw {ExceptionType} ({FailureKind}).", ex.GetType().Name, failureKind);
            return Fail(payload, recipient, sanitized, failureKind);
        }
    }

    private static FailureKind ClassifyPushoverFailure(HttpStatusCode statusCode, string errorText)
    {
        if (statusCode == HttpStatusCode.BadRequest)
            return ClassifyPushoverErrorText(errorText);

        return HttpDeliveryHelper.ClassifyStatusCode(statusCode);
    }

    private static FailureKind ClassifyPushoverErrorText(string errorText)
    {
        if (errorText.Contains("application token is invalid", StringComparison.OrdinalIgnoreCase) ||
            errorText.Contains("user identifier is not a valid", StringComparison.OrdinalIgnoreCase) ||
            errorText.Contains("user key is invalid", StringComparison.OrdinalIgnoreCase))
        {
            return FailureKind.Terminal;
        }

        if (errorText.Contains("limit", StringComparison.OrdinalIgnoreCase) &&
            errorText.Contains("exceeded", StringComparison.OrdinalIgnoreCase))
        {
            return FailureKind.RateLimited;
        }

        return FailureKind.InvalidPayload;
    }

    private static TimeSpan? ExtractPushoverLimitReset(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("X-Limit-App-Reset", out var values))
        {
            var raw = values.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(raw) &&
                long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds) &&
                unixSeconds >= -62135596800L && unixSeconds <= 253402300799L)
            {
                var resetAt = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
                var delta = resetAt - DateTimeOffset.UtcNow;
                return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
            }
        }
        return null;
    }

    private static string RedactCredentials(string message, string token, string user)
    {
        var redacted = HttpDeliveryHelper.RedactSecret(message, token);
        return HttpDeliveryHelper.RedactSecret(redacted, user);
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
        Provider = "pushover",
        Recipient = recipient,
        Error = error,
        FailureKind = failureKind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class PushoverApiResponse
{
    [JsonPropertyName("status")]
    public int Status { get; set; }

    [JsonPropertyName("request")]
    public string? Request { get; set; }

    [JsonPropertyName("receipt")]
    public string? Receipt { get; set; }

    [JsonPropertyName("errors")]
    public string[]? Errors { get; set; }
}
