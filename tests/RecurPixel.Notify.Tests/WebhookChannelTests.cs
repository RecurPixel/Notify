using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Tests;

public class WebhookChannelTests
{
    private static (WebhookChannel channel, List<HttpRequestMessage> requests, List<byte[]> bodies) BuildChannel(
        HttpStatusCode statusCode,
        string responseBody = "ok",
        WebhookOptions? options = null,
        Action<HttpResponseMessage>? configureResponse = null)
    {
        var capturedRequests = new List<HttpRequestMessage>();
        var capturedBodies = new List<byte[]>();

        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns<HttpRequestMessage, CancellationToken>(async (req, ct) =>
            {
                capturedRequests.Add(req);
                capturedBodies.Add(req.Content is null
                    ? Array.Empty<byte>()
                    : await req.Content.ReadAsByteArrayAsync(ct));

                var resp = new HttpResponseMessage
                {
                    StatusCode = statusCode,
                    Content = new StringContent(responseBody)
                };
                configureResponse?.Invoke(resp);
                return resp;
            });

        var client = new HttpClient(handlerMock.Object);
        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(client);

        var opts = Options.Create(options ?? new WebhookOptions
        {
            Url = "https://example.com/webhooks/notify",
            SigningSecret = "whsec_test_secret_123"
        });

        return (new WebhookChannel(opts, factoryMock.Object, NullLogger<WebhookChannel>.Instance),
            capturedRequests,
            capturedBodies);
    }

