# Changelog

All notable changes to RecurPixel.Notify will be documented here.

---

## [0.5.0] — January 2027

### Additive Public API (`RecurPixel.Notify.Core`)

- `EmailAttachment` (`FromBytes`, bounded `FromStreamAsync`, cross-platform `Path.GetFileName` sanitization, CR/LF/NUL rejection, inline `ContentId` support)
- `EmailMetadataKeys` (`Cc`, `Bcc`, `ReplyTo`, `Attachments`, `MaxAttachmentBytes`)
- `EmailPayloadExtensions` (`.WithCc()`, `.WithBcc()`, `.WithReplyTo()`, `.WithAttachment()`, `.WithInlineAttachment()`, `.WithMaxAttachmentBytes()`, `DefaultMaxTotalAttachmentBytes = 10 MB`)
- `EmailOptions.MaxTotalAttachmentBytes`
- Provider options additions: `SmtpOptions.TimeoutSeconds`, `MailgunOptions.Region`/`BaseUrl`, `SinchOptions.Region`/`BaseUrl`, `ApnsOptions.UseSandbox`, `MetaCloudOptions.ApiVersion` (`"v25.0"`), `FacebookOptions.ApiVersion` (`"v25.0"`)/`MessagingType` (`"UPDATE"`), `VonageWhatsAppOptions.UseSandbox`/`BaseUrl`, `InAppOptions.UseHandler` `CancellationToken` overloads, and dynamic/SSRF flags on `MattermostOptions` and `RocketChatOptions`
- `AddApnsChannel`, `AddFcmChannel`, `AddTwilioWhatsAppChannel`, and `AddMetaCloudWhatsAppChannel` registration aliases

### Email Adapters & Resend Batch

- Wired CC, BCC, Reply-To, regular attachments, and inline `cid:` attachments consistently across `Smtp`, `SendGrid`, `Mailgun`, `Postmark`, `Resend`, `AwsSes`, and `AzureCommEmail`
- `SendGrid`: case-insensitive deduplication across `to`/`cc`/`bcc`; bypasses multicast when rich fields or distinct bodies are present
- `Mailgun`: switches to `MultipartFormDataContent` only when attachments exist (using `ContentId` as filename for inline parts); bypasses bulk when rich fields are present
- `Postmark`: enforces 10 MB per-email and 50 MB batch limits measured after Base64 expansion; prefixes inline `ContentID` with `cid:`
- `Resend`: added native `POST /emails/batch` (chunks of 100), bypassing to individual `POST /emails` when any payload in the batch includes attachments
- `AwsSes`: uses `EmailContent.Simple.Attachments` with `MemoryStream` disposal in `finally`
- `AzureCommEmail`: added internal `IAzureCommEmailRichClient` keeping public `IAzureCommEmailClient` unchanged for `ApiCompat`
- Redacted `email.bcc` and `email.attachments` from `NotifyResult.Metadata`, `InAppNotification.Metadata`, and Dashboard logs

### Hardening & Fixes

- Hardened all 29 legacy adapters with `HttpDeliveryHelper`, `ResponseHeadersRead`, 4 KB bounded reads, disposal, `FailureKind`/`StatusCode`/`RetryAfter`, secret redaction, and `OperationCanceledException` propagation
- Fixed critical issues in `Fcm`, `VonageWhatsApp`, `AwsSns`, `TwilioSms`, `TwilioWhatsApp`, and `Facebook`
- Fixed bulk distinct-body cross-recipient leakage in `SendGrid`, `Mailgun`, `Sinch`, `OneSignal`, `AzureCommSms`, and `Fcm`
- Upgraded `Mattermost` and `RocketChat` to `IDynamicNotificationChannel` with split static/dynamic SSRF-guarded clients
- `NotifyService`: parallel `Task.WhenAll` preserving result order, fallback `WithCondition` enforcement, warning-level hook error logging
- `Dashboard` & `Dashboard.EfCore`: serialized `DashboardDeliveryObserver` writes with warning logging, fixed empty `RoutePrefix` passthrough, security headers on `401`/`403`, invariant `DateTimeOffset` parsing, UTC normalization, and case-insensitive filtering
- Build & hygiene: enabled `GenerateDocumentationFile` and `TreatWarningsAsErrors`, removed obsolete artifacts, consolidated `MessagingProviderOptions.cs`, added `.gitattributes`, fixed `publish-nuget.ps1`, aligned `IntegrationTests.csproj`, and bumped `ApiCompat` baseline to `0.4.0`

---

## [0.4.0] — December 2026

### New Packages

