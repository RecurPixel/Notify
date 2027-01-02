using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;
using Twilio.Clients;
using Twilio.Exceptions;
using Twilio.Http;
using Twilio.Rest.Api.V2010.Account;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// WhatsApp channel adapter using the Twilio WhatsApp API.
/// Uses an isolated <see cref="TwilioRestClient"/> backed by <see cref="IHttpClientFactory"/>
/// so concurrent SMS and WhatsApp sends never race on global static <c>TwilioClient</c>.
/// </summary>
public sealed class TwilioWhatsAppChannel : NotificationChannelBase
{
    private readonly TwilioOptions _options;
    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly ILogger<TwilioWhatsAppChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "whatsapp";

    /// <summary>Initialises a new instance of <see cref="TwilioWhatsAppChannel"/>.</summary>
    public TwilioWhatsAppChannel(
        IOptionsMonitor<TwilioOptions> options,
        ILogger<TwilioWhatsAppChannel> logger)
        : this(options, httpClientFactory: null, logger)
    {
    }

    /// <summary>Initialises a new instance of <see cref="TwilioWhatsAppChannel"/> with <see cref="IHttpClientFactory"/>.</summary>
    [ActivatorUtilitiesConstructor]
    public TwilioWhatsAppChannel(
        IOptionsMonitor<TwilioOptions> options,
        IHttpClientFactory? httpClientFactory,
        ILogger<TwilioWhatsAppChannel> logger)
    {
        _options = options.Get(TwilioWhatsAppRegistrar.OptionsName);
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _logger.LogDebug("Twilio WhatsApp: attempting send to {Recipient}", payload.To);

        try
        {
            var httpClient = _httpClientFactory is not null
                ? new SystemNetHttpClient(_httpClientFactory.CreateClient(TwilioWhatsAppRegistrar.OptionsName))
                : null;
            var client = new TwilioRestClient(_options.AccountSid, _options.AuthToken, httpClient: httpClient);

            var from = _options.FromNumber.StartsWith("whatsapp:", StringComparison.OrdinalIgnoreCase)
                ? _options.FromNumber
                : $"whatsapp:{_options.FromNumber}";

            var to = payload.To.StartsWith("whatsapp:", StringComparison.OrdinalIgnoreCase)
                ? payload.To
                : $"whatsapp:{payload.To}";

            var message = await MessageResource.CreateAsync(
                to: new global::Twilio.Types.PhoneNumber(to),
                from: new global::Twilio.Types.PhoneNumber(from),
                body: payload.Body,
                client: client).ConfigureAwait(false);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "twilio",
                ProviderId = message.Sid,
                Recipient = payload.To,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ApiException ex)
        {
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.AccountSid, _options.AuthToken);
            return new NotifyResult
            {
                Success = false,
                Channel = ChannelName,
                Provider = "twilio",
                Recipient = payload.To,
                Error = safeError,
                StatusCode = ex.Status,
                FailureKind = HttpDeliveryHelper.ClassifyStatusCode(ex.Status),
                SentAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.AccountSid, _options.AuthToken);
            return new NotifyResult
            {
                Success = false,
                Channel = ChannelName,
                Provider = "twilio",
                Recipient = payload.To,
                Error = safeError,
                FailureKind = HttpDeliveryHelper.ClassifyException(ex, ct),
                SentAt = DateTime.UtcNow
            };
        }
    }
}
