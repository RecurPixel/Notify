// RecurPixel.Notify — Playground
//
// Start Mailpit first:   docker compose up -d
// Open email UI at:      http://localhost:8025
// Open dashboard at:     http://localhost:5000/notify-dashboard
// Open Swagger at:       http://localhost:5000/swagger
//
// MSG91 keys (optional): fill Playground:Msg91:AuthKey in appsettings.json
//   SMS endpoints appear automatically once AuthKey is non-empty.
//   WhatsApp endpoints appear once AuthKey + IntegratedNumber are set.
//
// Retry / fallback demo:
//   Stop Mailpit (docker compose stop mailpit) then hit POST /notify/alert.
//   Email will retry 3× (watch console), then fall back to InApp.
//   Restart Mailpit to resume normal delivery.

using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RecurPixel.Notify;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Dashboard.EfCore;
using RecurPixel.Notify.Playground;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

// ── Read config ───────────────────────────────────────────────────────────────
var smtpHost = cfg["Playground:Smtp:Host"] ?? "localhost";
var smtpPort = int.Parse(cfg["Playground:Smtp:Port"] ?? "1025");
var smtpFrom = cfg["Playground:Smtp:FromEmail"] ?? "playground@recurpixel.local";
var smtpName = cfg["Playground:Smtp:FromName"] ?? "RecurPixel Playground";

var msg91Key = cfg["Playground:Msg91:AuthKey"] ?? "";
var msg91Sender = cfg["Playground:Msg91:SenderId"] ?? "NOTIFY";
var msg91WaNum = cfg["Playground:Msg91:IntegratedNumber"] ?? "";
var msg91WaNs = cfg["Playground:Msg91:Namespace"] ?? "";

var webhookUrl = cfg["Playground:Webhook:Url"];
var webhookSecret = cfg["Playground:Webhook:SigningSecret"];
var googleChatUrl = cfg["Playground:GoogleChat:WebhookUrl"];
var pagerDutyKey = cfg["Playground:PagerDuty:RoutingKey"];
var pagerDutyRegion = cfg["Playground:PagerDuty:Region"] ?? "us";
var ntfyBaseUrl = cfg["Playground:Ntfy:BaseUrl"] ?? "https://ntfy.sh";
var ntfyTopic = cfg["Playground:Ntfy:Topic"];
var pushoverToken = cfg["Playground:Pushover:Token"];
var pushoverUser = cfg["Playground:Pushover:UserKey"];

var hasSms = !string.IsNullOrWhiteSpace(msg91Key);
var hasWa = !string.IsNullOrWhiteSpace(msg91Key) && !string.IsNullOrWhiteSpace(msg91WaNum);

// ── OpenTelemetry (native ActivitySource/Meter + optional package) ────────────
var exportedSpans = new List<Activity>();
var spanLock = new object();
using var tracerProvider = Sdk.CreateTracerProviderBuilder()
    .AddRecurPixelNotifyInstrumentation()
    .AddInMemoryExporter(exportedSpans)
    .Build();
using var meterProvider = Sdk.CreateMeterProviderBuilder()
    .AddRecurPixelNotifyInstrumentation()
    .Build();
builder.Services.AddSingleton(tracerProvider);
builder.Services.AddSingleton(meterProvider);

// ── InApp: register BEFORE AddRecurPixelNotify ────────────────────────────────
// InAppRegistrar uses TryAddSingleton — registering here first means our handler
// wins, and the registrar's no-op empty options are ignored.
builder.Services.AddInAppChannel(inApp => inApp
    .UseHandler(notification =>
    {
        Console.WriteLine(
            $"  [InApp] ► userId={notification.UserId} | {notification.Subject}" +
            $" | {notification.Body[..Math.Min(80, notification.Body.Length)]}");
        return Task.FromResult(new NotifyResult { Success = true, SentAt = DateTime.UtcNow });
    }));

