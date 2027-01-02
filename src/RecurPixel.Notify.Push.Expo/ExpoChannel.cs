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
/// Notification channel adapter for Expo push notification delivery.
/// Supports native batch sending via the Expo push tickets API.
/// </summary>
public sealed class ExpoChannel : NotificationChannelBase
{
    private readonly ExpoOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ExpoChannel> _logger;

    private const string SendEndpoint = "https://exp.host/--/api/v2/push/send";
    private const int MaxBatchResponseBytes = 256 * 1024;

    /// <inheritdoc />
    public override string ChannelName => "push";

    /// <summary>Initialises a new instance of <see cref="ExpoChannel"/>.</summary>
    public ExpoChannel(
        IOptions<ExpoOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<ExpoChannel> logger)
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
        _logger.LogDebug("Expo: sending push to token {DeviceToken}", payload.To);

        try
        {
            var message = BuildMessage(payload);
            var http = _httpClientFactory.CreateClient("push:expo");
            using var request = BuildRequest(new[] { message });

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.AccessToken);
                return Fail(
                    payload.To,
                    $"HTTP {(int)response.StatusCode}: {safeRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    (int)response.StatusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = string.IsNullOrWhiteSpace(raw)
                ? null
                : JsonSerializer.Deserialize<ExpoPushResponse>(raw, NotifyJsonOptions.CamelCase);

            if (result?.Errors is { Count: > 0 })
            {
                var firstErr = result.Errors[0];
                return Fail(
                    payload.To,
                    HttpDeliveryHelper.RedactSecret($"Expo error {firstErr.Code}: {firstErr.Message}", _options.AccessToken),
                    FailureKind.InvalidPayload,
                    (int)response.StatusCode);
            }

            var ticket = result?.Data?.FirstOrDefault();
            if (ticket is null || !string.Equals(ticket.Status, "ok", StringComparison.OrdinalIgnoreCase))
            {
                var error = ticket is null
                    ? "Expo returned no push ticket."
                    : $"Expo error {ticket.Details?.Error}: {ticket.Message}";
                return Fail(
                    payload.To,
                    HttpDeliveryHelper.RedactSecret(error, _options.AccessToken),
                    ClassifyTicketError(ticket?.Details?.Error),
                    (int)response.StatusCode);
            }

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "expo",
                ProviderId = ticket.Id,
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
            return Fail(payload.To, HttpDeliveryHelper.RedactSecret(ex.Message, _options.AccessToken), HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    /// <inheritdoc />
    public override async Task<BulkNotifyResult> SendBulkAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct = default)
    {
        if (payloads is null) throw new ArgumentNullException(nameof(payloads));

        var allResults = new List<NotifyResult>(payloads.Count);
        foreach (var chunk in payloads.Chunk(100))
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var messages = chunk.Select(BuildMessage).ToList();
                var http = _httpClientFactory.CreateClient("push:expo");
                using var request = BuildRequest(messages);

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, MaxBatchResponseBytes, ct: ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.AccessToken);
                    var kind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                    var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                    var error = $"HTTP {(int)response.StatusCode}: {safeRaw}";

                    foreach (var p in chunk)
                        allResults.Add(Fail(p.To, error, kind, (int)response.StatusCode, retryAfter));
                    continue;
                }

                var result = string.IsNullOrWhiteSpace(raw)
                    ? null
                    : JsonSerializer.Deserialize<ExpoPushResponse>(raw, NotifyJsonOptions.CamelCase);

                if (result?.Errors is { Count: > 0 })
                {
                    var firstErr = result.Errors[0];
                    var error = HttpDeliveryHelper.RedactSecret($"Expo error {firstErr.Code}: {firstErr.Message}", _options.AccessToken);
                    foreach (var p in chunk)
                        allResults.Add(Fail(p.To, error, FailureKind.InvalidPayload, (int)response.StatusCode));
                    continue;
                }

                var tickets = result?.Data ?? new List<ExpoPushTicket>();
                for (var i = 0; i < chunk.Length; i++)
                {
                    var payload = chunk[i];
                    var ticket = i < tickets.Count ? tickets[i] : null;

                    if (ticket is not null && string.Equals(ticket.Status, "ok", StringComparison.OrdinalIgnoreCase))
                    {
                        allResults.Add(new NotifyResult
                        {
                            Success = true,
                            Channel = ChannelName,
                            Provider = "expo",
                            ProviderId = ticket.Id,
                            StatusCode = (int)response.StatusCode,
                            Recipient = payload.To,
                            SentAt = DateTime.UtcNow
                        });
                    }
                    else
                    {
                        var error = ticket is null
                            ? "Missing Expo push ticket in batch response."
                            : $"Expo error {ticket.Details?.Error}: {ticket.Message}";
                        allResults.Add(Fail(
                            payload.To,
                            HttpDeliveryHelper.RedactSecret(error, _options.AccessToken),
                            ticket is null ? FailureKind.Transient : ClassifyTicketError(ticket.Details?.Error),
                            (int)response.StatusCode));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var safeError = HttpDeliveryHelper.RedactSecret(ex.Message, _options.AccessToken);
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

    private static FailureKind ClassifyTicketError(string? code) =>
        code switch
        {
            "DeviceNotRegistered" or "InvalidCredentials" or "MismatchSenderId" => FailureKind.Terminal,
            "MessageTooBig" => FailureKind.InvalidPayload,
            "MessageRateExceeded" => FailureKind.RateLimited,
            _ => FailureKind.Unknown
        };

    private static ExpoPushMessage BuildMessage(NotificationPayload payload) =>
        new()
        {
            To = payload.To,
            Title = payload.Subject,
            Body = payload.Body ?? string.Empty
        };

    private HttpRequestMessage BuildRequest(IEnumerable<ExpoPushMessage> messages)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint);
        if (!string.IsNullOrEmpty(_options.AccessToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken);
        request.Content = JsonContent.Create(messages, options: NotifyJsonOptions.CamelCase);
        return request;
    }

    private NotifyResult Fail(
        string to,
        string error,
        FailureKind kind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "expo",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class ExpoPushMessage
{
    [JsonPropertyName("to")]
    public string To { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;
}

internal sealed class ExpoPushResponse
{
    [JsonPropertyName("data")]
    public List<ExpoPushTicket>? Data { get; set; }

    [JsonPropertyName("errors")]
    public List<ExpoTopLevelError>? Errors { get; set; }
}

internal sealed class ExpoTopLevelError
{
    [JsonPropertyName("code")]
    public string? Code { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

internal sealed class ExpoPushTicket
{
    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("details")]
    public ExpoPushTicketDetails? Details { get; set; }
}

internal sealed class ExpoPushTicketDetails
{
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}
