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

        var attachmentStreams = new List<MemoryStream>();
        try
        {
            if (!EmailPayloadReader.TryRead(payload, out var emailData, out var validationError))
                return Fail(payload.To, validationError ?? "Invalid email payload.", FailureKind.InvalidPayload);

            var isHtml = EmailContentHelper.IsHtml(payload);
            var destination = new Destination
            {
                ToAddresses = new List<string> { payload.To }
            };

            if (emailData!.Cc.Count > 0)
                destination.CcAddresses = emailData.Cc.ToList();

            if (emailData.Bcc.Count > 0)
                destination.BccAddresses = emailData.Bcc.ToList();

            var simple = new Message
            {
                Subject = new Content { Data = payload.Subject ?? string.Empty },
                Body = new Body
                {
                    Html = isHtml ? new Content { Data = payload.Body ?? string.Empty } : null,
                    Text = isHtml ? null : new Content { Data = payload.Body ?? string.Empty }
                }
            };

            if (emailData.HasAttachments)
            {
                simple.Attachments = new List<Attachment>(emailData.Attachments.Count);
                foreach (var att in emailData.Attachments)
                {
                    var stream = new MemoryStream(att.Content, writable: false);
                    attachmentStreams.Add(stream);
                    simple.Attachments.Add(new Attachment
                    {
                        FileName = att.FileName,
                        ContentType = att.ContentType,
                        RawContent = stream,
                        ContentDisposition = att.IsInline
                            ? AttachmentContentDisposition.INLINE
                            : AttachmentContentDisposition.ATTACHMENT,
                        ContentId = att.IsInline ? att.ContentId : null
                    });
                }
            }

            var request = new SendEmailRequest
            {
                FromEmailAddress = EmailContentHelper.FormatFromAddress(_options.FromEmail, _options.FromName),
                Destination = destination,
                ReplyToAddresses = !string.IsNullOrWhiteSpace(emailData.ReplyTo)
                    ? new List<string> { emailData.ReplyTo }
                    : null,
                Content = new EmailContent
                {
                    Simple = simple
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
        finally
        {
            foreach (var stream in attachmentStreams)
                stream.Dispose();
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
