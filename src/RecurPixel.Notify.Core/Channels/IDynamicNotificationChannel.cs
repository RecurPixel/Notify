using System.Threading;
using System.Threading.Tasks;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Optional sibling contract for channel adapters that support per-call runtime
/// destination, credential, and property overrides via <see cref="NotificationChannelOverride"/>.
/// </summary>
public interface IDynamicNotificationChannel : INotificationChannel
{
    /// <summary>
    /// Sends a notification using per-call runtime overrides instead of (or merged with)
    /// static channel configuration.
    /// All exceptions must be caught internally and returned as <see cref="NotifyResult"/> with <c>Success = false</c>.
    /// </summary>
    /// <param name="payload">The notification content and logical destination metadata.</param>
    /// <param name="channelOverride">Per-call destination, credential, and property overrides.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The result of the send attempt.</returns>
    Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        NotificationChannelOverride channelOverride,
        CancellationToken ct = default);
}
