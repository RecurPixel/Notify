using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for AWS Simple Email Service v2.
/// Bulk sending is handled by <see cref="NotificationChannelBase.SendBulkAsync"/>.
/// </summary>
public sealed class AwsSesChannel : NotificationChannelBase
{
    private readonly AwsSesOptions _options;
    private readonly IAmazonSimpleEmailServiceV2 _ses;
    private readonly ILogger<AwsSesChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "email";

    /// <summary>Initialises a new instance of <see cref="AwsSesChannel"/>.</summary>
    public AwsSesChannel(
        IOptions<AwsSesOptions> options,
        IAmazonSimpleEmailServiceV2 ses,
        ILogger<AwsSesChannel> logger)
    {
        _options = options.Value;
        _ses = ses;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        _logger.LogDebug("AwsSes: sending email to {To}", payload.To);

        try
        {
            var isHtml = EmailContentHelper.IsHtml(payload);
            var request = new SendEmailRequest
            {
                FromEmailAddress = EmailContentHelper.FormatFromAddress(_options.FromEmail, _options.FromName),
                Destination = new Destination
                {
                    ToAddresses = new List<string> { payload.To }
                },
                Content = new EmailContent
                {
                    Simple = new Message
                    {
                        Subject = new Content { Data = payload.Subject ?? string.Empty },
                        Body = new Body
                        {
                            Html = isHtml ? new Content { Data = payload.Body ?? string.Empty } : null,
                            Text = isHtml ? null : new Content { Data = payload.Body ?? string.Empty }
                        }
                    }
                }
            };

            var response = await _ses.SendEmailAsync(request, ct).ConfigureAwait(false);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "awsses",
                ProviderId = response.MessageId,
                Recipient = payload.To,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (AmazonServiceException ex)
        {
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.AccessKey, _options.SecretKey);
            return Fail(payload.To, safeError, HttpDeliveryHelper.ClassifyStatusCode(ex.StatusCode), (int)ex.StatusCode);
        }
        catch (Exception ex)
        {
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.AccessKey, _options.SecretKey);
            return Fail(payload.To, safeError, HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    private NotifyResult Fail(string to, string error, FailureKind kind, int? statusCode = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "awsses",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        SentAt = DateTime.UtcNow
    };
}
