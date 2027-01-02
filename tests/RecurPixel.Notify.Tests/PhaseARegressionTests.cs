using System.Net.Http;
using System.Security.Claims;
using System.Text;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RecurPixel.Notify.Dashboard;
using RecurPixel.Notify.Email.AzureCommEmail;
using RecurPixel.Notify.Push.Fcm;
using RecurPixel.Notify.Sms.AzureCommSms;

namespace RecurPixel.Notify.Tests;

public sealed class PhaseARegressionTests
{
    private static (IHttpClientFactory Factory, List<(HttpMethod Method, string Url, string Body, string? Auth)> Requests)
        CreateCapturingFactory(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var requests = new List<(HttpMethod, string, string, string?)>();
        var handler = new Mock<HttpMessageHandler>();
        handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                var body = req.Content is not null
                    ? req.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                    : string.Empty;
                lock (requests)
                {
                    requests.Add((req.Method, req.RequestUri?.ToString() ?? string.Empty, body, req.Headers.Authorization?.ToString()));
                }
                return responder(req);
            });

        var client = new HttpClient(handler.Object);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(client);
        return (factory.Object, requests);
    }

    // ── FCM DI & bulk non-leakage ────────────────────────────────────────────

    [Fact]
    public void FcmRegistrar_ResolvesChannelFromDI_WithoutMissingFirebaseMessaging()
    {
        if (FirebaseApp.DefaultInstance is null)
            FirebaseApp.Create(new AppOptions { Credential = GoogleCredential.FromAccessToken("test-only") });

        var services = new ServiceCollection();
        services.AddLogging();
        new FcmRegistrar().Register(services, new NotifyOptions
        {
            Push = new PushOptions
            {
                Fcm = new FcmOptions { ServiceAccountJson = "test-only" }
            }
        });

        using var sp = services.BuildServiceProvider();
        var channel = sp.GetKeyedService<INotificationChannel>("push:fcm");
        Assert.NotNull(channel);
        Assert.IsType<FcmChannel>(channel);
    }

    [Fact]
    public async Task FcmChannel_DistinctBodies_UsesSendEachAsync_NotMulticast()
    {
        var mockClient = new Mock<IFcmMessagingClient>();
        mockClient
            .Setup(c => c.SendEachAsync(It.IsAny<IReadOnlyList<NotificationPayload>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new FcmSendResponse { IsSuccess = true, MessageId = "m1" },
                new FcmSendResponse { IsSuccess = true, MessageId = "m2" }
            });

        var channel = new FcmChannel(
            Options.Create(new FcmOptions { ProjectId = "p", ServiceAccountJson = "{}" }),
            mockClient.Object,
            NullLogger<FcmChannel>.Instance);

        var result = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "tok-1", Subject = "A", Body = "Body A" },
            new NotificationPayload { To = "tok-2", Subject = "B", Body = "Body B" }
        });

        Assert.True(result.AllSucceeded);
        mockClient.Verify(c => c.SendEachAsync(It.Is<IReadOnlyList<NotificationPayload>>(l => l.Count == 2), It.IsAny<CancellationToken>()), Times.Once);
        mockClient.Verify(c => c.SendMulticastAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FcmChannel_UniformBodies_UsesMulticast()
    {
        var mockClient = new Mock<IFcmMessagingClient>();
        mockClient
            .Setup(c => c.SendMulticastAsync(It.IsAny<IReadOnlyList<string>>(), "Same", "Hello", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new FcmSendResponse { IsSuccess = true, MessageId = "m1" },
                new FcmSendResponse { IsSuccess = true, MessageId = "m2" }
            });

        var channel = new FcmChannel(
            Options.Create(new FcmOptions { ProjectId = "p", ServiceAccountJson = "{}" }),
            mockClient.Object,
            NullLogger<FcmChannel>.Instance);

        var result = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "tok-1", Subject = "Same", Body = "Hello" },
            new NotificationPayload { To = "tok-2", Subject = "Same", Body = "Hello" }
        });

        Assert.True(result.AllSucceeded);
        mockClient.Verify(c => c.SendMulticastAsync(It.IsAny<IReadOnlyList<string>>(), "Same", "Hello", It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Bulk distinct-body non-leakage ───────────────────────────────────────

    [Fact]
    public async Task SendGridChannel_DistinctBodies_SendsIndividually()
    {
        var (factory, requests) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.Accepted));

        var channel = new SendGridChannel(
            Options.Create(new SendGridOptions { ApiKey = "SG.test", FromEmail = "from@example.com" }),
            factory,
            NullLogger<SendGridChannel>.Instance);

        var result = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "a@example.com", Subject = "S1", Body = "Body 1" },
            new NotificationPayload { To = "b@example.com", Subject = "S2", Body = "Body 2" }
        });

        Assert.True(result.AllSucceeded);
        Assert.Equal(2, requests.Count);
        Assert.Contains(requests, r => r.Body.Contains("Body 1") && !r.Body.Contains("Body 2"));
        Assert.Contains(requests, r => r.Body.Contains("Body 2") && !r.Body.Contains("Body 1"));
    }

    [Fact]
    public async Task MailgunChannel_DistinctBodies_SendsIndividually()
    {
        var (factory, requests) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"<msg@example.com>","message":"Queued."}""", Encoding.UTF8, "application/json")
            });

        var channel = new MailgunChannel(
            Options.Create(new MailgunOptions { ApiKey = "mg-key", Domain = "mg.example.com", FromEmail = "from@example.com" }),
            factory,
            NullLogger<MailgunChannel>.Instance);

        var result = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "a@example.com", Subject = "S1", Body = "FirstBody" },
            new NotificationPayload { To = "b@example.com", Subject = "S2", Body = "SecondBody" }
        });

        Assert.True(result.AllSucceeded);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task SinchChannel_DistinctBodies_SendsIndividually()
    {
        var (factory, requests) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("""{"id":"batch-1"}""", Encoding.UTF8, "application/json")
            });

        var channel = new SinchChannel(
            Options.Create(new SinchOptions { ServicePlanId = "sp-1", ApiToken = "tok-1", FromNumber = "+15550001111" }),
            factory,
            NullLogger<SinchChannel>.Instance);

        var result = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "+15550002222", Body = "Msg A" },
            new NotificationPayload { To = "+15550003333", Body = "Msg B" }
        });

        Assert.True(result.AllSucceeded);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task OneSignalChannel_DistinctBodies_SendsIndividually()
    {
        var (factory, requests) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"os-1"}""", Encoding.UTF8, "application/json")
            });

        var channel = new OneSignalChannel(
            Options.Create(new OneSignalOptions { AppId = "app-1", ApiKey = "key-1" }),
            factory,
            NullLogger<OneSignalChannel>.Instance);

        var result = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "u1", Body = "Body One" },
            new NotificationPayload { To = "u2", Body = "Body Two" }
        });

        Assert.True(result.AllSucceeded);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task AzureCommSmsChannel_DistinctBodies_SendsIndividually()
    {
        var client = new Mock<IAzureCommSmsClient>();
        client.Setup(c => c.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string to, string _, CancellationToken _) => new AcsSmsResult(to, "m-" + to, true, 202, null));

        var channel = new AzureCommSmsChannel(
            Options.Create(new AzureCommSmsOptions { ConnectionString = "endpoint=https://x/;accesskey=secret", FromNumber = "+15550001111" }),
            client.Object,
            NullLogger<AzureCommSmsChannel>.Instance);

        var result = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "+15550001", Body = "One" },
            new NotificationPayload { To = "+15550002", Body = "Two" }
        });

        Assert.True(result.AllSucceeded);
        client.Verify(c => c.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        client.Verify(c => c.SendBulkAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── VonageWhatsApp v1 flat schema & endpoint toggle ──────────────────────

    [Fact]
    public async Task VonageWhatsApp_UsesProductionEndpointAndFlatSchema_AndSupportsSandbox()
    {
        var (factory, requests) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent("""{"message_uuid":"uuid-1"}""", Encoding.UTF8, "application/json")
            });

        var prodChannel = new VonageWhatsAppChannel(
            Options.Create(new VonageWhatsAppOptions { ApiKey = "k", ApiSecret = "s", FromNumber = "14155550100" }),
            factory,
            NullLogger<VonageWhatsAppChannel>.Instance);
        var r1 = await prodChannel.SendAsync(new NotificationPayload { To = "14155550199", Body = "Hi" });
        Assert.True(r1.Success);
        Assert.Equal("https://api.nexmo.com/v1/messages", requests[0].Url);
        using var doc = JsonDocument.Parse(requests[0].Body);
        Assert.Equal("text", doc.RootElement.GetProperty("message_type").GetString());
        Assert.Equal("Hi", doc.RootElement.GetProperty("text").GetString());

        var sandboxChannel = new VonageWhatsAppChannel(
            Options.Create(new VonageWhatsAppOptions { ApiKey = "k", ApiSecret = "s", FromNumber = "14155550100", UseSandbox = true }),
            factory,
            NullLogger<VonageWhatsAppChannel>.Instance);
        var r2 = await sandboxChannel.SendAsync(new NotificationPayload { To = "14155550199", Body = "Hi" });
        Assert.True(r2.Success);
        Assert.Contains("messages-sandbox.nexmo.com", requests[1].Url);
    }

    // ── AwsSns omits empty SenderID ──────────────────────────────────────────

    [Fact]
    public async Task AwsSns_OmitsSenderIdAttribute_WhenUnset()
    {
        PublishRequest? captured = null;
        var sns = new Mock<IAmazonSimpleNotificationService>();
        sns.Setup(s => s.PublishAsync(It.IsAny<PublishRequest>(), It.IsAny<CancellationToken>()))
            .Callback<PublishRequest, CancellationToken>((r, _) => captured = r)
            .ReturnsAsync(new PublishResponse { MessageId = "sns-1" });

        var channel = new AwsSnsChannel(
            Options.Create(new AwsSnsOptions { AccessKey = "ak", SecretKey = "sk", Region = "us-east-1", SenderId = null }),
            sns.Object,
            NullLogger<AwsSnsChannel>.Instance);

        var result = await channel.SendAsync(new NotificationPayload { To = "+15550001234", Body = "Test" });
        Assert.True(result.Success);
        Assert.NotNull(captured);
        Assert.DoesNotContain("AWS.SNS.SMS.SenderID", captured!.MessageAttributes.Keys);
    }

    // ── Twilio isolated client + ApiException classification/redaction ───────

    [Fact]
    public async Task TwilioSms_UsesHttpClientFactory_AndRedactsCredentialsOnApiError()
    {
        const string sid = "AC_SECRET_SID";
        const string token = "SECRET_AUTH_TOKEN";
        var (factory, requests) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent($$"""{"code":20003,"message":"Auth failed for {{sid}} {{token}}","status":401}""", Encoding.UTF8, "application/json")
            });

        var optionsMock = new Mock<IOptionsMonitor<TwilioOptions>>();
        optionsMock.Setup(o => o.Get(TwilioSmsRegistrar.OptionsName))
            .Returns(new TwilioOptions { AccountSid = sid, AuthToken = token, FromNumber = "+15550001111" });

        var channel = new TwilioSmsChannel(optionsMock.Object, factory, NullLogger<TwilioSmsChannel>.Instance);
        var result = await channel.SendAsync(new NotificationPayload { To = "+15550002222", Body = "Hi" });

        Assert.False(result.Success);
        Assert.Single(requests);
        Assert.Equal(FailureKind.Terminal, result.FailureKind);
        Assert.Equal(401, result.StatusCode);
        Assert.DoesNotContain(sid, result.Error);
        Assert.DoesNotContain(token, result.Error);
    }

    // ── Facebook Bearer header + messaging_type + ApiVersion ─────────────────

    [Fact]
    public async Task Facebook_SendsBearerHeader_MessagingType_AndConfiguredApiVersion()
    {
        const string token = "fb-page-secret-token";
        var (factory, requests) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"message_id":"mid.123"}""", Encoding.UTF8, "application/json")
            });

        var channel = new FacebookChannel(
            Options.Create(new FacebookOptions { PageAccessToken = token }),
            factory,
            NullLogger<FacebookChannel>.Instance);

        var result = await channel.SendAsync(new NotificationPayload { To = "psid-1", Body = "Hello" });
        Assert.True(result.Success);
        Assert.Single(requests);
        Assert.Contains("/v25.0/me/messages", requests[0].Url);
        Assert.DoesNotContain("access_token", requests[0].Url);
        Assert.Equal($"Bearer {token}", requests[0].Auth);
        using var doc = JsonDocument.Parse(requests[0].Body);
        Assert.Equal("UPDATE", doc.RootElement.GetProperty("messaging_type").GetString());
    }

    // ── HTTP 200 body error checks (OneSignal, Expo, Postmark) ───────────────

    [Fact]
    public async Task OneSignal_Http200WithErrors_ReturnsFailure()
    {
        var (factory, _) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"","errors":["All included players are not subscribed"]}""", Encoding.UTF8, "application/json")
            });

        var channel = new OneSignalChannel(
            Options.Create(new OneSignalOptions { AppId = "a", ApiKey = "k" }),
            factory,
            NullLogger<OneSignalChannel>.Instance);

        var result = await channel.SendAsync(new NotificationPayload { To = "u1", Body = "Hi" });
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Expo_Http200WithTopLevelErrors_ReturnsFailure()
    {
        var (factory, _) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"errors":[{"code":"PUSH_TOO_MANY_EXPERIENCE_IDS","message":"mismatch"}]}""", Encoding.UTF8, "application/json")
            });

        var channel = new ExpoChannel(
            Options.Create(new ExpoOptions()),
            factory,
            NullLogger<ExpoChannel>.Instance);

        var result = await channel.SendAsync(new NotificationPayload { To = "ExponentPushToken[abc]", Body = "Hi" });
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Postmark_Http200WithNonZeroErrorCode_ReturnsFailure()
    {
        var (factory, _) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ErrorCode":406,"Message":"Inactive recipient"}""", Encoding.UTF8, "application/json")
            });

        var channel = new PostmarkChannel(
            Options.Create(new PostmarkOptions { ApiKey = "pm-secret", FromEmail = "from@example.com" }),
            factory,
            NullLogger<PostmarkChannel>.Instance);

        var result = await channel.SendAsync(new NotificationPayload { To = "bad@example.com", Subject = "S", Body = "B" });
        Assert.False(result.Success);
        Assert.Equal(FailureKind.InvalidPayload, result.FailureKind);
    }

    // ── AzureCommEmail bare sender ───────────────────────────────────────────

    [Fact]
    public async Task AzureCommEmail_UsesBareFromEmail_EvenWhenFromNameSet()
    {
        string? capturedSender = null;
        var client = new Mock<IAzureCommEmailClient>();
        client.Setup(c => c.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, string?, string?, CancellationToken>((s, _, _, _, _, _) => capturedSender = s)
            .ReturnsAsync("acs-msg-1");

        var channel = new AzureCommEmailChannel(
            Options.Create(new AzureCommEmailOptions
            {
                ConnectionString = "endpoint=https://x/;accesskey=k",
                FromEmail = "noreply@example.com",
                FromName = "My App"
            }),
            client.Object,
            NullLogger<AzureCommEmailChannel>.Instance);

        var result = await channel.SendAsync(new NotificationPayload { To = "to@example.com", Subject = "Hi", Body = "Hello" });
        Assert.True(result.Success);
        Assert.Equal("noreply@example.com", capturedSender);
    }

    // ── Mattermost & RocketChat SSRF + redaction ─────────────────────────────

    [Fact]
    public async Task Mattermost_DynamicOverride_BlocksLoopback_AndRedactsUrl()
    {
        var (factory, _) = CreateCapturingFactory(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var channel = new MattermostChannel(
            Options.Create(new MattermostOptions { AllowDynamicOverrides = true }),
            factory,
            NullLogger<MattermostChannel>.Instance);

        var secretUrl = "https://127.0.0.1/hooks/secret-token-123";
        var result = await channel.SendAsync(
            new NotificationPayload { To = "ch", Body = "Alert" },
            new NotificationChannelOverride { Destination = secretUrl });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.Terminal, result.FailureKind);
        Assert.DoesNotContain(secretUrl, result.Error);
    }

    [Fact]
    public async Task RocketChat_DynamicOverride_BlocksLoopback_AndRedactsUrl()
    {
        var (factory, _) = CreateCapturingFactory(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var channel = new RocketChatChannel(
            Options.Create(new RocketChatOptions { AllowDynamicOverrides = true }),
            factory,
            NullLogger<RocketChatChannel>.Instance);

        var secretUrl = "https://127.0.0.1/hooks/rc-secret-456";
        var result = await channel.SendAsync(
            new NotificationPayload { To = "ch", Body = "Alert" },
            new NotificationChannelOverride { Destination = secretUrl });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.Terminal, result.FailureKind);
        Assert.DoesNotContain(secretUrl, result.Error);
    }

    // ── Orchestrator parallel dispatch + fallback condition + metadata strip ──

    [Fact]
    public async Task NotifyService_DispatchesChannelsInParallel_PreservesOrder_StripsSensitiveMetadata_AndHonorsFallbackCondition()
    {
        var bothStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startedCount = 0;

        var emailAdapter = new Mock<INotificationChannel>();
        emailAdapter.SetupGet(c => c.ChannelName).Returns("email");
        emailAdapter.Setup(c => c.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()))
            .Returns(async (NotificationPayload _, CancellationToken ct) =>
            {
                if (Interlocked.Increment(ref startedCount) == 2)
                    bothStarted.TrySetResult(true);
                await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return new NotifyResult { Success = false, Channel = "email", Provider = "smtp", Error = "fail" };
            });

        var smsAdapter = new Mock<INotificationChannel>();
        smsAdapter.SetupGet(c => c.ChannelName).Returns("sms");
        smsAdapter.Setup(c => c.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()))
            .Returns(async (NotificationPayload _, CancellationToken ct) =>
            {
                if (Interlocked.Increment(ref startedCount) == 2)
                    bothStarted.TrySetResult(true);
                await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return new NotifyResult { Success = false, Channel = "sms", Provider = "twilio", Error = "fail" };
            });

        var slackAdapter = new Mock<INotificationChannel>();
        slackAdapter.SetupGet(c => c.ChannelName).Returns("slack");
        slackAdapter.Setup(c => c.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotifyResult { Success = true, Channel = "slack", Provider = "slack" });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKeyedSingleton("email:smtp", emailAdapter.Object);
        services.AddKeyedSingleton("sms:twilio", smsAdapter.Object);
        services.AddKeyedSingleton("slack:default", slackAdapter.Object);

        var notifyOptions = new NotifyOptions
        {
            Email = new EmailOptions { Provider = "smtp", Smtp = new SmtpOptions { Host = "h", FromEmail = "a@b.com" } },
            Sms = new SmsOptions { Provider = "twilio", Twilio = new TwilioOptions { AccountSid = "s", AuthToken = "t", FromNumber = "+1" } },
            Slack = new SlackOptions { WebhookUrl = "https://hooks.slack.com/x" }
        };
        services.AddSingleton(notifyOptions);
        services.AddRecurPixelNotifyOrchestrator(o =>
        {
            o.DefineEvent("alert", e => e
                .UseChannels("email", "sms")
                .WithCondition("slack", _ => false)
                .WithFallback("slack"));
        });

        using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var notify = scope.ServiceProvider.GetRequiredService<INotifyService>();

        var context = new NotifyContext
        {
            User = new NotifyUser { Email = "u@example.com", Phone = "+15550001" },
            Channels = new Dictionary<string, NotificationPayload>
            {
                ["email"] = new() { Body = "E" },
                ["sms"] = new() { Body = "S" },
                ["slack"] = new() { Body = "SL" }
            },
            Metadata = new Dictionary<string, object>
            {
                ["safe"] = "ok",
                ["email.bcc"] = new[] { "hidden@example.com" },
                ["email.attachments"] = new object()
            }
        };

        var result = await notify.TriggerAsync("alert", context);

        Assert.Equal(new[] { "email", "sms" }, result.ChannelResults.Select(r => r.Channel).ToArray());
        Assert.All(result.ChannelResults, r =>
        {
            Assert.NotNull(r.Metadata);
            Assert.True(r.Metadata!.ContainsKey("safe"));
            Assert.False(r.Metadata.ContainsKey("email.bcc"));
            Assert.False(r.Metadata.ContainsKey("email.attachments"));
        });
        slackAdapter.Verify(c => c.SendAsync(It.IsAny<NotificationPayload>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Dashboard observer concurrency + warning log ─────────────────────────

    [Fact]
    public async Task DashboardDeliveryObserver_SerializesConcurrentWrites_AndLogsWarningOnFailure()
    {
        var active = 0;
        var maxConcurrent = 0;
        var store = new Mock<INotificationLogStore>();
        store.Setup(s => s.AddAsync(It.IsAny<NotificationLog>(), It.IsAny<CancellationToken>()))
            .Returns(async (NotificationLog log, CancellationToken _) =>
            {
                var current = Interlocked.Increment(ref active);
                int prev;
                do { prev = maxConcurrent; }
                while (current > prev && Interlocked.CompareExchange(ref maxConcurrent, current, prev) != prev);

                await Task.Delay(25);
                Interlocked.Decrement(ref active);

                if (log.Channel == "boom")
                    throw new InvalidOperationException("DB down");
            });

        var warnings = new List<string>();
        var logger = new Mock<ILogger<DashboardDeliveryObserver>>();
        logger.Setup(l => l.Log(
            LogLevel.Warning,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback<LogLevel, EventId, object, Exception?, Delegate>((_, _, state, _, _) => warnings.Add(state.ToString()!));

        var services = new ServiceCollection();
        services.AddScoped(_ => store.Object);
        using var sp = services.BuildServiceProvider();
        using var observer = new DashboardDeliveryObserver(sp, logger.Object);

        await Task.WhenAll(
            observer.OnDeliveryAsync(new NotifyResult { Channel = "email", Provider = "smtp", Success = true }),
            observer.OnDeliveryAsync(new NotifyResult { Channel = "sms", Provider = "twilio", Success = true }),
            observer.OnDeliveryAsync(new NotifyResult { Channel = "boom", Provider = "x", Success = false }));

        Assert.Equal(1, maxConcurrent);
        Assert.NotEmpty(warnings);
    }

    // ── Dashboard middleware empty prefix + security headers on 401/403 ──────

    [Fact]
    public async Task DashboardMiddleware_EmptyPrefix_PassesThroughHostApiRoutes_AndSetsSecurityHeadersOn401()
    {
        var store = new Mock<INotificationLogStore>();
        NotificationLogQuery? capturedQuery = null;
        store.Setup(s => s.QueryAsync(It.IsAny<NotificationLogQuery>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationLogQuery, CancellationToken>((q, _) => capturedQuery = q)
            .ReturnsAsync(Array.Empty<NotificationLog>());

        using var openHost = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer()
                    .ConfigureServices(s =>
                    {
                        s.AddLogging();
                        s.AddSingleton(new DashboardOptions { RoutePrefix = "", PageSize = 25 });
                        s.AddScoped(_ => store.Object);
                    })
                    .Configure(app =>
                    {
                        app.UseNotifyDashboard();
                        app.Run(async ctx =>
                        {
                            ctx.Response.StatusCode = 200;
                            await ctx.Response.WriteAsync($"host:{ctx.Request.Path}");
                        });
                    });
            })
            .StartAsync();

        var openClient = openHost.GetTestClient();
        var passthrough = await openClient.GetStringAsync("/api/orders");
        Assert.Equal("host:/api/orders", passthrough);

        var logsResp = await openClient.GetAsync("/api/logs?from=2026-01-01T00:00:00Z");
        Assert.Equal(HttpStatusCode.OK, logsResp.StatusCode);
        Assert.NotNull(capturedQuery);
        Assert.Equal(25, capturedQuery!.PageSize);
        Assert.Equal(DateTimeKind.Utc, capturedQuery.From!.Value.Kind);

        using var authHost = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer()
                    .ConfigureServices(s =>
                    {
                        s.AddLogging();
                        s.AddSingleton(new DashboardOptions { RoutePrefix = "/notify-dashboard", RequireRole = "Admin" });
                        s.AddScoped(_ => store.Object);
                    })
                    .Configure(app => app.UseNotifyDashboard());
            })
            .StartAsync();

        var authResp = await authHost.GetTestClient().GetAsync("/notify-dashboard/api/stats");
        Assert.Equal(HttpStatusCode.Unauthorized, authResp.StatusCode);
        Assert.Equal("no-store", authResp.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", authResp.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", authResp.Headers.GetValues("X-Frame-Options").Single());
    }
}
