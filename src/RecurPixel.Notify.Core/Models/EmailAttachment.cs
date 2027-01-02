using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

/// <summary>
/// Represents an immutable email attachment (regular or inline <c>cid:</c>) backed by a byte array
/// so it can be safely retried, fanned out across fallbacks, or inspected without stream lifetime issues.
/// </summary>
public sealed class EmailAttachment
{
    /// <summary>Sanitized file name with directory components stripped.</summary>
    public string FileName { get; }

    /// <summary>Raw attachment bytes.</summary>
    public byte[] Content { get; }

    /// <summary>MIME content type (defaults to <c>application/octet-stream</c>).</summary>
    public string ContentType { get; }

    /// <summary>Optional Content-ID for inline <c>cid:</c> references in HTML email bodies.</summary>
    public string? ContentId { get; }

    /// <summary>True when <see cref="ContentId"/> is specified (inline attachment).</summary>
    public bool IsInline => !string.IsNullOrWhiteSpace(ContentId);

    private EmailAttachment(string fileName, byte[] content, string contentType, string? contentId)
    {
        FileName = fileName;
        Content = content;
        ContentType = contentType;
        ContentId = contentId;
    }

    /// <summary>
    /// Creates an <see cref="EmailAttachment"/> from an in-memory byte array.
    /// Copies the array defensively so caller mutations cannot corrupt queued retries.
    /// </summary>
    public static EmailAttachment FromBytes(
        string fileName,
        byte[] content,
        string contentType = "application/octet-stream",
        string? contentId = null)
    {
        if (content is null)
            throw new ArgumentNullException(nameof(content));

        var sanitizedName = SanitizeFileName(fileName);
        var sanitizedContentType = ValidateContentType(contentType);
        var sanitizedContentId = ValidateContentId(contentId);

        var copy = new byte[content.Length];
        Buffer.BlockCopy(content, 0, copy, 0, content.Length);
        return new EmailAttachment(sanitizedName, copy, sanitizedContentType, sanitizedContentId);
    }

    /// <summary>
    /// Reads a stream into an <see cref="EmailAttachment"/> enforcing a strict byte ceiling.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maxBytes"/> is not positive.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the stream exceeds <paramref name="maxBytes"/>.</exception>
    public static async Task<EmailAttachment> FromStreamAsync(
        string fileName,
        Stream stream,
        string contentType = "application/octet-stream",
        string? contentId = null,
        long maxBytes = EmailPayloadExtensions.DefaultMaxTotalAttachmentBytes,
        CancellationToken ct = default)
    {
        if (stream is null)
            throw new ArgumentNullException(nameof(stream));
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "maxBytes must be greater than zero.");

        var sanitizedName = SanitizeFileName(fileName);
        var sanitizedContentType = ValidateContentType(contentType);
        var sanitizedContentId = ValidateContentId(contentId);

        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;

        while (true)
        {
#if NET5_0_OR_GREATER
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
#else
            var read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
#endif
            if (read == 0)
                break;

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidOperationException(
                    $"Attachment '{sanitizedName}' exceeds the maximum allowed size of {maxBytes} bytes.");
            }

            ms.Write(buffer, 0, read);
        }

        return new EmailAttachment(sanitizedName, ms.ToArray(), sanitizedContentType, sanitizedContentId);
    }

    internal static string SanitizeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("Attachment file name is required.", nameof(fileName));

        if (EmailContentHelper.ContainsHeaderInjectionChar(fileName))
            throw new ArgumentException("Attachment file name contains invalid control characters.", nameof(fileName));

        var trimmed = fileName.Trim();
        // Split on both POSIX and Windows separators so cross-platform paths cannot leak directories.
        var lastSep = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        var baseName = lastSep >= 0 ? trimmed.Substring(lastSep + 1) : trimmed;
        baseName = Path.GetFileName(baseName).Trim();

        if (string.IsNullOrWhiteSpace(baseName) || baseName == "." || baseName == "..")
            throw new ArgumentException("Attachment file name is invalid after sanitization.", nameof(fileName));

        if (EmailContentHelper.ContainsHeaderInjectionChar(baseName))
            throw new ArgumentException("Attachment file name contains invalid control characters.", nameof(fileName));

        return baseName;
    }

    internal static string ValidateContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return "application/octet-stream";

        var trimmed = contentType!.Trim();
        if (EmailContentHelper.ContainsHeaderInjectionChar(trimmed))
            throw new ArgumentException("Attachment content type contains invalid control characters.", nameof(contentType));

        return trimmed;
    }

    internal static string? ValidateContentId(string? contentId)
    {
        if (string.IsNullOrWhiteSpace(contentId))
            return null;

        var trimmed = contentId!.Trim();
        if (EmailContentHelper.ContainsHeaderInjectionChar(trimmed))
            throw new ArgumentException("Attachment content ID contains invalid control characters.", nameof(contentId));

        // Normalize angle brackets / cid: prefix away so each adapter formats per provider spec.
        if (trimmed.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed.Substring(4).Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[trimmed.Length - 1] == '>')
            trimmed = trimmed.Substring(1, trimmed.Length - 2).Trim();

        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }
}
