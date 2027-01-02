using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Communication.Email;
using AcsEmailAttachment = Azure.Communication.Email.EmailAttachment;

namespace RecurPixel.Notify.Email.AzureCommEmail;

/// <summary>
/// Internal extended client contract supporting CC, BCC, Reply-To, and attachments
/// without altering the public <see cref="IAzureCommEmailClient"/> interface.
/// </summary>
internal interface IAzureCommEmailRichClient : IAzureCommEmailClient
{
    Task<string?> SendAsync(
        string senderAddress,
        string recipientAddress,
        string subject,
        string? html,
        string? plainText,
        IReadOnlyList<string> cc,
        IReadOnlyList<string> bcc,
        string? replyTo,
        IReadOnlyList<RecurPixel.Notify.EmailAttachment> attachments,
        CancellationToken ct);
}

/// <summary>
/// Production wrapper around <see cref="EmailClient"/>.
/// </summary>
internal sealed class AzureCommEmailClientWrapper : IAzureCommEmailRichClient
{
    private readonly EmailClient _client;

    public AzureCommEmailClientWrapper(EmailClient client)
    {
        _client = client;
    }

    public Task<string?> SendAsync(
        string senderAddress,
        string recipientAddress,
        string subject,
        string? html,
        string? plainText,
        CancellationToken ct)
        => SendAsync(
            senderAddress,
            recipientAddress,
            subject,
            html,
            plainText,
            Array.Empty<string>(),
            Array.Empty<string>(),
            replyTo: null,
            Array.Empty<RecurPixel.Notify.EmailAttachment>(),
            ct);

    public async Task<string?> SendAsync(
        string senderAddress,
        string recipientAddress,
        string subject,
        string? html,
        string? plainText,
        IReadOnlyList<string> cc,
        IReadOnlyList<string> bcc,
        string? replyTo,
        IReadOnlyList<RecurPixel.Notify.EmailAttachment> attachments,
        CancellationToken ct)
    {
        var recipients = new EmailRecipients(
            to: new List<EmailAddress> { new(recipientAddress) },
            cc: cc.Count > 0 ? cc.Select(addr => new EmailAddress(addr)).ToList() : null,
            bcc: bcc.Count > 0 ? bcc.Select(addr => new EmailAddress(addr)).ToList() : null);

        var message = new EmailMessage(
            senderAddress: senderAddress,
            content: new EmailContent(subject)
            {
                Html = html,
                PlainText = plainText
            },
            recipients: recipients);

        if (!string.IsNullOrWhiteSpace(replyTo))
            message.ReplyTo.Add(new EmailAddress(replyTo));

        foreach (var att in attachments)
        {
            var acsAtt = new AcsEmailAttachment(att.FileName, att.ContentType, BinaryData.FromBytes(att.Content));
            if (att.IsInline)
                acsAtt.ContentId = att.ContentId;
            message.Attachments.Add(acsAtt);
        }

        var operation = await _client.SendAsync(WaitUntil.Completed, message, ct).ConfigureAwait(false);
        return operation.Id;
    }
}
