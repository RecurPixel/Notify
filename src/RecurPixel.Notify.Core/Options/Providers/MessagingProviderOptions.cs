using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify;

namespace RecurPixel.Notify.Configuration;

/// <summary>Meta Cloud API credentials for WhatsApp.</summary>
public class MetaCloudOptions
{
    /// <summary>Meta Cloud API access token.</summary>
    public string AccessToken { get; set; } = string.Empty;
    /// <summary>WhatsApp Business phone number ID.</summary>
    public string PhoneNumberId { get; set; } = string.Empty;
    /// <summary>Meta Graph API version (e.g. "v25.0"). Default: "v25.0".</summary>
    public string ApiVersion { get; set; } = "v25.0";
}

/// <summary>Slack credentials. WebhookUrl for simple posting, BotToken for Bot API.</summary>
public class SlackOptions
{
    /// <summary>Slack incoming webhook URL.</summary>
    public string? WebhookUrl { get; set; }
    /// <summary>Optional Slack bot OAuth token.</summary>
    public string? BotToken { get; set; }

    /// <summary>
    /// Allows registering the Slack adapter with no static credentials so per-call
    /// <see cref="NotificationChannelOverride"/> values can be dispatched dynamically.
    /// </summary>
    public bool AllowDynamicOverrides { get; set; }

    /// <summary>
    /// Opt-in SSRF protection for static <see cref="WebhookUrl"/> sends.
    /// Default: false (preserves corporate HTTP proxy compatibility for static deployments).
    /// Dynamic overrides always enforce SSRF protection unless <see cref="AllowPrivateNetworks"/> is true.
    /// </summary>
    public bool EnableStaticSsrfGuard { get; set; }

    /// <summary>
    /// Allows dynamic overrides (and SSRF-guarded static sends) to connect to private/loopback networks.
    /// Cloud metadata endpoints remain blocked unless <see cref="AllowCloudMetadata"/> is true.
    /// Default: false.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>
    /// Allows connections to cloud metadata endpoints (e.g. 169.254.169.254, 168.63.129.16, fd00:ec2::254).
    /// Default: false.
    /// </summary>
    public bool AllowCloudMetadata { get; set; }
}

/// <summary>Discord webhook credentials.</summary>
public class DiscordOptions
{
    /// <summary>Discord incoming webhook URL.</summary>
    public string WebhookUrl { get; set; } = string.Empty;

    /// <summary>
    /// Allows registering the Discord adapter with no static credentials for dynamic overrides.
    /// </summary>
    public bool AllowDynamicOverrides { get; set; }

    /// <summary>
    /// Opt-in SSRF protection for static <see cref="WebhookUrl"/> sends.
    /// Default: false.
    /// </summary>
    public bool EnableStaticSsrfGuard { get; set; }

    /// <summary>
    /// Allows dynamic overrides (and SSRF-guarded static sends) to connect to private/loopback networks.
    /// Default: false.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>
    /// Allows connections to cloud metadata endpoints.
    /// Default: false.
    /// </summary>
    public bool AllowCloudMetadata { get; set; }
}

/// <summary>Microsoft Teams webhook credentials.</summary>
public class TeamsOptions
{
    /// <summary>Microsoft Teams incoming webhook URL.</summary>
    public string WebhookUrl { get; set; } = string.Empty;

    /// <summary>
    /// Allows registering the Teams adapter with no static credentials for dynamic overrides.
    /// </summary>
    public bool AllowDynamicOverrides { get; set; }

    /// <summary>
    /// Opt-in SSRF protection for static <see cref="WebhookUrl"/> sends.
    /// Default: false.
    /// </summary>
    public bool EnableStaticSsrfGuard { get; set; }

    /// <summary>
    /// Allows dynamic overrides (and SSRF-guarded static sends) to connect to private/loopback networks.
    /// Default: false.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>
    /// Allows connections to cloud metadata endpoints.
    /// Default: false.
    /// </summary>
    public bool AllowCloudMetadata { get; set; }
}

/// <summary>Telegram Bot API credentials.</summary>
public class TelegramOptions
{
    /// <summary>Telegram Bot API token.</summary>
    public string BotToken { get; set; } = string.Empty;
    /// <summary>Default chat ID. Can be overridden per send via NotificationPayload.To.</summary>
    public string? ChatId { get; set; }
    /// <summary>Optional: "HTML" or "MarkdownV2". Null = plain text.</summary>
    public string? ParseMode { get; set; }

