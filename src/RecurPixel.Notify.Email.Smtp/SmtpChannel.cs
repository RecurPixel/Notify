using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Email channel adapter for SMTP.
/// No native bulk API — bulk is handled automatically by the base class loop.
/// </summary>
public sealed class SmtpChannel : NotificationChannelBase
{
    private readonly SmtpOptions _options;
    private readonly ILogger<SmtpChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "email";

    /// <summary>Initialises a new instance of <see cref="SmtpChannel"/>.</summary>
    public SmtpChannel(
        IOptions<SmtpOptions> options,
        ILogger<SmtpChannel> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _logger.LogDebug("Smtp: attempting send to {Recipient}", payload.To);

        try
        {
            if (EmailContentHelper.ContainsHeaderInjectionChar(payload.To))
                return Fail(payload.To, "Recipient address contains invalid control characters.", FailureKind.InvalidPayload);

            var timeoutMs = _options.TimeoutSeconds > 0 ? _options.TimeoutSeconds * 1000 : 30_000;
            using var client = new SmtpClient(_options.Host, _options.Port)
            {
                EnableSsl = _options.UseSsl,
                Timeout = timeoutMs
            };

            if (!string.IsNullOrWhiteSpace(_options.Username))
                client.Credentials = new NetworkCredential(_options.Username, _options.Password);

            var from = string.IsNullOrWhiteSpace(_options.FromName)
                ? new MailAddress(_options.FromEmail)
                : new MailAddress(_options.FromEmail, _options.FromName);
            var to = new MailAddress(payload.To);

            using var message = new MailMessage(from, to)
            {
                Subject = payload.Subject,
                Body = payload.Body,
                IsBodyHtml = EmailContentHelper.IsHtml(payload)
            };

            await client.SendMailAsync(message, ct).ConfigureAwait(false);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "smtp",
                Recipient = payload.To,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (FormatException ex)
        {
            _logger.LogDebug(ex, "Smtp: send failed for {Recipient}", payload.To);
            return Fail(payload.To, HttpDeliveryHelper.RedactSecret(ex.Message, _options.Password), FailureKind.InvalidPayload);
        }
        catch (SmtpException ex)
        {
            _logger.LogDebug(ex, "Smtp: send failed for {Recipient}", payload.To);
            var kind = ClassifySmtpStatus(ex.StatusCode);
            return Fail(payload.To, HttpDeliveryHelper.RedactSecret(ex.Message, _options.Password), kind, (int)ex.StatusCode);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Smtp: send failed for {Recipient}", payload.To);
            return Fail(payload.To, HttpDeliveryHelper.RedactSecret(ex.Message, _options.Password), HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    private static FailureKind ClassifySmtpStatus(SmtpStatusCode code) =>
        code switch
        {
            SmtpStatusCode.MailboxBusy or SmtpStatusCode.InsufficientStorage or
            SmtpStatusCode.LocalErrorInProcessing or SmtpStatusCode.ServiceNotAvailable or
            SmtpStatusCode.ServiceClosingTransmissionChannel or SmtpStatusCode.TransactionFailed => FailureKind.Transient,
            SmtpStatusCode.ExceededStorageAllocation or SmtpStatusCode.BadCommandSequence or
            SmtpStatusCode.SyntaxError or SmtpStatusCode.CommandParameterNotImplemented => FailureKind.InvalidPayload,
            SmtpStatusCode.MailboxUnavailable or SmtpStatusCode.MailboxNameNotAllowed or
            SmtpStatusCode.UserNotLocalWillForward or SmtpStatusCode.UserNotLocalTryAlternatePath or
            SmtpStatusCode.MustIssueStartTlsFirst or SmtpStatusCode.ClientNotPermitted => FailureKind.Terminal,
            _ => FailureKind.Transient
        };

    private NotifyResult Fail(string to, string error, FailureKind kind, int? statusCode = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "smtp",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        SentAt = DateTime.UtcNow
    };
}
