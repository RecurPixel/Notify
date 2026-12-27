using System.Collections.Generic;

namespace RecurPixel.Notify;

/// <summary>
/// Per-call runtime override for dynamic notification channel dispatch.
/// Allows multi-tenant callers to supply destination URLs, credentials, or
/// channel-specific properties per send without static <see cref="NotifyOptions"/> configuration.
/// </summary>
public sealed class NotificationChannelOverride
{
    /// <summary>
    /// Runtime destination override (for example, webhook URL, Slack/Discord/Teams incoming webhook URL, or Telegram chat ID).
    /// </summary>
    public string? Destination { get; set; }

    /// <summary>
    /// Runtime credential override (for example, Telegram bot token or webhook HMAC signing secret).
    /// </summary>
    public string? Credential { get; set; }

    /// <summary>
    /// Optional channel-specific runtime properties (for example, <c>delivery_id</c>, <c>parse_mode</c>, <c>format</c>, or custom headers).
    /// </summary>
    public IReadOnlyDictionary<string, string>? Properties { get; set; }
}
