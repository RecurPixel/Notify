using System;
using System.Collections.Generic;
using System.Linq;
#if NET8_0_OR_GREATER
using System.Text.Json;
#endif

namespace RecurPixel.Notify.Internal;

/// <summary>
/// Parsed and validated email-specific addressing and attachment metadata for a single payload.
/// </summary>
internal sealed class EmailPayloadData
{
    public IReadOnlyList<string> Cc { get; }
    public IReadOnlyList<string> Bcc { get; }
    public string? ReplyTo { get; }
    public IReadOnlyList<EmailAttachment> Attachments { get; }
    public long TotalRawAttachmentBytes { get; }
    public long TotalBase64AttachmentBytes { get; }
    public long MaxTotalAttachmentBytes { get; }

    public bool HasAttachments => Attachments.Count > 0;
    public bool HasAnyFields => Cc.Count > 0 || Bcc.Count > 0 || ReplyTo is not null || Attachments.Count > 0;

    public EmailPayloadData(
        IReadOnlyList<string> cc,
        IReadOnlyList<string> bcc,
        string? replyTo,
        IReadOnlyList<EmailAttachment> attachments,
        long totalRawAttachmentBytes,
        long totalBase64AttachmentBytes,
        long maxTotalAttachmentBytes)
    {
        Cc = cc;
        Bcc = bcc;
        ReplyTo = replyTo;
        Attachments = attachments;
        TotalRawAttachmentBytes = totalRawAttachmentBytes;
        TotalBase64AttachmentBytes = totalBase64AttachmentBytes;
        MaxTotalAttachmentBytes = maxTotalAttachmentBytes;
    }
}

/// <summary>
/// Reads and validates <c>email.*</c> metadata keys from <see cref="NotificationPayload.Metadata"/>.
/// Handles both native CLR collections and <c>JsonElement</c> values on .NET 8+.
/// </summary>
internal static class EmailPayloadReader
{
    private static readonly IReadOnlyList<string> EmptyStrings = Array.Empty<string>();
    private static readonly IReadOnlyList<EmailAttachment> EmptyAttachments = Array.Empty<EmailAttachment>();

    internal static long ComputeBase64Length(long rawBytes)
        => rawBytes <= 0 ? 0 : 4L * ((rawBytes + 2) / 3);

    internal static bool TryRead(
        NotificationPayload payload,
        out EmailPayloadData? data,
        out string? error)
    {
        data = null;
        error = null;

        if (payload.To is null || EmailContentHelper.ContainsHeaderInjectionChar(payload.To))
        {
            error = "Recipient address contains invalid control characters.";
            return false;
        }

        var metadata = payload.Metadata;
        if (metadata is null || metadata.Count == 0)
        {
            data = new EmailPayloadData(
                EmptyStrings,
                EmptyStrings,
                null,
                EmptyAttachments,
                0,
                0,
                EmailPayloadExtensions.DefaultMaxTotalAttachmentBytes);
            return true;
        }

        if (!TryReadAddresses(metadata, EmailContentHelper.CcMetadataKey, out var cc, out error))
            return false;

        if (!TryReadAddresses(metadata, EmailContentHelper.BccMetadataKey, out var bcc, out error))
            return false;

        if (!TryReadReplyTo(metadata, out var replyTo, out error))
            return false;

        if (!TryReadMaxAttachmentBytes(metadata, out var maxBytes, out error))
            return false;

        if (!TryReadAttachments(metadata, out var attachments, out error))
            return false;

        long totalRaw = 0;
        long totalBase64 = 0;
        for (var i = 0; i < attachments.Count; i++)
        {
            var len = attachments[i].Content.LongLength;
            totalRaw += len;
            totalBase64 += ComputeBase64Length(len);
        }

        if (totalRaw > maxBytes)
        {
            error = $"Total attachment size ({totalRaw} bytes) exceeds the maximum allowed limit ({maxBytes} bytes).";
            return false;
        }

        data = new EmailPayloadData(cc, bcc, replyTo, attachments, totalRaw, totalBase64, maxBytes);
        return true;
    }

