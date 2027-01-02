using System;
using System.Collections.Generic;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

/// <summary>
/// Reserved metadata keys used by email adapters for CC, BCC, Reply-To, and attachments.
/// Non-email channels ignore these keys silently.
/// </summary>
public static class EmailMetadataKeys
{
    /// <summary>CC email addresses (<see cref="IReadOnlyList{T}"/> of <see cref="string"/>).</summary>
    public const string Cc = EmailContentHelper.CcMetadataKey;

    /// <summary>BCC email addresses (<see cref="IReadOnlyList{T}"/> of <see cref="string"/>). Stripped from logs and results.</summary>
    public const string Bcc = EmailContentHelper.BccMetadataKey;

    /// <summary>Reply-To email address (<see cref="string"/>).</summary>
    public const string ReplyTo = EmailContentHelper.ReplyToMetadataKey;

    /// <summary>Email attachments (<see cref="IReadOnlyList{T}"/> of <see cref="EmailAttachment"/>). Stripped from logs and results.</summary>
    public const string Attachments = EmailContentHelper.AttachmentsMetadataKey;

    /// <summary>Per-payload maximum combined raw attachment bytes (<see cref="long"/>).</summary>
    public const string MaxAttachmentBytes = EmailContentHelper.MaxAttachmentBytesMetadataKey;
}

/// <summary>
/// Fluent extension methods for attaching email-specific addressing (CC, BCC, Reply-To)
/// and attachments onto a <see cref="NotificationPayload"/> without bloating core payloads
/// for non-email channels.
/// </summary>
public static class EmailPayloadExtensions
{
    /// <summary>Default maximum combined raw attachment size per email (10 MB).</summary>
    public const long DefaultMaxTotalAttachmentBytes = 10L * 1024 * 1024;

    /// <summary>Appends one or more CC email addresses.</summary>
    public static NotificationPayload WithCc(this NotificationPayload payload, params string[] addresses)
        => payload.WithCc((IEnumerable<string>)addresses);

    /// <summary>Appends CC email addresses.</summary>
    public static NotificationPayload WithCc(this NotificationPayload payload, IEnumerable<string> addresses)
        => AppendAddresses(payload, EmailMetadataKeys.Cc, addresses);

    /// <summary>Appends one or more BCC email addresses.</summary>
    public static NotificationPayload WithBcc(this NotificationPayload payload, params string[] addresses)
        => payload.WithBcc((IEnumerable<string>)addresses);

    /// <summary>Appends BCC email addresses.</summary>
    public static NotificationPayload WithBcc(this NotificationPayload payload, IEnumerable<string> addresses)
        => AppendAddresses(payload, EmailMetadataKeys.Bcc, addresses);

    /// <summary>Sets the Reply-To email address.</summary>
    public static NotificationPayload WithReplyTo(this NotificationPayload payload, string address)
    {
        if (payload is null) throw new ArgumentNullException(nameof(payload));
        if (string.IsNullOrWhiteSpace(address))
            throw new ArgumentException("Reply-To address is required.", nameof(address));

        var trimmed = address.Trim();
        if (EmailContentHelper.ContainsHeaderInjectionChar(trimmed))
            throw new ArgumentException("Reply-To address contains invalid control characters.", nameof(address));

        var metadata = EnsureMetadata(payload);
        metadata[EmailMetadataKeys.ReplyTo] = trimmed;
        return payload;
    }

    /// <summary>Appends an <see cref="EmailAttachment"/> to the payload.</summary>
    public static NotificationPayload WithAttachment(this NotificationPayload payload, EmailAttachment attachment)
    {
        if (payload is null) throw new ArgumentNullException(nameof(payload));
        if (attachment is null) throw new ArgumentNullException(nameof(attachment));

        var metadata = EnsureMetadata(payload);
        var list = GetOrCreateAttachmentList(metadata);
        list.Add(attachment);
        return payload;
    }

    /// <summary>Appends an inline (<c>cid:</c>) attachment for HTML email bodies.</summary>
    public static NotificationPayload WithInlineAttachment(
        this NotificationPayload payload,
        string fileName,
        byte[] content,
        string contentType,
        string contentId)
    {
        if (string.IsNullOrWhiteSpace(contentId))
            throw new ArgumentException("contentId is required for inline attachments.", nameof(contentId));

        var attachment = EmailAttachment.FromBytes(fileName, content, contentType, contentId);
        return payload.WithAttachment(attachment);
    }

    /// <summary>Overrides the maximum combined raw attachment bytes allowed for this payload.</summary>
    public static NotificationPayload WithMaxAttachmentBytes(this NotificationPayload payload, long maxBytes)
    {
        if (payload is null) throw new ArgumentNullException(nameof(payload));
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "maxBytes must be greater than zero.");

        var metadata = EnsureMetadata(payload);
        metadata[EmailMetadataKeys.MaxAttachmentBytes] = maxBytes;
        return payload;
    }

    private static NotificationPayload AppendAddresses(
        NotificationPayload payload,
        string key,
        IEnumerable<string> addresses)
    {
        if (payload is null) throw new ArgumentNullException(nameof(payload));
        if (addresses is null) throw new ArgumentNullException(nameof(addresses));

        var metadata = EnsureMetadata(payload);
        var list = GetOrCreateStringList(metadata, key);

        foreach (var raw in addresses)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var trimmed = raw.Trim();
            if (EmailContentHelper.ContainsHeaderInjectionChar(trimmed))
                throw new ArgumentException($"Address for '{key}' contains invalid control characters.", nameof(addresses));

            list.Add(trimmed);
        }

        return payload;
    }

    private static Dictionary<string, object> EnsureMetadata(NotificationPayload payload)
    {
        if (payload.Metadata is null)
            payload.Metadata = new Dictionary<string, object>();

        return payload.Metadata;
    }

    private static List<string> GetOrCreateStringList(Dictionary<string, object> metadata, string key)
    {
        if (metadata.TryGetValue(key, out var existing))
        {
            if (existing is List<string> existingList)
                return existingList;

            if (existing is IEnumerable<string> enumerable)
            {
                var copy = new List<string>(enumerable);
                metadata[key] = copy;
                return copy;
            }
        }

        var list = new List<string>();
        metadata[key] = list;
        return list;
    }

    private static List<EmailAttachment> GetOrCreateAttachmentList(Dictionary<string, object> metadata)
    {
        if (metadata.TryGetValue(EmailMetadataKeys.Attachments, out var existing))
        {
            if (existing is List<EmailAttachment> existingList)
                return existingList;

            if (existing is IEnumerable<EmailAttachment> enumerable)
            {
                var copy = new List<EmailAttachment>(enumerable);
                metadata[EmailMetadataKeys.Attachments] = copy;
                return copy;
            }
        }

        var list = new List<EmailAttachment>();
        metadata[EmailMetadataKeys.Attachments] = list;
        return list;
    }
}
