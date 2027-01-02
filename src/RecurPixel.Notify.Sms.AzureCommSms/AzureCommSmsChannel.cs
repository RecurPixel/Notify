using Azure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;
using RecurPixel.Notify.Sms.AzureCommSms;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Azure Communication Services SMS.
/// Supports native bulk sending via the ACS SMS batch API when bodies are uniform.
/// </summary>
public sealed class AzureCommSmsChannel : NotificationChannelBase
{
    private readonly AzureCommSmsOptions _options;
    private readonly IAzureCommSmsClient _client;
    private readonly ILogger<AzureCommSmsChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "sms";

    /// <summary>Initialises a new instance of <see cref="AzureCommSmsChannel"/>.</summary>
    public AzureCommSmsChannel(
        IOptions<AzureCommSmsOptions> options,
        IAzureCommSmsClient client,
        ILogger<AzureCommSmsChannel> logger)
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
        _logger.LogDebug("AzureCommSms: sending SMS to {To}", payload.To);

        try
        {
            var item = await _client.SendAsync(
                from: _options.FromNumber,
                to: payload.To,
                message: payload.Body ?? string.Empty,
                ct: ct).ConfigureAwait(false);

            if (!item.Successful)
            {
                var error = $"ACS SMS error {item.StatusCode}: {item.ErrorMessage}";
                return Fail(payload.To, error, HttpDeliveryHelper.ClassifyStatusCode(item.StatusCode), item.StatusCode);
            }

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "azurecommsms",
                ProviderId = item.MessageId,
                StatusCode = item.StatusCode,
                Recipient = payload.To,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (RequestFailedException ex)
        {
            var accessKey = HttpDeliveryHelper.RedactConnectionStringKey(_options.ConnectionString);
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ConnectionString, accessKey);
            return Fail(payload.To, safeError, HttpDeliveryHelper.ClassifyStatusCode(ex.Status), ex.Status);
        }
        catch (Exception ex)
        {
            var accessKey = HttpDeliveryHelper.RedactConnectionStringKey(_options.ConnectionString);
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ConnectionString, accessKey);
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
        foreach (var chunk in payloads.Chunk(100))
        {
            ct.ThrowIfCancellationRequested();

            var recipients = chunk.Select(p => p.To).ToList();
            try
            {
                var items = await _client.SendBulkAsync(
                    from: _options.FromNumber,
                    to: recipients,
                    message: firstBody,
                    ct: ct).ConfigureAwait(false);

                foreach (var item in items)
                {
                    if (item.Successful)
                    {
                        allResults.Add(new NotifyResult
                        {
                            Success = true,
                            Channel = ChannelName,
                            Provider = "azurecommsms",
                            ProviderId = item.MessageId,
                            StatusCode = item.StatusCode,
                            Recipient = item.To,
                            SentAt = DateTime.UtcNow
                        });
                    }
                    else
                    {
                        allResults.Add(Fail(
                            item.To,
                            $"ACS SMS error {item.StatusCode}: {item.ErrorMessage}",
                            HttpDeliveryHelper.ClassifyStatusCode(item.StatusCode),
                            item.StatusCode));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (RequestFailedException ex)
            {
                var accessKey = HttpDeliveryHelper.RedactConnectionStringKey(_options.ConnectionString);
                var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ConnectionString, accessKey);
                var kind = HttpDeliveryHelper.ClassifyStatusCode(ex.Status);
                foreach (var p in chunk)
                    allResults.Add(Fail(p.To, safeError, kind, ex.Status));
            }
            catch (Exception ex)
            {
                var accessKey = HttpDeliveryHelper.RedactConnectionStringKey(_options.ConnectionString);
                var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ConnectionString, accessKey);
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

    private NotifyResult Fail(string to, string error, FailureKind kind, int? statusCode = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "azurecommsms",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        SentAt = DateTime.UtcNow
    };
}
