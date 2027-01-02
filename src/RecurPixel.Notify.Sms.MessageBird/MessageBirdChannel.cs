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
/// Notification channel adapter for MessageBird SMS delivery.
/// MessageBird has no native bulk API — bulk is handled by the base class loop.
/// </summary>
public sealed class MessageBirdChannel : NotificationChannelBase
{
    private readonly MessageBirdOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MessageBirdChannel> _logger;

    private const string SendEndpoint = "https://rest.messagebird.com/messages";

    /// <inheritdoc />
    public override string ChannelName => "sms";

    /// <summary>Initialises a new instance of <see cref="MessageBirdChannel"/>.</summary>
    public MessageBirdChannel(
        IOptions<MessageBirdOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<MessageBirdChannel> logger)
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
        _logger.LogDebug("MessageBird: sending SMS to {To}", payload.To);

        try
        {
            var body = new MessageBirdSendRequest
            {
                Originator = _options.Originator,
                Recipients = new[] { payload.To },
                Body = payload.Body ?? string.Empty
            };

            var http = _httpClientFactory.CreateClient("sms:messagebird");
            using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("AccessKey", _options.ApiKey);
            request.Content = JsonContent.Create(body, options: NotifyJsonOptions.CamelCase);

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
                : JsonSerializer.Deserialize<MessageBirdSendResponse>(raw, NotifyJsonOptions.CamelCase);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "messagebird",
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

    private NotifyResult Fail(
        string to,
        string error,
        FailureKind kind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "messagebird",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class MessageBirdSendRequest
{
    [JsonPropertyName("originator")]
    public string Originator { get; set; } = string.Empty;

    [JsonPropertyName("recipients")]
    public string[] Recipients { get; set; } = Array.Empty<string>();

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;
}

internal sealed class MessageBirdSendResponse
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("reference")]
    public string? Reference { get; set; }
}
