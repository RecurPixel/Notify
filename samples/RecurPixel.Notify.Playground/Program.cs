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

using Microsoft.EntityFrameworkCore;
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

var hasSms = !string.IsNullOrWhiteSpace(msg91Key);
var hasWa = !string.IsNullOrWhiteSpace(msg91Key) && !string.IsNullOrWhiteSpace(msg91WaNum);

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

        // Global retry: 3 attempts, 500 ms base, exponential back-off
        options.Retry = new RetryOptions
        {
            MaxAttempts = 3,
            DelayMs = 500,
            ExponentialBackoff = true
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

        // ── OnDelivery hook ───────────────────────────────────────────────────
        // Fires once per NotifyResult — after every send attempt, success or failure.
        // The Dashboard observer also fires here (registered separately below).
        orchestrator.OnDelivery(result =>
        {
            var icon = result.Success ? "✓" : "✗";
            var fallback = result.UsedFallback ? " [FALLBACK]" : "";
            Console.WriteLine(
                $"  [Delivery {icon}]{fallback} event={result.EventName}" +
                $" channel={result.Channel}/{result.Provider}" +
                $" to={result.Recipient}" +
                (result.Success ? "" : $" ERROR: {result.Error}"));
            return Task.CompletedTask;
        });
    });

// ── Dashboard ─────────────────────────────────────────────────────────────────
// Logs every send attempt automatically via INotifyDeliveryObserver.
// No changes to AddRecurPixelNotify required.
builder.Services.AddNotifyDashboard(opts =>
{
    opts.RoutePrefix = "notify-dashboard";
    opts.PageTitle = "RecurPixel Playground V1";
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
        c.Recipient,
        c.UsedFallback,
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
