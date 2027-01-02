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
/// Notification channel adapter for Sinch SMS delivery.
/// Supports native batch sending via the Sinch Batch SMS API when bodies are uniform.
/// </summary>
public sealed class SinchChannel : NotificationChannelBase
{
    private readonly SinchOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<SinchChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "sms";

    /// <summary>Initialises a new instance of <see cref="SinchChannel"/>.</summary>
    public SinchChannel(
        IOptions<SinchOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<SinchChannel> logger)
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
        _logger.LogDebug("Sinch: sending SMS to {To}", payload.To);

        try
        {
            var url = ResolveEndpoint();
            var body = new SinchSendRequest
            {
                From = _options.FromNumber,
                To = new[] { payload.To },
                Body = payload.Body ?? string.Empty
            };

            var http = _httpClientFactory.CreateClient("sms:sinch");
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiToken);
            request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var safeRaw = HttpDeliveryHelper.RedactSecrets(raw, _options.ServicePlanId, _options.ApiToken);
                return Fail(
                    payload.To,
                    $"HTTP {(int)response.StatusCode}: {safeRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    (int)response.StatusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = string.IsNullOrWhiteSpace(raw)
                ? null
                : JsonSerializer.Deserialize<SinchSendResponse>(raw, NotifyJsonOptions.SnakeCase);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "sinch",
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
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ServicePlanId, _options.ApiToken);
            return Fail(payload.To, safeError, HttpDeliveryHelper.ClassifyException(ex, ct));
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

        var firstBody = payloads[0].Body ?? string.Empty;
        if (!payloads.All(p => string.Equals(p.Body ?? string.Empty, firstBody, StringComparison.Ordinal)))
            return await base.SendBulkAsync(payloads, ct).ConfigureAwait(false);

        var allResults = new List<NotifyResult>(payloads.Count);
        string url;
        try
        {
            url = ResolveEndpoint();
        }
        catch (Exception ex)
        {
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ServicePlanId, _options.ApiToken);
            return new BulkNotifyResult
            {
                Results = payloads.Select(p => Fail(p.To, safeError, FailureKind.InvalidPayload)).ToList(),
                Channel = ChannelName,
                UsedNativeBatch = true
            };
        }

        foreach (var chunk in payloads.Chunk(1000))
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var body = new SinchSendRequest
                {
                    From = _options.FromNumber,
                    To = chunk.Select(p => p.To).Distinct(StringComparer.Ordinal).ToArray(),
                    Body = firstBody
                };

                var http = _httpClientFactory.CreateClient("sms:sinch");
                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiToken);
                request.Content = JsonContent.Create(body, options: NotifyJsonOptions.SnakeCase);

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var safeRaw = HttpDeliveryHelper.RedactSecrets(raw, _options.ServicePlanId, _options.ApiToken);
                    var kind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                    var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                    var error = $"HTTP {(int)response.StatusCode}: {safeRaw}";

                    foreach (var p in chunk)
                        allResults.Add(Fail(p.To, error, kind, (int)response.StatusCode, retryAfter));
                    continue;
                }

                var result = string.IsNullOrWhiteSpace(raw)
                    ? null
                    : JsonSerializer.Deserialize<SinchSendResponse>(raw, NotifyJsonOptions.SnakeCase);
                var messageId = result?.Id;

                foreach (var p in chunk)
                {
                    allResults.Add(new NotifyResult
                    {
                        Success = true,
                        Channel = ChannelName,
                        Provider = "sinch",
                        ProviderId = messageId,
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
                var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ServicePlanId, _options.ApiToken);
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

    private string ResolveEndpoint()
    {
        if (string.IsNullOrWhiteSpace(_options.ServicePlanId) ||
            _options.ServicePlanId.IndexOfAny(['/', '\\', '?', '#', ' ']) >= 0 ||
            _options.ServicePlanId.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException("SinchOptions.ServicePlanId contains invalid characters.");
        }

        var baseUrl = !string.IsNullOrWhiteSpace(_options.BaseUrl)
            ? _options.BaseUrl!.TrimEnd('/')
            : _options.Region?.ToLowerInvariant() switch
            {
                "eu" => "https://eu.sms.api.sinch.com",
                "au" => "https://au.sms.api.sinch.com",
                "br" => "https://br.sms.api.sinch.com",
                "ca" => "https://ca.sms.api.sinch.com",
                _ => "https://us.sms.api.sinch.com"
            };

        return $"{baseUrl}/xms/v1/{Uri.EscapeDataString(_options.ServicePlanId)}/batches";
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
        Provider = "sinch",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class SinchSendRequest
{
    [JsonPropertyName("from")]
    public string From { get; set; } = string.Empty;

    [JsonPropertyName("to")]
    public string[] To { get; set; } = Array.Empty<string>();

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;
}

internal sealed class SinchSendResponse
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }
}