// ── Notify core + adapters ────────────────────────────────────────────────────
builder.Services.AddRecurPixelNotify(
    options =>
    {
        // Email → SMTP → Mailpit (always active)
        options.Email = new EmailOptions
        {
            Provider = "smtp",
            Smtp = new SmtpOptions
            {
                Host = smtpHost,
                Port = smtpPort,
                FromEmail = smtpFrom,
                FromName = smtpName,
                UseSsl = false,   // Mailpit does not use SSL
            }
        };

        // SMS → MSG91 (activated by filling AuthKey in appsettings.json)
        if (hasSms)
            options.Sms = new SmsOptions
            {
                Provider = "msg91",
                Msg91 = new Msg91SmsOptions
                {
                    AuthKey = msg91Key,
                    SenderId = msg91Sender,
                    Route = "4"   // 4 = transactional
                }
            };

        // WhatsApp → MSG91 (activated by filling AuthKey + IntegratedNumber)
        if (hasWa)
            options.WhatsApp = new WhatsAppOptions
            {
                Provider = "msg91",
                Msg91 = new Msg91WhatsAppOptions
                {
                    AuthKey = msg91Key,
                    IntegratedNumber = msg91WaNum,
                    Namespace = msg91WaNs
                }
            };

        // v0.4.0 pure-HTTP adapters (dynamic overrides enabled by default)
        options.Webhook = new WebhookOptions
        {
            Url = string.IsNullOrWhiteSpace(webhookUrl) ? null : webhookUrl,
            SigningSecret = string.IsNullOrWhiteSpace(webhookSecret) ? null : webhookSecret,
            AllowDynamicOverrides = true
        };

        options.GoogleChat = new GoogleChatOptions
        {
            WebhookUrl = string.IsNullOrWhiteSpace(googleChatUrl) ? null : googleChatUrl,
            AllowDynamicOverrides = true
        };

        options.PagerDuty = new PagerDutyOptions
        {
            RoutingKey = string.IsNullOrWhiteSpace(pagerDutyKey) ? null : pagerDutyKey,
            Region = pagerDutyRegion,
            AllowDynamicOverrides = true
        };

        options.Ntfy = new NtfyOptions
        {
            BaseUrl = ntfyBaseUrl,
            Topic = string.IsNullOrWhiteSpace(ntfyTopic) ? null : ntfyTopic,
            AllowDynamicOverrides = true
        };

        options.Pushover = new PushoverOptions
        {
            Token = string.IsNullOrWhiteSpace(pushoverToken) ? null : pushoverToken,
            UserKey = string.IsNullOrWhiteSpace(pushoverUser) ? null : pushoverUser,
            AllowDynamicOverrides = true
        };

        // Global retry: 3 attempts, 500 ms base, exponential back-off capped at 10 s
        options.Retry = new RetryOptions
        {
            MaxAttempts = 3,
            DelayMs = 500,
            ExponentialBackoff = true,
            MaxDelayMs = 10_000
        };
    },
    orchestrator =>
    {
        // ── Event definitions ─────────────────────────────────────────────────

        // 1. Welcome — email only
        orchestrator.DefineEvent("user.welcome", e => e
            .UseChannels("email"));

        // 2. Order placed — email + inapp dispatched in parallel
        orchestrator.DefineEvent("order.placed", e => e
            .UseChannels("email", "inapp"));

        // 3. Order bulk — email with increased retry (used by BulkTriggerAsync)
        //    BulkBatchId groups all recipients in the dashboard batch view.
        orchestrator.DefineEvent("order.bulk", e => e
            .UseChannels("email")
            .WithRetry(5, 300));

        // 4. Critical alert — email primary, InApp fallback if email exhausts retries.
        //    Demo: stop Mailpit to trigger the fallback path.
        orchestrator.DefineEvent("alert.critical", e => e
            .UseChannels("email")
            .WithFallback("inapp")
            .WithRetry(3, 1000, exponentialBackoff: false));

        // 5. InApp only (no email or SMS)
        orchestrator.DefineEvent("inapp.notify", e => e
            .UseChannels("inapp"));

        // 6-7. MSG91 — only defined when credentials are present
        if (hasSms)
            orchestrator.DefineEvent("msg91.sms", e => e
                .UseChannels("sms"));

        if (hasWa)
            orchestrator.DefineEvent("msg91.whatsapp", e => e
                .UseChannels("whatsapp"));

        // 8-12. v0.4.0 pure-HTTP channels with dynamic overrides and RetryOptions.MaxDelayMs
        orchestrator.DefineEvent("webhook.event", e => e
            .UseChannels("webhook")
            .WithRetry(3, 500, exponentialBackoff: true, maxDelayMs: 10_000));

        orchestrator.DefineEvent("googlechat.alert", e => e
            .UseChannels("googlechat")
            .WithRetry(3, 500, exponentialBackoff: true, maxDelayMs: 10_000));

        orchestrator.DefineEvent("pagerduty.incident", e => e
            .UseChannels("pagerduty")
            .WithRetry(3, 500, exponentialBackoff: true, maxDelayMs: 10_000));

        orchestrator.DefineEvent("ntfy.push", e => e
            .UseChannels("ntfy")
            .WithRetry(3, 500, exponentialBackoff: true, maxDelayMs: 10_000));

        orchestrator.DefineEvent("pushover.alert", e => e
            .UseChannels("pushover")
            .WithRetry(3, 500, exponentialBackoff: true, maxDelayMs: 10_000));

        // ── OnDelivery hook ───────────────────────────────────────────────────
        // Fires once per NotifyResult — after every send attempt, success or failure.
        // The Dashboard observer also fires here (registered separately below).
        orchestrator.OnDelivery(result =>
        {
            var icon = result.Success ? "✓" : "✗";
            var fallback = result.UsedFallback ? " [FALLBACK]" : "";
            var detail = result.Success
                ? $" id={result.ProviderId} status={result.StatusCode}"
                : $" kind={result.FailureKind} status={result.StatusCode} retryAfter={result.RetryAfter?.TotalSeconds}s ERROR: {result.Error}";
            Console.WriteLine(
                $"  [Delivery {icon}]{fallback} event={result.EventName}" +
                $" channel={result.Channel}/{result.Provider}" +
                $" to={result.Recipient}{detail}");
            return Task.CompletedTask;
        });
    });

