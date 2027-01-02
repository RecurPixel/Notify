---
layout: default
title: Migration Guide
nav_order: 9
---

# Migration Guide

---

## v0.4.0 → v0.5.0

**No breaking changes.** All v0.4.0 code compiles and runs without modification (`AssemblyVersion` remains `0.3.0.0`).

### What's new (opt-in)

- **Email CC, BCC, Reply-To & Attachments**: `EmailAttachment` (`FromBytes`, bounded `FromStreamAsync`), `EmailMetadataKeys`, `EmailOptions.MaxTotalAttachmentBytes` (10 MB default), and fluent `.WithCc()` / `.WithBcc()` / `.WithReplyTo()` / `.WithAttachment()` / `.WithInlineAttachment()` / `.WithMaxAttachmentBytes()` extensions wired across all 7 email adapters (`Smtp`, `SendGrid`, `Mailgun`, `Postmark`, `Resend`, `AwsSes`, `AzureCommEmail`). `email.bcc` and `email.attachments` are stripped from `NotifyResult.Metadata`, `InAppNotification.Metadata`, and Dashboard logs.
- **Resend Native Batch**: `POST /emails/batch` (chunks of 100), automatically falling back to individual `POST /emails` when any payload in the batch includes attachments.
- **Adapter, Orchestrator & Dashboard Hardening**: hardened all 29 legacy adapters (`HttpDeliveryHelper`, `FailureKind`, secret redaction, disposal, bulk distinct-body non-leakage), fixed 6 critical bugs (`Fcm`, `VonageWhatsApp`, `AwsSns`, `TwilioSms`, `TwilioWhatsApp`, `Facebook`), added `IDynamicNotificationChannel` + split SSRF clients to `Mattermost`/`RocketChat`, defaulted Meta Graph API `ApiVersion` to `"v25.0"`, parallelized `NotifyService.TriggerCoreAsync` with `Task.WhenAll`, enforced fallback `WithCondition`, and fixed `DashboardDeliveryObserver` concurrency/warning logs and empty-prefix Dashboard routing.
- **Registration Aliases**: added `AddApnsChannel`, `AddFcmChannel`, `AddTwilioWhatsAppChannel`, and `AddMetaCloudWhatsAppChannel`.

---

## v0.3.0 → v0.4.0

**No breaking changes.** All v0.3.0 code compiles and runs without modification (`AssemblyVersion` remains `0.3.0.0`).

### What's new (opt-in)

- **`RecurPixel.Notify.Webhook`**, **`RecurPixel.Notify.GoogleChat`**, **`RecurPixel.Notify.PagerDuty`**, **`RecurPixel.Notify.Ntfy`**, **`RecurPixel.Notify.Pushover`** (all included in `RecurPixel.Notify.Sdk`): pure-HTTP adapters with `IDynamicNotificationChannel`, `ResponseHeadersRead` + 4 KB bounded error reads, structured `FailureKind`/`RetryAfter`/`StatusCode`, secret redaction, and SSRF protection.
- **`RecurPixel.Notify.OpenTelemetry`** (standalone; not in `Sdk`): `.AddRecurPixelNotifyInstrumentation()` for `TracerProviderBuilder` and `MeterProviderBuilder`. Native `ActivitySource("RecurPixel.Notify")` and `Meter("RecurPixel.Notify")` are emitted directly by the Orchestrator.
- **Dynamic Channel Overrides**: `NotificationChannelOverride`, `IDynamicNotificationChannel`, and `NotifyContext.ChannelOverrides` on `Slack`, `Discord`, `Telegram`, `Teams`, `Webhook`, `GoogleChat`, `PagerDuty`, `Ntfy`, and `Pushover` (plus parameterless `Add*Channel()` registration overloads and `AllowDynamicOverrides = true`).
- **Structured Failure Handling**: `FailureKind`, `NotifyResult.RetryAfter`, `NotifyResult.StatusCode`, and `RetryOptions.MaxDelayMs`. Existing adapters that leave `FailureKind` null keep their v0.3.0 retry behavior.
- **SSRF & HTTP Hardening**: Default-on SSRF protection for `Webhook` and dynamic override clients (`slack:dynamic`, `discord:dynamic`, `teams:dynamic`, `googlechat:dynamic`, `pagerduty:dynamic`, `ntfy:dynamic`); static clients remain proxy-compatible (`UseProxy = true`, opt-in `EnableStaticSsrfGuard = true`).
- **Adapter & Dashboard Fixes**: Slack `BotToken`-only registration fix; Telegram token validation/redaction and HTTP 200 `ok:false` handling; Teams `@type`/`@context`, Power Automate `AdaptiveCard`, `sig=` redaction, and legacy HTTP 200 error detection; Dashboard `NotificationLog.FromResult` column truncation, SQL `GROUP BY` stats query, `403 Forbidden` for authenticated-but-unauthorized requests, and response security headers (`Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`).

{: .warning }
> **OpenTelemetry `AddHttpClientInstrumentation()` note:** Standard HTTP client instrumentation records `url.full`, which can expose Telegram bot tokens, Google Chat `key=`/`token=` query parameters, Teams `sig=` query parameters, and Slack/Discord webhook URLs. Configure `url.full` redaction or filtering when enabling HTTP client instrumentation.

---

## v0.2.0 → v0.3.0

**No breaking changes.** All v0.2.0 code compiles and runs without modification.

v0.3.0 adds four new packages and four new fields on `NotifyResult`. Opt in to what you want.

