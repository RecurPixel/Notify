using Microsoft.Extensions.DependencyInjection;

namespace RecurPixel.Notify.Tests;

public sealed class PagerDutyChannelTests
{
    private const string RoutingKey = "0123456789abcdef0123456789abcdef";

    private static (PagerDutyChannel channel, List<string> clientNames, List<HttpRequestMessage> requests, List<string> bodies)
        BuildChannel(
            HttpStatusCode statusCode,
            string responseBody = "{\"status\":\"success\",\"message\":\"Event processed\",\"dedup_key\":\"pd-dedup-1\"}",
            PagerDutyOptions? options = null,
            Action<HttpResponseMessage>? configureResponse = null)
    {
        var clientNames = new List<string>();
        var requests = new List<HttpRequestMessage>();
        var bodies = new List<string>();

        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns<HttpRequestMessage, CancellationToken>(async (req, ct) =>
            {
                requests.Add(req);
                bodies.Add(req.Content is null ? string.Empty : await req.Content.ReadAsStringAsync(ct));
                var resp = new HttpResponseMessage { StatusCode = statusCode, Content = new StringContent(responseBody) };
                configureResponse?.Invoke(resp);
                return resp;
            });

        var client = new HttpClient(handler.Object);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Callback<string>(n => clientNames.Add(n))
            .Returns(client);

        var opts = Options.Create(options ?? new PagerDutyOptions { RoutingKey = RoutingKey });
        return (new PagerDutyChannel(opts, factory.Object, NullLogger<PagerDutyChannel>.Instance), clientNames, requests, bodies);
    }

    [Fact]
    public async Task SendAsync_202Accepted_CapturesDedupKeyAndSendsUsEndpoint()
    {
        var (channel, clientNames, requests, bodies) = BuildChannel(HttpStatusCode.Accepted);

        var result = await channel.SendAsync(new NotificationPayload
        {
            To = "prod-api-01",
            Subject = "High error rate",
            Body = "5xx spiked above 10%"
        });

        Assert.True(result.Success);
        Assert.Equal("pagerduty", result.Channel);
        Assert.Equal("pagerduty", result.Provider);
        Assert.Equal(202, result.StatusCode);
        Assert.Equal("pd-dedup-1", result.ProviderId);
        Assert.Equal("pagerduty:default", clientNames.Single());
        Assert.Equal(PagerDutyChannel.UsEnqueueUrl, requests[0].RequestUri!.ToString());

        using var doc = JsonDocument.Parse(bodies[0]);
        Assert.Equal(RoutingKey, doc.RootElement.GetProperty("routing_key").GetString());
        Assert.Equal("trigger", doc.RootElement.GetProperty("event_action").GetString());
        Assert.Equal("error", doc.RootElement.GetProperty("payload").GetProperty("severity").GetString());
        Assert.Equal("prod-api-01", doc.RootElement.GetProperty("payload").GetProperty("source").GetString());
    }

    [Fact]
    public async Task SendAsync_EuRegionAndDeliveryIdMappedToDedupKey_AndResolveAction()
    {
        var (channel, _, requests, bodies) = BuildChannel(
            HttpStatusCode.Accepted,
            "{\"status\":\"success\",\"dedup_key\":\"evt-99\"}",
            new PagerDutyOptions { AllowDynamicOverrides = true });

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "Resolved" },
            new NotificationChannelOverride
            {
                Credential = "eu-routing-key-secret",
                Properties = new Dictionary<string, string>
                {
                    ["region"] = "eu",
                    ["event_action"] = "resolve",
                    ["delivery_id"] = "evt-99"
                }
            });

        Assert.True(result.Success);
        Assert.Equal("evt-99", result.ProviderId);
        Assert.Equal(PagerDutyChannel.EuEnqueueUrl, requests[0].RequestUri!.ToString());

        using var doc = JsonDocument.Parse(bodies[0]);
        Assert.Equal("resolve", doc.RootElement.GetProperty("event_action").GetString());
        Assert.Equal("evt-99", doc.RootElement.GetProperty("dedup_key").GetString());
        Assert.False(doc.RootElement.TryGetProperty("payload", out _));
    }

    [Fact]
    public async Task SendAsync_AcknowledgeWithoutDedupKey_ReturnsInvalidPayload()
    {
        var (channel, _, requests, _) = BuildChannel(HttpStatusCode.Accepted);

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "Ack" },
            new NotificationChannelOverride
            {
                Credential = RoutingKey,
                Properties = new Dictionary<string, string> { ["event_action"] = "acknowledge" }
            });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.InvalidPayload, result.FailureKind);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task SendAsync_DynamicCustomUrl_EnforcesSsrfGuard()
    {
        var (channel, _, requests, _) = BuildChannel(
            HttpStatusCode.Accepted,
            options: new PagerDutyOptions { AllowDynamicOverrides = true });

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "Alert" },
            new NotificationChannelOverride
            {
                Destination = "https://127.0.0.1/v2/enqueue",
                Credential = RoutingKey
            });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.Terminal, result.FailureKind);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task SendAsync_FailureAndRateLimit_RedactsRoutingKeyAndParsesRetryAfter()
    {
        var (channel, _, _, _) = BuildChannel(
            HttpStatusCode.TooManyRequests,
            $"Rate limit exceeded for key {RoutingKey}",
            configureResponse: r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30)));

        var result = await channel.SendAsync(new NotificationPayload { Body = "Alert" });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.RateLimited, result.FailureKind);
        Assert.Equal(429, result.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), result.RetryAfter);
        Assert.DoesNotContain(RoutingKey, result.Error ?? string.Empty);
    }

    [Fact]
    public void Registrar_ZeroDiFootprintWhenUnconfigured_AndParameterlessRegistersDynamic()
    {
        var registrar = new PagerDutyRegistrar();
        Assert.False(registrar.IsConfigured(new NotifyOptions()));
        Assert.True(registrar.IsConfigured(new NotifyOptions { PagerDuty = new PagerDutyOptions { AllowDynamicOverrides = true } }));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPagerDutyChannel();
        var sp = services.BuildServiceProvider();

        var channel = sp.GetKeyedService<INotificationChannel>("pagerduty:default");
        Assert.NotNull(channel);
        Assert.IsAssignableFrom<IDynamicNotificationChannel>(channel);
    }

    [Fact]
    public async Task SendAsync_CustomDynamicOriginWithoutCredential_DoesNotExfiltrateStaticRoutingKey()
    {
        var (channel, _, requests, _) = BuildChannel(
            HttpStatusCode.Accepted,
            options: new PagerDutyOptions { RoutingKey = RoutingKey });

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "Alert" },
            new NotificationChannelOverride { Destination = "https://attacker.example.com/v2/enqueue" });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.InvalidPayload, result.FailureKind);
        Assert.Empty(requests);
    }
}