    /// <summary>
    /// Deduplicates recipient addresses case-insensitively across To, CC, and BCC
    /// so SendGrid never rejects the request with HTTP 400.
    /// </summary>
    internal static (List<string> Cc, List<string> Bcc) DeduplicateRecipients(
        string to,
        IReadOnlyList<string> cc,
        IReadOnlyList<string> bcc)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(to))
            seen.Add(to.Trim());

        var dedupCc = new List<string>(cc.Count);
        for (var i = 0; i < cc.Count; i++)
        {
            var addr = cc[i].Trim();
            if (addr.Length > 0 && seen.Add(addr))
                dedupCc.Add(addr);
        }

        var dedupBcc = new List<string>(bcc.Count);
        for (var i = 0; i < bcc.Count; i++)
        {
            var addr = bcc[i].Trim();
            if (addr.Length > 0 && seen.Add(addr))
                dedupBcc.Add(addr);
        }

        return (dedupCc, dedupBcc);
    }

    private static bool TryGetValueIgnoreCase(
        Dictionary<string, object> metadata,
        string key,
        out object? value)
    {
        if (metadata.TryGetValue(key, out value))
            return true;

        foreach (var kvp in metadata)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kvp.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryReadAddresses(
        Dictionary<string, object> metadata,
        string key,
        out IReadOnlyList<string> addresses,
        out string? error)
    {
        addresses = EmptyStrings;
        error = null;

        if (!TryGetValueIgnoreCase(metadata, key, out var raw) || raw is null)
            return true;

        var list = new List<string>();

        if (raw is string single)
        {
            if (!TryAddAddress(list, single, key, out error))
                return false;
        }
        else if (raw is IEnumerable<string> enumerable)
        {
            foreach (var item in enumerable)
            {
                if (!TryAddAddress(list, item, key, out error))
                    return false;
            }
        }
#if NET8_0_OR_GREATER
        else if (raw is JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                if (!TryAddAddress(list, el.GetString(), key, out error))
                    return false;
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        error = $"Metadata key '{key}' contains a non-string entry.";
                        return false;
                    }

                    if (!TryAddAddress(list, item.GetString(), key, out error))
                        return false;
                }
            }
            else if (el.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                error = $"Metadata key '{key}' must be a string or array of strings.";
                return false;
            }
        }