    /// <summary>
    /// Allows registering the Telegram adapter with no static credentials for dynamic overrides.
    /// </summary>
    public bool AllowDynamicOverrides { get; set; }
}

/// <summary>Generic outbound webhook configuration.</summary>
public class WebhookOptions
{
    /// <summary>Optional default webhook URL used when no per-call override destination is supplied.</summary>
    public string? Url { get; set; }

    /// <summary>Optional default HMAC-SHA256 signing secret.</summary>
    public string? SigningSecret { get; set; }

    /// <summary>
    /// Optional previous HMAC-SHA256 signing secret for zero-downtime key rotation.
    /// When set alongside <see cref="SigningSecret"/>, emits <c>v1=&lt;current&gt;,v1=&lt;previous&gt;</c>.
    /// </summary>
    public string? PreviousSigningSecret { get; set; }

    /// <summary>Default <c>Content-Type</c> media type for webhook requests. Default: <c>application/json</c>.</summary>
    public string ContentType { get; set; } = "application/json";

    /// <summary>Header name used for the idempotent delivery ID. Default: <c>X-Notify-Delivery-Id</c>.</summary>
    public string DeliveryIdHeaderName { get; set; } = "X-Notify-Delivery-Id";

    /// <summary>
    /// Allows registering the Webhook adapter with no static <see cref="Url"/> for dynamic overrides.
    /// </summary>
    public bool AllowDynamicOverrides { get; set; }

    /// <summary>
    /// Allows connections to private/loopback networks (for example, self-hosted internal webhooks).
    /// Cloud metadata endpoints remain blocked unless <see cref="AllowCloudMetadata"/> is also true.
    /// Default: false.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>
    /// Allows plaintext <c>http://</c> webhook URLs in addition to <c>https://</c>.
    /// Default: false.
    /// </summary>
    public bool AllowHttp { get; set; }

    /// <summary>
    /// Allows connections to cloud metadata endpoints (e.g. 169.254.169.254, 168.63.129.16, fd00:ec2::254).
    /// Default: false.
    /// </summary>
    public bool AllowCloudMetadata { get; set; }

    /// <summary>HTTP request timeout in seconds. Default: 30.</summary>
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>Google Chat incoming webhook configuration.</summary>
public class GoogleChatOptions
{
    /// <summary>Incoming webhook URL from Google Chat space settings.</summary>
    public string? WebhookUrl { get; set; }

    /// <summary>
    /// Allows registering the Google Chat adapter with no static <see cref="WebhookUrl"/>
    /// for dynamic per-call overrides.
    /// </summary>
    public bool AllowDynamicOverrides { get; set; }

    /// <summary>
    /// Opt-in SSRF protection for static <see cref="WebhookUrl"/> sends.
    /// Default: false (preserves corporate HTTP proxy compatibility).
    /// Dynamic overrides always enforce SSRF protection unless <see cref="AllowPrivateNetworks"/> is true.
    /// </summary>
    public bool EnableStaticSsrfGuard { get; set; }

    /// <summary>
    /// Allows dynamic overrides (and SSRF-guarded static sends) to connect to private/loopback networks.
    /// Cloud metadata endpoints remain blocked unless <see cref="AllowCloudMetadata"/> is true.
    /// Default: false.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Allows connections to cloud metadata endpoints. Default: false.</summary>
    public bool AllowCloudMetadata { get; set; }
}

/// <summary>PagerDuty Events API v2 configuration.</summary>
public class PagerDutyOptions
{
    /// <summary>32-character PagerDuty Events API v2 integration / routing key.</summary>
    public string? RoutingKey { get; set; }

    /// <summary>
    /// PagerDuty service region: <c>"us"</c> (default, <c>https://events.pagerduty.com/v2/enqueue</c>)
    /// or <c>"eu"</c> (<c>https://events.eu.pagerduty.com/v2/enqueue</c>).
    /// </summary>
    public string Region { get; set; } = "us";

