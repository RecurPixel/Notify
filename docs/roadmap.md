---
layout: default
title: Roadmap
nav_order: 10
---

# Roadmap

---

## v0.4.0 — Shipped

- **Dynamic Channel Overrides** — `IDynamicNotificationChannel`, `NotificationChannelOverride`, `NotifyContext.ChannelOverrides` on `Slack`, `Discord`, `Telegram`, `Teams`, `Webhook`, `GoogleChat`, `PagerDuty`, `Ntfy`, and `Pushover`.
- **Structured Failure Handling** — `FailureKind`, `NotifyResult.RetryAfter`, `NotifyResult.StatusCode`, `RetryOptions.MaxDelayMs`, and immediate retry short-circuiting on `Terminal`/`InvalidPayload`.
- **New Pure-HTTP Adapters** — `RecurPixel.Notify.Webhook`, `RecurPixel.Notify.GoogleChat`, `RecurPixel.Notify.PagerDuty`, `RecurPixel.Notify.Ntfy`, and `RecurPixel.Notify.Pushover`.
- **OpenTelemetry** — native `ActivitySource("RecurPixel.Notify")` + `Meter("RecurPixel.Notify")` and optional `RecurPixel.Notify.OpenTelemetry` package (`AddRecurPixelNotifyInstrumentation()`). Note: when enabling `AddHttpClientInstrumentation()`, configure `url.full` redaction so Telegram bot tokens, Google Chat `key=`/`token=` query params, Teams `sig=` query params, and webhook URLs are not exported.
- **Adapter, Orchestrator & Dashboard Hardening** — split-client SSRF protection, `ResponseHeadersRead` + 4 KB bounded error reads, Slack/Telegram/Teams fixes, Dashboard column truncation, SQL `GROUP BY` stats, `403 Forbidden`, and response security headers.

---

## v0.5.0 — Shipped

- **Email CC, BCC, Reply-To & Attachments** — `EmailAttachment` (`FromBytes`, bounded `FromStreamAsync`), `EmailMetadataKeys`, and fluent `.WithCc()` / `.WithBcc()` / `.WithReplyTo()` / `.WithAttachment()` / `.WithInlineAttachment()` / `.WithMaxAttachmentBytes()` extensions in `RecurPixel.Notify.Core`, wired across all 7 email adapters (`Smtp`, `SendGrid`, `Mailgun`, `Postmark`, `Resend`, `AwsSes`, `AzureCommEmail`) with `email.bcc`/`email.attachments` redaction.
- **Resend Native Batch API** — `POST /emails/batch` in chunks of 100, bypassing to individual `POST /emails` when attachments are present.
- **Legacy Adapter, Orchestrator & Dashboard Hardening** — hardened all 29 legacy adapters, fixed 6 critical bugs (`Fcm`, `VonageWhatsApp`, `AwsSns`, `TwilioSms`, `TwilioWhatsApp`, `Facebook`), added dynamic SSRF support to `Mattermost`/`RocketChat`, updated Meta Graph API defaults to `v25.0`, switched Orchestrator to parallel `Task.WhenAll`, enforced fallback `WithCondition`, serialized `DashboardDeliveryObserver` writes with warning logs, and enabled `GenerateDocumentationFile` + `TreatWarningsAsErrors`.

---

## v0.6.0 — Planned

### Phase 18 — Polly Resilience Hooks

Opt-in Polly policy integration per adapter. Every HTTP-based adapter will expose an `IHttpClientBuilder` hook so you can attach your own Polly policies — retry, timeout, circuit breaker, bulkhead — without any Polly dependency inside the library.

```csharp
// Planned API — subject to change before release
builder.Services.AddRecurPixelNotify(options => { ... })
    .ConfigureEmailHttpClient(http => http
        .AddResiliencePipeline("email", pipeline => pipeline
            .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 })
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                FailureRatio    = 0.5,
                SamplingDuration = TimeSpan.FromSeconds(30),
                BreakDuration   = TimeSpan.FromSeconds(60),
            })
            .AddTimeout(TimeSpan.FromSeconds(10))));
```

**What this means:** you own the resilience policy entirely. The library owns the `HttpClient` lifetime and named client wiring. No Polly dependency in `RecurPixel.Notify.Core` — you bring Polly if you want it.

**Circuit breaking today (no library needed):** Wrap `TriggerAsync` in a Polly `ResiliencePipeline` in your own service layer. It's roughly 10–15 lines and gives you full control over failure thresholds, sampling windows, and break duration.

---

### Phase 20 — Additional Adapters

New provider adapters based on adoption:

| Package | Provider | Channel |
|---|---|---|
| `RecurPixel.Notify.Sms.Kaleyra` | Kaleyra | SMS |
| `RecurPixel.Notify.WhatsApp.Gupshup` | Gupshup | WhatsApp |
| `RecurPixel.Notify.WhatsApp.AiSensy` | AiSensy | WhatsApp |

Community contributions welcome. Requirements: extend `NotificationChannelBase`, include a full unit test suite, and provide a `SkippableFact` integration test that skips when credentials are absent.

---

### Phase 21 — Dashboard v2

Read-only enhancements to the [Dashboard](dashboard) introduced in v0.3.0:

- **Batch detail page** — dedicated view for a single bulk send with per-recipient status rows
- **Provider health indicators** — per-provider success rate over the last 24h in the summary row
- **CSV export** — download filtered log results from the UI

{: .warning }
> **Retry actions are not in v0.6.0.** Resending a failed notification from the dashboard requires storing the original payload (not currently persisted) and solving idempotency. This needs a design document before any implementation.

---

## What Will Never Be Built

These are explicitly out of scope. Build them in your application layer if you need them.

| Feature | Why not |
|---|---|
| **Template engine** | You own subject, body, and HTML. We deliver the payload, we don't build it. |
| **Background queue / dispatcher** | Call `TriggerAsync` from your own Hangfire, Quartz, or MassTransit job. |
| **Scheduled send** | Requires a persistent scheduler — wire your own, call `TriggerAsync` at fire time. |
| **First-class circuit breaker** | Phase 18 (Polly hooks) gives you a full circuit breaker in ~15 lines using Polly's own `CircuitBreakerStrategy`. Building a duplicate inside the library adds stateful infrastructure and duplicates work Polly already does better. |
| **Load balancing / round-robin across providers** | Use Named Provider Routing for intent-based routing; random distribution across providers is not a notification library concern. |
| **A/B testing across providers** | Same reason. |
| **Notification log storage (without Dashboard)** | `OnDelivery` hook exists; you write to your own DB. The Dashboard package is opt-in for those who want a built-in store. |
