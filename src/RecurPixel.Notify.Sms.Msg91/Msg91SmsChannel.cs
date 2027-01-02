using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for MSG91 SMS delivery.
/// Uses the MSG91 v2 Send SMS API. No native bulk — base class loop handles bulk.
/// </summary>
public sealed class Msg91SmsChannel : NotificationChannelBase
{
    private readonly Msg91SmsOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<Msg91SmsChannel> _logger;

    private const string SendEndpoint = "https://api.msg91.com/api/v2/sendsms";

    /// <inheritdoc />
    public override string ChannelName => "sms";

    /// <summary>Initialises a new instance of <see cref="Msg91SmsChannel"/>.</summary>
    public Msg91SmsChannel(
        IOptions<Msg91SmsOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<Msg91SmsChannel> logger)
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
        _logger.LogDebug("MSG91 SMS: sending to {To}", payload.To);

        try
        {
            var body = new Msg91SmsRequest
            {
                Sender  = _options.SenderId,
                Route   = _options.Route,
                Country = "0",
                Sms     = new[]
                {
                    new Msg91SmsItem
                    {
                        Message = payload.Body ?? string.Empty,
                        To      = new[] { payload.To }
                    }
                }
            };

            var http = _httpClientFactory.CreateClient("sms:msg91");
            using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint);
            request.Headers.Add("authkey", _options.AuthKey);
            request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.AuthKey);
                return Fail(
                    payload.To,
                    $"HTTP {(int)response.StatusCode}: {safeRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    (int)response.StatusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = string.IsNullOrWhiteSpace(raw)
                ? null
                : JsonSerializer.Deserialize<Msg91SmsResponse>(raw, NotifyJsonOptions.SnakeCase);

            if (result?.Type != "success")
            {
                var error = HttpDeliveryHelper.RedactSecret($"MSG91 error: {result?.Message}", _options.AuthKey);
                return Fail(payload.To, error, FailureKind.InvalidPayload, (int)response.StatusCode);
            }

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "msg91",
                ProviderId = result.Message,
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
            return Fail(payload.To, HttpDeliveryHelper.RedactSecret(ex.Message, _options.AuthKey), HttpDeliveryHelper.ClassifyException(ex, ct));
        }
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
        Provider = "msg91",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class Msg91SmsRequest
{
    [JsonPropertyName("sender")]
    public string Sender { get; set; } = string.Empty;

    [JsonPropertyName("route")]
    public string Route { get; set; } = "4";

    [JsonPropertyName("country")]
    public string Country { get; set; } = "0";

    [JsonPropertyName("sms")]
    public Msg91SmsItem[] Sms { get; set; } = Array.Empty<Msg91SmsItem>();
}

internal sealed class Msg91SmsItem
{
    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("to")]
    public string[] To { get; set; } = Array.Empty<string>();
}

internal sealed class Msg91SmsResponse
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}
