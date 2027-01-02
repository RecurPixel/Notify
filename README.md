# RecurPixel.Notify

A modular, DI-native NuGet notification library for ASP.NET Core. Drop it in. Bring your own API keys. Own your data.

[![NuGet](https://img.shields.io/nuget/v/RecurPixel.Notify.Sdk)](https://www.nuget.org/packages/RecurPixel.Notify.Sdk)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

**v0.5.0** — 45 packages · 575 tests · Email CC/BCC/Reply-To/Attachments · Resend Native Batch · Adapter & Orchestrator Hardening · Parallel Dispatch

Used in production by [8080.sh](https://8080.sh).

---

## What It Is

RecurPixel.Notify is a pure .NET library — not a platform, not SaaS, no external dependency. It handles multi-channel notification delivery (Email, SMS, Push, WhatsApp, Slack, Discord, Teams, Google Chat, Mattermost, Rocket.Chat, Telegram, Facebook, LINE, Viber, Webhook, PagerDuty, ntfy, Pushover, In-App) through a single consistent interface.

**You bring:** your API keys, your message content.  
**We handle:** provider API calls, retry with exponential backoff, cross-channel fallback chains, parallel dispatch, delivery hooks, and optional delivery log dashboard.

---

## Adapter Coverage & Test Matrix

All adapters are unit-tested. The table below shows which have integration testing (real API verification) and community usage. This matrix validates the **"stable" label** — you're not betting on guesses.

| Package                | Provider                          | Channel   | Unit Tested | Integration Tested | Community Approved |
| ---------------------- | --------------------------------- | --------- | ----------- | ------------------ | ------------------ |
| `Email.SendGrid`       | Twilio SendGrid                   | Email     | ✅           | ✅                  | 🔲                  |
| `Email.Smtp`           | Any SMTP server                   | Email     | ✅           | ✅                  | 🔲                  |
| `Email.Mailgun`        | Mailgun                           | Email     | ✅           | 🔲                  | 🔲                  |
| `Email.Resend`         | Resend                            | Email     | ✅           | 🔲                  | 🔲                  |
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
| `Sms.Msg91`            | MSG91                             | SMS       | ✅           | ✅                  | 🔲                  |
| `Push.Fcm`             | Firebase Cloud Messaging          | Push      | ✅           | 🔲                  | 🔲                  |
| `Push.Apns`            | Apple Push Notification Service   | Push      | ✅           | 🔲                  | 🔲                  |
| `Push.OneSignal`       | OneSignal                         | Push      | ✅           | 🔲                  | 🔲                  |
| `Push.Expo`            | Expo Push                         | Push      | ✅           | 🔲                  | 🔲                  |
| `WhatsApp.Twilio`      | Twilio WhatsApp                   | WhatsApp  | ✅           | ✅                  | 🔲                  |
| `WhatsApp.MetaCloud`   | Meta Cloud API                    | WhatsApp  | ✅           | 🔲                  | 🔲                  |
| `WhatsApp.Vonage`      | Vonage WhatsApp                   | WhatsApp  | ✅           | 🔲                  | 🔲                  |
| `WhatsApp.Msg91`       | MSG91 WhatsApp Business           | WhatsApp  | ✅           | ✅                  | 🔲                  |
| `Slack`                | Slack Webhooks / Bot API          | Team Chat | ✅           | ✅                  | 🔲                  |
| `Discord`              | Discord Webhooks                  | Team Chat | ✅           | ✅                  | 🔲                  |
| `Teams`                | Microsoft Teams Webhooks          | Team Chat | ✅           | 🔲                  | 🔲                  |
| `Mattermost`           | Mattermost Webhooks               | Team Chat | ✅           | 🔲                  | 🔲                  |
| `RocketChat`           | Rocket.Chat Webhooks              | Team Chat | ✅           | 🔲                  | 🔲                  |
| `GoogleChat`           | Google Chat Webhooks              | Team Chat | ✅           | 🔲                  | 🔲                  |
| `Facebook`             | Meta Messenger API                | Social    | ✅           | 🔲                  | 🔲                  |
| `Telegram`             | Telegram Bot API                  | Social    | ✅           | ✅                  | 🔲                  |
| `Line`                 | LINE Messaging API                | Social    | ✅           | 🔲                  | 🔲                  |
| `Viber`                | Viber Business Messages           | Social    | ✅           | 🔲                  | 🔲                  |
| `InApp`                | Hook-based (user-defined storage) | In-App    | ✅           | ✅                  | 🔲                  |
| `Webhook`              | Outbound HTTP Webhooks (HMAC/SSRF)| Webhook   | ✅           | ✅                  | 🔲                  |
| `PagerDuty`            | PagerDuty Events API v2           | Incident  | ✅           | 🔲                  | 🔲                  |
| `Ntfy`                 | ntfy.sh / Self-Hosted ntfy        | Push/Ops  | ✅           | ✅                  | 🔲                  |
| `Pushover`             | Pushover Messages API             | Push/Ops  | ✅           | 🔲                  | 🔲                  |

**Legend:** ✅ Complete · 🔲 Not yet · ⚠️ Partial

---

## Install

```bash
# Full SDK — everything included
dotnet add package RecurPixel.Notify.Sdk

# Or install only what you need
dotnet add package RecurPixel.Notify
dotnet add package RecurPixel.Notify.Email.SendGrid
dotnet add package RecurPixel.Notify.Sms.Twilio
```

→ [Getting Started](https://recurpixel.com/Notify/getting-started) · [Quick Start](https://recurpixel.com/Notify/quick-start) · [Usage Tiers](https://recurpixel.com/Notify/usage-tiers) · [Adapter Reference](https://recurpixel.com/Notify/adapters)

> **Upgrading from v0.1.0-beta.1 or v0.2.0-beta?**
> v0.2.0 includes breaking changes: namespace reorganization, new meta-package structure, typed `TriggerResult` returns, and explicit `UseHandler` for InApp channels.
> **→ See the [Migration Guide](https://recurpixel.com/Notify/migration)** for step-by-step upgrade instructions.

---

## Design Principles

- **Zero infrastructure** — pure library, no platform to host or sign up for
- **Provider agnostic** — swap Twilio for Vonage with a config change, nothing else breaks
- **DI-native** — registers via `AddRecurPixelNotify()`, injected as `INotifyService`
- **Config agnostic** — accepts `IConfiguration`, options builder, or a raw POCO
- **Content agnostic** — we deliver the payload, you build the subject and body
- **Config-filtered registration** — only adapters whose credentials are present get registered in DI; unconfigured providers have zero DI footprint
- **Pluggable observability** — `OnDelivery()` hook for user-owned logging, or drop in `RecurPixel.Notify.Dashboard` for a zero-config delivery log with embedded UI

---

## What's New in v0.5.0

### Email CC, BCC, Reply-To, and Attachments (All 7 Email Adapters)

`RecurPixel.Notify.Core` adds `EmailAttachment` (`FromBytes`, bounded `FromStreamAsync`) and fluent `NotificationPayload` extensions (`.WithCc()`, `.WithBcc()`, `.WithReplyTo()`, `.WithAttachment()`, `.WithInlineAttachment()`, `.WithMaxAttachmentBytes()`) backed by reserved `EmailMetadataKeys` — keeping `NotificationPayload` lean for non-email channels. Wired uniformly across `Smtp`, `SendGrid`, `Mailgun`, `Postmark`, `Resend`, `AwsSes`, and `AzureCommEmail`.

```csharp
var payload = new NotificationPayload
{
    To = "alice@example.com",
    Subject = "Invoice #1042",
    Body = "<p>See attached. <img src=\"cid:logo\" /></p>"
}
.WithCc("billing@example.com")
.WithBcc("audit@example.com")
.WithReplyTo("support@example.com")
.WithAttachment(EmailAttachment.FromBytes("invoice.pdf", pdfBytes, "application/pdf"))
.WithInlineAttachment("logo.png", logoBytes, "image/png", "logo");
```

- **Header injection & size guardrails** — cross-platform `Path.GetFileName` sanitization, CR/LF/NUL rejection, configurable `EmailOptions.MaxTotalAttachmentBytes` (10 MB default), returning non-retryable `FailureKind.InvalidPayload`.
- **Provider quirks handled automatically** — SendGrid case-insensitive `to`/`cc`/`bcc` deduplication, Mailgun `multipart/form-data` vs `form-urlencoded` switching, Postmark 10 MB per-email / 50 MB batch limits measured **after** Base64 expansion, and Resend native `POST /emails/batch` (chunks of 100, bypassing to individual `POST /emails` when attachments are present).
- **Redaction & non-email no-op** — `email.bcc` and `email.attachments` are stripped from `NotifyResult.Metadata`, `InAppNotification.Metadata`, and Dashboard logs. Non-email channels ignore `email.*` keys silently.

### Legacy Adapter, Orchestrator & Dashboard Hardening

- Hardened all 29 legacy adapters with `HttpDeliveryHelper`, `ResponseHeadersRead` + 4 KB bounded reads, `HttpResponseMessage` disposal, `FailureKind`/`StatusCode`/`RetryAfter`, secret redaction, and `OperationCanceledException` propagation.
- Fixed critical bugs across `Push.Fcm` (named `FirebaseApp`, DI factory registration, `SendEachAsync` for distinct bulk payloads), `WhatsApp.Vonage` (production v1 flat JSON schema + `UseSandbox`), `Sms.AwsSns` (omit empty `SenderID`), `Sms.Twilio`/`WhatsApp.Twilio` (isolated per-send `TwilioRestClient` via `IHttpClientFactory`), and `Facebook` (`Authorization: Bearer`, `messaging_type`, configurable `ApiVersion` defaulting to `"v25.0"`).
- Fixed bulk cross-recipient body leakage across `SendGrid`, `Mailgun`, `Sinch`, `OneSignal`, `AzureCommSms`, and `Fcm`.
- Upgraded `Mattermost` and `RocketChat` to `IDynamicNotificationChannel` with split static/dynamic SSRF-guarded clients.
- Switched `NotifyService.TriggerCoreAsync` to parallel `Task.WhenAll` (preserving result order), enforced `WithCondition` on fallback candidates, and serialized `DashboardDeliveryObserver` writes with warning-level error logging.
- Fixed `NotifyDashboardMiddleware` empty `RoutePrefix` passthrough, security headers on `401`/`403`, invariant `DateTimeOffset` parsing, UTC normalization, and case-insensitive `EfCoreNotificationLogStore` filtering.
- Enabled `<GenerateDocumentationFile>true</GenerateDocumentationFile>` and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` with `ApiCompat` validated against `0.4.0`.

---

## What's New in v0.4.0

### Dynamic Channel Overrides (`IDynamicNotificationChannel`)

Pass per-call destination URLs, credentials, and properties via `NotifyContext.ChannelOverrides` without static `IConfiguration` credentials. Supported on `Slack`, `Discord`, `Telegram`, `Teams`, `Webhook`, `GoogleChat`, `PagerDuty`, `Ntfy`, and `Pushover` (with parameterless `Add*Channel()` registration overloads or `AllowDynamicOverrides = true`).

### Structured Failure Handling (`FailureKind`)

`NotifyResult` adds `FailureKind?`, `TimeSpan? RetryAfter`, and `int? StatusCode`. The orchestrator retries `Transient`, `RateLimited` (honoring `RetryAfter` up to `RetryOptions.MaxDelayMs`), and `null`/`Unknown` (preserving v0.3.0 behavior), while short-circuiting retries and advancing fallback chains immediately on `Terminal` (401/403/404/410, SSRF block, rejected 3xx) and `InvalidPayload`.

### Outbound Webhook & Ops/Chat Adapters (`Webhook`, `GoogleChat`, `PagerDuty`, `Ntfy`, `Pushover`)

- `RecurPixel.Notify.Webhook` — verbatim UTF-8 body delivery, byte-exact HMAC-SHA256 signing (`X-Notify-Timestamp`, `X-Notify-Signature: v1=<hex>` over `{ts}.{rawBody}`), stable `X-Notify-Delivery-Id` across retries, 4 KB bounded error snippets, `AllowAutoRedirect = false`, `UseProxy = false`, and DNS-resolved SSRF protection (`AllowPrivateNetworks = false` default).
- `RecurPixel.Notify.GoogleChat` — incoming webhooks (`text`, `cardsV2`, `threadKey`), split static/dynamic SSRF clients, and `key=`/`token=` redaction.
- `RecurPixel.Notify.PagerDuty` — Events API v2 (`us`/`eu` endpoints), `trigger`/`acknowledge`/`resolve`, `dedup_key` correlation, and `routing_key` redaction.
- `RecurPixel.Notify.Ntfy` — `ntfy.sh` and self-hosted servers (`Title`, `Priority`, `Tags`, `Click`, `Markdown`, Bearer/Basic auth), topic injection guards, and split static/dynamic SSRF clients.
- `RecurPixel.Notify.Pushover` — Messages API (`priority -2..2` with emergency `retry`/`expire`, `sound`, `url`, `url_title`, `device`), JSON `status == 1` validation, and `token`/`user` redaction.

### OpenTelemetry (`ActivitySource` + `Meter` + `RecurPixel.Notify.OpenTelemetry`)

The Orchestrator natively emits `ActivitySource("RecurPixel.Notify")` spans (with hashed `notify.recipient_hash`, never raw PII) and low-cardinality `Meter("RecurPixel.Notify")` metrics with zero extra dependencies. Install optional `RecurPixel.Notify.OpenTelemetry` for `.AddRecurPixelNotifyInstrumentation()` on tracing and metrics builders.

> **Security note (`AddHttpClientInstrumentation`):** Standard OpenTelemetry HTTP client instrumentation records `url.full`, which can expose Telegram bot tokens, Google Chat `key=`/`token=` query parameters, Teams `sig=` query parameters, and Slack/Discord webhook URLs. Configure URL redaction/filtering when enabling HTTP client instrumentation.

### Adapter, Orchestrator & Dashboard Hardening

- **Split-client SSRF & bounded HTTP reads** — Default-on DNS-resolved SSRF protection (`AllowAutoRedirect = false`, `UseProxy = false`, `UseCookies = false`, `AutomaticDecompression = None`) on `Webhook` and dynamic override clients (`slack:dynamic`, `discord:dynamic`, `teams:dynamic`, `googlechat:dynamic`, `pagerduty:dynamic`, `ntfy:dynamic`), keeping static clients proxy-compatible (`UseProxy = true`, opt-in `EnableStaticSsrfGuard`). All pure-HTTP adapters use `ResponseHeadersRead`, `HttpResponseMessage` disposal, and 4 KB bounded error reads.
- **Adapter & Orchestrator fixes** — Slack `BotToken`-only registration fix; Telegram bot-token validation/redaction and HTTP 200 `ok:false` handling; Teams `@type`/`@context`, Power Automate `AdaptiveCard`, `sig=` redaction, and legacy HTTP 200 error detection; `NotificationChannelBase.SendBulkAsync` preserving redacted recipients; `ChannelDispatcher` cancellation/overflow/fallback-metadata fixes.
- **Dashboard hardening** — `NotificationLog.FromResult` column-length truncation (including 2,000-char `Error`), SQL `GROUP BY` stats query in `EfCoreNotificationLogStore.GetTodayStatsAsync`, `403 Forbidden` for authenticated-but-unauthorized requests, empty `RoutePrefix` routing fix, and response security headers (`Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`).

---

## What's New in v0.3.0

### Dashboard (`RecurPixel.Notify.Dashboard` + `RecurPixel.Notify.Dashboard.EfCore`)

Drop-in delivery log dashboard. Pattern is identical to Hangfire — one middleware call, embedded HTML, zero Razor/Blazor dependencies.

```csharp
// Program.cs
builder.Services.AddNotifyDashboard(options =>
{
    options.RoutePrefix = "notify-dashboard";
    options.PageTitle   = "My App — Notifications";
    options.RequireRole = "Admin";            // null = open (warns in non-Development)
});

// Option A — standalone context (own connection string, own migration)
builder.Services.AddNotifyDashboardEfCore(db =>
    db.UseSqlite(connectionString));

// Option B — plug into your existing DbContext (one DB, one migration)
builder.Services.AddDbContext<AppDbContext>(db => db.UseSqlite(connectionString));
builder.Services.AddNotifyDashboardEfCore<AppDbContext>();

app.UseNotifyDashboard();
```

**Option B** requires your `DbContext` to call `builder.AddNotifyDashboard()` in `OnModelCreating`:

```csharp
protected override void OnModelCreating(ModelBuilder builder)
{
    base.OnModelCreating(builder);
    builder.AddNotifyDashboard();  // adds NotificationLogs table + indexes
}
```

**What it shows:** summary row (total today, success rate, failure count, active channels), filterable log table with channel/provider/status badges, bulk row expansion (all recipients grouped inline), failed row expansion (full error text).

**Bring your own store:** implement `INotificationLogStore` and skip the EfCore package entirely.

---

### MSG91 Adapters

```bash
dotnet add package RecurPixel.Notify.Sms.Msg91
dotnet add package RecurPixel.Notify.WhatsApp.Msg91
```

```json
"Sms": {
  "Provider": "msg91",
  "Msg91": { "AuthKey": "your-auth-key", "SenderId": "NOTIFY", "Route": "4" }
},
"WhatsApp": {
  "Provider": "msg91",
  "Msg91": { "AuthKey": "your-auth-key", "IntegratedNumber": "+91XXXXXXXXXX", "Namespace": "your-ns" }
}
```

---

### NotifyResult improvements

Every `NotifyResult` now carries full delivery context:

```csharp
result.EventName    // which event triggered this send
result.BulkBatchId  // groups all results from one BulkTriggerAsync call
result.Metadata     // passthrough from NotifyContext
result.Subject      // payload subject — useful for dashboard display
```

No breaking changes. Existing `OnDelivery` handlers work without modification.

---

### IAdapterRegistrar refactor — 10 bug fixes

Auto-registration is now driven by one `IAdapterRegistrar` per adapter package. Fixes: FCM crash, AwsSns/AwsSes/AzureComm registration crashes, Twilio credential corruption when SMS + WhatsApp are both configured, 19 HTTP adapters missing timeouts, MetaCloud key mismatch. See [CHANGELOG](changelogs/CHANGELOG.md) for full details.

---

## What's Coming in v0.5.0

- **Polly hooks** — expose `IHttpClientBuilder` per adapter for user-owned resilience policies
- **Additional adapters** — `Sms.Kaleyra`, `WhatsApp.Gupshup`, `WhatsApp.AiSensy`, community-submitted
- **Dashboard v2** — batch detail page, provider health indicators, CSV export

---

## License

MIT — see [LICENSE](LICENSE).
