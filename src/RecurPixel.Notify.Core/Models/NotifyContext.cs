namespace RecurPixel.Notify;

/// <summary>
/// The full context passed to TriggerAsync or BulkTriggerAsync.
/// Combines the recipient user with the per-channel payloads for this notification.
/// </summary>
public class NotifyContext
{
    /// <summary>
    /// The recipient of this notification.
    /// Used for condition evaluation and logging.
    /// </summary>
    public NotifyUser User { get; set; } = new();

    /// <summary>
    /// Per-channel payloads keyed by channel name.
    /// Key must match a registered channel name e.g. "email", "sms", "push".
    /// Only channels present in this dictionary will be attempted.
    /// </summary>
    public Dictionary<string, NotificationPayload> Channels { get; set; } = new();

    /// <summary>
    /// Caller-defined metadata passed through to every NotifyResult produced by this context.
    /// Use for correlation IDs, request IDs, or any context you need inside OnDelivery.
    /// </summary>
    public Dictionary<string, object>? Metadata { get; set; }

    /// <summary>
    /// Optional per-channel runtime overrides keyed by logical channel name (e.g. "slack", "discord", "webhook").
    /// Lookup is performed case-insensitively by the Orchestrator.
    /// When present for a channel, the resolved adapter must implement <c>IDynamicNotificationChannel</c>.
    /// </summary>
    public Dictionary<string, NotificationChannelOverride>? ChannelOverrides { get; set; }
}