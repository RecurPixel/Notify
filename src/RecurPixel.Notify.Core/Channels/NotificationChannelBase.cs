using RecurPixel.Notify;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Base class for all notification channel adapters.
/// Provides a default SendBulkAsync implementation that loops SendAsync with a concurrency cap.
/// Adapters with native batch APIs override SendBulkAsync.
/// Adapters without native batch APIs extend this class and implement only SendAsync.
/// Never implement INotificationChannel directly — always extend this base class.
/// </summary>
public abstract class NotificationChannelBase : INotificationChannel
{
    /// <inheritdoc />
    public abstract string ChannelName { get; }

    /// <inheritdoc />
    public abstract Task<NotifyResult> SendAsync(NotificationPayload payload, CancellationToken ct = default);

    /// <summary>
    /// Default bulk implementation — loops SendAsync with a concurrency cap.
    /// Override this only if the provider has a native batch API.
    /// The concurrency cap is controlled by <see cref="BulkConcurrencyLimit"/>.
    /// </summary>
    public virtual async Task<BulkNotifyResult> SendBulkAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct = default)
    {
        if (payloads is null) throw new ArgumentNullException(nameof(payloads));

        if (payloads.Count == 0)
        {
            return new BulkNotifyResult
            {
                Results = Array.Empty<NotifyResult>(),
                Channel = ChannelName,
                UsedNativeBatch = false
            };
        }

        var results = new NotifyResult[payloads.Count];
        var workerCount = Math.Max(1, Math.Min(BulkConcurrencyLimit, payloads.Count));
        var nextIndex = -1;

        var workers = new Task[workerCount];
        for (var w = 0; w < workerCount; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var index = Interlocked.Increment(ref nextIndex);
                    if (index >= payloads.Count)
                        break;

                    var payload = payloads[index];
                    var result = await SendAsync(payload, ct).ConfigureAwait(false);
                    if (result.Recipient is null)
                        result.Recipient = payload.To;
                    results[index] = result;
                }
            }, ct);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);

        return new BulkNotifyResult
        {
            Results = results,
            Channel = ChannelName,
            UsedNativeBatch = false
        };
    }

    /// <summary>
    /// Maximum number of concurrent SendAsync calls in the default bulk loop.
    /// Prevents rate limit violations when looping single-send APIs at scale.
    /// Override per adapter if the provider has a lower or higher rate limit.
    /// Default: 10
    /// </summary>
    protected virtual int BulkConcurrencyLimit => 10;
}