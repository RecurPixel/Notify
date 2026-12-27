using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace RecurPixel.Notify.Tests.Adapters;

public class DynamicAdaptersHardeningTests
{
    private static (IHttpClientFactory factory, List<string> clientNames, List<HttpRequestMessage> requests, List<string> bodies)
        MakeMockFactory(HttpStatusCode statusCode, string responseBody, Action<HttpResponseMessage>? configureResponse = null)
    {
        var clientNames = new List<string>();
        var requests = new List<HttpRequestMessage>();
        var bodies = new List<string>();

        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns<HttpRequestMessage, CancellationToken>(async (req, ct) =>
            {
                requests.Add(req);
                bodies.Add(req.Content is null ? string.Empty : await req.Content.ReadAsStringAsync(ct));
                var resp = new HttpResponseMessage
                {
                    StatusCode = statusCode,
                    Content = new StringContent(responseBody)
                };
                configureResponse?.Invoke(resp);
                return resp;
            });

        var client = new HttpClient(handler.Object);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Callback<string>(name => clientNames.Add(name))
            .Returns(client);

        return (factory.Object, clientNames, requests, bodies);
    }

    [Fact]
    public async Task Slack_DynamicOverride_UsesDynamicClient_AndBlocksSsrf()
    {
        var (factory, clientNames, requests, _) = MakeMockFactory(HttpStatusCode.OK, "ok");
        var channel = new SlackChannel(Options.Create(new SlackOptions()), factory, NullLogger<SlackChannel>.Instance);

        var ok = await channel.SendAsync(
            new NotificationPayload { To = "#alerts", Body = "Hello" },
            new NotificationChannelOverride { Destination = "https://hooks.slack.com/services/T1/B1/SECRET" });

        Assert.True(ok.Success);
        Assert.Equal("slack:dynamic", clientNames.Single());
        Assert.Equal("#alerts", ok.Recipient);

        var blocked = await channel.SendAsync(
            new NotificationPayload { To = "#alerts", Body = "Hello" },
            new NotificationChannelOverride { Destination = "https://169.254.169.254/latest/meta-data/" });

        Assert.False(blocked.Success);
        Assert.Equal(FailureKind.Terminal, blocked.FailureKind);
        Assert.Single(requests); // SSRF blocked before HTTP call
    }

    [Fact]
    public void SlackRegistrar_BotTokenOnly_IsNotConfigured_AndParameterlessRegistersDynamic()
    {
        var registrar = new SlackRegistrar();
        Assert.False(registrar.IsConfigured(new NotifyOptions { Slack = new SlackOptions { BotToken = "xoxb-only" } }));
        Assert.True(registrar.IsConfigured(new NotifyOptions { Slack = new SlackOptions { AllowDynamicOverrides = true } }));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSlackChannel();
        var sp = services.BuildServiceProvider();
        Assert.NotNull(sp.GetKeyedService<INotificationChannel>("slack:default"));
    }

    [Fact]
    public async Task Discord_DynamicOverride_ParsesJsonFractionalRetryAfter()
    {
        var (factory, clientNames, _, _) = MakeMockFactory(
            HttpStatusCode.TooManyRequests,
            "{\"message\":\"You are being rate limited.\",\"retry_after\":1.5}");

        var channel = new DiscordChannel(Options.Create(new DiscordOptions()), factory, NullLogger<DiscordChannel>.Instance);

        var res = await channel.SendAsync(
            new NotificationPayload { To = "alerts", Body = "Test" },
            new NotificationChannelOverride { Destination = "https://discord.com/api/webhooks/123/abc" });

        Assert.False(res.Success);
        Assert.Equal("discord:dynamic", clientNames.Single());
        Assert.Equal(FailureKind.RateLimited, res.FailureKind);
        Assert.Equal(429, res.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(1.5), res.RetryAfter);
    }