    /// <summary>
    /// Optional explicit Events API v2 enqueue endpoint URL. Overrides <see cref="Region"/> when set.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>Default event severity (<c>critical</c>, <c>error</c>, <c>warning</c>, <c>info</c>). Default: <c>error</c>.</summary>
    public string DefaultSeverity { get; set; } = "error";

    /// <summary>Default <c>payload.source</c> when <c>payload.To</c> and <c>Properties["source"]</c> are empty.</summary>
    public string DefaultSource { get; set; } = "RecurPixel.Notify";

    /// <summary>
    /// Allows registering the PagerDuty adapter with no static <see cref="RoutingKey"/>
    /// for dynamic per-call overrides.
    /// </summary>
    public bool AllowDynamicOverrides { get; set; }

    /// <summary>Opt-in SSRF protection for static endpoint sends. Default: false.</summary>
    public bool EnableStaticSsrfGuard { get; set; }

    /// <summary>Allows dynamic custom URLs to connect to private/loopback networks. Default: false.</summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Allows connections to cloud metadata endpoints. Default: false.</summary>
    public bool AllowCloudMetadata { get; set; }
}

/// <summary>ntfy HTTP publishing configuration (ntfy.sh or self-hosted server).</summary>
public class NtfyOptions
{
    /// <summary>Base URL of the ntfy server. Default: <c>https://ntfy.sh</c>.</summary>
    public string BaseUrl { get; set; } = "https://ntfy.sh";

    /// <summary>Optional default topic name. Can be overridden via <c>payload.To</c> or <see cref="NotificationChannelOverride.Destination"/>.</summary>
    public string? Topic { get; set; }

    /// <summary>Optional Bearer access token (<c>Authorization: Bearer ...</c>).</summary>
    public string? AccessToken { get; set; }

    /// <summary>Optional Basic auth username (paired with <see cref="Password"/>).</summary>
    public string? Username { get; set; }

    /// <summary>Optional Basic auth password (paired with <see cref="Username"/>).</summary>
    public string? Password { get; set; }

    /// <summary>Optional default priority (<c>1</c>-<c>5</c> or <c>min</c>/<c>low</c>/<c>default</c>/<c>high</c>/<c>max</c>).</summary>
    public string? Priority { get; set; }

    /// <summary>Optional comma-separated default tags or emoji shortcodes.</summary>
    public string? Tags { get; set; }

    /// <summary>Optional default click URL opened when tapping the notification.</summary>
    public string? ClickUrl { get; set; }

    /// <summary>Enables Markdown rendering in ntfy notifications by default.</summary>
    public bool Markdown { get; set; }

    /// <summary>
    /// Allows registering the ntfy adapter with no static <see cref="Topic"/> or credentials
    /// for dynamic per-call overrides.
    /// </summary>
    public bool AllowDynamicOverrides { get; set; }

    /// <summary>Opt-in SSRF protection for static server sends. Default: false.</summary>
    public bool EnableStaticSsrfGuard { get; set; }

    /// <summary>Allows dynamic overrides (e.g. self-hosted ntfy) to connect to private/loopback networks. Default: false.</summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Allows plaintext <c>http://</c> ntfy server URLs on dynamic overrides. Default: false.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>Allows connections to cloud metadata endpoints. Default: false.</summary>
    public bool AllowCloudMetadata { get; set; }
}

/// <summary>Pushover Messages API configuration.</summary>
public class PushoverOptions
{
    /// <summary>Pushover application API token.</summary>
    public string? Token { get; set; }

    /// <summary>Optional default Pushover user or group key. Can be overridden via <c>payload.To</c> or <see cref="NotificationChannelOverride.Destination"/>.</summary>
    public string? UserKey { get; set; }

    /// <summary>Optional default device name to target.</summary>
    public string? Device { get; set; }

    /// <summary>Optional default priority (-2 to 2). Null uses Pushover's default (0).</summary>
    public int? Priority { get; set; }

    /// <summary>Default retry interval in seconds for priority 2 (emergency) messages. Minimum 30. Default: 60.</summary>
    public int RetrySeconds { get; set; } = 60;

    /// <summary>Default expiration in seconds for priority 2 (emergency) messages. Maximum 10800. Default: 3600.</summary>
    public int ExpireSeconds { get; set; } = 3600;