// ── Dashboard ─────────────────────────────────────────────────────────────────
// Logs every send attempt automatically via INotifyDeliveryObserver.
// No changes to AddRecurPixelNotify required.
builder.Services.AddNotifyDashboard(opts =>
{
    opts.RoutePrefix = "notify-dashboard";
    opts.PageTitle = "RecurPixel Playground";
    // RequireRole / PolicyName left null → open for local dev (startup warning expected in prod)
});

// Option B: plug into PlaygroundDbContext (user-owned context with AddNotifyDashboard() in OnModelCreating)
// PlaygroundDbContext.OnModelCreating calls builder.AddNotifyDashboard() — one DB, one migration.
builder.Services.AddDbContext<PlaygroundDbContext>(db =>
    db.UseSqlite(cfg.GetConnectionString("Dashboard") ?? "Data Source=playground-dashboard.db"));
builder.Services.AddNotifyDashboardEfCore<PlaygroundDbContext>();

// ── Swagger ───────────────────────────────────────────────────────────────────
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
    c.SwaggerDoc("v1", new() { Title = "RecurPixel.Notify Playground", Version = "v1" }));

var app = builder.Build();

// ── Ensure dashboard DB exists ────────────────────────────────────────────────
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PlaygroundDbContext>();
    await db.Database.EnsureCreatedAsync();
}

// ── Middleware ────────────────────────────────────────────────────────────────
app.UseSwagger();
app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Playground v1"));
app.UseNotifyDashboard();

// Redirect root → dashboard
app.MapGet("/", () => Results.Redirect("/notify-dashboard")).ExcludeFromDescription();

// ── Endpoints ────────────────────────────────────────────────────────────────

// 1. Welcome email (SMTP → Mailpit)
app.MapPost("/notify/welcome", async (SendRequest req, INotifyService notify) =>
{
    var result = await notify.TriggerAsync("user.welcome", new NotifyContext
    {
        User = new NotifyUser { UserId = req.To, Email = req.To },
        Channels = { ["email"] = new NotificationPayload { To = req.To, Subject = req.Subject, Body = req.Body } }
    });
    return Results.Ok(Summarize(result));
})
.WithTags("Email")
.WithSummary("Welcome email via SMTP → Mailpit. Check http://localhost:8025");

// 2. Order placed (email + inapp parallel)
app.MapPost("/notify/order", async (SendRequest req, INotifyService notify) =>
{
    var result = await notify.TriggerAsync("order.placed", new NotifyContext
    {
        User = new NotifyUser { UserId = req.To, Email = req.To },
        Channels =
        {
            ["email"] = new NotificationPayload { To = req.To, Subject = req.Subject, Body = req.Body },
            ["inapp"] = new NotificationPayload { To = req.To, Subject = req.Subject, Body = req.Body }
        }
    });
    return Results.Ok(Summarize(result));
})
.WithTags("Email + InApp")
.WithSummary("Order placed — parallel email + inapp dispatch");

