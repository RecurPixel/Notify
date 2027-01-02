using Azure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Email.AzureCommEmail;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Azure Communication Services Email.
/// Bulk is handled by the base class loop — ACS Email has no native batch API.
/// </summary>
public sealed class AzureCommEmailChannel : NotificationChannelBase
{
    private readonly AzureCommEmailOptions _options;
    private readonly IAzureCommEmailClient _client;
    private readonly ILogger<AzureCommEmailChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "email";

    /// <summary>Initialises a new instance of <see cref="AzureCommEmailChannel"/>.</summary>
    public AzureCommEmailChannel(
        IOptions<AzureCommEmailOptions> options,
        IAzureCommEmailClient client,
        ILogger<AzureCommEmailChannel> logger)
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
        _logger.LogDebug("AzureCommEmail: sending email to {To}", payload.To);

        try
        {
            if (!EmailPayloadReader.TryRead(payload, out var emailData, out var validationError))
                return Fail(payload.To, validationError ?? "Invalid email payload.", FailureKind.InvalidPayload);

            // ACS Email requires a bare sender address; display names are configured in Azure Portal.
            var from = _options.FromEmail.Trim();
            var isHtml = EmailContentHelper.IsHtml(payload);

            string? messageId;
            if (_client is IAzureCommEmailRichClient richClient)
            {
                messageId = await richClient.SendAsync(
                    senderAddress: from,
                    recipientAddress: payload.To,
                    subject: payload.Subject ?? string.Empty,
                    html: isHtml ? payload.Body : null,
                    plainText: isHtml ? null : payload.Body,
                    cc: emailData!.Cc,
                    bcc: emailData.Bcc,
                    replyTo: emailData.ReplyTo,
                    attachments: emailData.Attachments,
                    ct: ct).ConfigureAwait(false);
            }
            else if (emailData!.HasAnyFields)
            {
                return Fail(
                    payload.To,
                    "The registered IAzureCommEmailClient implementation does not support CC, BCC, Reply-To, or attachments.",
                    FailureKind.InvalidPayload);
            }
            else
            {
                messageId = await _client.SendAsync(
                    senderAddress: from,
                    recipientAddress: payload.To,
                    subject: payload.Subject ?? string.Empty,
                    html: isHtml ? payload.Body : null,
                    plainText: isHtml ? null : payload.Body,
                    ct: ct).ConfigureAwait(false);
            }

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "azurecommemail",
                ProviderId = messageId,
                Recipient = payload.To,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (RequestFailedException ex)
        {
            var accessKey = HttpDeliveryHelper.RedactConnectionStringKey(_options.ConnectionString);
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ConnectionString, accessKey);
            return Fail(payload.To, safeError, HttpDeliveryHelper.ClassifyStatusCode(ex.Status), ex.Status);
        }
        catch (Exception ex)
        {
            var accessKey = HttpDeliveryHelper.RedactConnectionStringKey(_options.ConnectionString);
            var safeError = HttpDeliveryHelper.RedactSecrets(ex.Message, _options.ConnectionString, accessKey);
            return Fail(payload.To, safeError, HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    private NotifyResult Fail(string to, string error, FailureKind kind, int? statusCode = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "azurecommemail",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        SentAt = DateTime.UtcNow
    };
}
