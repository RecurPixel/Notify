using System.Linq;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

// ── Internal HTTP client abstraction ─────────────────────────────────────────

/// <summary>Result of a Meta Cloud API send attempt.</summary>
internal sealed class MetaCloudSendResult
{
    public bool IsSuccess { get; init; }
    public string? MessageId { get; init; }
    public string? Error { get; init; }
    public FailureKind FailureKind { get; init; }
    public int? StatusCode { get; init; }
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>
/// Abstracts the Meta Cloud API HTTP call for testability.
/// </summary>
internal interface IMetaCloudClient
{
    Task<MetaCloudSendResult> SendAsync(
        string to,
        string body,
        CancellationToken ct);
}

/// <summary>
/// Real <see cref="IMetaCloudClient"/> — calls the Meta WhatsApp Cloud API.
/// POST https://graph.facebook.com/{apiVersion}/{phoneNumberId}/messages
/// </summary>
internal sealed class MetaCloudHttpClient : IMetaCloudClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly MetaCloudOptions _options;

    public MetaCloudHttpClient(IHttpClientFactory httpClientFactory, MetaCloudOptions options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
    }

    public async Task<MetaCloudSendResult> SendAsync(
        string to,
        string body,
        CancellationToken ct)
    {
        var phoneNumberId = _options.PhoneNumberId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(phoneNumberId) ||
            phoneNumberId.Contains('/') ||
            phoneNumberId.Contains('?') ||
            phoneNumberId.Contains('#') ||
            phoneNumberId.Contains(".."))
        {
            return new MetaCloudSendResult
            {
                IsSuccess = false,
                Error = "MetaCloudOptions.PhoneNumberId is invalid.",
                FailureKind = FailureKind.InvalidPayload
            };
        }

        var apiVersion = string.IsNullOrWhiteSpace(_options.ApiVersion)
            ? "v25.0"
            : _options.ApiVersion.Trim().Trim('/');
        if (apiVersion.Contains('/') || apiVersion.Contains('?') || apiVersion.Contains('#') || apiVersion.Contains(".."))
        {
            return new MetaCloudSendResult
            {
                IsSuccess = false,
                Error = "MetaCloudOptions.ApiVersion is invalid.",
                FailureKind = FailureKind.InvalidPayload
            };
        }

        var url = $"https://graph.facebook.com/{Uri.EscapeDataString(apiVersion)}/{Uri.EscapeDataString(phoneNumberId)}/messages";

        var http = _httpClientFactory.CreateClient("whatsapp:metacloud");
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Authorization", $"Bearer {_options.AccessToken}");

        request.Content = JsonContent.Create(new
        {
            messaging_product = "whatsapp",
            to,
            type = "text",
            text = new { body }
        });

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var statusCode = (int)response.StatusCode;
        var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct);

        if (response.IsSuccessStatusCode)
        {
            MetaSuccessResponse? json = null;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    json = JsonSerializer.Deserialize<MetaSuccessResponse>(raw, NotifyJsonOptions.SnakeCase);
                }
                catch (JsonException)
                {
                    // Treat malformed 2xx body as success with no message id only if body is non-error JSON.
                }
            }

            var messageId = json?.Messages?.FirstOrDefault()?.Id;
            return new MetaCloudSendResult
            {
                IsSuccess = true,
                MessageId = messageId,
                StatusCode = statusCode
            };
        }

        return new MetaCloudSendResult
        {
            IsSuccess = false,
            Error = HttpDeliveryHelper.RedactSecret($"Meta Cloud API returned HTTP {statusCode}: {raw}", _options.AccessToken),
            FailureKind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
            StatusCode = statusCode,
            RetryAfter = HttpDeliveryHelper.ExtractRetryAfter(response)
        };
    }

    // Minimal response shapes — only fields we need
    private sealed class MetaSuccessResponse
    {
        [JsonPropertyName("messages")]
        public MetaMessage[]? Messages { get; set; }
    }

    private sealed class MetaMessage
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }
    }
}

// ── Channel ───────────────────────────────────────────────────────────────────

/// <summary>
/// WhatsApp channel adapter using the Meta WhatsApp Cloud API.
/// No native bulk API — bulk is handled automatically by the base class loop.
/// </summary>
public sealed class MetaCloudWhatsAppChannel : NotificationChannelBase
{
    private readonly MetaCloudOptions _options;
    private readonly IMetaCloudClient _client;
    private readonly ILogger<MetaCloudWhatsAppChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "whatsapp";

    /// <summary>DI constructor — uses the real Meta Cloud HTTP client.</summary>
    public MetaCloudWhatsAppChannel(
        IOptions<MetaCloudOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<MetaCloudWhatsAppChannel> logger)
        : this(
            options,
            new MetaCloudHttpClient(httpClientFactory, options.Value),
            logger)
    { }

    /// <summary>Internal constructor — accepts a mock client for testing.</summary>
    internal MetaCloudWhatsAppChannel(
        IOptions<MetaCloudOptions> options,
        IMetaCloudClient client,
        ILogger<MetaCloudWhatsAppChannel> logger)
    {
        _options = options.Value;
        _client = client;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(payload.Body))
        {
            return new NotifyResult
            {
                Success = false,
                Channel = ChannelName,
                Provider = "metacloud",
                Recipient = payload.To,
                Error = "Message body cannot be empty.",
                FailureKind = FailureKind.InvalidPayload,
                SentAt = DateTime.UtcNow
            };
        }

        _logger.LogDebug(
            "Meta Cloud WhatsApp: attempting send to {Recipient}", payload.To);

        try
        {
            var result = await _client.SendAsync(payload.To, payload.Body, ct);

            if (result.IsSuccess)
            {
                _logger.LogDebug(
                    "Meta Cloud WhatsApp: send succeeded to {Recipient} messageId={MessageId}",
                    payload.To, result.MessageId);

                return new NotifyResult
                {
                    Success = true,
                    Channel = ChannelName,
                    Provider = "metacloud",
                    ProviderId = result.MessageId,
                    Recipient = payload.To,
                    StatusCode = result.StatusCode,
                    SentAt = DateTime.UtcNow
                };
            }

            var error = HttpDeliveryHelper.RedactSecret(result.Error ?? "Meta Cloud API error.", _options.AccessToken);
            _logger.LogDebug(
                "Meta Cloud WhatsApp: send failed for {Recipient} error={Error}",
                payload.To, error);

            return new NotifyResult
            {
                Success = false,
                Channel = ChannelName,
                Provider = "metacloud",
                Recipient = payload.To,
                Error = error,
                FailureKind = result.FailureKind == default ? FailureKind.Unknown : result.FailureKind,
                StatusCode = result.StatusCode,
                RetryAfter = result.RetryAfter,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var error = HttpDeliveryHelper.RedactSecret(ex.Message, _options.AccessToken);
            _logger.LogDebug(ex,
                "Meta Cloud WhatsApp: send threw for {Recipient}", payload.To);

            return new NotifyResult
            {
                Success = false,
                Channel = ChannelName,
                Provider = "metacloud",
                Recipient = payload.To,
                Error = error,
                FailureKind = HttpDeliveryHelper.ClassifyException(ex, ct),
                SentAt = DateTime.UtcNow
            };
        }
    }

    // No SendBulkAsync override — Meta policy restricts bulk WhatsApp.
    // The base class loop handles bulk automatically.
}
