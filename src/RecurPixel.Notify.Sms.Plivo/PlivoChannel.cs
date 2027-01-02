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
/// Notification channel adapter for Plivo SMS delivery.
/// Plivo has no native bulk API — bulk is handled by the base class loop.
/// </summary>
public sealed class PlivoChannel : NotificationChannelBase
{
    private readonly PlivoOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PlivoChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "sms";

    /// <summary>Initialises a new instance of <see cref="PlivoChannel"/>.</summary>
    public PlivoChannel(
        IOptions<PlivoOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<PlivoChannel> logger)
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
        _logger.LogDebug("Plivo: sending SMS to {To}", payload.To);

        try
        {
            if (string.IsNullOrWhiteSpace(_options.AuthId) ||
                _options.AuthId.IndexOfAny(['/', '\\', '?', '#', ' ']) >= 0 ||
                _options.AuthId.Contains("..", StringComparison.Ordinal))
            {
                return Fail(payload.To, "PlivoOptions.AuthId contains invalid characters.", FailureKind.InvalidPayload);
            }

            var url = $"https://api.plivo.com/v1/Account/{Uri.EscapeDataString(_options.AuthId)}/Message/";

            var body = new PlivoSendRequest
            {
                Src = _options.FromNumber,
                Dst = payload.To,
                Text = payload.Body ?? string.Empty
            };

            var http = _httpClientFactory.CreateClient("sms:plivo");
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            var credentials = Convert.ToBase64String(
                Encoding.ASCII.GetBytes($"{_options.AuthId}:{_options.AuthToken}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
            request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var safeRaw = HttpDeliveryHelper.RedactSecrets(raw, _options.AuthId, _options.AuthToken);
                return Fail(
                    payload.To,
                    $"HTTP {(int)response.StatusCode}: {safeRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    (int)response.StatusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = string.IsNullOrWhiteSpace(raw)
                ? null
                : JsonSerializer.Deserialize<PlivoSendResponse>(raw, NotifyJsonOptions.SnakeCase);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "plivo",
                ProviderId = result?.MessageUuid?.FirstOrDefault(),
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
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.AuthId, _options.AuthToken);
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
        Provider = "plivo",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class PlivoSendRequest
{
    [JsonPropertyName("src")]
    public string Src { get; set; } = string.Empty;

    [JsonPropertyName("dst")]
    public string Dst { get; set; } = string.Empty;

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

internal sealed class PlivoSendResponse
{
    [JsonPropertyName("message_uuid")]
    public string[]? MessageUuid { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}
