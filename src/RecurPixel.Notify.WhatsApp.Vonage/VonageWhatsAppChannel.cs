using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Vonage WhatsApp Business messaging (Messages API v1).
/// Bulk is handled by the base class loop.
/// </summary>
public sealed class VonageWhatsAppChannel : NotificationChannelBase
{
    private readonly VonageWhatsAppOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<VonageWhatsAppChannel> _logger;

    private const string ProductionEndpoint = "https://api.nexmo.com/v1/messages";
    private const string SandboxEndpoint = "https://messages-sandbox.nexmo.com/v1/messages";

    /// <inheritdoc />
    public override string ChannelName => "whatsapp";

    /// <summary>Initialises a new instance of <see cref="VonageWhatsAppChannel"/>.</summary>
    public VonageWhatsAppChannel(
        IOptions<VonageWhatsAppOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<VonageWhatsAppChannel> logger)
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
        _logger.LogDebug("Vonage WhatsApp: sending message to {To}", payload.To);

        try
        {
            var endpoint = !string.IsNullOrWhiteSpace(_options.BaseUrl)
                ? _options.BaseUrl!
                : _options.UseSandbox ? SandboxEndpoint : ProductionEndpoint;

            var text = string.IsNullOrWhiteSpace(payload.Subject)
                ? payload.Body ?? string.Empty
                : $"{payload.Subject}\n\n{payload.Body}";

            if (string.IsNullOrWhiteSpace(text))
                return Fail(payload.To, "Message body is required.", FailureKind.InvalidPayload);

            var body = new VonageWhatsAppRequest
            {
                From = _options.FromNumber,
                To = payload.To,
                MessageType = "text",
                Text = text,
                Channel = "whatsapp"
            };

            var credentials = Convert.ToBase64String(
                Encoding.ASCII.GetBytes($"{_options.ApiKey}:{_options.ApiSecret}"));

            var http = _httpClientFactory.CreateClient("whatsapp:vonage");
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
            request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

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
                : JsonSerializer.Deserialize<VonageWhatsAppResponse>(raw, NotifyJsonOptions.SnakeCase);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "vonage",
                ProviderId = result?.MessageUuid,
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

internal sealed class VonageWhatsAppRequest
{
    [JsonPropertyName("from")]
    public string From { get; set; } = string.Empty;

    [JsonPropertyName("to")]
    public string To { get; set; } = string.Empty;

    [JsonPropertyName("message_type")]
    public string MessageType { get; set; } = "text";

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("channel")]
    public string Channel { get; set; } = "whatsapp";
}

internal sealed class VonageWhatsAppResponse
{
    [JsonPropertyName("message_uuid")]
    public string? MessageUuid { get; set; }
}
