using System.Net.Http;
using dotAPNS;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Push notification channel adapter for Apple Push Notification service (APNs).
/// No native bulk API — bulk is handled automatically by the base class loop.
/// </summary>
public sealed class ApnsChannel : NotificationChannelBase
{
    private readonly ApnsOptions _options;
    private readonly IApnsClient _client;
    private readonly ILogger<ApnsChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "push";

    /// <summary>DI constructor — builds the real APNs client using an IHttpClientFactory-managed HttpClient.</summary>
    public ApnsChannel(
        IOptions<ApnsOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<ApnsChannel> logger)
        : this(options, CreateClient(options.Value, httpClientFactory), logger) { }

    internal ApnsChannel(
        IOptions<ApnsOptions> options,
        IApnsClient client,
        ILogger<ApnsChannel> logger)
    {
        _options = options.Value;
        _client = client;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        _logger.LogDebug("APNs: attempting send to {Recipient}", payload.To);

        try
        {
            var push = new ApplePush(ApplePushType.Alert);
            if (string.IsNullOrWhiteSpace(payload.Subject))
                push.AddAlert(payload.Body);
            else
                push.AddAlert(payload.Subject, payload.Body);
            push.AddToken(payload.To);
            if (_options.UseSandbox)
                push.SendToDevelopmentServer();

            var response = await _client.SendAsync(push, ct).ConfigureAwait(false);

            if (response.IsSuccessful)
            {
                return new NotifyResult
                {
                    Success = true,
                    Channel = ChannelName,
                    Provider = "apns",
                    Recipient = payload.To,
                    SentAt = DateTime.UtcNow
                };
            }

            var error = HttpDeliveryHelper.RedactSecret(
                response.ReasonString ?? response.Reason.ToString(),
                _options.PrivateKey);

            return new NotifyResult
            {
                Success = false,
                Channel = ChannelName,
                Provider = "apns",
                Recipient = payload.To,
                Error = error,
                FailureKind = ClassifyApnsReason(response.Reason),
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new NotifyResult
            {
                Success = false,
                Channel = ChannelName,
                Provider = "apns",
                Recipient = payload.To,
                Error = HttpDeliveryHelper.RedactSecret(ex.Message, _options.PrivateKey),
                FailureKind = HttpDeliveryHelper.ClassifyException(ex, ct),
                SentAt = DateTime.UtcNow
            };
        }
    }

    private static FailureKind ClassifyApnsReason(ApnsResponseReason reason) =>
        reason switch
        {
            ApnsResponseReason.BadDeviceToken or ApnsResponseReason.Unregistered or
            ApnsResponseReason.DeviceTokenNotForTopic or ApnsResponseReason.BadCertificate or
            ApnsResponseReason.BadCertificateEnvironment or ApnsResponseReason.ExpiredProviderToken or
            ApnsResponseReason.InvalidProviderToken or ApnsResponseReason.Forbidden or
            ApnsResponseReason.MissingProviderToken => FailureKind.Terminal,
            ApnsResponseReason.PayloadEmpty or ApnsResponseReason.PayloadTooLarge or
            ApnsResponseReason.BadCollapseId or ApnsResponseReason.BadMessageId or
            ApnsResponseReason.BadPriority or ApnsResponseReason.BadTopic or
            ApnsResponseReason.TopicDisallowed or ApnsResponseReason.MissingDeviceToken => FailureKind.InvalidPayload,
            ApnsResponseReason.TooManyRequests or ApnsResponseReason.TooManyProviderTokenUpdates => FailureKind.RateLimited,
            ApnsResponseReason.InternalServerError or ApnsResponseReason.ServiceUnavailable or
            ApnsResponseReason.Shutdown or ApnsResponseReason.IdleTimeout => FailureKind.Transient,
            _ => FailureKind.Unknown
        };

    private static IApnsClient CreateClient(ApnsOptions options, IHttpClientFactory httpClientFactory)
    {
        var jwtOptions = new ApnsJwtOptions
        {
            BundleId = options.BundleId,
            KeyId = options.KeyId,
            TeamId = options.TeamId,
            CertContent = options.PrivateKey
        };

        return ApnsClient.CreateUsingJwt(httpClientFactory.CreateClient("push:apns"), jwtOptions);
    }
}