// 3. Bulk order (BulkTriggerAsync — multiple recipients, single batch)
app.MapPost("/notify/bulk-order", async (BulkSendRequest req, INotifyService notify) =>
{
    if (req.Recipients.Length == 0)
        return Results.BadRequest("Provide at least one recipient.");

    var contexts = req.Recipients
        .Select(r => new NotifyContext
        {
            User = new NotifyUser { UserId = r, Email = r },
            Channels = { ["email"] = new NotificationPayload { To = r, Subject = req.Subject, Body = req.Body } }
        })
        .ToList();

    var result = await notify.BulkTriggerAsync("order.bulk", contexts);
    return Results.Ok(SummarizeBulk(result));
})
.WithTags("Bulk")
.WithSummary("Bulk email — all recipients share a BulkBatchId visible in the dashboard");

// 4. Critical alert (email → inapp fallback)
//    Stop Mailpit to see retries + fallback in action.
app.MapPost("/notify/alert", async (SendRequest req, INotifyService notify) =>
{
    var result = await notify.TriggerAsync("alert.critical", new NotifyContext
    {
        User = new NotifyUser { UserId = req.To, Email = req.To },
        Channels =
        {
            ["email"] = new NotificationPayload { To = req.To, Subject = req.Subject, Body = req.Body },
            ["inapp"] = new NotificationPayload { To = req.To, Subject = req.Subject, Body = req.Body }
        }
    });
    return Results.Ok(Summarize(result));
})
.WithTags("Fallback")
.WithSummary("Critical alert — email with inapp fallback. Stop Mailpit to trigger fallback.");

// 5. InApp only
app.MapPost("/notify/inapp", async (SendRequest req, INotifyService notify) =>
{
    var result = await notify.TriggerAsync("inapp.notify", new NotifyContext
    {
        User = new NotifyUser { UserId = req.To },
        Channels = { ["inapp"] = new NotificationPayload { To = req.To, Subject = req.Subject, Body = req.Body } }
    });
    return Results.Ok(Summarize(result));
})
.WithTags("InApp")
.WithSummary("In-app delivery — hook fires synchronously, result logged to console");

// 6. MSG91 SMS (only available when AuthKey is configured)
if (hasSms)
{
    app.MapPost("/notify/msg91-sms", async (PhoneRequest req, INotifyService notify) =>
    {
        var result = await notify.TriggerAsync("msg91.sms", new NotifyContext
        {
            User = new NotifyUser { UserId = req.Phone, Phone = req.Phone },
            Channels = { ["sms"] = new NotificationPayload { To = req.Phone, Body = req.Body } }
        });
        return Results.Ok(Summarize(result));
    })
    .WithTags("MSG91")
    .WithSummary("SMS via MSG91 — requires Playground:Msg91:AuthKey in appsettings.json");
}

// 7. MSG91 WhatsApp (only available when AuthKey + IntegratedNumber are configured)
if (hasWa)
{
    app.MapPost("/notify/msg91-whatsapp", async (PhoneRequest req, INotifyService notify) =>
    {
        var result = await notify.TriggerAsync("msg91.whatsapp", new NotifyContext
        {
            User = new NotifyUser { UserId = req.Phone, Phone = req.Phone },
            Channels = { ["whatsapp"] = new NotificationPayload { To = req.Phone, Body = req.Body } }
        });
        return Results.Ok(Summarize(result));
    })
    .WithTags("MSG91")
    .WithSummary("WhatsApp via MSG91 — requires AuthKey + IntegratedNumber in appsettings.json");
}

// 8. Webhook (v0.4.0 — HMAC-SHA256 + SSRF guard + dynamic override)
app.MapPost("/notify/webhook", async (WebhookRequest req, INotifyService notify) =>
{
    var ctx = new NotifyContext
    {
        Channels = { ["webhook"] = new NotificationPayload { Body = req.Body } }
    };
    if (!string.IsNullOrWhiteSpace(req.Url) ||
        !string.IsNullOrWhiteSpace(req.SigningSecret) ||
        !string.IsNullOrWhiteSpace(req.DeliveryId))
    {
        var props = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(req.DeliveryId))
            props["delivery_id"] = req.DeliveryId;

        ctx.ChannelOverrides = new Dictionary<string, NotificationChannelOverride>
        {
            ["webhook"] = new NotificationChannelOverride
            {
                Destination = req.Url,
                Credential = req.SigningSecret,
                Properties = props.Count > 0 ? props : null
            }
        };
    }

    var result = await notify.TriggerAsync("webhook.event", ctx);
    return Results.Ok(Summarize(result));
})
.WithTags("v0.4.0")
.WithSummary("Outbound webhook with optional dynamic URL, HMAC signing secret, and delivery_id");

