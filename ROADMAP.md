# RecurPixel.Notify — Roadmap

> Last updated: January 2027
> Current stable: v0.5.0
> Next: v0.6.0 (planned)

---

## What ships in each version

| Version | Headline | Status |
|---|---|---|
| v0.2.0 | 35 adapters across all channels | Stable |
| v0.3.0 | Dashboard observability + MSG91 + NotifyResult improvements | Stable |
| v0.4.0 | Dynamic channel overrides, structured failure handling, Webhook, Google Chat, PagerDuty, ntfy, Pushover, OpenTelemetry | Stable |
| v0.5.0 | Email CC/BCC/Reply-To/Attachments, Resend native batch, legacy adapter/orchestrator/dashboard hardening, XML docs & TreatWarningsAsErrors | Stable |
| v0.6.0 | Polly hooks, additional adapters (Kaleyra, Gupshup, AiSensy), Dashboard v2 | Planned |

---

## v0.3.0

### What's in scope

**NotifyResult improvements (Phase 14)**

The smallest change with the biggest practical impact. Every `NotifyResult` and `BulkNotifyResult` now carries:

```csharp
public class NotifyResult
{
    // ... existing fields unchanged ...

    // NEW in v0.3.0
    public string?  EventName    { get; set; }  // which event triggered this send
    public string?  BulkBatchId  { get; set; }  // groups all results from one BulkTriggerAsync call
    public Dictionary<string, object>? Metadata { get; set; }  // passthrough from NotifyContext
}
```

`BulkBatchId` is a `Guid` generated once per `BulkTriggerAsync` call and stamped on every individual result in that batch. This is what makes the dashboard's "view all in this batch" feature possible.

`EventName` and `Metadata` passthrough means your `OnDelivery` hook now has full context — you can log which event fired, correlate with your own request IDs via metadata, and trace a notification back to the action that caused it.

No breaking changes. Existing `OnDelivery` handlers continue to work without modification.

---

**Dashboard — `RecurPixel.Notify.Dashboard` (Phase 15 + 16)**

Two new packages:

```
RecurPixel.Notify.Dashboard         ← middleware, UI, INotificationLogStore interface
RecurPixel.Notify.Dashboard.EfCore  ← EF Core implementation, IEntityTypeConfiguration, migration
```

Both are added to `RecurPixel.Notify.Sdk`.

**What the dashboard tracks**

Every send attempt is logged automatically once you install the dashboard packages. No changes to your existing `TriggerAsync` or `OnDelivery` code.

```csharp
public class NotificationLog
{
    public long      Id            { get; set; }
    public string    Channel       { get; set; }   // "email", "sms", "push" etc
    public string    Provider      { get; set; }   // "sendgrid", "twilio", "msg91" etc
    public string    Recipient     { get; set; }   // To field — email, phone, device token
    public string?   Subject       { get; set; }   // null for channels with no subject
    public string?   EventName     { get; set; }   // which event fired
    public bool      Success       { get; set; }
    public string?   ProviderId    { get; set; }   // provider's own message ID
    public string?   Error         { get; set; }   // populated on failure
    public bool      IsBulk        { get; set; }
    public string?   BulkBatchId   { get; set; }   // groups a bulk send together
    public bool      UsedFallback  { get; set; }
    public string?   NamedProvider { get; set; }   // set when named routing was used
    public DateTime  SentAt        { get; set; }
}
```

**Registration**

```csharp
// Program.cs
builder.Services.AddNotifyDashboard(options =>
{
    options.RoutePrefix  = "notify-dashboard";   // default — dashboard at /notify-dashboard
    options.PageTitle    = "Notifications";      // browser tab title
    options.RequireRole  = "Admin";              // null = open (dev only, warns in production)
    options.PolicyName   = null;                 // use an existing named auth policy instead
    options.PageSize     = 50;
});

// Option A — standalone context (own connection string, own migration)
builder.Services.AddNotifyDashboardEfCore(db =>
    db.UseSqlite(connectionString));

// Option B — plug into your existing DbContext (v0.3.0+)
// Your DbContext must call builder.AddNotifyDashboard() in OnModelCreating.
builder.Services.AddDbContext<AppDbContext>(db => db.UseSqlite(connectionString));
builder.Services.AddNotifyDashboardEfCore<AppDbContext>();

// Middleware
app.UseNotifyDashboard();
```

**Bring your own store**