    [Fact]
    public async Task Teams_SerializesAtTypeAndAtContext_DetectsLegacy200Error_AndSupportsPowerAutomate()
    {
        // Legacy MessageCard uses @type and @context; plain-text 200 error fails
        var (errFactory, _, _, errBodies) = MakeMockFactory(HttpStatusCode.OK, "Webhook message delivery failed with error: Bad payload");
        var errChannel = new TeamsChannel(
            Options.Create(new TeamsOptions { WebhookUrl = "https://outlook.office.com/webhook/abc" }),
            errFactory,
            NullLogger<TeamsChannel>.Instance);

        var errRes = await errChannel.SendAsync(new NotificationPayload { To = "eng", Subject = "Sub", Body = "Body" });

        Assert.False(errRes.Success);
        Assert.Equal(FailureKind.InvalidPayload, errRes.FailureKind);
        Assert.Contains("\"@type\":\"MessageCard\"", errBodies[0]);
        Assert.Contains("\"@context\":\"https://schema.org/extensions\"", errBodies[0]);

        // Power Automate host auto-selects AdaptiveCard and uses dynamic client
        var (paFactory, clientNames, _, paBodies) = MakeMockFactory(HttpStatusCode.Accepted, "");
        var paChannel = new TeamsChannel(Options.Create(new TeamsOptions()), paFactory, NullLogger<TeamsChannel>.Instance);

        var paRes = await paChannel.SendAsync(
            new NotificationPayload { To = "eng", Subject = "Alert", Body = "CPU high" },
            new NotificationChannelOverride { Destination = "https://prod-12.westus.logic.azure.com/workflows/abc?sig=secret" });

        Assert.True(paRes.Success);
        Assert.Equal("teams:dynamic", clientNames.Single());
        Assert.Contains("AdaptiveCard", paBodies[0]);
        Assert.Contains("\"$schema\":\"http://adaptivecards.io/schemas/adaptive-card.json\"", paBodies[0]);
    }

    [Fact]
    public async Task Telegram_RejectsInjectedToken_HandlesOkFalse_AndRedactsToken()
    {
        var (factory, _, requests, _) = MakeMockFactory(HttpStatusCode.OK, "{\"ok\":false,\"description\":\"Bad Request: chat not found\"}");
        var channel = new TelegramChannel(Options.Create(new TelegramOptions()), factory, NullLogger<TelegramChannel>.Instance);

        // Path traversal / injection and trailing newline blocked before any HTTP call
        var injected = await channel.SendAsync(
            new NotificationPayload { To = "123", Body = "Hi" },
            new NotificationChannelOverride { Destination = "123", Credential = "12345:abc/../../getMe" });

        Assert.False(injected.Success);
        Assert.Equal(FailureKind.InvalidPayload, injected.FailureKind);

        var newlineToken = await channel.SendAsync(
            new NotificationPayload { To = "123", Body = "Hi" },
            new NotificationChannelOverride { Destination = "123", Credential = "123456:ABC_def\n" });

        Assert.False(newlineToken.Success);
        Assert.Equal(FailureKind.InvalidPayload, newlineToken.FailureKind);
        Assert.Empty(requests);

        // HTTP 200 with ok=false detected as failure
        var okFalse = await channel.SendAsync(
            new NotificationPayload { To = "123", Body = "Hi" },
            new NotificationChannelOverride { Destination = "123", Credential = "123456:ABC_def-789" });

        Assert.False(okFalse.Success);
        Assert.Equal(FailureKind.Terminal, okFalse.FailureKind);
        Assert.DoesNotContain("123456:ABC_def-789", okFalse.Error ?? string.Empty);

        // Exception redacts bot token
        var throwingHandler = new Mock<HttpMessageHandler>();
        throwingHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Failed connecting to https://api.telegram.org/bot999999:SUPER_SECRET_TOKEN/sendMessage"));
        var throwingFactory = new Mock<IHttpClientFactory>();
        throwingFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(throwingHandler.Object));

        var throwingChannel = new TelegramChannel(Options.Create(new TelegramOptions()), throwingFactory.Object, NullLogger<TelegramChannel>.Instance);
        var exRes = await throwingChannel.SendAsync(
            new NotificationPayload { To = "123", Body = "Hi" },
            new NotificationChannelOverride { Destination = "123", Credential = "999999:SUPER_SECRET_TOKEN" });

        Assert.False(exRes.Success);
        Assert.Equal(FailureKind.Transient, exRes.FailureKind);
        Assert.DoesNotContain("999999:SUPER_SECRET_TOKEN", exRes.Error ?? string.Empty);
    }

    [Fact]
    public async Task NotificationChannelBase_SendBulkAsync_PreservesNonNullRedactedRecipient()
    {
        var channel = new RedactingStubChannel();
        var bulk = await channel.SendBulkAsync([new NotificationPayload { To = "https://secret.webhook/url", Body = "Hi" }]);

        Assert.Single(bulk.Results);
        Assert.Equal(string.Empty, bulk.Results[0].Recipient);
    }

    private sealed class RedactingStubChannel : NotificationChannelBase
    {
        public override string ChannelName => "stub";

        public override Task<NotifyResult> SendAsync(NotificationPayload payload, CancellationToken ct = default)
            => Task.FromResult(new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = ChannelName,
                Recipient = string.Empty,
                SentAt = DateTime.UtcNow
            });
    }
}