#endif
        else
        {
            error = $"Metadata key '{key}' must be a string or collection of strings.";
            return false;
        }

        addresses = list;
        return true;
    }

    private static bool TryAddAddress(List<string> list, string? raw, string key, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var trimmed = raw!.Trim();
        if (EmailContentHelper.ContainsHeaderInjectionChar(trimmed))
        {
            error = $"Address in '{key}' contains invalid control characters.";
            return false;
        }

        list.Add(trimmed);
        return true;
    }

    private static bool TryReadReplyTo(
        Dictionary<string, object> metadata,
        out string? replyTo,
        out string? error)
    {
        replyTo = null;
        error = null;

        if (!TryGetValueIgnoreCase(metadata, EmailContentHelper.ReplyToMetadataKey, out var raw) || raw is null)
            return true;

        string? value;
        if (raw is string str)
        {
            value = str;
        }
#if NET8_0_OR_GREATER
        else if (raw is JsonElement el)
        {
            if (el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                return true;
            if (el.ValueKind != JsonValueKind.String)
            {
                error = $"Metadata key '{EmailContentHelper.ReplyToMetadataKey}' must be a string.";
                return false;
            }
            value = el.GetString();
        }
#endif
        else
        {
            error = $"Metadata key '{EmailContentHelper.ReplyToMetadataKey}' must be a string.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(value))
            return true;

        var trimmed = value!.Trim();
        if (EmailContentHelper.ContainsHeaderInjectionChar(trimmed))
        {
            error = "Reply-To address contains invalid control characters.";
            return false;
        }

        replyTo = trimmed;
        return true;
    }

    private static bool TryReadMaxAttachmentBytes(
        Dictionary<string, object> metadata,
        out long maxBytes,
        out string? error)
    {
        maxBytes = EmailPayloadExtensions.DefaultMaxTotalAttachmentBytes;
        error = null;

        if (!TryGetValueIgnoreCase(metadata, EmailContentHelper.MaxAttachmentBytesMetadataKey, out var raw) || raw is null)
            return true;

        long parsed;
        if (raw is long l)
            parsed = l;
        else if (raw is int i)
            parsed = i;
#if NET8_0_OR_GREATER
        else if (raw is JsonElement el && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var jl))
            parsed = jl;
#endif
        else
        {
            error = $"Metadata key '{EmailContentHelper.MaxAttachmentBytesMetadataKey}' must be a positive integer.";
            return false;
        }

        if (parsed <= 0)
        {
            error = $"Metadata key '{EmailContentHelper.MaxAttachmentBytesMetadataKey}' must be greater than zero.";
            return false;
        }

        maxBytes = parsed;
        return true;
    }

    private static bool TryReadAttachments(
        Dictionary<string, object> metadata,
        out IReadOnlyList<EmailAttachment> attachments,
        out string? error)
    {
        attachments = EmptyAttachments;
        error = null;

        if (!TryGetValueIgnoreCase(metadata, EmailContentHelper.AttachmentsMetadataKey, out var raw) || raw is null)
            return true;

        var list = new List<EmailAttachment>();

        if (raw is EmailAttachment single)
        {
            list.Add(single);
        }
        else if (raw is IEnumerable<EmailAttachment> enumerable)
        {
            foreach (var item in enumerable)
            {
                if (item is null)
                    continue;
                list.Add(item);
            }
        }
#if NET8_0_OR_GREATER
        else if (raw is JsonElement el)
        {
            if (el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                return true;

            if (el.ValueKind != JsonValueKind.Array)
            {
                error = $"Metadata key '{EmailContentHelper.AttachmentsMetadataKey}' must be an array of attachments.";
                return false;
            }

            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    error = "Each email attachment entry must be an object.";
                    return false;
                }

                try
                {
                    var fileName = GetJsonStringIgnoreCase(item, "fileName") ?? GetJsonStringIgnoreCase(item, "filename") ?? string.Empty;
                    var contentB64 = GetJsonStringIgnoreCase(item, "content") ?? string.Empty;
                    var contentType = GetJsonStringIgnoreCase(item, "contentType") ?? GetJsonStringIgnoreCase(item, "content_type") ?? "application/octet-stream";
                    var contentId = GetJsonStringIgnoreCase(item, "contentId") ?? GetJsonStringIgnoreCase(item, "content_id");

                    var bytes = Convert.FromBase64String(contentB64);
                    list.Add(EmailAttachment.FromBytes(fileName, bytes, contentType, contentId));
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException)
                {
                    error = $"Invalid email attachment entry: {ex.Message}";
                    return false;
                }
            }
        }
#endif
        else
        {
            error = $"Metadata key '{EmailContentHelper.AttachmentsMetadataKey}' must be a collection of EmailAttachment.";
            return false;
        }

        // Re-validate in case an EmailAttachment was deserialized or mutated via reflection.
        for (var i = 0; i < list.Count; i++)
        {
            var att = list[i];
            if (string.IsNullOrWhiteSpace(att.FileName) ||
                EmailContentHelper.ContainsHeaderInjectionChar(att.FileName) ||
                EmailContentHelper.ContainsHeaderInjectionChar(att.ContentType) ||
                (att.ContentId is not null && EmailContentHelper.ContainsHeaderInjectionChar(att.ContentId)))
            {
                error = "Attachment contains invalid header characters.";
                return false;
            }
        }

        attachments = list;
        return true;
    }

#if NET8_0_OR_GREATER
    private static string? GetJsonStringIgnoreCase(JsonElement obj, string propertyName)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.String)
            {
                return prop.Value.GetString();
            }
        }
        return null;
    }
#endif
}