If you're not using EF Core, implement `INotificationLogStore` directly:

```csharp
public interface INotificationLogStore
{
    Task AddAsync(NotificationLog log, CancellationToken ct = default);
    Task<IReadOnlyList<NotificationLog>> QueryAsync(NotificationLogQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<NotificationLog>> GetBatchAsync(string bulkBatchId, CancellationToken ct = default);
    Task<NotificationLogStats> GetTodayStatsAsync(CancellationToken ct = default);
}

// Register your implementation
builder.Services.AddNotifyDashboard(options => { ... });
builder.Services.AddSingleton<INotificationLogStore, MyDapperLogStore>();
```

**Migration (EF Core path)**

The `EfCore` package ships an `IEntityTypeConfiguration<NotificationLog>` you apply in two ways:

```csharp
// Option A — standalone context (own connection string, own migration)
// Run: dotnet ef migrations add InitDashboard --context NotifyDashboardDbContext

// Option B — plug into your existing DbContext
protected override void OnModelCreating(ModelBuilder builder)
{
    base.OnModelCreating(builder);
    builder.AddNotifyDashboard();  // adds NotificationLog to your existing schema
}
```

Option B is what most real projects will use. One DB, one migration run.

**What the UI shows**

Single page. No framework. Served as embedded HTML from the middleware, pattern identical to Hangfire's dashboard.

- Summary row: total sent today, success rate, failure count, active channels
- Log table: time, channel (badge), provider, recipient, subject (truncated), status (badge), bulk indicator
- Expanding bulk rows: click any bulk row to see all recipients in that batch grouped together
- Failed row detail: click to see full error text and provider response
- Filters: channel, status (all/success/failed), date range, recipient search

**What the dashboard does NOT do in v0.3.0**

- No retry actions (planned for v0.4.0 — requires careful design)
- No delete/archive
- No config editing
- No real-time streaming

---

**MSG91 adapter (Phase 17)**

```
RecurPixel.Notify.Sms.Msg91        ← SMS via MSG91
RecurPixel.Notify.WhatsApp.Msg91   ← WhatsApp Business via MSG91
```

Both use the same API key. Same registration pattern as all other adapters.

```json
"Sms": {
  "Provider": "msg91",
  "Msg91": {
    "AuthKey":  "your-auth-key",
    "SenderId": "NOTIFY",
    "Route":    "4"
  }
},
"WhatsApp": {
  "Provider": "msg91",
  "Msg91": {
    "AuthKey":       "your-auth-key",
    "IntegratedNumber": "+91XXXXXXXXXX",
    "Namespace":     "your-namespace"
  }
}
```

MSG91 has no native bulk SMS API — the base class loop handles bulk automatically.

---

### What is NOT in v0.3.0

| Feature | Why not | Where it goes |
|---|---|---|
| Circuit breaker | Needs its own design — per-provider state, closed/open/half-open, reset timers | v0.4.0 |
| OpenTelemetry | Clean add-on, no rush | v0.4.0 |
| Scheduled send | Requires background infrastructure — contradicts "we don't ship a queue" | Separate design doc first |
| Template engine | Contradicts core philosophy — user owns content | Never |
| Dashboard retry actions | Dashboard needs to stabilise before adding write operations | v0.4.0 |

**For scheduled sends today:** Use Hangfire or Quartz.NET. Call `TriggerAsync` from your background job. RecurPixel.Notify does not ship a scheduler and never will.

**For circuit breaking today:** Wrap `TriggerAsync` in a Polly `ResiliencePipeline`. This is ~30 lines in your own service layer and requires no library support. Example:

```csharp
// In your service
private readonly ResiliencePipeline _pipeline = new ResiliencePipelineBuilder()
    .AddCircuitBreaker(new CircuitBreakerStrategyOptions
    {
        FailureRatio          = 0.5,
        SamplingDuration      = TimeSpan.FromSeconds(30),
        MinimumThroughput     = 5,
        BreakDuration         = TimeSpan.FromSeconds(60),
    })
    .Build();

public async Task SendAsync(string eventName, NotifyContext ctx)
    => await _pipeline.ExecuteAsync(ct => _notify.TriggerAsync(eventName, ctx, ct));
```

---

### v0.3.0 build order

