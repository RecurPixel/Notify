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
/// Notification channel adapter for Resend email delivery.
/// </summary>
public sealed class ResendChannel : NotificationChannelBase
{
    private readonly ResendOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ResendChannel> _logger;

    private const string SendEndpoint = "https://api.resend.com/emails";

    /// <inheritdoc />
    public override string ChannelName => "email";

    /// <summary>Initialises a new instance of <see cref="ResendChannel"/>.</summary>
    public ResendChannel(
        IOptions<ResendOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<ResendChannel> logger)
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
        _logger.LogDebug("Resend: sending email to {To}", payload.To);

        try
        {
            var isHtml = EmailContentHelper.IsHtml(payload);
            var body = new ResendSendRequest
            {
                From = EmailContentHelper.FormatFromAddress(_options.FromEmail, _options.FromName),
                To = new[] { payload.To },
                Subject = payload.Subject ?? string.Empty,
                Html = isHtml ? payload.Body : null,
                Text = isHtml ? null : payload.Body
            };

            var http = _httpClientFactory.CreateClient("email:resend");
            using var request = new HttpRequestMessage(HttpMethod.Post, SendEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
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
                : JsonSerializer.Deserialize<ResendSendResponse>(raw, NotifyJsonOptions.SnakeCase);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "resend",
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
        Provider = "resend",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class ResendSendRequest
{
    [JsonPropertyName("from")]
    public string From { get; set; } = string.Empty;

    [JsonPropertyName("to")]
    public string[] To { get; set; } = Array.Empty<string>();

    [JsonPropertyName("subject")]
    public string Subject { get; set; } = string.Empty;

    [JsonPropertyName("html")]
    public string? Html { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }
}

internal sealed class ResendSendResponse
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }
}