// 9. Google Chat (v0.4.0 — incoming webhook + threadKey + dynamic override)
app.MapPost("/notify/googlechat", async (GoogleChatRequest req, INotifyService notify) =>
{
    var ctx = new NotifyContext
    {
        Channels = { ["googlechat"] = new NotificationPayload { Subject = req.Subject, Body = req.Body } }
    };
    if (!string.IsNullOrWhiteSpace(req.WebhookUrl) || !string.IsNullOrWhiteSpace(req.ThreadKey))
    {
        var props = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(req.ThreadKey))
            props["threadKey"] = req.ThreadKey;

        ctx.ChannelOverrides = new Dictionary<string, NotificationChannelOverride>
        {
            ["googlechat"] = new NotificationChannelOverride
            {
                Destination = req.WebhookUrl,
                Properties = props.Count > 0 ? props : null
            }
        };
    }

    var result = await notify.TriggerAsync("googlechat.alert", ctx);
    return Results.Ok(Summarize(result));
})
.WithTags("v0.4.0")
.WithSummary("Google Chat incoming webhook with optional dynamic URL and threadKey");

// 10. PagerDuty (v0.4.0 — Events API v2 + dynamic override)
app.MapPost("/notify/pagerduty", async (PagerDutyRequest req, INotifyService notify) =>
{
    var ctx = new NotifyContext
    {
        Channels = { ["pagerduty"] = new NotificationPayload { Subject = req.Subject, Body = req.Body } }
    };
    if (!string.IsNullOrWhiteSpace(req.RoutingKey) ||
        !string.IsNullOrWhiteSpace(req.EventAction) ||
        !string.IsNullOrWhiteSpace(req.Severity) ||
        !string.IsNullOrWhiteSpace(req.DedupKey))
    {
        var props = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(req.EventAction)) props["event_action"] = req.EventAction;
        if (!string.IsNullOrWhiteSpace(req.Severity)) props["severity"] = req.Severity;
        if (!string.IsNullOrWhiteSpace(req.DedupKey)) props["dedup_key"] = req.DedupKey;

        ctx.ChannelOverrides = new Dictionary<string, NotificationChannelOverride>
        {
            ["pagerduty"] = new NotificationChannelOverride
            {
                Credential = req.RoutingKey,
                Properties = props.Count > 0 ? props : null
            }
        };
    }

    var result = await notify.TriggerAsync("pagerduty.incident", ctx);
    return Results.Ok(Summarize(result));
})
.WithTags("v0.4.0")
.WithSummary("PagerDuty Events API v2 (trigger/acknowledge/resolve)");

// 11. ntfy (v0.4.0 — ntfy.sh or self-hosted + dynamic override)
app.MapPost("/notify/ntfy", async (NtfyRequest req, INotifyService notify) =>
{
    var ctx = new NotifyContext
    {
        Channels = { ["ntfy"] = new NotificationPayload { Subject = req.Subject, Body = req.Body } }
    };
    if (!string.IsNullOrWhiteSpace(req.Destination) ||
        !string.IsNullOrWhiteSpace(req.Priority) ||
        !string.IsNullOrWhiteSpace(req.Tags) ||
        !string.IsNullOrWhiteSpace(req.Click) ||
        req.Markdown.HasValue)
    {
        var props = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(req.Priority)) props["priority"] = req.Priority;
        if (!string.IsNullOrWhiteSpace(req.Tags)) props["tags"] = req.Tags;
        if (!string.IsNullOrWhiteSpace(req.Click)) props["click"] = req.Click;
        if (req.Markdown.HasValue) props["markdown"] = req.Markdown.Value ? "true" : "false";

        ctx.ChannelOverrides = new Dictionary<string, NotificationChannelOverride>
        {
            ["ntfy"] = new NotificationChannelOverride
            {
                Destination = req.Destination,
                Properties = props.Count > 0 ? props : null
            }
        };
    }

    var result = await notify.TriggerAsync("ntfy.push", ctx);
    return Results.Ok(Summarize(result));
})
.WithTags("v0.4.0")
.WithSummary("ntfy push notification (topic name or full URL)");