### What's new (opt-in)

**New packages:**
- `RecurPixel.Notify.Dashboard` + `RecurPixel.Notify.Dashboard.EfCore` — delivery log UI and REST API. See [Dashboard](dashboard) to set it up.
- `RecurPixel.Notify.Sms.Msg91` — MSG91 SMS adapter
- `RecurPixel.Notify.WhatsApp.Msg91` — MSG91 WhatsApp Business adapter

**New `NotifyResult` fields:**

| Field          | Type                               | Description                                           |
| -------------- | ---------------------------------- | ----------------------------------------------------- |
| `EventName`    | `string?`                          | The event name that produced this result              |
| `BulkBatchId`  | `string?`                          | Shared correlation ID across all results in a bulk send |
| `Subject`      | `string?`                          | Notification subject, populated from the payload      |
| `Metadata`     | `Dictionary<string, object>?`      | Passthrough from `NotifyContext.Metadata` — use for correlation IDs, request IDs, or any contextual data you want back in `OnDelivery` |

These are nullable — existing `OnDelivery` hooks that don't reference them continue to work with no changes.

### Upgrade checklist

- [ ] Update `RecurPixel.Notify.Sdk` (or individual packages) to `0.3.0`
- [ ] Optionally install `RecurPixel.Notify.Dashboard` and `RecurPixel.Notify.Dashboard.EfCore` — see [Dashboard](dashboard)
- [ ] Optionally install `RecurPixel.Notify.Sms.Msg91` or `RecurPixel.Notify.WhatsApp.Msg91`
- [ ] Optionally add `EventName`, `BulkBatchId`, `Subject` to your `OnDelivery` log table

---

## v0.1.0-beta.1 → v0.2.0

v0.2.0 introduced breaking changes in package structure and namespace layout.

### Breaking Changes

**1. Package structure**

`RecurPixel.Notify.Core` and `RecurPixel.Notify.Orchestrator` are merged into `RecurPixel.Notify`:

```bash
dotnet remove package RecurPixel.Notify.Core
dotnet remove package RecurPixel.Notify.Orchestrator
dotnet add package RecurPixel.Notify
```

**2. Namespace reorganization**

Update your `using` statements:

| Old Namespace                             | New Namespace                                                                                      |
| ----------------------------------------- | -------------------------------------------------------------------------------------------------- |
| `RecurPixel.Notify.Core.Models`           | `RecurPixel.Notify`                                                                                |
| `RecurPixel.Notify.Core.Channels`         | `RecurPixel.Notify.Channels`                                                                       |
| `RecurPixel.Notify.Core.Options`          | `RecurPixel.Notify` (core options) or `RecurPixel.Notify.Configuration` (channel/provider options) |
| `RecurPixel.Notify.Orchestrator.Services` | `RecurPixel.Notify`                                                                                |
| `RecurPixel.Notify.[Channel].[Provider]`  | `RecurPixel.Notify` (for ServiceCollectionExtensions)                                              |

**3. Return types**

`TriggerAsync` now returns strongly-typed `TriggerResult` (was `dynamic`). `BulkTriggerAsync` returns `BulkTriggerResult`.

```csharp
// Before (v0.1.0-beta.1)
dynamic result = await notify.TriggerAsync(...);
if (result.Success) { ... }

// After (v0.2.0+)
TriggerResult result = await notify.TriggerAsync(...);
if (result.AllSucceeded) { ... }
foreach (var failure in result.Failures) { ... }
```

**4. InApp handler setup**

`notifyOptions.InApp` and `notifyOptions.OnDelivery` properties are replaced with explicit calls:

```csharp
// Before (v0.1.0-beta.1)
notifyOptions.InApp = new() { /* ... */ };
notifyOptions.OnDelivery = async result => { /* ... */ };

// After (v0.2.0+)
// ① InApp handler — separate call before AddRecurPixelNotify
builder.Services.AddInAppChannel(opts =>
    opts.UseHandler<IApplicationDbContext>(async (notification, db) => { /* ... */ }));

// ② Main registration
builder.Services.AddRecurPixelNotify(
    notifyOptions => { /* ... */ },
    orchestratorOptions =>
    {
        // ③ Delivery hook — inside AddRecurPixelNotify
        orchestratorOptions.OnDelivery<IApplicationDbContext>(async (result, db) => { /* ... */ });
    });
```

**Key distinction:**
- **`UseHandler`** — where you implement the send (e.g. write InApp notifications to DB)
- **`OnDelivery`** — audit hook that fires after every send, for logging and metrics

### Code Update Checklist

- [ ] Remove `RecurPixel.Notify.Core` and `RecurPixel.Notify.Orchestrator` packages
- [ ] Add `RecurPixel.Notify` package
- [ ] Update `using RecurPixel.Notify.Core.*` → `using RecurPixel.Notify`
- [ ] Update `using RecurPixel.Notify.Core.Options.*` → `using RecurPixel.Notify.Configuration`
- [ ] Update `using RecurPixel.Notify.Core.Channels` → `using RecurPixel.Notify.Channels`
- [ ] Update `using RecurPixel.Notify.Orchestrator.Services` → `using RecurPixel.Notify`
- [ ] Move `notifyOptions.InApp` logic into `UseHandler<T>` call
- [ ] Move `notifyOptions.OnDelivery` logic into `OnDelivery<T>` call
- [ ] Update code that inspects `TriggerResult` (now strongly typed, not dynamic)
