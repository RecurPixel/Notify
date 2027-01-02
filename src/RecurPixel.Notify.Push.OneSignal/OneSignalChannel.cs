using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for OneSignal push notification delivery.
/// Supports native bulk sending when subject/body are uniform.
/// </summary>
public sealed class OneSignalChannel : NotificationChannelBase
{
    private readonly OneSignalOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<OneSignalChannel> _logger;

    private const string SendEndpoint = "https://onesignal.com/api/v1/notifications";

    /// <inheritdoc />
    public override string ChannelName => "push";

    /// <summary>Initialises a new instance of <see cref="OneSignalChannel"/>.</summary>
    public OneSignalChannel(
        IOptions<OneSignalOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<OneSignalChannel> logger)
    {
        _options = options.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        _logger.LogDebug("OneSignal: sending push to device {DeviceToken}", payload.To);

        try
        {
            var body = new OneSignalSendRequest
            {
                AppId = _options.AppId,
                IncludePlayerIds = new[] { payload.To },
                Headings = new OneSignalContent { En = payload.Subject ?? string.Empty },
                Contents = new OneSignalContent { En = payload.Body ?? string.Empty }
            };

            var http = _httpClientFactory.CreateClient("push:onesignal");
            using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _options.ApiKey);
            request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.ApiKey);
                return Fail(
                    payload.To,
                    $"HTTP {(int)response.StatusCode}: {safeRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    (int)response.StatusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = string.IsNullOrWhiteSpace(raw)
                ? null
                : JsonSerializer.Deserialize<OneSignalSendResponse>(raw, NotifyJsonOptions.SnakeCase);

            if (HasApplicationError(result))
            {
                var safeErr = HttpDeliveryHelper.RedactSecret(FormatOneSignalError(result, raw), _options.ApiKey);
                return Fail(payload.To, safeErr, FailureKind.InvalidPayload, (int)response.StatusCode);
            }

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "onesignal",
                ProviderId = result?.Id,
                StatusCode = (int)response.StatusCode,
                Recipient = payload.To,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(payload.To, HttpDeliveryHelper.RedactSecret(ex.Message, _options.ApiKey), HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    /// <inheritdoc />
    public override async Task<BulkNotifyResult> SendBulkAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct = default)
    {
        if (payloads is null) throw new ArgumentNullException(nameof(payloads));
        if (payloads.Count == 0)
            return new BulkNotifyResult { Results = Array.Empty<NotifyResult>(), Channel = ChannelName, UsedNativeBatch = false };

        var first = payloads[0];
        var uniform = payloads.All(p =>
            string.Equals(p.Subject, first.Subject, StringComparison.Ordinal) &&
            string.Equals(p.Body, first.Body, StringComparison.Ordinal));
        if (!uniform)
            return await base.SendBulkAsync(payloads, ct).ConfigureAwait(false);

        var allResults = new List<NotifyResult>(payloads.Count);
        foreach (var chunk in payloads.Chunk(2000))
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var body = new OneSignalSendRequest
                {
                    AppId = _options.AppId,
                    IncludePlayerIds = chunk.Select(p => p.To).Distinct(StringComparer.Ordinal).ToArray(),
                    Headings = new OneSignalContent { En = first.Subject ?? string.Empty },
                    Contents = new OneSignalContent { En = first.Body ?? string.Empty }
                };

                var http = _httpClientFactory.CreateClient("push:onesignal");
                using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _options.ApiKey);
                request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.ApiKey);
                    var kind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                    var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                    var error = $"HTTP {(int)response.StatusCode}: {safeRaw}";

                    foreach (var p in chunk)
                        allResults.Add(Fail(p.To, error, kind, (int)response.StatusCode, retryAfter));
                    continue;
                }

                var result = string.IsNullOrWhiteSpace(raw)
                    ? null
                    : JsonSerializer.Deserialize<OneSignalSendResponse>(raw, NotifyJsonOptions.SnakeCase);

                if (HasApplicationError(result))
                {
                    var safeErr = HttpDeliveryHelper.RedactSecret(FormatOneSignalError(result, raw), _options.ApiKey);
                    foreach (var p in chunk)
                        allResults.Add(Fail(p.To, safeErr, FailureKind.InvalidPayload, (int)response.StatusCode));
                    continue;
                }

                var notificationId = result?.Id;
                foreach (var p in chunk)
                {
                    allResults.Add(new NotifyResult
                    {
                        Success = true,
                        Channel = ChannelName,
                        Provider = "onesignal",
                        ProviderId = notificationId,
                        StatusCode = (int)response.StatusCode,
                        Recipient = p.To,
                        SentAt = DateTime.UtcNow
                    });
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var safeError = HttpDeliveryHelper.RedactSecret(ex.Message, _options.ApiKey);
                var kind = HttpDeliveryHelper.ClassifyException(ex, ct);
                foreach (var p in chunk)
                    allResults.Add(Fail(p.To, safeError, kind));
            }
        }

        return new BulkNotifyResult
        {
            Results = allResults,
            Channel = ChannelName,
            UsedNativeBatch = true
        };
    }

    private static bool HasApplicationError(OneSignalSendResponse? result) =>
        result is null || string.IsNullOrWhiteSpace(result.Id) || result.Errors is not null;

    private static string FormatOneSignalError(OneSignalSendResponse? result, string raw) =>
        result?.Errors is not null
            ? $"OneSignal error: {JsonSerializer.Serialize(result.Errors)}"
            : $"OneSignal returned empty notification ID: {raw}";

    private NotifyResult Fail(
        string to,
        string error,
        FailureKind kind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "onesignal",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class OneSignalSendRequest
{
    [JsonPropertyName("app_id")]
    public string AppId { get; set; } = string.Empty;

    [JsonPropertyName("include_player_ids")]
    public string[] IncludePlayerIds { get; set; } = Array.Empty<string>();

    [JsonPropertyName("headings")]
    public OneSignalContent? Headings { get; set; }

    [JsonPropertyName("contents")]
    public OneSignalContent? Contents { get; set; }
}

internal sealed class OneSignalContent
{
    [JsonPropertyName("en")]
    public string En { get; set; } = string.Empty;
}

internal sealed class OneSignalSendResponse
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("recipients")]
    public int Recipients { get; set; }

    [JsonPropertyName("errors")]
    public object? Errors { get; set; }
}
