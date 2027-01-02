using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for AWS Simple Notification Service SMS delivery.
/// Bulk sending is handled by <see cref="NotificationChannelBase.SendBulkAsync"/>.
/// </summary>
public sealed class AwsSnsChannel : NotificationChannelBase
{
    private readonly AwsSnsOptions _options;
    private readonly IAmazonSimpleNotificationService _sns;
    private readonly ILogger<AwsSnsChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "sms";

    /// <summary>Initialises a new instance of <see cref="AwsSnsChannel"/>.</summary>
    public AwsSnsChannel(
        IOptions<AwsSnsOptions> options,
        IAmazonSimpleNotificationService sns,
        ILogger<AwsSnsChannel> logger)
    {
        _options = options.Value;
        _sns = sns;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        _logger.LogDebug("AwsSns: sending SMS to {To}", payload.To);

        try
        {
            var attributes = new Dictionary<string, MessageAttributeValue>
            {
                ["AWS.SNS.SMS.SMSType"] = new MessageAttributeValue
                {
                    DataType = "String",
                    StringValue = string.IsNullOrWhiteSpace(_options.SmsType) ? "Transactional" : _options.SmsType
                }
            };

            // AWS SNS rejects empty String message attributes with InvalidParameterValueException.
            if (!string.IsNullOrWhiteSpace(_options.SenderId))
            {
                attributes["AWS.SNS.SMS.SenderID"] = new MessageAttributeValue
                {
                    DataType = "String",
                    StringValue = _options.SenderId
                };
            }

            var request = new PublishRequest
            {
                PhoneNumber = payload.To,
                Message = payload.Body ?? string.Empty,
                MessageAttributes = attributes
            };

            var response = await _sns.PublishAsync(request, ct).ConfigureAwait(false);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "awssns",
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
        Provider = "awssns",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        SentAt = DateTime.UtcNow
    };
}