- `RecurPixel.Notify.Webhook` — outbound webhook adapter with verbatim UTF-8 body delivery, HMAC-SHA256 (`v1=<hex>` over `{ts}.{rawBody}` + key rotation), stable `X-Notify-Delivery-Id`, 4 KB bounded error snippets, and DNS-resolved SSRF protection (included in `RecurPixel.Notify.Sdk`).
- `RecurPixel.Notify.GoogleChat` — Google Chat incoming webhook adapter (`text`, `cardsV2`, `threadKey`, split static/dynamic SSRF clients, `key=`/`token=` redaction; included in `RecurPixel.Notify.Sdk`).
- `RecurPixel.Notify.PagerDuty` — PagerDuty Events API v2 adapter (`us`/`eu` endpoints, `trigger`/`acknowledge`/`resolve`, `dedup_key` correlation, `routing_key` redaction; included in `RecurPixel.Notify.Sdk`).
- `RecurPixel.Notify.Ntfy` — ntfy (`ntfy.sh` and self-hosted) adapter with headers (`Title`, `Priority`, `Tags`, `Click`, `Markdown`), Bearer/Basic auth, topic validation, split static/dynamic SSRF clients (included in `RecurPixel.Notify.Sdk`).
- `RecurPixel.Notify.Pushover` — Pushover Messages API adapter (`priority -2..2` with emergency `retry`/`expire`, `sound`, `url`, `url_title`, `device`, JSON `status == 1` validation, `token`/`user` redaction; included in `RecurPixel.Notify.Sdk`).
- `RecurPixel.Notify.OpenTelemetry` — optional `AddRecurPixelNotifyInstrumentation()` extensions for `TracerProviderBuilder` and `MeterProviderBuilder` (standalone; not included in `RecurPixel.Notify.Sdk`).

### Additive Public API (`RecurPixel.Notify.Core`)

- `FailureKind` enum (`Unknown`, `Transient`, `RateLimited`, `Terminal`, `InvalidPayload`)
- `NotificationChannelOverride` (`Destination`, `Credential`, `Properties`)
- `IDynamicNotificationChannel : INotificationChannel`
- `NotifyResult`: `FailureKind?`, `TimeSpan? RetryAfter`, `int? StatusCode` (`{ get; set; }`)
- `NotifyContext`: `Dictionary<string, NotificationChannelOverride>? ChannelOverrides` (`{ get; set; }`)
- `RetryOptions`: `MaxDelayMs` (default `30000`)
- `NotifyOptions`: `WebhookOptions? Webhook`, `GoogleChatOptions? GoogleChat`, `PagerDutyOptions? PagerDuty`, `NtfyOptions? Ntfy`, `PushoverOptions? Pushover`
- `WebhookOptions`, `GoogleChatOptions`, `PagerDutyOptions`, `NtfyOptions`, `PushoverOptions`, and opt-in dynamic/SSRF flags on `SlackOptions`, `DiscordOptions`, `TeamsOptions`, `TelegramOptions`
- `NotifyDiagnostics.ActivitySourceName` and `NotifyDiagnostics.MeterName` (`"RecurPixel.Notify"`)
- Parameterless `AddSlackChannel()`, `AddDiscordChannel()`, `AddTeamsChannel()`, `AddTelegramChannel()`, `AddWebhookChannel()`, `AddGoogleChatChannel()`, `AddPagerDutyChannel()`, `AddNtfyChannel()`, `AddPushoverChannel()` overloads and `ConfigureRecurPixelSsrfGuard()`

### Orchestrator & Telemetry

- Case-insensitive `ChannelOverrides` lookup across primary and fallback dispatch; fail-closed (`FailureKind.InvalidPayload`) when targeting non-dynamic adapters.
- `RoutingChannel` implements `IDynamicNotificationChannel`.
- Structured retry policy: retries `Transient`, `RateLimited` (clamped / short-circuited if `RetryAfter > MaxDelayMs`), and `null`/`Unknown`; short-circuits retries and advances fallback immediately on `Terminal` and `InvalidPayload`.
- Stable `delivery_id` generated once before retries on `webhook` when not supplied by caller.
- Native BCL `ActivitySource("RecurPixel.Notify")` and `Meter("RecurPixel.Notify")` with PII-safe `notify.recipient_hash` on spans only and bounded metric tags.
- Security note: hosts enabling OpenTelemetry `AddHttpClientInstrumentation()` should scrub `url.full` so Telegram bot tokens, Google Chat `key=`/`token=` query params, Teams `sig=` query params, and webhook URLs are not exported.
- Fixed backoff integer overflow, `MaxAttempts <= 0`, caller cancellation short-circuiting, per-handler `OnDelivery` exception isolation, and fallback metadata stamping before `OnDelivery`.

