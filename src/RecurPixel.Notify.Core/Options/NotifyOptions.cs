using RecurPixel.Notify.Configuration;

namespace RecurPixel.Notify;

/// <summary>
/// Root configuration object for RecurPixel.Notify.
/// Every property is nullable — only configure the channels you use.
/// Passed to <c>AddRecurPixelNotify()</c> via fluent builder or raw POCO.
/// </summary>
public class NotifyOptions
{
    // ── Channels ──────────────────────────────────────────────────────────────
    /// <summary>Email channel configuration.</summary>
    public EmailOptions? Email { get; set; }
    /// <summary>SMS channel configuration.</summary>
    public SmsOptions? Sms { get; set; }
    /// <summary>Push notification channel configuration.</summary>
    public PushOptions? Push { get; set; }
    /// <summary>WhatsApp channel configuration.</summary>
    public WhatsAppOptions? WhatsApp { get; set; }
    /// <summary>Slack incoming webhook configuration.</summary>
    public SlackOptions? Slack { get; set; }
    /// <summary>Discord incoming webhook configuration.</summary>
    public DiscordOptions? Discord { get; set; }
    /// <summary>Microsoft Teams incoming webhook configuration.</summary>
    public TeamsOptions? Teams { get; set; }
    /// <summary>Telegram Bot API configuration.</summary>
    public TelegramOptions? Telegram { get; set; }
    /// <summary>Facebook Messenger configuration.</summary>
    public FacebookOptions? Facebook { get; set; }
    /// <summary>LINE Messaging API configuration.</summary>
    public LineOptions? Line { get; set; }
    /// <summary>Viber Business Messages configuration.</summary>
    public ViberOptions? Viber { get; set; }
    /// <summary>Mattermost incoming webhook configuration.</summary>
    public MattermostOptions? Mattermost { get; set; }
    /// <summary>Rocket.Chat incoming webhook configuration.</summary>
    public RocketChatOptions? RocketChat { get; set; }
    /// <summary>Generic outbound webhook configuration.</summary>
    public WebhookOptions? Webhook { get; set; }
    /// <summary>Google Chat incoming webhook configuration.</summary>
    public GoogleChatOptions? GoogleChat { get; set; }
    /// <summary>PagerDuty Events API v2 configuration.</summary>
    public PagerDutyOptions? PagerDuty { get; set; }
    /// <summary>ntfy HTTP publishing configuration.</summary>
    public NtfyOptions? Ntfy { get; set; }
    /// <summary>Pushover Messages API configuration.</summary>
    public PushoverOptions? Pushover { get; set; }

    // ── Global behaviour ──────────────────────────────────────────────────────
    /// <summary>Global retry settings. Can be overridden per event in the orchestrator.</summary>
    public RetryOptions? Retry { get; set; }

    /// <summary>Global cross-channel fallback chain. Can be overridden per event.</summary>
    public FallbackOptions? Fallback { get; set; }

    /// <summary>Bulk and batch send behaviour settings.</summary>
    public BulkOptions? Bulk { get; set; }
}