// 12. Pushover (v0.4.0 — Messages API + dynamic override)
app.MapPost("/notify/pushover", async (PushoverRequest req, INotifyService notify) =>
{
    var ctx = new NotifyContext
    {
        Channels = { ["pushover"] = new NotificationPayload { To = req.UserKey ?? string.Empty, Subject = req.Subject, Body = req.Body } }
    };
    if (!string.IsNullOrWhiteSpace(req.Token) ||
        !string.IsNullOrWhiteSpace(req.UserKey) ||
        req.Priority.HasValue)
    {
        var props = new Dictionary<string, string>();
        if (req.Priority.HasValue) props["priority"] = req.Priority.Value.ToString();

        ctx.ChannelOverrides = new Dictionary<string, NotificationChannelOverride>
        {
            ["pushover"] = new NotificationChannelOverride
            {
                Destination = req.UserKey,
                Credential = req.Token,
                Properties = props.Count > 0 ? props : null
            }
        };
    }

    var result = await notify.TriggerAsync("pushover.alert", ctx);
    return Results.Ok(Summarize(result));
})
.WithTags("v0.4.0")
.WithSummary("Pushover Messages API notification");

// 13. OpenTelemetry spans snapshot
app.MapGet("/notify/telemetry", () =>
{
    tracerProvider.ForceFlush();
    object[] spans;
    lock (spanLock)
    {
        spans = exportedSpans
            .TakeLast(50)
            .Select(a => (object)new
            {
                a.DisplayName,
                Channel = a.GetTagItem("notify.channel"),
                Provider = a.GetTagItem("notify.provider"),
                EventName = a.GetTagItem("notify.event_name"),
                Success = a.GetTagItem("notify.success"),
                FailureKind = a.GetTagItem("notify.failure_kind"),
                RecipientHash = a.GetTagItem("notify.recipient_hash")
            })
            .ToArray();
    }
    return Results.Ok(spans);
})
.WithTags("v0.4.0")
.WithSummary("Recent OpenTelemetry notify.* spans captured in-memory");

Console.WriteLine();
Console.WriteLine("RecurPixel.Notify Playground running.");
Console.WriteLine($"  Swagger:          http://localhost:5100/swagger");
Console.WriteLine($"  Dashboard:        http://localhost:5100/notify-dashboard");
Console.WriteLine($"  Mailpit UI:       http://localhost:8025");
Console.WriteLine($"  MSG91 SMS:        {(hasSms ? "enabled" : "disabled (set Playground:Msg91:AuthKey)")}");
Console.WriteLine($"  MSG91 WhatsApp:   {(hasWa ? "enabled" : "disabled (set AuthKey + IntegratedNumber)")}");
Console.WriteLine();

app.Run();

// ── Response helpers ──────────────────────────────────────────────────────────
static object Summarize(TriggerResult r) => new
{
    r.EventName,
    r.AllSucceeded,
    r.AnySucceeded,
    Channels = r.ChannelResults.Select(c => new
    {
        c.Channel,
        c.Provider,
        c.Success,
        c.ProviderId,
        c.Recipient,
        c.UsedFallback,
        FailureKind = c.FailureKind?.ToString(),
        c.StatusCode,
        RetryAfterSeconds = c.RetryAfter?.TotalSeconds,
        c.Error,
        c.EventName,
        c.BulkBatchId,
        SentAt = c.SentAt.ToString("O")
    })
};

static object SummarizeBulk(BulkTriggerResult r)
{
    var batchId = r.Results
        .SelectMany(tr => tr.ChannelResults)
        .FirstOrDefault(c => c.BulkBatchId is not null)
        ?.BulkBatchId;

    return new
    {
        r.Total,
        r.SuccessCount,
        r.FailureCount,
        r.AllSucceeded,
        BulkBatchId = batchId,
        PerRecipient = r.Results.Select(tr => new
        {
            tr.UserId,
            tr.AllSucceeded,
            Channels = tr.ChannelResults.Select(c => new
            {
                c.Channel,
                c.Success,
                c.Error
            })
        })
    };
}

// ── Request types ─────────────────────────────────────────────────────────────
record SendRequest(string To, string Subject, string Body);
record BulkSendRequest(string[] Recipients, string Subject, string Body);
record PhoneRequest(string Phone, string Body);
record WebhookRequest(string Body, string? Url = null, string? SigningSecret = null, string? DeliveryId = null);
record GoogleChatRequest(string Subject, string Body, string? WebhookUrl = null, string? ThreadKey = null);
record PagerDutyRequest(string Subject, string Body, string? RoutingKey = null, string? EventAction = null, string? Severity = null, string? DedupKey = null);
record NtfyRequest(string Subject, string Body, string? Destination = null, string? Priority = null, string? Tags = null, string? Click = null, bool? Markdown = null);
record PushoverRequest(string Subject, string Body, string? Token = null, string? UserKey = null, int? Priority = null);