### Adapter & Dashboard Hardening

- Split-client SSRF model: default-on DNS-resolved SSRF guard (`AllowAutoRedirect = false`, `UseProxy = false`, `UseCookies = false`, `AutomaticDecompression = None`, blocking loopback, RFC 1918, CGNAT, link-local, Azure WireServer `168.63.129.16`, `0.0.0.0/8`, NAT64, Teredo, 6to4, ULA/`fd00:ec2::254`, IPv6 `ScopeId != 0`, and IPv4-embedded cloud metadata addresses) on `Webhook` and dynamic override clients (`slack:dynamic`, `discord:dynamic`, `teams:dynamic`, `googlechat:dynamic`, `pagerduty:dynamic`, `ntfy:dynamic`), keeping static clients proxy-compatible (`UseProxy = true`, opt-in `EnableStaticSsrfGuard`).
- Applied `HttpCompletionOption.ResponseHeadersRead`, `using var response`, and 4 KB bounded stream reads across `Slack`, `Discord`, `Teams`, `Telegram`, `Webhook`, `GoogleChat`, `PagerDuty`, `Ntfy`, and `Pushover`.
- Prevented static credential exfiltration to custom dynamic origins in `Webhook`, `PagerDuty`, and `Ntfy`.
- Fixed `SlackRegistrar.IsConfigured` returning `true` for `BotToken`-only configs; prevented null/overwrite bugs in registrars.
- Fixed `TelegramChannel` token path injection, token redaction in errors, and HTTP 200 `ok: false` detection.
- Fixed `TeamsChannel` `@type`/`@context` JSON serialization, added Power Automate `AdaptiveCard` support, legacy HTTP 200 error body detection, and `sig=` redaction.
- Fixed `NotificationChannelBase.SendBulkAsync` overwriting non-null redacted `Recipient`.
- Dashboard: truncated `NotificationLog.FromResult` fields to match EF Core column lengths (including 2,000-char `Error`), changed `EfCoreNotificationLogStore.GetTodayStatsAsync` to SQL `GROUP BY`, returned `403 Forbidden` for authenticated-but-unauthorized requests, fixed empty `RoutePrefix` routing, added response security headers (`Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`), and added new channels to the dashboard filter dropdown.
- Compatibility: guarded `Core/IsExternalInit.cs` with `#if !NET5_0_OR_GREATER` and preserved `AssemblyVersion` `0.3.0.0`.

---

## [0.3.0] — May 2026

### New Packages

- `RecurPixel.Notify.Dashboard` — delivery observability middleware, embedded UI, REST API, `INotificationLogStore`
- `RecurPixel.Notify.Dashboard.EfCore` — EF Core implementation, `NotifyDashboardDbContext`, `AddNotifyDashboard()` integration
- `RecurPixel.Notify.Sms.Msg91` — MSG91 SMS adapter
- `RecurPixel.Notify.WhatsApp.Msg91` — MSG91 WhatsApp Business adapter

Both MSG91 packages are included in `RecurPixel.Notify.Sdk` alongside both Dashboard packages.

### New Features

**NotifyResult improvements**

Three new fields on every `NotifyResult`, with zero breaking changes:

```csharp
public string?  EventName   { get; set; }  // which event triggered this send
public string?  BulkBatchId { get; set; }  // groups all results from one BulkTriggerAsync call
public Dictionary<string, object>? Metadata { get; set; }  // passthrough from NotifyContext
```

`BulkBatchId` is a `Guid` generated once per `BulkTriggerAsync` call and stamped on every result in the batch — this is what makes the dashboard's "view all in this batch" drill-down possible. `EventName` and `Metadata` give `OnDelivery` handlers full context without any changes to existing hook code.

**Dashboard**

Drop-in delivery log dashboard. Pattern is identical to Hangfire — one middleware call, zero Razor/Blazor dependencies.

```csharp
// Program.cs
builder.Services.AddNotifyDashboard(options =>
{
    options.RoutePrefix = "notify-dashboard";
    options.RequireRole = "Admin";
});

// Option A — standalone context (own connection string, own migration)
builder.Services.AddNotifyDashboardEfCore(db =>
    db.UseSqlite(connectionString));

// Option B — plug into your existing DbContext (one DB, one migration)
// Your DbContext must call builder.AddNotifyDashboard() in OnModelCreating.
builder.Services.AddDbContext<AppDbContext>(db => db.UseSqlite(connectionString));
builder.Services.AddNotifyDashboardEfCore<AppDbContext>();

app.UseNotifyDashboard();
```

