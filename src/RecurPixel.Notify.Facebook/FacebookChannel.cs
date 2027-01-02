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
/// Notification channel adapter for the Meta Messenger Send API.
/// Sends messages to a recipient via their page-scoped user ID (PSID).
/// </summary>
public sealed class FacebookChannel : NotificationChannelBase
{
    private readonly FacebookOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<FacebookChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "facebook";

    /// <summary>Initialises a new instance of <see cref="FacebookChannel"/>.</summary>
    public FacebookChannel(
        IOptions<FacebookOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<FacebookChannel> logger)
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
        _logger.LogDebug("Facebook: sending message to PSID {Psid}", payload.To);

        var text = string.IsNullOrWhiteSpace(payload.Subject)
            ? payload.Body
            : $"{payload.Subject}\n\n{payload.Body}";

        if (string.IsNullOrWhiteSpace(text))
            return Fail(payload, "Message body is required.", FailureKind.InvalidPayload);

        var messagingType = !string.IsNullOrWhiteSpace(_options.MessagingType)
            ? _options.MessagingType
            : "UPDATE";
        if (payload.Metadata is not null &&
            payload.Metadata.TryGetValue("messaging_type", out var mt) &&
            mt is string mtStr &&
            !string.IsNullOrWhiteSpace(mtStr))
        {
            messagingType = mtStr;
        }

        var apiVersion = string.IsNullOrWhiteSpace(_options.ApiVersion)
            ? "v25.0"
            : _options.ApiVersion.Trim();

        try
        {
            var url = $"https://graph.facebook.com/{Uri.EscapeDataString(apiVersion)}/me/messages";

            var body = new FacebookSendRequest
            {
                MessagingType = messagingType,
                Recipient = new FacebookRecipient { Id = payload.To },
                Message = new FacebookMessage { Text = text }
            };

            var http = _httpClientFactory.CreateClient("facebook:default");
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.PageAccessToken);
            request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.PageAccessToken);
                return Fail(
                    payload,
                    $"HTTP {(int)response.StatusCode}: {safeRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    (int)response.StatusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = string.IsNullOrWhiteSpace(raw)
                ? null
                : JsonSerializer.Deserialize<FacebookSendResponse>(raw, NotifyJsonOptions.SnakeCase);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "facebook",
                ProviderId = result?.MessageId,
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
            var safeError = HttpDeliveryHelper.RedactSecret(ex.Message, _options.PageAccessToken);
            return Fail(payload, safeError, HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    private NotifyResult Fail(
        NotificationPayload payload,
        string error,
        FailureKind kind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "facebook",
        Recipient = payload.To,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class FacebookSendRequest
{
    [JsonPropertyName("messaging_type")]
    public string MessagingType { get; set; } = "UPDATE";

    [JsonPropertyName("recipient")]
    public FacebookRecipient Recipient { get; set; } = new();

    [JsonPropertyName("message")]
    public FacebookMessage Message { get; set; } = new();
}

internal sealed class FacebookRecipient
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;
}

internal sealed class FacebookMessage
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

internal sealed class FacebookSendResponse
{
    [JsonPropertyName("message_id")]
    public string? MessageId { get; set; }

    [JsonPropertyName("recipient_id")]
    public string? RecipientId { get; set; }
}
