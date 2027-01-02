using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;
using RecurPixel.Notify.Push.Fcm;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Push notification channel adapter for Firebase Cloud Messaging (FCM).
/// Single send uses the FCM messages API.
/// Bulk send uses FCM batch send (up to 500 messages per call) preserving per-recipient content.
/// </summary>
public sealed class FcmChannel : NotificationChannelBase
{
    private readonly FcmOptions _options;
    private readonly IFcmMessagingClient _client;
    private readonly ILogger<FcmChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "push";

    internal FcmChannel(
        IOptions<FcmOptions> options,
        IFcmMessagingClient client,
        ILogger<FcmChannel> logger)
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
        _logger.LogDebug("FCM: attempting single send to {Recipient}", payload.To);

        try
        {
            var messageId = await _client.SendAsync(
                payload.To, payload.Subject, payload.Body, ct).ConfigureAwait(false);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "fcm",
                ProviderId = messageId,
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
            var error = HttpDeliveryHelper.RedactSecret(ex.Message, _options.ServiceAccountJson);
            _logger.LogDebug(ex, "FCM: single send failed for {Recipient}", payload.To);

            return new NotifyResult
            {
                Success = false,
                Channel = ChannelName,
                Provider = "fcm",
                Recipient = payload.To,
                Error = error,
                FailureKind = FirebaseMessagingClient.ClassifyException(ex, ct),
                SentAt = DateTime.UtcNow
            };
        }
    }

    /// <summary>
    /// Sends push notifications to multiple device tokens in batches of up to 500 (FCM limit).
    /// Uses multicast when all items in a chunk share identical subject/body, and per-message
    /// <c>SendEachAsync</c> when items differ so per-recipient content never leaks across devices.
    /// </summary>
    public override async Task<BulkNotifyResult> SendBulkAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct = default)
    {
        if (payloads is null) throw new ArgumentNullException(nameof(payloads));

        var allResults = new List<NotifyResult>(payloads.Count);
        foreach (var chunk in payloads.Chunk(500))
        {
            if (ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);

            try
            {
                var first = chunk[0];
                var uniform = chunk.All(p =>
                    string.Equals(p.Subject, first.Subject, StringComparison.Ordinal) &&
                    string.Equals(p.Body, first.Body, StringComparison.Ordinal));

                IReadOnlyList<FcmSendResponse> responses = uniform
                    ? await _client.SendMulticastAsync(chunk.Select(p => p.To).ToList(), first.Subject, first.Body, ct).ConfigureAwait(false)
                    : await _client.SendEachAsync(chunk, ct).ConfigureAwait(false);

                for (var i = 0; i < chunk.Length; i++)
                {
                    var r = i < responses.Count ? responses[i] : null;
                    allResults.Add(r is { IsSuccess: true }
                        ? new NotifyResult
                        {
                            Success = true,
                            Channel = ChannelName,
                            Provider = "fcm",
                            ProviderId = r.MessageId,
                            Recipient = chunk[i].To,
                            SentAt = DateTime.UtcNow
                        }
                        : new NotifyResult
                        {
                            Success = false,
                            Channel = ChannelName,
                            Provider = "fcm",
                            Recipient = chunk[i].To,
                            Error = r?.Error ?? "Missing FCM batch response entry.",
                            FailureKind = r?.FailureKind ?? FailureKind.Unknown,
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
                var error = HttpDeliveryHelper.RedactSecret(ex.Message, _options.ServiceAccountJson);
                var kind = FirebaseMessagingClient.ClassifyException(ex, ct);
                foreach (var p in chunk)
                {
                    allResults.Add(new NotifyResult
                    {
                        Success = false,
                        Channel = ChannelName,
                        Provider = "fcm",
                        Recipient = p.To,
                        Error = error,
                        FailureKind = kind,
                        SentAt = DateTime.UtcNow
                    });
                }
            }
        }

        return new BulkNotifyResult
        {
            Results = allResults,
            Channel = ChannelName,
            UsedNativeBatch = true
        };
    }
}