What it shows: summary row (total today, success rate, failure count, active channels), filterable log table with channel/provider/status badges, bulk row expansion (all recipients in a batch grouped inline), failed row expansion (full error text), filters by channel, status, date range, and recipient.

Bring-your-own-store: implement `INotificationLogStore` and skip the EfCore package entirely.

**MSG91 adapters**

```json
"Sms":      { "Provider": "msg91", "Msg91": { "AuthKey": "...", "SenderId": "NOTIFY" } }
"WhatsApp": { "Provider": "msg91", "Msg91": { "AuthKey": "...", "IntegratedNumber": "91XXXXXXXXXX" } }
```

No native bulk API on either — base class loop handles bulk automatically.

**IAdapterRegistrar refactor — 10 bug fixes**

Auto-registration is now driven by one `IAdapterRegistrar` per adapter package rather than two monolithic switch/case tables in the Orchestrator. Fixes shipped in this refactor:

| Bug | Fix |
|-----|-----|
| FCM gated on `ProjectId` instead of `ServiceAccountJson` | FCM registrar gates on `ServiceAccountJson` |
| FCM crash — `IFcmMessagingClient` not registered | FCM registrar registers `IFcmMessagingClient` |
| AwsSns crash — `IAmazonSimpleNotificationService` not registered | AwsSns registrar registers it |
| AwsSes crash — `IAmazonSimpleEmailServiceV2` not registered | AwsSes registrar registers it |
| AzureCommSms crash — `IAzureCommSmsClient` not registered | AzureCommSms registrar registers it |
| AzureCommEmail crash — `IAzureCommEmailClient` not registered | AzureCommEmail registrar registers it |
| Twilio SMS and WhatsApp credentials overwrite each other | Named options isolation: `"sms:twilio"` / `"whatsapp:twilio"` |
| 19 HTTP adapters used unnamed `HttpClient` — no timeout, no DNS rotation | All HTTP registrars register named clients with 30s timeout |
| MetaCloud used key `"whatsapp:metacloud"` in channel, `"whatsapp:metacloudwhatsapp"` in registrar | Both normalised to `"whatsapp:metacloud"` |
| `All Add{X}Channel()` explicit methods bypassed the registrar | All explicit methods delegate to their registrar |

### Bug Fixes

- `NotifyOptionsValidator` now accepts `"msg91"` as a valid SMS provider and WhatsApp provider
- `NotifyOptionsValidator` now accepts `"azurecommsms"` as a valid SMS provider
- `NotifyOptionsValidator` now accepts `"azurecommemail"` as a valid Email provider
- `SmsOptions.Provider` and `WhatsAppOptions.Provider` doc comments updated to list all accepted values
- **InApp channel registration order** — `InAppRegistrar` now uses `TryAddSingleton` for the default empty options so that calling `AddInAppChannel(opts => opts.UseHandler(...))` before `AddRecurPixelNotify()` correctly preserves the user-configured handler

### No Breaking Changes

All existing code compiles without modification. New `NotifyResult` fields default to `null`. Existing `OnDelivery` handlers work unchanged. `Add{X}Channel()` explicit methods still exist with the same signatures.

### Adapter Status in v0.3.0

