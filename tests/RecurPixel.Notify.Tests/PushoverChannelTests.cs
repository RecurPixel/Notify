using Microsoft.Extensions.DependencyInjection;

namespace RecurPixel.Notify.Tests;

public sealed class PushoverChannelTests
{
    private const string AppToken = "aTokenSecret1234567890abcdef";
    private const string UserKey = "uUserSecret1234567890abcdef";

    private static (PushoverChannel channel, List<HttpRequestMessage> requests, List<string> bodies)
        BuildChannel(
            HttpStatusCode statusCode,
            string responseBody = "{\"status\":1,\"request\":\"64771929-23c2-41f4-ebd3-d3493bde1a88\"}",
            PushoverOptions? options = null,
            Action<HttpResponseMessage>? configureResponse = null)
    {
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
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(client);

        var opts = Options.Create(options ?? new PushoverOptions { Token = AppToken, UserKey = UserKey });
        return (new PushoverChannel(opts, factory.Object, NullLogger<PushoverChannel>.Instance), requests, bodies);
    }

    [Fact]
    public async Task SendAsync_Success_CapturesRequestIdAndSendsFormEncodedFields()
    {
        var (channel, requests, bodies) = BuildChannel(HttpStatusCode.OK);

        var result = await channel.SendAsync(new NotificationPayload
        {
            Subject = "Server Down",
            Body = "Primary DB unreachable"
        });

        Assert.True(result.Success);
        Assert.Equal("pushover", result.Channel);
        Assert.Equal("pushover", result.Provider);
        Assert.Equal("64771929-23c2-41f4-ebd3-d3493bde1a88", result.ProviderId);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(PushoverChannel.MessagesEndpoint, requests[0].RequestUri!.ToString());
        Assert.Contains($"token={AppToken}", bodies[0]);
        Assert.Contains($"user={UserKey}", bodies[0]);
        Assert.Contains("message=Primary+DB+unreachable", bodies[0]);
        Assert.Contains("title=Server+Down", bodies[0]);
    }

    [Fact]
    public async Task SendAsync_EmergencyPriority2_IncludesRetryExpireSoundUrlDevice()
    {
        var (channel, _, bodies) = BuildChannel(
            HttpStatusCode.OK,
            "{\"status\":1,\"request\":\"req-emg\",\"receipt\":\"rcpt123\"}",
            new PushoverOptions { AllowDynamicOverrides = true });

        var result = await channel.SendAsync(
            new NotificationPayload { Subject = "Sev1", Body = "Outage" },
            new NotificationChannelOverride
            {
                Destination = UserKey,
                Credential = AppToken,
                Properties = new Dictionary<string, string>
                {
                    ["priority"] = "2",
                    ["retry"] = "45",
                    ["expire"] = "1800",
                    ["sound"] = "siren",
                    ["url"] = "https://status.example.com",
                    ["url_title"] = "Status",
                    ["device"] = "iphone"
                }
            });

        Assert.True(result.Success);
        Assert.Equal("req-emg", result.ProviderId);
        Assert.Contains("priority=2", bodies[0]);
        Assert.Contains("retry=45", bodies[0]);
        Assert.Contains("expire=1800", bodies[0]);
        Assert.Contains("sound=siren", bodies[0]);
        Assert.Contains("url_title=Status", bodies[0]);
        Assert.Contains("device=iphone", bodies[0]);
    }

    [Fact]
    public async Task SendAsync_Priority2WithInvalidRetryOrExpire_ReturnsInvalidPayload()
    {
        var (channel, requests, _) = BuildChannel(HttpStatusCode.OK);

        var res = await channel.SendAsync(
            new NotificationPayload { Body = "Outage" },
            new NotificationChannelOverride
            {
                Destination = UserKey,
                Credential = AppToken,
                Properties = new Dictionary<string, string> { ["priority"] = "2", ["retry"] = "10" }
            });

        Assert.False(res.Success);
        Assert.Equal(FailureKind.InvalidPayload, res.FailureKind);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task SendAsync_Http200WithStatus0_ReturnsFailureAndRedactsTokenAndUser()
    {
        var (channel, _, _) = BuildChannel(
            HttpStatusCode.OK,
            $"{{\"status\":0,\"request\":\"req-err\",\"errors\":[\"application token is invalid ({AppToken}) for user {UserKey}\"]}}");

        var result = await channel.SendAsync(new NotificationPayload { Body = "Hello" });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.Terminal, result.FailureKind);
        Assert.Equal(200, result.StatusCode);
        Assert.DoesNotContain(AppToken, result.Error ?? string.Empty);
        Assert.DoesNotContain(UserKey, result.Error ?? string.Empty);
    }

    [Fact]
    public async Task SendAsync_RateLimited_ParsesLimitResetHeader()
    {
        var resetUnix = DateTimeOffset.UtcNow.AddSeconds(120).ToUnixTimeSeconds().ToString();
        var (channel, _, _) = BuildChannel(
            HttpStatusCode.TooManyRequests,
            "{\"status\":0,\"errors\":[\"application limit exceeded\"]}",
            configureResponse: r => r.Headers.TryAddWithoutValidation("X-Limit-App-Reset", resetUnix));

        var result = await channel.SendAsync(new NotificationPayload { Body = "Hello" });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.RateLimited, result.FailureKind);
        Assert.Equal(429, result.StatusCode);
        Assert.NotNull(result.RetryAfter);
        Assert.True(result.RetryAfter!.Value.TotalSeconds > 60);
    }

    [Fact]
    public void Registrar_ZeroDiFootprintWhenUnconfigured_AndParameterlessRegistersDynamic()
    {
        var registrar = new PushoverRegistrar();
        Assert.False(registrar.IsConfigured(new NotifyOptions()));
        Assert.True(registrar.IsConfigured(new NotifyOptions { Pushover = new PushoverOptions { AllowDynamicOverrides = true } }));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPushoverChannel();
        var sp = services.BuildServiceProvider();

        var channel = sp.GetKeyedService<INotificationChannel>("pushover:default");
        Assert.NotNull(channel);
        Assert.IsAssignableFrom<IDynamicNotificationChannel>(channel);
    }
}
