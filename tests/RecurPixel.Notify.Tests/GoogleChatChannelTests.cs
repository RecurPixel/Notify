using System.Text;
using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Tests;

public sealed class GoogleChatChannelTests
{
    private const string StaticWebhookUrl = "https://chat.googleapis.com/v1/spaces/AAAA123/messages?key=AIzaSecretKey123&token=TokSecret456";

    private static (GoogleChatChannel channel, List<string> clientNames, List<HttpRequestMessage> requests, List<string> bodies)
        BuildChannel(
            HttpStatusCode statusCode,
            string responseBody = "{\"name\":\"spaces/AAAA123/messages/msg-1\"}",
            GoogleChatOptions? options = null,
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

        var opts = Options.Create(options ?? new GoogleChatOptions { WebhookUrl = StaticWebhookUrl });
        return (new GoogleChatChannel(opts, factory.Object, NullLogger<GoogleChatChannel>.Instance), clientNames, requests, bodies);
    }

    [Fact]
    public async Task SendAsync_StaticSuccess_CapturesMessageNameAndUsesStaticClient()
    {
        var (channel, clientNames, requests, bodies) = BuildChannel(HttpStatusCode.OK);

        var result = await channel.SendAsync(new NotificationPayload
        {
            To = "ops-space",
            Subject = "Deploy",
            Body = "v0.4.0 deployed"
        });

        Assert.True(result.Success);
        Assert.Equal("googlechat", result.Channel);
        Assert.Equal("googlechat", result.Provider);
        Assert.Equal("spaces/AAAA123/messages/msg-1", result.ProviderId);
        Assert.Equal("ops-space", result.Recipient);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("googlechat:default", clientNames.Single());
        Assert.Contains("*Deploy*", bodies[0]);
        Assert.Contains("v0.4.0 deployed", bodies[0]);
        Assert.Single(requests);
    }

    [Fact]
    public async Task SendAsync_DynamicOverride_SupportsThreadKeyCardsV2AndDynamicClient()
    {
        var (channel, clientNames, requests, bodies) = BuildChannel(
            HttpStatusCode.OK,
            options: new GoogleChatOptions { AllowDynamicOverrides = true });

        var cardsJson = "[{\"cardId\":\"c1\",\"card\":{\"header\":{\"title\":\"Alert\"}}}]";
        var result = await channel.SendAsync(
            new NotificationPayload { To = "eng", Body = "Fallback text" },
            new NotificationChannelOverride
            {
                Destination = StaticWebhookUrl,
                Properties = new Dictionary<string, string>
                {
                    ["threadKey"] = "incident-42",
                    ["cardsV2"] = cardsJson
                }
            });

        Assert.True(result.Success);
        Assert.Equal("googlechat:dynamic", clientNames.Single());
        var uri = requests[0].RequestUri!.ToString();
        Assert.Contains("messageReplyOption=REPLY_MESSAGE_FALLBACK_TO_NEW_THREAD", uri);
        Assert.Contains("\"thread\":{\"threadKey\":\"incident-42\"}", bodies[0]);
        Assert.Contains("\"cardsV2\"", bodies[0]);
        Assert.Contains("\"cardId\":\"c1\"", bodies[0]);
    }

    [Fact]
    public async Task SendAsync_DynamicOverride_BlocksSsrfUrls()
    {
        var (channel, _, requests, _) = BuildChannel(
            HttpStatusCode.OK,
            options: new GoogleChatOptions { AllowDynamicOverrides = true });

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "hi" },
            new NotificationChannelOverride { Destination = "https://169.254.169.254/latest/meta-data/" });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.Terminal, result.FailureKind);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task SendAsync_InvalidCardsV2Json_ReturnsInvalidPayload()
    {
        var (channel, _, requests, _) = BuildChannel(HttpStatusCode.OK);

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "hi" },
            new NotificationChannelOverride
            {
                Destination = StaticWebhookUrl,
                Properties = new Dictionary<string, string> { ["cardsV2"] = "{\"not\":\"an-array\"}" }
            });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.InvalidPayload, result.FailureKind);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task SendAsync_ErrorAndException_RedactKeyAndTokenFromErrorAndRecipient()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException($"POST failed for {StaticWebhookUrl}"));

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handler.Object));

        var channel = new GoogleChatChannel(
            Options.Create(new GoogleChatOptions { WebhookUrl = StaticWebhookUrl }),
            factory.Object,
            NullLogger<GoogleChatChannel>.Instance);

        var result = await channel.SendAsync(new NotificationPayload
        {
            To = StaticWebhookUrl,
            Body = "Test"
        });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.Transient, result.FailureKind);
        Assert.DoesNotContain("AIzaSecretKey123", result.Error ?? string.Empty);
        Assert.DoesNotContain("TokSecret456", result.Error ?? string.Empty);
        Assert.DoesNotContain("AIzaSecretKey123", result.Recipient ?? string.Empty);
        Assert.DoesNotContain("TokSecret456", result.Recipient ?? string.Empty);
    }

    [Fact]
    public async Task SendAsync_RateLimitedAndLargeError_BoundedAndClassified()
    {
        var (channel, _, _, _) = BuildChannel(
            HttpStatusCode.TooManyRequests,
            new string('X', 10_000),
            configureResponse: r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(15)));

        var result = await channel.SendAsync(new NotificationPayload { Body = "hi" });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.RateLimited, result.FailureKind);
        Assert.Equal(429, result.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(15), result.RetryAfter);
        Assert.True(Encoding.UTF8.GetByteCount(result.Error!) <= HttpDeliveryHelper.MaxErrorBodyBytes + 64);
    }

    [Fact]
    public void Registrar_ZeroDiFootprintWhenUnconfigured_AndParameterlessRegistersDynamic()
    {
        var registrar = new GoogleChatRegistrar();
        Assert.False(registrar.IsConfigured(new NotifyOptions()));
        Assert.True(registrar.IsConfigured(new NotifyOptions { GoogleChat = new GoogleChatOptions { AllowDynamicOverrides = true } }));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddGoogleChatChannel();
        var sp = services.BuildServiceProvider();

        var channel = sp.GetKeyedService<INotificationChannel>("googlechat:default");
        Assert.NotNull(channel);
        Assert.IsAssignableFrom<IDynamicNotificationChannel>(channel);
    }
}