| Package | Provider | Channel | Unit Tested | Integration Tested |
|---|---|---|---|---|
| `Email.SendGrid` | Twilio SendGrid | Email | ✅ | ✅ |
| `Email.Smtp` | Any SMTP server | Email | ✅ | ✅ |
| `Email.Mailgun` | Mailgun | Email | ✅ | 🔲 |
| `Email.Resend` | Resend | Email | ✅ | 🔲 |
| `Email.Postmark` | Postmark | Email | ✅ | 🔲 |
| `Email.AwsSes` | AWS SES | Email | ✅ | 🔲 |
| `Email.AzureCommEmail` | Azure Communication Services | Email | ✅ | 🔲 |
| `Sms.Twilio` | Twilio | SMS | ✅ | ✅ |
| `Sms.Vonage` | Vonage (Nexmo) | SMS | ✅ | 🔲 |
| `Sms.Plivo` | Plivo | SMS | ✅ | 🔲 |
| `Sms.Sinch` | Sinch | SMS | ✅ | 🔲 |
| `Sms.MessageBird` | MessageBird | SMS | ✅ | 🔲 |
| `Sms.AwsSns` | AWS SNS | SMS | ✅ | 🔲 |
| `Sms.AzureCommSms` | Azure Communication Services | SMS | ✅ | 🔲 |
| `Sms.Msg91` | MSG91 | SMS | ✅ | ✅ |
| `Push.Fcm` | Firebase Cloud Messaging | Push | ✅ | 🔲 |
| `Push.Apns` | Apple Push Notification Service | Push | ✅ | 🔲 |
| `Push.OneSignal` | OneSignal | Push | ✅ | 🔲 |
| `Push.Expo` | Expo Push | Push | ✅ | 🔲 |
| `WhatsApp.Twilio` | Twilio WhatsApp | WhatsApp | ✅ | ✅ |
| `WhatsApp.MetaCloud` | Meta Cloud API | WhatsApp | ✅ | 🔲 |
| `WhatsApp.Vonage` | Vonage WhatsApp | WhatsApp | ✅ | 🔲 |
| `WhatsApp.Msg91` | MSG91 WhatsApp | WhatsApp | ✅ | ✅ |
| `Slack` | Slack Webhooks / Bot API | Team Chat | ✅ | ✅ |
| `Discord` | Discord Webhooks | Team Chat | ✅ | ✅ |
| `Teams` | Microsoft Teams Webhooks | Team Chat | ✅ | 🔲 |
| `Mattermost` | Mattermost Webhooks | Team Chat | ✅ | 🔲 |
| `RocketChat` | Rocket.Chat Webhooks | Team Chat | ✅ | 🔲 |
| `Facebook` | Meta Messenger API | Social | ✅ | 🔲 |
| `Telegram` | Telegram Bot API | Social | ✅ | ✅ |
| `Line` | LINE Messaging API | Social | ✅ | 🔲 |
| `Viber` | Viber Business Messages | Social | ✅ | 🔲 |
| `InApp` | Hook-based (user-defined storage) | In-App | ✅ | ✅ |

**Tests:** 442 passing

---

## [0.2.0] — March 2026 — STABLE

**🎉 STABLE RELEASE — Production Ready**

The v0.2.0 stable release brings a fully restructured, production-ready notification library with 35+ adapter packages across 13+ channels and providers.

### Adapter Maturity Matrix

This table reflects the testing and verification status of each adapter in v0.2.0. All adapters are included in the stable release. The matrix **validates the "stable" label** — unit tests confirm core logic, integration tests verify provider APIs for adapters marked ✅, and community-backed adapters provide real-world usage assurance.

| Package                | Provider                          | Channel   | Unit Tested | Integration Tested | Community Approved |
| ---------------------- | --------------------------------- | --------- | ----------- | ------------------ | ------------------ |
| `Email.SendGrid`       | Twilio SendGrid                   | Email     | ✅           | ✅                  | 🔲                  |
| `Email.Smtp`           | Any SMTP server                   | Email     | ✅           | ✅                  | 🔲                  |
| `Email.Mailgun`        | Mailgun                           | Email     | ✅           | 🔲                  | 🔲                  |
| `Email.Resend`         | Resend                            | Email     | ✅           | ✅                  | 🔲                  |
| `Email.Postmark`       | Postmark                          | Email     | ✅           | 🔲                  | 🔲                  |
| `Email.AwsSes`         | AWS SES                           | Email     | ✅           | 🔲                  | 🔲                  |
| `Email.AzureCommEmail` | Azure Communication Services      | Email     | ✅           | 🔲                  | 🔲                  |
| `Sms.Twilio`           | Twilio                            | SMS       | ✅           | ✅                  | 🔲                  |
| `Sms.Vonage`           | Vonage (Nexmo)                    | SMS       | ✅           | 🔲                  | 🔲                  |
| `Sms.Plivo`            | Plivo                             | SMS       | ✅           | 🔲                  | 🔲                  |
| `Sms.Sinch`            | Sinch                             | SMS       | ✅           | 🔲                  | 🔲                  |
| `Sms.MessageBird`      | MessageBird                       | SMS       | ✅           | 🔲                  | 🔲                  |
| `Sms.AwsSns`           | AWS SNS                           | SMS       | ✅           | 🔲                  | 🔲                  |
| `Sms.AzureCommSms`     | Azure Communication Services      | SMS       | ✅           | 🔲                  | 🔲                  |
| `Push.Fcm`             | Firebase Cloud Messaging          | Push      | ✅           | 🔲                  | 🔲                  |
| `Push.Apns`            | Apple Push Notification Service   | Push      | ✅           | 🔲                  | 🔲                  |
| `Push.OneSignal`       | OneSignal                         | Push      | ✅           | 🔲                  | 🔲                  |
| `Push.Expo`            | Expo Push                         | Push      | ✅           | 🔲                  | 🔲                  |
| `WhatsApp.Twilio`      | Twilio WhatsApp                   | WhatsApp  | ✅           | ✅                  | 🔲                  |
| `WhatsApp.MetaCloud`   | Meta Cloud API                    | WhatsApp  | ✅           | 🔲                  | 🔲                  |
| `WhatsApp.Vonage`      | Vonage WhatsApp                   | WhatsApp  | ✅           | 🔲                  | 🔲                  |
| `Slack`                | Slack Webhooks / Bot API          | Team Chat | ✅           | ✅                  | 🔲                  |
| `Discord`              | Discord Webhooks                  | Team Chat | ✅           | ✅                  | 🔲                  |
| `Teams`                | Microsoft Teams Webhooks          | Team Chat | ✅           | 🔲                  | 🔲                  |
| `Mattermost`           | Mattermost Webhooks               | Team Chat | ✅           | 🔲                  | 🔲                  |
| `RocketChat`           | Rocket.Chat Webhooks              | Team Chat | ✅           | 🔲                  | 🔲                  |
| `Facebook`             | Meta Messenger API                | Social    | ✅           | 🔲                  | 🔲                  |
| `Telegram`             | Telegram Bot API                  | Social    | ✅           | ✅                  | 🔲                  |
| `Line`                 | LINE Messaging API                | Social    | ✅           | 🔲                  | 🔲                  |
| `Viber`                | Viber Business Messages           | Social    | ✅           | 🔲                  | 🔲                  |
| `InApp`                | Hook-based (user-defined storage) | In-App    | ✅           | ✅                  | 🔲                  |