| Phase | Deliverable | Dependency |
|---|---|---|
| 14 | `NotifyResult` — add `EventName`, `BulkBatchId`, `Metadata` | None — start here |
| 15 | Dashboard data layer — `NotificationLog`, `INotificationLogStore`, `Dashboard.EfCore` | Phase 14 (`BulkBatchId` must exist first) |
| 16 | Dashboard UI — middleware, embedded HTML, REST API, auth | Phase 15 (needs query layer) |
| 17 | MSG91 adapters — `Sms.Msg91`, `WhatsApp.Msg91` | None — parallel with 15/16 |

---

## v0.4.0

### Shipped

- **Dynamic Channel Overrides** — `NotificationChannelOverride`, `IDynamicNotificationChannel`, `NotifyContext.ChannelOverrides` (case-insensitive lookup, fail-closed on non-dynamic adapters), implemented on `Slack`, `Discord`, `Telegram`, `Teams`, `Webhook`, `GoogleChat`, `PagerDuty`, `Ntfy`, and `Pushover` with dynamic-only registration overloads and `AllowDynamicOverrides`.
- **Structured Failure Handling** — `FailureKind` (`Unknown`, `Transient`, `RateLimited`, `Terminal`, `InvalidPayload`), `NotifyResult.FailureKind`, `NotifyResult.RetryAfter`, `NotifyResult.StatusCode`, and `RetryOptions.MaxDelayMs`. Orchestrator short-circuits retries and advances fallback immediately on `Terminal` and `InvalidPayload`.
- **New Pure-HTTP Adapters** — `RecurPixel.Notify.Webhook` (verbatim UTF-8 body, HMAC-SHA256 `v1=<hex>` over `{ts}.{body}`, stable `X-Notify-Delivery-Id`, 4 KB bounded error snippets, DNS-resolved SSRF guard), `RecurPixel.Notify.GoogleChat`, `RecurPixel.Notify.PagerDuty`, `RecurPixel.Notify.Ntfy`, and `RecurPixel.Notify.Pushover`.
- **OpenTelemetry** — native BCL `ActivitySource("RecurPixel.Notify")` + `Meter("RecurPixel.Notify")` in Orchestrator (strict PII-safe `notify.recipient_hash` on spans only; bounded metric tags) plus optional `RecurPixel.Notify.OpenTelemetry` (`AddRecurPixelNotifyInstrumentation()`).
- **Adapter & Dashboard Hardening** — split-client SSRF model (default-on for Webhook and dynamic override clients; proxy-compatible static clients), `ResponseHeadersRead` + 4 KB bounded error reads + `HttpResponseMessage` disposal, Telegram token validation/redaction & `ok:false` handling, Teams `@type`/`@context` + AdaptiveCard + legacy HTTP 200 error detection, Dashboard `NotificationLog` column truncation, SQL `GROUP BY` stats query, `403 Forbidden` for authenticated-but-unauthorized users, and response security headers (`Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`).

---

## v0.5.0

### Shipped

- **Email CC, BCC, Reply-To & Attachments** — `EmailAttachment` (`FromBytes`, bounded `FromStreamAsync`), `EmailMetadataKeys`, fluent `.WithCc()`/`.WithBcc()`/`.WithReplyTo()`/`.WithAttachment()`/`.WithInlineAttachment()`/`.WithMaxAttachmentBytes()`, and `EmailOptions.MaxTotalAttachmentBytes` wired across all 7 email adapters (`Smtp`, `SendGrid`, `Mailgun`, `Postmark`, `Resend`, `AwsSes`, `AzureCommEmail`).
- **Resend Native Batch API** — `POST /emails/batch` (chunks of 100), bypassing to individual `POST /emails` when any payload has attachments.
- **Legacy Adapter, Orchestrator & Dashboard Hardening** — hardened all 29 legacy adapters (`HttpDeliveryHelper`, `FailureKind`, secret redaction, disposal, bulk distinct-body non-leakage), fixed 6 critical bugs (`Fcm`, `VonageWhatsApp`, `AwsSns`, `TwilioSms`, `TwilioWhatsApp`, `Facebook`), added dynamic SSRF support to `Mattermost`/`RocketChat`, upgraded Meta Graph API defaults to `v25.0`, switched Orchestrator to parallel `Task.WhenAll`, enforced fallback `WithCondition`, serialized `DashboardDeliveryObserver` writes with warning logs, and fixed empty-prefix Dashboard routing/UTC/case-insensitivity.
- **Quality & Compatibility** — enabled `GenerateDocumentationFile` and `TreatWarningsAsErrors`, cleaned stale repository artifacts, consolidated options, and validated `ApiCompat` against `0.4.0` while preserving `AssemblyVersion` `0.3.0.0`.

