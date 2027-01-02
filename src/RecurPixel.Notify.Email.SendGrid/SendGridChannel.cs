using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;
using SendGrid;
using SendGrid.Helpers.Mail;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Email channel adapter for Twilio SendGrid.
/// Supports both single send and native batch send (up to 1000 recipients per call).
/// </summary>
public sealed class SendGridChannel : NotificationChannelBase
{
    private readonly SendGridOptions _options;
    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly ILogger<SendGridChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "email";

    /// <summary>Initialises a new instance of <see cref="SendGridChannel"/>.</summary>
    public SendGridChannel(
        IOptions<SendGridOptions> options,
        ILogger<SendGridChannel> logger)
        : this(options, httpClientFactory: null, logger)
    {
    }

    /// <summary>Initialises a new instance of <see cref="SendGridChannel"/> with <see cref="IHttpClientFactory"/>.</summary>
    [ActivatorUtilitiesConstructor]
    public SendGridChannel(
        IOptions<SendGridOptions> options,
        IHttpClientFactory? httpClientFactory,
        ILogger<SendGridChannel> logger)
    {
        _options = options.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        _logger.LogDebug("SendGrid: attempting single send to {Recipient}", payload.To);

        try
        {
            if (!EmailPayloadReader.TryRead(payload, out var emailData, out var validationError))
                return Fail(payload.To, validationError ?? "Invalid email payload.", FailureKind.InvalidPayload);

            var client = CreateClient();
            var from = string.IsNullOrWhiteSpace(_options.FromName)
                ? new EmailAddress(_options.FromEmail)
                : new EmailAddress(_options.FromEmail, _options.FromName);
            var to = new EmailAddress(payload.To);
            var isHtml = EmailContentHelper.IsHtml(payload);
            var message = MailHelper.CreateSingleEmail(
                from,
                to,
                payload.Subject,
                plainTextContent: isHtml ? null : payload.Body,
                htmlContent: isHtml ? payload.Body : null);

            // SendGrid rejects the entire request with HTTP 400 if an address appears in more than one of to/cc/bcc.
            var (dedupCc, dedupBcc) = EmailPayloadReader.DeduplicateRecipients(
                payload.To, emailData!.Cc, emailData.Bcc);

            if (dedupCc.Count > 0)
            {
                message.Personalizations[0].Ccs = dedupCc.Select(addr => new EmailAddress(addr)).ToList();
            }

            if (dedupBcc.Count > 0)
            {
                message.Personalizations[0].Bccs = dedupBcc.Select(addr => new EmailAddress(addr)).ToList();
            }

            if (!string.IsNullOrWhiteSpace(emailData.ReplyTo))
            {
                message.ReplyTo = new EmailAddress(emailData.ReplyTo);
            }

            if (emailData.HasAttachments)
            {
                message.Attachments = emailData.Attachments.Select(att => new Attachment
                {
                    Content = Convert.ToBase64String(att.Content),
                    Filename = att.FileName,
                    Type = att.ContentType,
                    Disposition = att.IsInline ? "inline" : "attachment",
                    ContentId = att.IsInline ? att.ContentId : null
                }).ToList();
            }

            var response = await client.SendEmailAsync(message, ct).ConfigureAwait(false);
            var statusCode = (int)response.StatusCode;

            if (statusCode is >= 200 and < 300)
            {
                var messageId = response.Headers
                    .FirstOrDefault(h => string.Equals(h.Key, "X-Message-Id", StringComparison.OrdinalIgnoreCase)).Value?
                    .FirstOrDefault();

                return new NotifyResult
                {
                    Success = true,
                    Channel = ChannelName,
                    Provider = "sendgrid",
                    ProviderId = messageId,
                    StatusCode = statusCode,
                    Recipient = payload.To,
                    SentAt = DateTime.UtcNow
                };
            }

            var body = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Body, ct: ct).ConfigureAwait(false);
            var safeBody = HttpDeliveryHelper.RedactSecret(body, _options.ApiKey);

            return Fail(
                payload.To,
                $"SendGrid returned {response.StatusCode}: {safeBody}",
                HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                statusCode,
                ExtractRetryAfter(response));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(
                payload.To,
                HttpDeliveryHelper.RedactSecret(ex.Message, _options.ApiKey),
                HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    /// <summary>
    /// Sends to multiple recipients using SendGrid's native batch endpoint (up to 1000 per call).
    /// Falls back to <see cref="NotificationChannelBase.SendBulkAsync"/> when payloads carry
    /// distinct bodies or duplicate recipient addresses so content never leaks across recipients.
    /// </summary>
    public override async Task<BulkNotifyResult> SendBulkAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct = default)
    {
        if (payloads is null) throw new ArgumentNullException(nameof(payloads));
        if (payloads.Count == 0)
            return new BulkNotifyResult { Results = Array.Empty<NotifyResult>(), Channel = ChannelName, UsedNativeBatch = false };

        var first = payloads[0];
        var firstIsHtml = EmailContentHelper.IsHtml(first);
        var uniformBody = payloads.All(p =>
            string.Equals(p.Body, first.Body, StringComparison.Ordinal) &&
            EmailContentHelper.IsHtml(p) == firstIsHtml);
        var uniqueTos = payloads.Select(p => p.To).Distinct(StringComparer.OrdinalIgnoreCase).Count() == payloads.Count;

        var hasRichFields = payloads.Any(p =>
            !EmailPayloadReader.TryRead(p, out var d, out _) || d!.HasAnyFields);

        if (!uniformBody || !uniqueTos || hasRichFields)
            return await base.SendBulkAsync(payloads, ct).ConfigureAwait(false);

        var allResults = new List<NotifyResult>(payloads.Count);
        var client = CreateClient();
        var from = string.IsNullOrWhiteSpace(_options.FromName)
            ? new EmailAddress(_options.FromEmail)
            : new EmailAddress(_options.FromEmail, _options.FromName);

        foreach (var chunk in payloads.Chunk(1000))
        {
            ct.ThrowIfCancellationRequested();

            var personalizations = chunk.Select(p => new Personalization
            {
                Tos = new List<EmailAddress> { new(p.To) },
                Subject = p.Subject
            }).ToList();

            var message = new SendGridMessage
            {
                From = from,
                Personalizations = personalizations,
                HtmlContent = firstIsHtml ? first.Body : null,
                PlainTextContent = firstIsHtml ? null : first.Body
            };

            try
            {
                var response = await client.SendEmailAsync(message, ct).ConfigureAwait(false);
                var statusCode = (int)response.StatusCode;

                if (statusCode is >= 200 and < 300)
                {
                    var messageId = response.Headers
                        .FirstOrDefault(h => string.Equals(h.Key, "X-Message-Id", StringComparison.OrdinalIgnoreCase)).Value?
                        .FirstOrDefault();

                    foreach (var payload in chunk)
                    {
                        allResults.Add(new NotifyResult
                        {
                            Success = true,
                            Channel = ChannelName,
                            Provider = "sendgrid",
                            ProviderId = messageId,
                            StatusCode = statusCode,
                            Recipient = payload.To,
                            SentAt = DateTime.UtcNow
                        });
                    }
                }
                else
                {
                    var body = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Body, ct: ct).ConfigureAwait(false);
                    var safeBody = HttpDeliveryHelper.RedactSecret(body, _options.ApiKey);
                    var kind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                    var retryAfter = ExtractRetryAfter(response);
                    var error = $"SendGrid returned {response.StatusCode}: {safeBody}";

                    foreach (var payload in chunk)
                        allResults.Add(Fail(payload.To, error, kind, statusCode, retryAfter));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var safeError = HttpDeliveryHelper.RedactSecret(ex.Message, _options.ApiKey);
                var kind = HttpDeliveryHelper.ClassifyException(ex, ct);
                foreach (var payload in chunk)
                    allResults.Add(Fail(payload.To, safeError, kind));
            }
        }

        return new BulkNotifyResult
        {
            Results = allResults,
            Channel = ChannelName,
            UsedNativeBatch = true
        };
    }

    private SendGridClient CreateClient() =>
        _httpClientFactory is not null
            ? new SendGridClient(_httpClientFactory.CreateClient("email:sendgrid"), _options.ApiKey)
            : new SendGridClient(_options.ApiKey);

    private static TimeSpan? ExtractRetryAfter(Response response)
    {
        var ra = response.Headers?.RetryAfter;
        if (ra is null) return null;
        if (ra.Delta.HasValue) return ra.Delta.Value > TimeSpan.Zero ? ra.Delta.Value : TimeSpan.Zero;
        if (ra.Date.HasValue)
        {
            var delta = ra.Date.Value - DateTimeOffset.UtcNow;
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }
        return null;
    }

    private NotifyResult Fail(
        string to,
        string error,
        FailureKind kind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "sendgrid",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}