### What's New in v0.2.0

- **21 new or majorly restructured packages** — complete channel expansion
- **Backward-incompatible improvements** — API refined for production patterns
- **Zero SaaS platform dependency** — pure .NET library, full control
- **Auto-discovery of adapters** — install a package, configure credentials, go
- **DI-native setup** — single `AddRecurPixelNotify()` call
- **Delivery hooks** — custom logging to your own database
- **Retry with backoff** — built-in resilience
- **Fallback chains** — automatic failover between providers
- **Scoped service support** — `DbContext` and scoped dependencies work natively

### Breaking Changes from v0.2.0-beta.1/beta.2

**See [v0.2.0-beta.1](#020-beta1--march-2026) for complete breaking change documentation.**

Key differences:
- `TriggerAsync` now returns `TriggerResult` with typed channel results
- Package namespace reorganization (Core models moved to root namespace)
- InApp `OnDeliver` renamed to `UseHandler`
- Meta-package structure (install `RecurPixel.Notify` + adapters instead of separate Core + Orchestrator)

### What's Next: v0.3.0 Roadmap

We're committing to a structured v0.3.0 release with three major feature areas and a new Dashboard package:

#### 1. **Dashboard Package** (`RecurPixel.Notify.Dashboard`) — Delivery Tracking & Observability

**Build Order (Data-First Approach):**

The dashboard is implemented in phases. **UI is built last**, not first, ensuring data accuracy before visualization:

**Phase 1: Data Layer (Foundation)**
- `NotificationLog` entity — stores delivery attempts, results, retry context, provider responses
- `INotificationLogStore` interface — abstraction for log persistence (SQL, NoSQL, file, etc.)
- Wire `OnDelivery` hook into core Orchestrator — calls `INotificationLogStore.LogDeliveryAsync()`
- Verify logs are actually being written correctly — unit tests for store implementations

**Phase 2: API Layer (Backend)**
- JSON REST endpoints for log queries, filtering by date/channel/status, aggregations
- Batcher support — delivery history per `BulkBatchId`
- Performance queries (built-in pagination, indexing guidance)

**Phase 3: UI Layer (Client)**
- Embedded HTML dashboard — runs in your app's auth context
- Real-time delivery logs table, channel status breakdown, failure histogram
- Retry history and per-message provider responses
- **Why last:** UI is only useful if the data layer is solid

**Critical Change in Orchestrator:**
- `BulkTriggerAsync` generates a `BulkBatchId` (ULID/Guid) and passes it through to each individual `NotifyResult`
- Minimal, isolated change: only `BulkTriggerAsync` and `NotifyResult` touched
- Prototype this early (before UI work) to validate the plumbing

#### 2. **Adapter Improvements**

- **Community Adapter Approval Process** — peer-reviewed providers to earn 🟢 status
- **Circuit Breaker Pattern** — auto-disable broken channels without code changes
- **Adapter Analytics** — built-in success/failure rate tracking (feeds Dashboard)

#### 3. **Developer Experience**

- **Scheduled Send** — send notifications at future times
- **Template Engine** — inline or DB-backed notification templates
- **OpenTelemetry Integration** — full tracing for all channels

---

## v0.2.0-beta.2 — CI Fix

This release includes all v0.2.0-beta.1 changes (see [v0.2.0-beta.1](#020-beta1--march-2026)) plus:

### Fixes
- Fixed GitHub Actions integration tests configuration loading
- `appsettings.integration.json` is now optional in CI — tests gracefully skip when credentials are missing

**Status:** Ready for NuGet publication

---

## [0.2.0-beta.1] — March 2026

### New Packages
- `RecurPixel.Notify` — merged meta-package replacing the separate Core + Orchestrator install
- `RecurPixel.Notify.Email.AzureCommEmail`
- `RecurPixel.Notify.Sms.AzureCommSms`
- `RecurPixel.Notify.Mattermost`
- `RecurPixel.Notify.RocketChat`

### Breaking Changes
- **`TriggerAsync` return type** — now returns `TriggerResult` with `IReadOnlyList<NotifyResult> ChannelResults`, `AllSucceeded`, `AnySucceeded`, and `Failures` for per-channel inspection
- **`BulkTriggerAsync` return type** — now returns `BulkTriggerResult` with one `TriggerResult` per input context
- **`TriggerResult` / `BulkTriggerResult` moved to Core** — namespace is now `RecurPixel.Notify.Core.Models`
- **Package restructure** — `RecurPixel.Notify` is now the primary install (Core + Orchestrator). Users of beta.1 should remove `RecurPixel.Notify.Core` and `RecurPixel.Notify.Orchestrator` and add `RecurPixel.Notify`
- **Core setup method renamed** — `AddRecurPixelNotify` in Core renamed to `AddNotifyOptions` to avoid confusion with the Orchestrator overload
- **`InAppOptions.OnDeliver` renamed to `UseHandler`** — aligns with the handler-as-implementation pattern
- **Dead properties removed** — `NotifyOptions.OnDelivery` and `NotifyOptions.InApp` removed; use `OrchestratorOptions.OnDelivery` and `AddInAppChannel` respectively
- **Namespace reorganization** — Major cleanup for cleaner public API surface:
  - Models (`NotificationPayload`, `NotifyResult`, `BulkNotifyResult`, `NotifyContext`, `NotifyUser`) moved from `RecurPixel.Notify.Core.Models` → `RecurPixel.Notify`
  - Channel interfaces and bases (`INotificationChannel`, `NotificationChannelBase`, `ChannelAdapterAttribute`) moved from `RecurPixel.Notify.Core.Channels` → `RecurPixel.Notify.Channels`
  - Core options (`NotifyOptions`, `RetryOptions`, `FallbackOptions`, `BulkOptions`) moved from `RecurPixel.Notify.Core.Options` → `RecurPixel.Notify`
  - Channel-specific options (`EmailOptions`, `SmsOptions`, `PushOptions`, `WhatsAppOptions`) and all provider credential options moved from `RecurPixel.Notify.Core.Options.*` → `RecurPixel.Notify.Configuration`
  - All public channel implementation classes moved to `RecurPixel.Notify.Channels` (e.g., `SendGridChannel`, `SlackChannel`, `TwilioSmsChannel`, etc.)
  - Services (`INotifyService`, `NotifyService`) moved from `RecurPixel.Notify.Orchestrator.Services` → `RecurPixel.Notify`
  - All adapter `ServiceCollectionExtensions` moved from `RecurPixel.Notify.[Channel].[Provider]` → `RecurPixel.Notify`

### Bug Fixes
- **Simple channel registration key mismatch** — all simple channels (InApp, Slack, Discord, Teams, Telegram, Facebook, Line, Viber, Mattermost, RocketChat) now register and resolve as `"channel:default"`
- **`IOptions<NotifyOptions>` not registered** — both raw `NotifyOptions` POCO and `IOptions<NotifyOptions>` are now registered; `ChannelDispatcher` receives the correct options
- **Adapter credentials not reaching DI** — `ConfigureAllKnownOptions` now maps every provider's credentials from the `NotifyOptions` POCO into `IOptions<TAdapterOptions>` at startup; adapters constructed by DI receive real credentials instead of empty defaults
- **Telegram `ChatId` fallback** — `TelegramChannel` now falls back to `TelegramOptions.ChatId` when `payload.To` is empty, with a clear error if neither is set
- **Misleading XML doc on `AddSmtpChannel`** — corrected; the method is not called internally by `AddRecurPixelNotify`

### DX Improvements
- **Single setup call** — `AddRecurPixelNotify(Action<NotifyOptions>, Action<OrchestratorOptions>)` combines options binding, adapter auto-registration, and orchestrator setup in one call
- **Auto-registration via assembly scanning** — install a provider package and configure its credentials; no `Add{X}Channel()` call required. `[ChannelAdapter]` attribute drives discovery at startup
- **Config-filtered registration** — only adapters with credentials present in `NotifyOptions` are registered; unconfigured providers have zero DI footprint
- **Startup validation** — `ValidateActiveProviders` throws `InvalidOperationException` at startup when `Provider` is set but credentials are missing — never silently at send time
- **`OnDelivery` composable** — multiple `OnDelivery` / `OnDelivery<TService>` registrations are additive; all handlers fire in registration order
- **`OnDelivery<TService>` scoped resolution** — creates a fresh DI scope per call; `DbContext` and other scoped services are safe to use directly without `IServiceScopeFactory`
- **`AddInAppChannel` + `UseHandler<TService>`** — InApp delivery wired via a typed scoped handler; `OnDelivery` remains a separate audit hook
- **Silent no-send warning** — `NotifyService` logs a warning when a channel is in the event definition but has no payload in `NotifyContext.Channels`
- **Improved `ResolveAdapter` error** — multi-cause diagnostic message when a channel adapter key is not found in DI
- **`INotifyService` channel properties** — added `Line`, `Viber`, `Mattermost`, `RocketChat` direct channel properties
- **All adapter extensions use `TryAddKeyedSingleton`** — idempotent; explicit `Add{X}Channel()` calls and auto-registration no longer conflict

### Documentation
- **All docs updated** — `getting-started.md`, `usage-tiers.md`, `quick-start.md`, `features.md` rewritten to reflect current API
- **New `examples.md`** — Tier 1 (single-channel OTP), Tier 2 (e-commerce), Tier 3 (full SDK), and a production-ready pattern with InApp + OnDelivery + event definitions
- **Scoped services pattern documented** — `OnDelivery<TService>` and `UseHandler<TService>` DI scope behaviour explained
- **`UseChannels` key names documented** — logical channel names only (`"email"`, `"sms"`), not provider names

---

## [0.1.0-beta.1] — February 2026

Initial beta release.

### Packages Published
- `RecurPixel.Notify.Core`
- `RecurPixel.Notify.Orchestrator`
- `RecurPixel.Notify.Email.SendGrid`
- `RecurPixel.Notify.Email.Smtp`
- `RecurPixel.Notify.Email.Mailgun`
- `RecurPixel.Notify.Email.Resend`
- `RecurPixel.Notify.Email.Postmark`
- `RecurPixel.Notify.Email.AwsSes`
- `RecurPixel.Notify.Sms.Twilio`
- `RecurPixel.Notify.Sms.Vonage`
- `RecurPixel.Notify.Sms.Plivo`
- `RecurPixel.Notify.Sms.Sinch`
- `RecurPixel.Notify.Sms.MessageBird`
- `RecurPixel.Notify.Sms.AwsSns`
- `RecurPixel.Notify.Push.Fcm`
- `RecurPixel.Notify.Push.Apns`
- `RecurPixel.Notify.Push.OneSignal`
- `RecurPixel.Notify.Push.Expo`
- `RecurPixel.Notify.WhatsApp.Twilio`
- `RecurPixel.Notify.WhatsApp.MetaCloud`
- `RecurPixel.Notify.WhatsApp.Vonage`
- `RecurPixel.Notify.Slack`
- `RecurPixel.Notify.Discord`
- `RecurPixel.Notify.Teams`
- `RecurPixel.Notify.Telegram`
- `RecurPixel.Notify.Facebook`
- `RecurPixel.Notify.Line`
- `RecurPixel.Notify.Viber`
- `RecurPixel.Notify.InApp`
- `RecurPixel.Notify.Sdk`

### Features
- Multi-channel notification delivery — Email, SMS, Push, WhatsApp, Slack, Discord, Teams, Telegram, Facebook, LINE, Viber, InApp
- Orchestrator with event registry, conditions, parallel dispatch, retry with exponential backoff, cross-channel fallback chains
- Multi-provider support per channel — named routing via `Metadata["provider"]`, within-channel fallback
- Bulk send — `BulkTriggerAsync` for multi-user dispatch; native batch API support for FCM, SendGrid, Postmark, Mailgun, AwsSes, Vonage, Sinch, OneSignal, Expo
- Delivery hook — `OnDelivery` callback for user-owned notification logging
- Direct send path — bypass orchestration for time-critical flows
- Three install tiers — single adapter, Core + Orchestrator, or full SDK meta-package

### Known Issues
See the beta.2 planned fixes above for the full list of confirmed issues discovered during initial integration testing.
