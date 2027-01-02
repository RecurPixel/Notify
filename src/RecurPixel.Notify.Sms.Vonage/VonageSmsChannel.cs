using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Vonage SMS delivery.
/// Bulk sending is handled by <see cref="NotificationChannelBase.SendBulkAsync"/>.
/// </summary>
public sealed class VonageSmsChannel : NotificationChannelBase
{
    private readonly VonageOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<VonageSmsChannel> _logger;

    private const string SendEndpoint = "https://rest.nexmo.com/sms/json";

    /// <inheritdoc />
    public override string ChannelName => "sms";

    /// <summary>Initialises a new instance of <see cref="VonageSmsChannel"/>.</summary>
    public VonageSmsChannel(
        IOptions<VonageOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<VonageSmsChannel> logger)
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
        _logger.LogDebug("Vonage: sending SMS to {To}", payload.To);

        try
        {
            var body = new VonageSendRequest
            {
                ApiKey = _options.ApiKey,
                ApiSecret = _options.ApiSecret,
                From = _options.FromNumber,
                To = payload.To,
                Text = payload.Body ?? string.Empty
            };

            var http = _httpClientFactory.CreateClient("sms:vonage");
            using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint)
            {
                Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase)
            };

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var safeRaw = HttpDeliveryHelper.RedactSecrets(raw, _options.ApiKey, _options.ApiSecret);
                return Fail(
                    payload.To,
                    $"HTTP {(int)response.StatusCode}: {safeRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    (int)response.StatusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = string.IsNullOrWhiteSpace(raw)
                ? null
                : JsonSerializer.Deserialize<VonageSendResponse>(raw, NotifyJsonOptions.SnakeCase);

            var first = result?.Messages?.FirstOrDefault();
            if (first is null || first.Status != "0")
            {
                var error = HttpDeliveryHelper.RedactSecrets(
                    $"Vonage status {first?.Status}: {first?.ErrorText}",
                    _options.ApiKey,
                    _options.ApiSecret);
                return Fail(payload.To, error, ClassifyVonageStatus(first?.Status), (int)response.StatusCode);
            }

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "vonage",
                ProviderId = first.MessageId,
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
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ApiKey, _options.ApiSecret);
            return Fail(payload.To, safeError, HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    private static FailureKind ClassifyVonageStatus(string? status) =>
        status switch
        {
            "1" => FailureKind.RateLimited,
            "5" or "13" => FailureKind.Transient,
            "2" or "3" or "6" or "15" or "16" or "29" => FailureKind.InvalidPayload,
            "4" or "7" or "8" or "9" or "11" => FailureKind.Terminal,
            _ => FailureKind.Unknown
        };

    private NotifyResult Fail(
        string to,
        string error,
        FailureKind kind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "vonage",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class VonageSendRequest
{
    [JsonPropertyName("api_key")]
    public string ApiKey { get; set; } = string.Empty;

    [JsonPropertyName("api_secret")]
    public string ApiSecret { get; set; } = string.Empty;

    [JsonPropertyName("from")]
    public string From { get; set; } = string.Empty;

    [JsonPropertyName("to")]
    public string To { get; set; } = string.Empty;

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

internal sealed class VonageSendResponse
{
    [JsonPropertyName("messages")]
    public List<VonageMessageResult>? Messages { get; set; }
}

internal sealed class VonageMessageResult
{
    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("message-id")]
    public string? MessageId { get; set; }

    [JsonPropertyName("error-text")]
    public string? ErrorText { get; set; }
}
