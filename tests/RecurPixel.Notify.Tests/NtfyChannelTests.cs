using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace RecurPixel.Notify.Tests;

public sealed class NtfyChannelTests
{
    private static (NtfyChannel channel, List<string> clientNames, List<HttpRequestMessage> requests, List<string> bodies)
        BuildChannel(
            HttpStatusCode statusCode,
            string responseBody = "{\"id\":\"sPs71M8A2T\",\"event\":\"message\",\"topic\":\"ops-alerts\"}",
            NtfyOptions? options = null,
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

        var opts = Options.Create(options ?? new NtfyOptions { Topic = "ops-alerts", AccessToken = "tk_secret_token_123" });
        return (new NtfyChannel(opts, factory.Object, NullLogger<NtfyChannel>.Instance), clientNames, requests, bodies);
    }

    [Fact]
    public async Task SendAsync_StaticDefaultNtfySh_SendsHeadersAuthAndCapturesId()
    {
        var (channel, clientNames, requests, bodies) = BuildChannel(
            HttpStatusCode.OK,
            options: new NtfyOptions
            {
                Topic = "ops-alerts",
                AccessToken = "tk_secret_token_123",
                Priority = "high",
                Tags = "warning,fire",
                ClickUrl = "https://status.example.com",
                Markdown = true
            });

        var result = await channel.SendAsync(new NotificationPayload
        {
            Subject = "Disk full",
            Body = "**99%** used on `/var`"
        });

        Assert.True(result.Success);
        Assert.Equal("ntfy", result.Channel);
        Assert.Equal("ntfy", result.Provider);
        Assert.Equal("sPs71M8A2T", result.ProviderId);
        Assert.Equal("ops-alerts", result.Recipient);
        Assert.Equal("ntfy:default", clientNames.Single());
        Assert.Equal("https://ntfy.sh/ops-alerts", requests[0].RequestUri!.ToString());
        Assert.Equal("**99%** used on `/var`", bodies[0]);
        Assert.Equal("Disk full", requests[0].Headers.GetValues("Title").Single());
        Assert.Equal("high", requests[0].Headers.GetValues("Priority").Single());
        Assert.Equal("warning,fire", requests[0].Headers.GetValues("Tags").Single());
        Assert.Equal("https://status.example.com", requests[0].Headers.GetValues("Click").Single());
        Assert.Equal("yes", requests[0].Headers.GetValues("Markdown").Single());
        Assert.Equal("Bearer tk_secret_token_123", requests[0].Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public async Task SendAsync_DynamicSelfHostedUrlWithBasicAuth_UsesDynamicClient()
    {
        var (channel, clientNames, requests, _) = BuildChannel(
            HttpStatusCode.OK,
            options: new NtfyOptions { AllowDynamicOverrides = true });

        var result = await channel.SendAsync(
            new NotificationPayload { Subject = "Ping", Body = "Hello self-hosted" },
            new NotificationChannelOverride
            {
                Destination = "https://ntfy.example.com/deployments",
                Credential = "alice:s3cr3tPass"
            });

        Assert.True(result.Success);
        Assert.Equal("ntfy:dynamic", clientNames.Single());
        Assert.Equal("https://ntfy.example.com/deployments", requests[0].RequestUri!.ToString());
        var expectedBasic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:s3cr3tPass"));
        Assert.Equal(expectedBasic, requests[0].Headers.GetValues("Authorization").Single());
    }

    [Theory]
    [InlineData("ops/admin")]
    [InlineData("../secret")]
    [InlineData("topic?poll=1")]
    [InlineData("topic#frag")]
    [InlineData("bad topic")]
    [InlineData("topic\\win")]
    public async Task SendAsync_InvalidTopicInjection_RejectedBeforeSending(string badTopic)
    {
        var (channel, _, requests, _) = BuildChannel(
            HttpStatusCode.OK,
            options: new NtfyOptions { AllowDynamicOverrides = true });

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "hi" },
            new NotificationChannelOverride { Destination = badTopic });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.InvalidPayload, result.FailureKind);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task SendAsync_DynamicPrivateUrl_BlockedBySsrfGuard()
    {
        var (channel, _, requests, _) = BuildChannel(
            HttpStatusCode.OK,
            options: new NtfyOptions { AllowDynamicOverrides = true });

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "hi" },
            new NotificationChannelOverride { Destination = "https://10.0.0.5/internal-topic" });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.Terminal, result.FailureKind);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task SendAsync_ErrorRedactsBearerAndBasicCredentials()
    {
        var (channel, _, _, _) = BuildChannel(
            HttpStatusCode.Unauthorized,
            "Invalid credentials tk_super_secret_999",
            options: new NtfyOptions { Topic = "ops", AccessToken = "tk_super_secret_999" });

        var result = await channel.SendAsync(new NotificationPayload { Body = "hi" });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.Terminal, result.FailureKind);
        Assert.Equal(401, result.StatusCode);
        Assert.DoesNotContain("tk_super_secret_999", result.Error ?? string.Empty);
    }

    [Fact]
    public void Registrar_ZeroDiFootprintWhenUnconfigured_AndParameterlessRegistersDynamic()
    {
        var registrar = new NtfyRegistrar();
        Assert.False(registrar.IsConfigured(new NotifyOptions()));
        Assert.True(registrar.IsConfigured(new NotifyOptions { Ntfy = new NtfyOptions { AllowDynamicOverrides = true } }));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNtfyChannel();
        var sp = services.BuildServiceProvider();

        var channel = sp.GetKeyedService<INotificationChannel>("ntfy:default");
        Assert.NotNull(channel);
        Assert.IsAssignableFrom<IDynamicNotificationChannel>(channel);
    }

    [Fact]
    public async Task SendAsync_NonAsciiTitle_UsesRfc2047Encoding()
    {
        var (channel, _, requests, _) = BuildChannel(HttpStatusCode.OK);

        var result = await channel.SendAsync(new NotificationPayload
        {
            Subject = "Alert 🔥 Déploiement",
            Body = "Body"
        });

        Assert.True(result.Success);
        var titleHeader = requests[0].Headers.GetValues("Title").Single();
        Assert.StartsWith("=?UTF-8?B?", titleHeader);
        Assert.EndsWith("?=", titleHeader);
    }

    [Fact]
    public async Task SendAsync_DynamicCustomServerWithoutCredential_DoesNotSendStaticToken()
    {
        var (channel, _, requests, _) = BuildChannel(
            HttpStatusCode.OK,
            options: new NtfyOptions { BaseUrl = "https://ntfy.sh", Topic = "ops", AccessToken = "tk_static_secret" });

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "Hi" },
            new NotificationChannelOverride { Destination = "https://other.example.com/topic" });

        Assert.True(result.Success);
        Assert.False(requests[0].Headers.Contains("Authorization"));
    }
}
