using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RecurPixel.Notify.Internal;

/// <summary>
/// Shared HTTP delivery helpers for bounded response reading, structured failure classification,
/// <c>Retry-After</c> parsing, secret redaction, and hardened handler creation.
/// </summary>
internal static class HttpDeliveryHelper
{
    internal const int MaxErrorBodyBytes = 4096;
    internal const int DefaultBodyReadTimeoutMs = 5000;

    /// <summary>
    /// Reads at most <paramref name="maxBytes"/> bytes from an HTTP response body stream
    /// with a linked read timeout to guard against oversized or slowloris responses.
    /// </summary>
    internal static async Task<string> ReadBoundedSnippetAsync(
        HttpContent? content,
        int maxBytes = MaxErrorBodyBytes,
        int readTimeoutMs = DefaultBodyReadTimeoutMs,
        CancellationToken ct = default)
    {
        if (content is null || maxBytes <= 0)
            return string.Empty;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(readTimeoutMs);
        var readCt = timeoutCts.Token;

        try
        {
#if NET5_0_OR_GREATER
            using var stream = await content.ReadAsStreamAsync(readCt).ConfigureAwait(false);
#else
            using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
#endif
            var buffer = new byte[maxBytes];
            var totalRead = 0;

            while (totalRead < maxBytes)
            {
                var read = await stream.ReadAsync(
                    buffer.AsMemory(totalRead, maxBytes - totalRead),
                    readCt).ConfigureAwait(false);

                if (read == 0)
                    break;

                totalRead += read;
            }

            if (totalRead == 0)
                return string.Empty;

            // If we hit maxBytes exactly, back off any trailing incomplete UTF-8 continuation bytes.
            if (totalRead == maxBytes)
            {
                var safeLen = TrimTrailingIncompleteUtf8(buffer, totalRead);
                return Encoding.UTF8.GetString(buffer, 0, safeLen);
            }

            return Encoding.UTF8.GetString(buffer, 0, totalRead);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "[response body read timed out]";
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return string.Empty;
        }
    }

    internal static FailureKind ClassifyStatusCode(int statusCode) =>
        statusCode switch
        {
            429 => FailureKind.RateLimited,
            408 => FailureKind.Transient,
            >= 500 and <= 599 => FailureKind.Transient,
            400 or 413 or 415 or 422 => FailureKind.InvalidPayload,
            401 or 403 or 404 or 410 => FailureKind.Terminal,
            >= 300 and <= 399 => FailureKind.Terminal,
            >= 400 and <= 499 => FailureKind.Terminal,
            _ => FailureKind.Unknown
        };

    /// <summary>
    /// Classifies a non-success HTTP status code into a structured <see cref="FailureKind"/>.
    /// </summary>
    internal static FailureKind ClassifyStatusCode(HttpStatusCode statusCode) =>
        ClassifyStatusCode((int)statusCode);

    /// <summary>
    /// Extracts a non-negative retry delay from HTTP <c>Retry-After</c> (delta seconds or HTTP date)
    /// or <c>X-RateLimit-Reset-After</c> (fractional seconds).
    /// </summary>
    internal static TimeSpan? ExtractRetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is not null)
        {
            if (retryAfter.Delta.HasValue)
                return retryAfter.Delta.Value > TimeSpan.Zero ? retryAfter.Delta.Value : TimeSpan.Zero;

            if (retryAfter.Date.HasValue)
            {
                var delta = retryAfter.Date.Value - DateTimeOffset.UtcNow;
                return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
            }
        }

        if (response.Headers.TryGetValues("X-RateLimit-Reset-After", out var values))
        {
            var raw = values.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(raw) &&
                double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                !double.IsNaN(seconds) && !double.IsInfinity(seconds))
            {
                return ClampSecondsToTimeSpan(seconds);
            }
        }

        return null;
    }

    internal static TimeSpan ClampSecondsToTimeSpan(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds))
            return TimeSpan.Zero;

        const double maxSeconds = 365.0 * 86400.0;
        var clamped = Math.Min(seconds, maxSeconds);
        return TimeSpan.FromSeconds(clamped);
    }

    /// <summary>
    /// Classifies an exception thrown during HTTP delivery into a structured <see cref="FailureKind"/>.
    /// </summary>
    internal static FailureKind ClassifyException(Exception ex, CancellationToken ct)
    {
        if (ex is SsrfBlockedException || ex.InnerException is SsrfBlockedException)
            return FailureKind.Terminal;

        if (ex is OperationCanceledException && ct.IsCancellationRequested)
            return FailureKind.Unknown;

        if (ex is TaskCanceledException or TimeoutException or HttpRequestException or SocketException or IOException)
            return FailureKind.Transient;

        if (ex is UriFormatException or ArgumentException)
            return FailureKind.InvalidPayload;

        return FailureKind.Unknown;
    }

    /// <summary>
    /// Redacts a secret value from an error string so credentials or secret webhook URLs
    /// never leak into <see cref="NotifyResult.Error"/>, logs, or telemetry.
    /// </summary>
    internal static string RedactSecret(string message, string? secret)
    {
        if (string.IsNullOrEmpty(message) || string.IsNullOrEmpty(secret))
            return message;

        var redacted = message.Replace(secret, "[REDACTED]");
        var encoded = Uri.EscapeDataString(secret);
        if (!string.Equals(encoded, secret, StringComparison.Ordinal))
            redacted = redacted.Replace(encoded, "[REDACTED]");

        return redacted;
    }

    internal static string RedactSecrets(string message, params string?[] secrets)
    {
        var result = message;
        for (var i = 0; i < secrets.Length; i++)
            result = RedactSecret(result, secrets[i]);
        return result;
    }

    internal static string? RedactConnectionStringKey(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return null;

        foreach (var part in connectionString!.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = part.IndexOf('=');
            if (idx > 0 && string.Equals(part.Substring(0, idx).Trim(), "accesskey", StringComparison.OrdinalIgnoreCase))
                return part.Substring(idx + 1).Trim();
        }
        return null;
    }

    private static int TrimTrailingIncompleteUtf8(byte[] buffer, int length)
    {
        var i = length - 1;
        var cont = 0;
        while (i >= 0 && (buffer[i] & 0xC0) == 0x80 && cont < 3)
        {
            i--;
            cont++;
        }

        if (i < 0)
            return length;

        var lead = buffer[i];
        var expected = (lead & 0x80) == 0 ? 1
            : (lead & 0xE0) == 0xC0 ? 2
            : (lead & 0xF0) == 0xE0 ? 3
            : (lead & 0xF8) == 0xF0 ? 4
            : 1;

        var actual = length - i;
        return actual < expected ? i : length;
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Creates a hardened <see cref="SocketsHttpHandler"/> for static adapter clients.
    /// Preserves system proxy settings (<c>UseProxy = true</c>) for enterprise deployments
    /// while disabling cookies and automatic decompression.
    /// </summary>
    internal static SocketsHttpHandler CreateStaticHttpHandler() => new()
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(10),
        MaxResponseHeadersLength = 64
    };
#endif
}
