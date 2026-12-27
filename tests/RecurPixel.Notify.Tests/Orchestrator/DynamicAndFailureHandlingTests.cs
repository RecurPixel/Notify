using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RecurPixel.Notify.Diagnostics;

namespace RecurPixel.Notify.Tests.Orchestrator;

public class DynamicAndFailureHandlingTests
{
    private static (INotifyService service, List<NotifyResult> hookResults) BuildService(
        Action<OrchestratorOptions> configureOrch,
        Action<NotifyOptions>? configureNotify = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var hookResults = new List<NotifyResult>();
        var notifyOptions = new NotifyOptions
        {
            Email = new EmailOptions { Provider = "sendgrid" }
        };
        configureNotify?.Invoke(notifyOptions);

        var services = new ServiceCollection();
        services.AddSingleton(Options.Create(notifyOptions));
        services.AddLogging();
        configureServices?.Invoke(services);

        services.AddRecurPixelNotifyOrchestrator(o =>
        {
            o.OnDelivery(r => { hookResults.Add(r); return Task.CompletedTask; });
            configureOrch(o);
        });

        var svc = services.BuildServiceProvider().GetRequiredService<INotifyService>();
        return (svc, hookResults);
    }

    [Fact]
    public async Task DynamicOverride_CaseInsensitiveLookup_DispatchesToIDynamicNotificationChannel()
    {
        var dynMock = new Mock<IDynamicNotificationChannel>();
        dynMock.Setup(m => m.ChannelName).Returns("slack");
        NotificationChannelOverride? capturedOverride = null;

        dynMock.Setup(m => m.SendAsync(
                It.IsAny<NotificationPayload>(),
                It.IsAny<NotificationChannelOverride>(),
                It.IsAny<CancellationToken>()))
            .Callback<NotificationPayload, NotificationChannelOverride, CancellationToken>((_, ov, _) => capturedOverride = ov)
            .ReturnsAsync(new NotifyResult { Success = true, Channel = "slack", Provider = "slack", SentAt = DateTime.UtcNow });

        var (svc, _) = BuildService(
            o => o.DefineEvent("alert.fired", e => e.UseChannels("slack")),
            configureServices: s => s.AddKeyedSingleton<INotificationChannel>("slack:default", (_, _) => dynMock.Object));

        var ctx = new NotifyContext
        {
            User = new NotifyUser { UserId = "u1" },
            Channels = new() { ["slack"] = new() { To = "#ops", Body = "Disk full" } },
            ChannelOverrides = new()
            {
                ["Slack"] = new NotificationChannelOverride { Destination = "https://hooks.slack.com/services/T/B/X" }
            }
        };

        var result = await svc.TriggerAsync("alert.fired", ctx);

        Assert.True(result.AllSucceeded);
        Assert.NotNull(capturedOverride);
        Assert.Equal("https://hooks.slack.com/services/T/B/X", capturedOverride!.Destination);
        dynMock.Verify(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DynamicOverride_NonDynamicAdapter_FailsClosedWithoutCallingStaticSend()
    {
        var staticOnlyMock = new Mock<INotificationChannel>();
        staticOnlyMock.Setup(m => m.ChannelName).Returns("email");

        var (svc, _) = BuildService(
            o => o.DefineEvent("alert.fired", e => e.UseChannels("email").WithRetry(3, delayMs: 0)),
            configureServices: s => s.AddKeyedSingleton<INotificationChannel>("email:sendgrid", (_, _) => staticOnlyMock.Object));

        var ctx = new NotifyContext
        {
            User = new NotifyUser { UserId = "u1" },
            Channels = new() { ["email"] = new() { To = "a@b.com", Body = "Hi" } },
            ChannelOverrides = new()
            {
                ["email"] = new NotificationChannelOverride { Destination = "other@b.com" }
            }
        };

        var result = await svc.TriggerAsync("alert.fired", ctx);

        Assert.False(result.AllSucceeded);
        Assert.Single(result.ChannelResults);
        Assert.Equal(FailureKind.InvalidPayload, result.ChannelResults[0].FailureKind);
        staticOnlyMock.Verify(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(FailureKind.Terminal, 404)]
    [InlineData(FailureKind.InvalidPayload, 400)]
    public async Task StructuredFailure_TerminalOrInvalidPayload_ShortCircuitsRetriesAndAdvancesFallback(
        FailureKind kind,
        int statusCode)
    {
        var primaryMock = new Mock<IDynamicNotificationChannel>();
        primaryMock.Setup(m => m.ChannelName).Returns("slack");
        primaryMock.Setup(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<NotificationChannelOverride>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotifyResult
            {
                Success = false,
                Channel = "slack",
                Provider = "slack",
                FailureKind = kind,
                StatusCode = statusCode,
                Error = $"HTTP {statusCode}",
                SentAt = DateTime.UtcNow
            });

        var fallbackMock = new Mock<IDynamicNotificationChannel>();
        fallbackMock.Setup(m => m.ChannelName).Returns("discord");
        NotificationChannelOverride? fallbackOverride = null;
        fallbackMock.Setup(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<NotificationChannelOverride>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationPayload, NotificationChannelOverride, CancellationToken>((_, ov, _) => fallbackOverride = ov)
            .ReturnsAsync(new NotifyResult { Success = true, Channel = "discord", Provider = "discord", SentAt = DateTime.UtcNow });

        var (svc, hook) = BuildService(
            o => o.DefineEvent("alert.fired", e => e
                .UseChannels("slack")
                .WithFallback("discord")
                .WithRetry(maxAttempts: 5, delayMs: 5000)),
            configureServices: s =>
            {
                s.AddKeyedSingleton<INotificationChannel>("slack:default", (_, _) => primaryMock.Object);
                s.AddKeyedSingleton<INotificationChannel>("discord:default", (_, _) => fallbackMock.Object);
            });

        var ctx = new NotifyContext
        {
            User = new NotifyUser { UserId = "u1" },
            Channels = new()
            {
                ["slack"] = new() { To = "#a", Body = "msg" },
                ["discord"] = new() { To = "#b", Body = "msg" }
            },
            ChannelOverrides = new()
            {
                ["slack"] = new() { Destination = "https://hooks.slack.com/services/1" },
                ["discord"] = new() { Destination = "https://discord.com/api/webhooks/2" }
            }
        };

        var result = await svc.TriggerAsync("alert.fired", ctx);

        Assert.True(result.AnySucceeded);
        // Primary short-circuited after 1 attempt (not 5!)
        primaryMock.Verify(
            m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<NotificationChannelOverride>(), It.IsAny<CancellationToken>()),
            Times.Once);
        // Fallback received its override AND had EventName stamped before OnDelivery hook
        Assert.NotNull(fallbackOverride);
        Assert.Equal("https://discord.com/api/webhooks/2", fallbackOverride!.Destination);
        Assert.Equal(2, hook.Count);
        Assert.Equal("alert.fired", hook[1].EventName);
        Assert.True(hook[1].UsedFallback);
    }

    [Fact]
    public async Task StructuredFailure_RateLimitedExceedingMaxDelay_ShortCircuitsAndPreservesRetryAfter()
    {
        var slackMock = new Mock<INotificationChannel>();
        slackMock.Setup(m => m.ChannelName).Returns("slack");
        slackMock.Setup(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotifyResult
            {
                Success = false,
                Channel = "slack",
                Provider = "slack",
                FailureKind = FailureKind.RateLimited,
                StatusCode = 429,
                RetryAfter = TimeSpan.FromHours(1),
                Error = "429 Too Many Requests",
                SentAt = DateTime.UtcNow
            });

        var (svc, _) = BuildService(
            o => o.DefineEvent("alert", e => e.UseChannels("slack")),
            configureNotify: n => n.Retry = new RetryOptions { MaxAttempts = 4, DelayMs = 10, MaxDelayMs = 200 },
            configureServices: s => s.AddKeyedSingleton<INotificationChannel>("slack:default", (_, _) => slackMock.Object));

        var result = await svc.TriggerAsync("alert", new NotifyContext
        {
            Channels = new() { ["slack"] = new() { To = "#a", Body = "hi" } }
        });

        Assert.False(result.AllSucceeded);
        Assert.Equal(TimeSpan.FromHours(1), result.ChannelResults[0].RetryAfter);
        slackMock.Verify(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WebhookRetries_PreserveGeneratedDeliveryIdAcrossAttempts()
    {
        var seenDeliveryIds = new List<string?>();
        var attempt = 0;

        var webhookMock = new Mock<IDynamicNotificationChannel>();
        webhookMock.Setup(m => m.ChannelName).Returns("webhook");
        webhookMock.Setup(m => m.SendAsync(
                It.IsAny<NotificationPayload>(),
                It.IsAny<NotificationChannelOverride>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((NotificationPayload _, NotificationChannelOverride ov, CancellationToken _) =>
            {
                seenDeliveryIds.Add(ov.Properties?["delivery_id"]);
                attempt++;
                return new NotifyResult
                {
                    Success = attempt >= 2,
                    Channel = "webhook",
                    Provider = "webhook",
                    FailureKind = attempt < 2 ? FailureKind.Transient : null,
                    StatusCode = attempt < 2 ? 503 : 200,
                    SentAt = DateTime.UtcNow
                };
            });

        var (svc, _) = BuildService(
            o => o.DefineEvent("hook.event", e => e.UseChannels("webhook").WithRetry(3, delayMs: 0)),
            configureServices: s => s.AddKeyedSingleton<INotificationChannel>("webhook:default", (_, _) => webhookMock.Object));

        var result = await svc.TriggerAsync("hook.event", new NotifyContext
        {
            Channels = new() { ["webhook"] = new() { Body = "{}" } },
            ChannelOverrides = new() { ["webhook"] = new() { Destination = "https://example.com/hook" } }
        });

        Assert.True(result.AllSucceeded);
        Assert.Equal(2, seenDeliveryIds.Count);
        Assert.False(string.IsNullOrWhiteSpace(seenDeliveryIds[0]));
        Assert.Equal(seenDeliveryIds[0], seenDeliveryIds[1]);
    }

    [Fact]
    public async Task RoutingChannel_ImplementsIDynamicNotificationChannel()
    {
        var dynMock = new Mock<IDynamicNotificationChannel>();
        dynMock.Setup(m => m.ChannelName).Returns("slack");
        dynMock.Setup(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<NotificationChannelOverride>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotifyResult { Success = true, Channel = "slack", Provider = "slack", SentAt = DateTime.UtcNow });

        var (svc, _) = BuildService(
            _ => { },
            configureServices: s => s.AddKeyedSingleton<INotificationChannel>("slack:default", (_, _) => dynMock.Object));

        var dynamicSlack = Assert.IsAssignableFrom<IDynamicNotificationChannel>(svc.Slack);
        var res = await dynamicSlack.SendAsync(
            new NotificationPayload { Body = "hi" },
            new NotificationChannelOverride { Destination = "https://hooks.slack.com/services/1" });

        Assert.True(res.Success);
    }

    [Fact]
    public async Task Telemetry_EmitsActivityWithHashedRecipientAndZeroRawPii()
    {
        const string rawRecipient = "sensitive-user@example.com";
        var uniqueEvent = $"user.welcome.{Guid.NewGuid():N}";
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == NotifyDiagnostics.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Add(activity)
        };
        ActivitySource.AddActivityListener(activityListener);

        var metricTags = new System.Collections.Concurrent.ConcurrentBag<KeyValuePair<string, object?>>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == NotifyDiagnostics.MeterName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var t in tags) metricTags.Add(t);
        });
        meterListener.Start();

        var emailMock = new Mock<INotificationChannel>();
        emailMock.Setup(m => m.ChannelName).Returns("email");
        emailMock.Setup(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotifyResult { Success = true, Channel = "email", Provider = "sendgrid", SentAt = DateTime.UtcNow });

        var (svc, _) = BuildService(
            o => o.DefineEvent(uniqueEvent, e => e.UseChannels("email")),
            configureServices: s => s.AddKeyedSingleton<INotificationChannel>("email:sendgrid", (_, _) => emailMock.Object));

        await svc.TriggerAsync(uniqueEvent, new NotifyContext
        {
            User = new NotifyUser { UserId = "u1", Email = rawRecipient },
            Channels = new() { ["email"] = new() { To = rawRecipient, Body = "Welcome" } }
        });

        var span = Assert.Single(activities, a => Equals(a.GetTagItem("notify.event_name"), uniqueEvent));
        Assert.Equal("email", span.GetTagItem("notify.channel"));
        Assert.Equal("sendgrid", span.GetTagItem("notify.provider"));
        Assert.Equal(uniqueEvent, span.GetTagItem("notify.event_name"));
        Assert.Equal(true, span.GetTagItem("notify.success"));

        var hash = span.GetTagItem("notify.recipient_hash") as string;
        Assert.NotNull(hash);
        Assert.Equal(8, hash!.Length);
        Assert.DoesNotContain(span.TagObjects, t => t.Value?.ToString()?.Contains(rawRecipient) == true);
        Assert.DoesNotContain(metricTags, t => t.Key == "notify.recipient_hash" || t.Value?.ToString()?.Contains(rawRecipient) == true);
    }

    [Fact]
    public async Task Telemetry_CrossChannelFallback_RecordsUsedFallbackTrue()
    {
        var uniqueEvent = $"fallback.otel.{Guid.NewGuid():N}";
        var activities = new System.Collections.Concurrent.ConcurrentBag<Activity>();

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == NotifyDiagnostics.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Add(activity)
        };
        ActivitySource.AddActivityListener(activityListener);

        var primaryMock = new Mock<INotificationChannel>();
        primaryMock.Setup(m => m.ChannelName).Returns("slack");
        primaryMock.Setup(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotifyResult { Success = false, Channel = "slack", Provider = "slack", FailureKind = FailureKind.Terminal, SentAt = DateTime.UtcNow });

        var fallbackMock = new Mock<INotificationChannel>();
        fallbackMock.Setup(m => m.ChannelName).Returns("discord");
        fallbackMock.Setup(m => m.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotifyResult { Success = true, Channel = "discord", Provider = "discord", SentAt = DateTime.UtcNow });

        var (svc, _) = BuildService(
            o => o.DefineEvent(uniqueEvent, e => e.UseChannels("slack").WithFallback("discord")),
            configureServices: s =>
            {
                s.AddKeyedSingleton<INotificationChannel>("slack:default", (_, _) => primaryMock.Object);
                s.AddKeyedSingleton<INotificationChannel>("discord:default", (_, _) => fallbackMock.Object);
            });

        var res = await svc.TriggerAsync(uniqueEvent, new NotifyContext
        {
            Channels = new()
            {
                ["slack"] = new() { To = "#a", Body = "x" },
                ["discord"] = new() { To = "#b", Body = "x" }
            }
        });

        Assert.True(res.AnySucceeded);
        var fallbackSpan = Assert.Single(activities, a =>
            Equals(a.GetTagItem("notify.event_name"), uniqueEvent) &&
            Equals(a.GetTagItem("notify.channel"), "discord"));
        Assert.Equal(true, fallbackSpan.GetTagItem("notify.used_fallback"));
    }

    [Fact]
    public void OpenTelemetryExtensions_WireActivitySourceAndMeter()
    {
        var tracerMock = new Mock<TracerProviderBuilder>();
        tracerMock.Setup(b => b.AddSource(NotifyDiagnostics.ActivitySourceName)).Returns(tracerMock.Object);
        tracerMock.Object.AddRecurPixelNotifyInstrumentation();
        tracerMock.Verify(b => b.AddSource(NotifyDiagnostics.ActivitySourceName), Times.Once);

        var meterMock = new Mock<MeterProviderBuilder>();
        meterMock.Setup(b => b.AddMeter(NotifyDiagnostics.MeterName)).Returns(meterMock.Object);
        meterMock.Object.AddRecurPixelNotifyInstrumentation();
        meterMock.Verify(b => b.AddMeter(NotifyDiagnostics.MeterName), Times.Once);
    }
}