    [Fact]
    public async Task SendAsync_SendsVerbatimUtf8Body_AndValidHmacV1Signature()
    {
        const string secret = "whsec_exact_byte_test";
        const string rawJson = "{\"event\":\"alert.fired\",\"score\":0.94,\"emoji\":\"🔥\"}";
        var (channel, requests, bodies) = BuildChannel(
            HttpStatusCode.OK,
            options: new WebhookOptions { Url = "https://example.com/hook", SigningSecret = secret });

        var payload = new NotificationPayload
        {
            To = "endpoint-1",
            Subject = "Ignored wrapper subject",
            Body = rawJson
        };

        var result = await channel.SendAsync(payload);

        Assert.True(result.Success);
        Assert.Equal("webhook", result.Channel);
        Assert.Equal("webhook", result.Provider);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("endpoint-1", result.Recipient);
        Assert.False(string.IsNullOrWhiteSpace(result.ProviderId));

        Assert.Single(requests);
        var req = requests[0];
        var sentBytes = bodies[0];
        Assert.Equal(Encoding.UTF8.GetBytes(rawJson), sentBytes);

        var ts = req.Headers.GetValues("X-Notify-Timestamp").Single();
        var sig = req.Headers.GetValues("X-Notify-Signature").Single();
        var deliveryId = req.Headers.GetValues("X-Notify-Delivery-Id").Single();

        Assert.Equal(deliveryId, result.ProviderId);
        Assert.StartsWith("v1=", sig);
        Assert.Equal(3 + 64, sig.Length);

        var expectedInput = Encoding.ASCII.GetBytes($"{ts}.").Concat(sentBytes).ToArray();
        var expectedHex = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), expectedInput)).ToLowerInvariant();
        Assert.Equal($"v1={expectedHex}", sig);
    }

    [Fact]
    public async Task SendAsync_WithPreviousSigningSecret_EmitsRotatedSignatures()
    {
        var (channel, requests, _) = BuildChannel(
            HttpStatusCode.OK,
            options: new WebhookOptions
            {
                Url = "https://example.com/hook",
                SigningSecret = "new-secret",
                PreviousSigningSecret = "old-secret"
            });

        var result = await channel.SendAsync(new NotificationPayload { Body = "{}" });

        Assert.True(result.Success);
        var sig = requests[0].Headers.GetValues("X-Notify-Signature").Single();
        var parts = sig.Split(',');
        Assert.Equal(2, parts.Length);
        Assert.All(parts, p => Assert.StartsWith("v1=", p));
        Assert.NotEqual(parts[0], parts[1]);
    }

    [Fact]
    public async Task SendAsync_DynamicOverride_UsesCallerDeliveryIdAndCustomHeader()
    {
        var (channel, requests, _) = BuildChannel(
            HttpStatusCode.Accepted,
            options: new WebhookOptions { AllowDynamicOverrides = true });

        var ov = new NotificationChannelOverride
        {
            Destination = "https://hooks.customer.example/in",
            Credential = "tenant-secret",
            Properties = new Dictionary<string, string>
            {
                ["delivery_id"] = "01950000-0000-7000-8000-000000000001",
                ["delivery_id_header"] = "X-8080-Delivery-Id",
                ["header:X-Tenant-Env"] = "prod"
            }
        };

        var result = await channel.SendAsync(
            new NotificationPayload { To = "ep-1", Body = "{\"ok\":true}" },
            ov);

        Assert.True(result.Success);
        Assert.Equal("01950000-0000-7000-8000-000000000001", result.ProviderId);
        Assert.Equal("https://hooks.customer.example/in", requests[0].RequestUri!.ToString());
        Assert.Equal("01950000-0000-7000-8000-000000000001", requests[0].Headers.GetValues("X-8080-Delivery-Id").Single());
        Assert.Equal("prod", requests[0].Headers.GetValues("X-Tenant-Env").Single());
    }

    [Fact]
    public async Task SendAsync_RestrictedOrCrlfHeader_ReturnsInvalidPayload()
    {
        var (channel, requests, _) = BuildChannel(HttpStatusCode.OK);

        var resRestricted = await channel.SendAsync(
            new NotificationPayload { Body = "{}" },
            new NotificationChannelOverride
            {
                Destination = "https://example.com/hook",
                Properties = new Dictionary<string, string> { ["header:Host"] = "evil.com" }
            });

        Assert.False(resRestricted.Success);
        Assert.Equal(FailureKind.InvalidPayload, resRestricted.FailureKind);
        Assert.Empty(requests);

        var resCrlf = await channel.SendAsync(
            new NotificationPayload { Body = "{}" },
            new NotificationChannelOverride
            {
                Destination = "https://example.com/hook",
                Properties = new Dictionary<string, string> { ["header:X-Test"] = "val\r\nInjected: 1" }
            });

        Assert.False(resCrlf.Success);
        Assert.Equal(FailureKind.InvalidPayload, resCrlf.FailureKind);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task SendAsync_LargeErrorBody_BoundedTo4KB()
    {
        var hugeError = new string('E', 20_000);
        var (channel, _, _) = BuildChannel(HttpStatusCode.InternalServerError, hugeError);

        var result = await channel.SendAsync(new NotificationPayload { Body = "{}" });

        Assert.False(result.Success);
        Assert.Equal(FailureKind.Transient, result.FailureKind);
        Assert.Equal(500, result.StatusCode);
        Assert.NotNull(result.Error);
        Assert.True(Encoding.UTF8.GetByteCount(result.Error!) <= HttpDeliveryHelper.MaxErrorBodyBytes + 64);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, FailureKind.Terminal)]
    [InlineData(HttpStatusCode.Forbidden, FailureKind.Terminal)]
    [InlineData(HttpStatusCode.NotFound, FailureKind.Terminal)]
    [InlineData(HttpStatusCode.Gone, FailureKind.Terminal)]
    [InlineData(HttpStatusCode.Found, FailureKind.Terminal)]
    [InlineData(HttpStatusCode.BadRequest, FailureKind.InvalidPayload)]
    [InlineData(HttpStatusCode.UnprocessableEntity, FailureKind.InvalidPayload)]
    [InlineData(HttpStatusCode.TooManyRequests, FailureKind.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, FailureKind.Transient)]
    public async Task SendAsync_ClassifiesHttpStatusCodes(HttpStatusCode status, FailureKind expected)
    {
        var (channel, _, _) = BuildChannel(
            status,
            "error body",
            configureResponse: r =>
            {
                if (status == HttpStatusCode.TooManyRequests)
                    r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(42));
            });

        var result = await channel.SendAsync(new NotificationPayload { Body = "{}" });

        Assert.False(result.Success);
        Assert.Equal(expected, result.FailureKind);
        Assert.Equal((int)status, result.StatusCode);
        if (status == HttpStatusCode.TooManyRequests)
            Assert.Equal(TimeSpan.FromSeconds(42), result.RetryAfter);
    }

    [Theory]
    [InlineData("http://example.com/hook")]
    [InlineData("https://user:pass@example.com/hook")]
    [InlineData("https://localhost/hook")]
    [InlineData("https://127.0.0.1/hook")]
    [InlineData("https://0.0.0.0/hook")]
    [InlineData("https://10.0.0.1/hook")]
    [InlineData("https://172.16.0.1/hook")]
    [InlineData("https://192.168.1.1/hook")]
    [InlineData("https://100.64.0.1/hook")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://168.63.129.16/machine")]
    [InlineData("https://100.100.100.200/latest/meta-data/")]
    [InlineData("https://[::1]/hook")]
    [InlineData("https://[::ffff:127.0.0.1]/hook")]
    [InlineData("https://[::ffff:169.254.169.254]/hook")]
    [InlineData("https://[64:ff9b::7f00:1]/hook")]
    [InlineData("https://[2002:7f00:0001::1]/hook")]
    [InlineData("https://[2001::1]/hook")]
    [InlineData("https://[fd00:ec2::254]/latest/meta-data/")]
    [InlineData("https://[fe80::1]/hook")]
    [InlineData("https://[fe80::1%25eth0]/hook")]
    public async Task SendAsync_SsrfUrls_BlockedWithoutSending(string blockedUrl)
    {
        var (channel, requests, _) = BuildChannel(HttpStatusCode.OK, options: new WebhookOptions { AllowDynamicOverrides = true });

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "{}" },
            new NotificationChannelOverride { Destination = blockedUrl });

        Assert.False(result.Success);
        Assert.True(result.FailureKind is FailureKind.Terminal or FailureKind.InvalidPayload);
        Assert.Empty(requests);
    }

    [Fact]
    public void SsrfGuard_AllowPrivateNetworks_AllowsRfc1918_StillBlocksCloudMetadata()
    {
        Assert.False(SsrfGuard.IsBlockedAddress(IPAddress.Parse("10.0.0.5"), allowPrivateNetworks: true, allowCloudMetadata: false));
        Assert.True(SsrfGuard.IsBlockedAddress(IPAddress.Parse("169.254.169.254"), allowPrivateNetworks: true, allowCloudMetadata: false));
        Assert.True(SsrfGuard.IsBlockedAddress(IPAddress.Parse("168.63.129.16"), allowPrivateNetworks: true, allowCloudMetadata: false));
        Assert.True(SsrfGuard.IsBlockedAddress(IPAddress.Parse("fd00:ec2::254"), allowPrivateNetworks: true, allowCloudMetadata: false));
        // IPv6-embedded metadata (NAT64, 6to4, deprecated IPv4-compatible, IPv4-translated)
        Assert.True(SsrfGuard.IsBlockedAddress(IPAddress.Parse("64:ff9b::169.254.169.254"), allowPrivateNetworks: true, allowCloudMetadata: false));
        Assert.True(SsrfGuard.IsBlockedAddress(IPAddress.Parse("2002:a9fe:a9fe::1"), allowPrivateNetworks: true, allowCloudMetadata: false));
        Assert.True(SsrfGuard.IsBlockedAddress(IPAddress.Parse("::169.254.169.254"), allowPrivateNetworks: true, allowCloudMetadata: false));
        Assert.True(SsrfGuard.IsBlockedAddress(IPAddress.Parse("::ffff:0:169.254.169.254"), allowPrivateNetworks: true, allowCloudMetadata: false));

        // ScopeId != 0 is always blocked
        var scoped = IPAddress.Parse("fe80::1");
        scoped.ScopeId = 4;
        Assert.True(SsrfGuard.IsBlockedAddress(scoped, allowPrivateNetworks: true, allowCloudMetadata: true));

        // Public IPs are allowed
        Assert.False(SsrfGuard.IsBlockedAddress(IPAddress.Parse("1.1.1.1")));
        Assert.False(SsrfGuard.IsBlockedAddress(IPAddress.Parse("2606:4700:4700::1111")));
    }

    [Fact]
    public void WebhookRegistrar_ParameterlessRegistration_RegistersKeyedChannel()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWebhookChannel();

        var sp = services.BuildServiceProvider();
        var channel = sp.GetKeyedService<INotificationChannel>("webhook:default");

        Assert.NotNull(channel);
        Assert.IsAssignableFrom<IDynamicNotificationChannel>(channel);
    }

    [Fact]
    public async Task SendAsync_DynamicDifferentOriginWithoutCredential_DoesNotReuseStaticSigningSecret()
    {
        var (channel, requests, _) = BuildChannel(
            HttpStatusCode.OK,
            options: new WebhookOptions
            {
                Url = "https://static.example.com/hook",
                SigningSecret = "static-secret-must-not-leak"
            });

        var result = await channel.SendAsync(
            new NotificationPayload { Body = "{}" },
            new NotificationChannelOverride { Destination = "https://other-tenant.example.com/hook" });

        Assert.True(result.Success);
        Assert.False(requests[0].Headers.Contains("X-Notify-Signature"));
    }
}