    /// <summary>Optional default notification sound name.</summary>
    public string? Sound { get; set; }

    /// <summary>Optional default supplementary URL.</summary>
    public string? Url { get; set; }

    /// <summary>Optional default title for the supplementary URL.</summary>
    public string? UrlTitle { get; set; }

    /// <summary>
    /// Allows registering the Pushover adapter with no static <see cref="Token"/>
    /// for dynamic per-call overrides.
    /// </summary>
    public bool AllowDynamicOverrides { get; set; }
}

/// <summary>Meta Messenger API credentials.</summary>
public class FacebookOptions
{
    /// <summary>Facebook Page access token.</summary>
    public string PageAccessToken { get; set; } = string.Empty;
    /// <summary>Meta Graph API version (e.g. "v25.0"). Default: "v25.0".</summary>
    public string ApiVersion { get; set; } = "v25.0";
    /// <summary>Messenger Send API messaging_type ("UPDATE", "RESPONSE", or "MESSAGE_TAG"). Default: "UPDATE".</summary>
    public string MessagingType { get; set; } = "UPDATE";
}

/// <summary>LINE Messaging API credentials.</summary>
public class LineOptions
{
    /// <summary>Channel Access Token from the LINE Developers console.</summary>
    public string ChannelAccessToken { get; set; } = string.Empty;
}

/// <summary>Viber Business Messages API credentials.</summary>
public class ViberOptions
{
    /// <summary>Bot Authentication Token from the Viber Admin Panel.</summary>
    public string BotAuthToken { get; set; } = string.Empty;

    /// <summary>Display name shown to recipients as the message sender.</summary>
    public string SenderName { get; set; } = string.Empty;

    /// <summary>Optional avatar URL shown alongside the sender name.</summary>
    public string? SenderAvatarUrl { get; set; }
}

/// <summary>
/// In-app notification options.
/// Call <see cref="UseHandler(Func{InAppNotification, Task{NotifyResult}})"/> to wire the
/// delivery implementation. Storage, SignalR, queuing — all user-owned.
/// </summary>
public class InAppOptions
{
    /// <summary>
    /// Internal handler invoked on every in-app send attempt.
    /// Receives the <see cref="InAppNotification"/> and the root <see cref="IServiceProvider"/>
    /// (use it to create a scope for scoped services).
    /// </summary>
    internal Func<InAppNotification, IServiceProvider, CancellationToken, Task<NotifyResult>>? DeliverHandler { get; private set; }

    /// <summary>
    /// Provides the delivery implementation for in-app notifications.
    /// The handler receives a strongly-typed <see cref="InAppNotification"/> and must
    /// return a <see cref="NotifyResult"/> indicating success or failure.
    /// </summary>
    public InAppOptions UseHandler(Func<InAppNotification, Task<NotifyResult>> handler)
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        DeliverHandler = (notification, _, _) => handler(notification);
        return this;
    }

    /// <summary>
    /// Provides a cancellation-aware delivery implementation for in-app notifications.
    /// </summary>
    public InAppOptions UseHandler(Func<InAppNotification, CancellationToken, Task<NotifyResult>> handler)
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        DeliverHandler = (notification, _, ct) => handler(notification, ct);
        return this;
    }

    /// <summary>
    /// Provides the delivery implementation with a scoped <typeparamref name="TService"/>
    /// resolved from a new DI scope for each invocation.
    /// </summary>
    public InAppOptions UseHandler<TService>(Func<InAppNotification, TService, Task<NotifyResult>> handler)
        where TService : class
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        DeliverHandler = async (notification, sp, _) =>
        {
            using var scope = sp.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<TService>();
            return await handler(notification, service);
        };
        return this;
    }

    /// <summary>
    /// Provides a cancellation-aware delivery implementation with a scoped <typeparamref name="TService"/>.
    /// </summary>
    public InAppOptions UseHandler<TService>(Func<InAppNotification, TService, CancellationToken, Task<NotifyResult>> handler)
        where TService : class
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        DeliverHandler = async (notification, sp, ct) =>
        {
            using var scope = sp.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<TService>();
            return await handler(notification, service, ct);
        };
        return this;
    }
}