---

## v0.6.0

### What's planned

**Polly hooks (Phase 18)**

Every HTTP-based adapter exposes an `IHttpClientBuilder` hook so you can attach Polly policies at registration time without the library needing to own resilience logic.

```csharp
builder.Services.AddRecurPixelNotify(options => { ... })
    .ConfigureEmailHttpClient(http => http
        .AddResiliencePipeline("email", builder => builder
            .AddRetry(...)
            .AddCircuitBreaker(...)));
```

This is the right division of responsibility — you own the resilience policy, the library owns the HTTP client lifetime.

---

**Additional adapters (Phase 20)**

Candidates based on adoption and testability:
- `Sms.Kaleyra` — strong India coverage
- `WhatsApp.Gupshup` — widely used in India, free sandbox
- `WhatsApp.AiSensy` — popular managed WhatsApp BSP
- Community-submitted adapters that pass the integration test requirement

Community adapters must extend `NotificationChannelBase`, include a unit test suite, and provide an integration test skeleton with a `SkippableFact` that gates on credentials.

---

**Dashboard v2 (Phase 21)**

Read-only enhancements on top of the v0.3.0 Dashboard:

- Batch detail page — dedicated view for a single bulk batch with per-recipient status rows
- Provider health indicators — per-provider success rate over the last 24h in the summary row
- CSV export — download filtered log results from the UI

**Not in v0.6.0 — retry actions:** Resending a failed notification from the dashboard requires storing the original `NotificationPayload` (not currently persisted), reconstructing a valid `NotifyContext`, and solving idempotency. This needs a dedicated design document before any code is written.

---

## What will never ship in this library

| Feature | Reason |
|---|---|
| Template engine | Core philosophy: "we deliver the payload, we do not build it" |
| Queue / background dispatcher | Core philosophy: "user calls TriggerAsync from their own worker" |
| User preference storage | User owns this — passed via conditions at event definition time |
| Notification log storage (without Dashboard) | User owns persistence — `OnDelivery` hook exists for this |
| First-class circuit breaker | Phase 18 (Polly hooks) gives users full Polly `CircuitBreakerStrategy` in ~10 lines. Building a duplicate in-library adds stateful infrastructure and contradicts "you own the resilience policy." |
| Load balancing / round-robin across providers | Over-engineering for a notification library |
| A/B testing across providers | Same |

---

## Upgrading

### v0.4.0 → v0.5.0

No breaking changes. Strictly binary- and source-compatible with v0.4.0 (`AssemblyVersion` preserved at `0.3.0.0`).

- Update `RecurPixel.Notify.Sdk` (or individual packages) to `0.5.0`
- Optionally use `.WithCc()`, `.WithBcc()`, `.WithReplyTo()`, `.WithAttachment()`, and `.WithInlineAttachment()` on email payloads

### v0.3.0 → v0.4.0

No breaking changes. Strictly binary- and source-compatible with v0.3.0 (`AssemblyVersion` preserved at `0.3.0.0`).

- Update `RecurPixel.Notify.Sdk` (or individual packages) to `0.4.0`
- Optionally install `RecurPixel.Notify.OpenTelemetry` (standalone; not included in `Sdk`) to hook native tracing and metrics into OpenTelemetry
- Optionally opt into dynamic overrides (`NotifyContext.ChannelOverrides` / parameterless `Add*Channel()`) or any of the five new adapters (`Webhook`, `GoogleChat`, `PagerDuty`, `Ntfy`, `Pushover`)

### v0.2.0 → v0.3.0

No breaking changes. All existing code compiles without modification.

New optional fields on `NotifyResult` default to `null` — existing `OnDelivery` handlers work unchanged.

To opt into dashboard logging:

1. Install `RecurPixel.Notify.Dashboard` and `RecurPixel.Notify.Dashboard.EfCore`
2. Call `AddNotifyDashboard()` and `AddNotifyDashboardEfCore()` in `Program.cs`
3. Call `app.UseNotifyDashboard()`
4. Run migrations (`dotnet ef migrations add AddNotifyDashboard`)
5. Done — logs appear automatically

---

*RecurPixel.Notify — Roadmap. January 2027.*
