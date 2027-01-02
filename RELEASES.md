# Releases

Quick reference for each released version. For comprehensive change details, see [CHANGELOG.md](changelogs/CHANGELOG.md).

---

## v0.5.0 (January 2027)

**Email CC/BCC/Reply-To/Attachments, Resend native batch, and full legacy adapter/orchestrator/dashboard hardening.**

**What's new:**
- `EmailAttachment` (`FromBytes`, bounded `FromStreamAsync`), `EmailMetadataKeys`, `EmailOptions.MaxTotalAttachmentBytes` (10 MB default), and fluent `.WithCc()`, `.WithBcc()`, `.WithReplyTo()`, `.WithAttachment()`, `.WithInlineAttachment()`, and `.WithMaxAttachmentBytes()` extensions in `RecurPixel.Notify.Core` (zero new NuGet packages; `NotificationPayload` stays lean for non-email channels)
- Wired consistently across all 7 email adapters: `Smtp`, `SendGrid` (case-insensitive `to`/`cc`/`bcc` dedup + multicast bypass), `Mailgun` (`multipart/form-data` vs `form-urlencoded` + inline `cid:` part filename + batch bypass), `Postmark` (10 MB per-email / 50 MB batch limits measured after Base64 expansion + `cid:` prefix), `Resend` (`POST /emails/batch` chunks of 100, bypassing to `POST /emails` when attachments exist), `AwsSes` (`Simple.Attachments` with `MemoryStream` disposal), and `AzureCommEmail` (internal `IAzureCommEmailRichClient` keeping public `IAzureCommEmailClient` unchanged)
- Sensitive metadata redaction: `email.bcc` and `email.attachments` are stripped from `NotifyResult.Metadata`, `InAppNotification.Metadata`, and Dashboard logs
- Legacy adapter hardening across all 29 legacy adapters (`HttpDeliveryHelper`, `ResponseHeadersRead`, 4 KB bounded reads, disposal, `FailureKind`/`StatusCode`/`RetryAfter`, secret redaction, `OperationCanceledException` propagation)
- Critical fixes: `Push.Fcm` (named `FirebaseApp`, DI factory registration, `SendEachAsync` for distinct bulk payloads), `WhatsApp.Vonage` (production v1 flat JSON schema + `UseSandbox`), `Sms.AwsSns` (omit empty `SenderID`), `Sms.Twilio`/`WhatsApp.Twilio` (isolated per-send `TwilioRestClient` via `IHttpClientFactory`), `Facebook` (`Authorization: Bearer`, `messaging_type`, `ApiVersion = "v25.0"`), `WhatsApp.MetaCloud` (`ApiVersion = "v25.0"`), bulk distinct-body non-leakage (`SendGrid`, `Mailgun`, `Sinch`, `OneSignal`, `AzureCommSms`, `Fcm`), HTTP 200 body error checks (`OneSignal`, `Expo`, `Postmark`), and `AzureCommEmail` bare sender
- `Mattermost` and `RocketChat` now implement `IDynamicNotificationChannel` with split static/dynamic SSRF-guarded clients
- Orchestrator: parallel `Task.WhenAll` dispatch preserving channel result order, `WithCondition` enforcement on fallback candidates, warning-level hook error logging, `RecurPixel.Notify`-prefixed assembly discovery via `AssemblyLoadContext.Default`, and fallback validation in `ValidateActiveProviders`
- Dashboard: `DashboardDeliveryObserver` write serialization (`SemaphoreSlim`) + warning logging, empty `RoutePrefix` exact route matching, security headers on `401`/`403`, invariant `DateTimeOffset` parsing, UTC normalization, and case-insensitive `EfCoreNotificationLogStore` queries
- Build & hygiene: `<GenerateDocumentationFile>true</GenerateDocumentationFile>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, `.gitattributes`, obsolete artifact cleanup, `publish-nuget.ps1` fixes, and `IntegrationTests.csproj` alignment

**Zero breaking changes.** Strictly binary- and source-compatible with v0.4.0 (`AssemblyVersion` preserved at `0.3.0.0`).

**Package Count:** 45

**Tests:** 575 passing

---

## v0.4.0 (December 2026)

**Dynamic channel overrides, structured failure handling, 5 new pure-HTTP adapters, and OpenTelemetry.**

**What's new:**
- `RecurPixel.Notify.Webhook` — outbound webhook adapter sending `payload.Body` verbatim UTF-8 bytes, HMAC-SHA256 signing (`X-Notify-Timestamp`, `X-Notify-Signature: v1=<hex>` over `{ts}.{rawBody}` with rotation support), stable `X-Notify-Delivery-Id` across retries, 4 KB bounded error snippets, and DNS-resolved SSRF guard (`AllowAutoRedirect = false`, `UseProxy = false`, `UseCookies = false`, `AutomaticDecompression = None`)
- `RecurPixel.Notify.GoogleChat` — Google Chat incoming webhook adapter (`text`, `cardsV2`, `threadKey`), split static/dynamic SSRF clients, `key=`/`token=` query secret redaction
- `RecurPixel.Notify.PagerDuty` — PagerDuty Events API v2 adapter (`us`/`eu` enqueue endpoints), `trigger`/`acknowledge`/`resolve`, `dedup_key` correlation, HTTP 202 handling, `routing_key` redaction
- `RecurPixel.Notify.Ntfy` — ntfy (`ntfy.sh` and self-hosted) adapter with `Title`/`Priority`/`Tags`/`Click`/`Markdown` headers, Bearer/Basic auth, topic injection validation, split static/dynamic SSRF clients
- `RecurPixel.Notify.Pushover` — Pushover Messages API adapter (`priority -2..2` with emergency `retry`/`expire`, `sound`, `url`, `url_title`, `device`), JSON `status == 1` verification, `token`/`user` redaction
- `RecurPixel.Notify.OpenTelemetry` — optional `AddRecurPixelNotifyInstrumentation()` extensions for `TracerProviderBuilder` and `MeterProviderBuilder` (excluded from `RecurPixel.Notify.Sdk` so `OpenTelemetry.Api` is never pulled transitively)
- Native BCL `ActivitySource("RecurPixel.Notify")` + `Meter("RecurPixel.Notify")` in Orchestrator with PII-safe `notify.recipient_hash` on spans and low-cardinality metric tags
- Dynamic channel overrides (`NotificationChannelOverride`, `IDynamicNotificationChannel`, `NotifyContext.ChannelOverrides` with case-insensitive lookup and fail-closed dispatch) on `Slack`, `Discord`, `Telegram`, `Teams`, `Webhook`, `GoogleChat`, `PagerDuty`, `Ntfy`, and `Pushover`, plus parameterless `Add*Channel()` registration overloads and `AllowDynamicOverrides`
- Structured failure handling (`FailureKind`, `NotifyResult.FailureKind`, `NotifyResult.RetryAfter`, `NotifyResult.StatusCode`, `RetryOptions.MaxDelayMs`): retries `Transient`, `RateLimited` (bounded inline delay), and `null`/`Unknown`; short-circuits retries and advances fallback immediately on `Terminal` and `InvalidPayload`
- Split-client SSRF and HTTP hardening: default-on SSRF guard on `Webhook` and dynamic clients (`slack:dynamic`, `discord:dynamic`, `teams:dynamic`, `googlechat:dynamic`, `pagerduty:dynamic`, `ntfy:dynamic`), proxy-compatible static clients (`UseProxy = true`, opt-in `EnableStaticSsrfGuard`), `ResponseHeadersRead` + 4 KB bounded reads + `HttpResponseMessage` disposal
- Adapter & Dashboard fixes: Slack `BotToken`-only `IsConfigured` fix; Telegram token validation/redaction and HTTP 200 `ok:false` handling; Teams `@type`/`@context`, Power Automate `AdaptiveCard`, `sig=` redaction, and legacy HTTP 200 error body detection; `NotificationChannelBase.SendBulkAsync` preserving redacted `Recipient`; `ChannelDispatcher` cancellation/overflow/fallback-metadata fixes; Dashboard `NotificationLog` column truncation, SQL `GROUP BY` stats query, `403 Forbidden` for authenticated-but-unauthorized requests, empty `RoutePrefix` routing fix, and response security headers (`Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`)

**Zero breaking changes.** Strictly binary- and source-compatible with v0.3.0 (`AssemblyVersion` preserved at `0.3.0.0`).

> **OTel `url.full` note:** Hosts enabling `AddHttpClientInstrumentation()` should scrub `url.full` to avoid exporting Telegram bot tokens, Google Chat `key=`/`token=` query parameters, Teams `sig=` query parameters, or Slack/Discord webhook URLs.

**Package Count:** 45 (adds `Webhook`, `GoogleChat`, `PagerDuty`, `Ntfy`, `Pushover` to SDK and standalone `OpenTelemetry`)

**Tests:** 534 passing

---

## v0.3.0 (May 2026)

**Dashboard observability + MSG91 adapters + auto-registration refactor.**

**What's new:**
- `RecurPixel.Notify.Dashboard` + `RecurPixel.Notify.Dashboard.EfCore` — delivery log dashboard, filterable UI, batch drill-down, bring-your-own-store support
- `AddNotifyDashboardEfCore<TContext>()` generic overload — Option B: plug the notification log table into your own `DbContext`, one DB, one migration
- `RecurPixel.Notify.Sms.Msg91` + `RecurPixel.Notify.WhatsApp.Msg91` — MSG91 SMS and WhatsApp Business adapters
- `NotifyResult` gains `EventName`, `BulkBatchId`, `Metadata`, `Subject` — full context in `OnDelivery` hooks, batch correlation for dashboard
- IAdapterRegistrar refactor — 10 auto-registration bugs fixed including Twilio credential isolation, FCM/AwsSns/AwsSes/AzureComm crash fixes, HTTP named clients with timeouts on all adapters
- InApp registrar uses `TryAddSingleton` — `AddInAppChannel()` before `AddRecurPixelNotify()` correctly preserves user-configured handler

**No breaking changes.** All v0.2.0 code compiles and runs without modification.

**Package Count:** 39 (adds Dashboard, Dashboard.EfCore, Sms.Msg91, WhatsApp.Msg91)

**Tests:** 442 passing

---

## v0.2.0-beta.2 (March 2026)

**Patch on top of beta.1 — no new breaking changes.**

**Fixes:**
- CI fix: `appsettings.integration.json` is now optional — integration tests gracefully skip when credentials are missing, so the GitHub Actions workflow passes without secrets

**Package Count:** 35 (same as beta.1)

**Tests:** 314 passing

---

## v0.2.0-beta.1 (March 2026)

**Key Changes:**
- **Namespace Reorganization** — cleaner public API: models and services in `RecurPixel.Notify`, channels in `RecurPixel.Notify.Channels`, options in `RecurPixel.Notify.Configuration`
- **New Meta-Package** — `RecurPixel.Notify` now bundles Core + Orchestrator (replaces separate packages)
- **Typed Return Values** — `TriggerAsync` returns strongly-typed `TriggerResult` (not dynamic) with per-channel inspection
- **Bulk Send** — `BulkTriggerAsync` returns `BulkTriggerResult` for multi-user event dispatch
- **InApp Handler Pattern** — explicit `UseHandler<T>` replaces `notifyOptions.InApp` callback
- **OnDelivery Hook** — now separate from send implementation, purely for audit logging
- **New Adapters** — added Azure Communication Services (Email + SMS), Mattermost, RocketChat

**Breaking Changes:**
- Package structure: remove `RecurPixel.Notify.Core` and `RecurPixel.Notify.Orchestrator`, add `RecurPixel.Notify`
- Namespace updates required in all imports (see [Migration Guide](https://recurpixel.com/Notify/migration))
- `TriggerResult` / `BulkTriggerResult` are now strongly typed
- InApp requires `AddInAppChannel(opts => opts.UseHandler(...))` before `AddRecurPixelNotify`

**Migration Path:**
→ See [Migration Guide](https://recurpixel.com/Notify/migration) for upgrade checklist and code examples.

**Package Count:** 35 (Core + Orchestrator + RecurPixel.Notify meta-package + 31 adapters + SDK meta-package)

**Tests:** 314 passing

---

## v0.1.0-beta.1 (February 2026)

Initial beta release.

**Features:**
- 30 provider adapters across 12 channels (Email, SMS, Push, WhatsApp, Chat, Social, In-App)
- Event-driven orchestration with retry/fallback
- Parallel dispatch and bulk send
- Delivery hooks via `OnDelivery` callback
- Direct channel access for time-critical flows
- Three usage tiers (single-channel, selective providers, full SDK)

**Package Count:** 32 (Core + Orchestrator + 30 adapters)

---

## Support & Feedback

- **Issues:** [GitHub Issues](https://github.com/RecurPixel/Notify/issues)
- **Discussions:** [GitHub Discussions](https://github.com/RecurPixel/Notify/discussions)
- **Docs:** [Official Documentation](https://recurpixel.com/Notify)
