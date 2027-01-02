using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RecurPixel.Notify.Internal;

/// <summary>
/// Shared email formatting, HTML detection, and sensitive metadata redaction helpers.
/// </summary>
internal static class EmailContentHelper
{
    internal const string CcMetadataKey = "email.cc";
    internal const string BccMetadataKey = "email.bcc";
    internal const string ReplyToMetadataKey = "email.reply_to";
    internal const string AttachmentsMetadataKey = "email.attachments";
    internal const string MaxAttachmentBytesMetadataKey = "email.max_attachment_bytes";
    internal const string IsHtmlMetadataKey = "is_html";

    private static readonly Regex HtmlTagPattern = new(
        @"<\s*(?:!doctype\s+html|html|head|body|table|thead|tbody|tr|td|th|div|span|p|br|hr|h[1-6]|ul|ol|li|a\s|img\s|strong|em|b|i|pre|code|blockquote|section|article|header|footer|style|meta)\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static bool IsHtml(NotificationPayload payload)
    {
        if (payload.Metadata is not null && TryGetBool(payload.Metadata, IsHtmlMetadataKey, out var explicitHtml))
            return explicitHtml;

        return IsHtml(payload.Body);
    }

    internal static bool IsHtml(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return false;

        return HtmlTagPattern.IsMatch(body);
    }

    /// <summary>
    /// Formats an RFC 5322 <c>From</c> header value, returning the bare email address when
    /// <paramref name="fromName"/> is null/whitespace and quoting display names containing specials.
    /// Rejects CR/LF/NUL characters to prevent header injection.
    /// </summary>
    internal static string FormatFromAddress(string fromEmail, string? fromName)
    {
        if (string.IsNullOrWhiteSpace(fromEmail))
            throw new ArgumentException("FromEmail is required.", nameof(fromEmail));

        var email = fromEmail.Trim();
        if (ContainsHeaderInjectionChar(email))
            throw new ArgumentException("FromEmail contains invalid control characters.", nameof(fromEmail));

        if (string.IsNullOrWhiteSpace(fromName))
            return email;

        var name = fromName!.Trim();
        if (ContainsHeaderInjectionChar(name))
            throw new ArgumentException("FromName contains invalid control characters.", nameof(fromName));

        var needsQuoting = name.IndexOfAny([',', ';', ':', '<', '>', '@', '\\', '"', '(', ')', '[', ']']) >= 0;
        if (needsQuoting)
        {
            var escaped = name.Replace("\\", "\\\\").Replace("\"", "\\\"");
            return $"\"{escaped}\" <{email}>";
        }

        return $"{name} <{email}>";
    }

    internal static bool ContainsHeaderInjectionChar(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is '\r' or '\n' or '\0')
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns a shallow copy of <paramref name="metadata"/> without sensitive email keys
    /// (<c>email.bcc</c>, <c>email.attachments</c>), or returns the original reference when absent.
    /// </summary>
    internal static Dictionary<string, object>? StripSensitiveMetadata(Dictionary<string, object>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
            return metadata;

        var hasSensitive = false;
        foreach (var key in metadata.Keys)
        {
            if (IsSensitiveMetadataKey(key))
            {
                hasSensitive = true;
                break;
            }
        }

        if (!hasSensitive)
            return metadata;

        var sanitized = new Dictionary<string, object>(metadata.Count, metadata.Comparer);
        foreach (var kvp in metadata)
        {
            if (!IsSensitiveMetadataKey(kvp.Key))
                sanitized[kvp.Key] = kvp.Value;
        }

        return sanitized;
    }

    internal static bool IsSensitiveMetadataKey(string key) =>
        string.Equals(key, BccMetadataKey, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, AttachmentsMetadataKey, StringComparison.OrdinalIgnoreCase);

    private static bool TryGetBool(Dictionary<string, object> metadata, string key, out bool value)
    {
        value = false;
        foreach (var kvp in metadata)
        {
            if (!string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
                continue;

            if (kvp.Value is bool b)
            {
                value = b;
                return true;
            }

            if (kvp.Value is string s && bool.TryParse(s, out var parsed))
            {
                value = parsed;
                return true;
            }
        }

        return false;
    }
}