/// <summary>MSG91 WhatsApp Business messaging credentials.</summary>
public class Msg91WhatsAppOptions
{
    /// <summary>MSG91 authentication key from the portal.</summary>
    public string AuthKey { get; set; } = string.Empty;

    /// <summary>MSG91 integrated WhatsApp number (with country code, e.g. "919XXXXXXXXX").</summary>
    public string IntegratedNumber { get; set; } = string.Empty;

    /// <summary>WhatsApp Business Account namespace for template messages.</summary>
    public string Namespace { get; set; } = string.Empty;
}

/// <summary>Vonage WhatsApp Business messaging credentials.</summary>
public class VonageWhatsAppOptions
{
    /// <summary>Vonage API key from the Vonage Dashboard.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Vonage API secret from the Vonage Dashboard.</summary>
    public string ApiSecret { get; set; } = string.Empty;

    /// <summary>WhatsApp sender number registered with Vonage.</summary>
    public string FromNumber { get; set; } = string.Empty;

    /// <summary>Use Vonage Messages sandbox endpoint (messages-sandbox.nexmo.com). Default: false.</summary>
    public bool UseSandbox { get; set; }

    /// <summary>Optional explicit Vonage Messages API endpoint URL. Overrides <see cref="UseSandbox"/> when set.</summary>
    public string? BaseUrl { get; set; }
}

/// <summary>Azure Communication Services Email credentials.</summary>
public class AzureCommEmailOptions
{
    /// <summary>Azure Communication Services connection string.</summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Sender email address registered in ACS.</summary>
    public string FromEmail { get; set; } = string.Empty;

    /// <summary>Optional display name for the sender.</summary>
    public string? FromName { get; set; }
}

/// <summary>Azure Communication Services SMS credentials.</summary>
public class AzureCommSmsOptions
{
    /// <summary>Azure Communication Services connection string.</summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Phone number purchased from ACS to send from.</summary>
    public string FromNumber { get; set; } = string.Empty;
}

/// <summary>Mattermost incoming webhook credentials.</summary>
public class MattermostOptions
{
    /// <summary>Incoming webhook URL from Mattermost integrations settings.</summary>
    public string WebhookUrl { get; set; } = string.Empty;

    /// <summary>Optional override for the bot username shown in Mattermost.</summary>
    public string? Username { get; set; }

    /// <summary>Optional override for the channel to post to (e.g. "town-square").</summary>
    public string? Channel { get; set; }

    /// <summary>Allows registering without a static <see cref="WebhookUrl"/> for dynamic overrides.</summary>
    public bool AllowDynamicOverrides { get; set; }

    /// <summary>Opt-in SSRF guard on static <see cref="WebhookUrl"/> sends. Default: false.</summary>
    public bool EnableStaticSsrfGuard { get; set; }

    /// <summary>Allows dynamic overrides (and SSRF-guarded static sends) to reach private/loopback networks. Default: false.</summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Allows plaintext http:// webhook URLs on dynamic overrides. Default: false.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>Allows connections to cloud metadata endpoints. Default: false.</summary>
    public bool AllowCloudMetadata { get; set; }
}

/// <summary>Rocket.Chat incoming webhook credentials.</summary>
public class RocketChatOptions
{
    /// <summary>Incoming webhook URL from Rocket.Chat administration settings.</summary>
    public string WebhookUrl { get; set; } = string.Empty;

    /// <summary>Optional override for the bot username shown in Rocket.Chat.</summary>
    public string? Username { get; set; }

    /// <summary>Optional override for the channel to post to (e.g. "#general").</summary>
    public string? Channel { get; set; }

    /// <summary>Allows registering without a static <see cref="WebhookUrl"/> for dynamic overrides.</summary>
    public bool AllowDynamicOverrides { get; set; }

    /// <summary>Opt-in SSRF guard on static <see cref="WebhookUrl"/> sends. Default: false.</summary>
    public bool EnableStaticSsrfGuard { get; set; }

    /// <summary>Allows dynamic overrides (and SSRF-guarded static sends) to reach private/loopback networks. Default: false.</summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Allows plaintext http:// webhook URLs on dynamic overrides. Default: false.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>Allows connections to cloud metadata endpoints. Default: false.</summary>
    public bool AllowCloudMetadata { get; set; }
}