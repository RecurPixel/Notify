using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RecurPixel.Notify.Internal;

/// <summary>
/// Exception thrown by <see cref="SsrfGuard"/> when a target URL or resolved IP address
/// violates outbound SSRF policy.
/// </summary>
internal sealed class SsrfBlockedException : HttpRequestException
{
    internal SsrfBlockedException(string message) : base(message) { }
}

/// <summary>
/// Validates outbound URLs and DNS-resolved IP addresses against SSRF targets
/// (loopback, RFC 1918, link-local, CGNAT, cloud metadata, Azure WireServer,
/// IPv4-mapped IPv6, NAT64, Teredo, 6to4, ULA, multicast, and IPv6 zone IDs).
/// </summary>
internal static class SsrfGuard
{
    /// <summary>
    /// Validates URL syntax, scheme, absence of credentials/fragments/zone IDs,
    /// and literal IP addresses prior to sending.
    /// </summary>
    internal static bool TryValidateUrl(
        string? url,
        bool allowPrivateNetworks,
        bool allowHttp,
        bool allowCloudMetadata,
        out Uri? uri,
        out string? error)
    {
        uri = null;
        error = null;

        if (string.IsNullOrWhiteSpace(url))
        {
            error = "Destination URL is required.";
            return false;
        }

        for (var i = 0; i < url.Length; i++)
        {
            if (char.IsControl(url[i]) || char.IsWhiteSpace(url[i]))
            {
                error = "Destination URL contains invalid whitespace or control characters.";
                return false;
            }
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            error = "Destination URL is not a valid absolute URI.";
            return false;
        }

        var isHttps = string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isHttp = string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);

        if (!isHttps && !(allowHttp && isHttp))
        {
            error = allowHttp
                ? "Destination URL must use http or https."
                : "Destination URL must use https.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = "Destination URL must not contain embedded credentials.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.Fragment))
        {
            error = "Destination URL must not contain a URI fragment.";
            return false;
        }

        if (parsed.Host.IndexOf('%') >= 0)
        {
            error = "Destination URL must not contain an IPv6 zone identifier.";
            return false;
        }

        var idnHost = parsed.IdnHost;
        if (string.IsNullOrWhiteSpace(idnHost))
        {
            error = "Destination URL must specify a host.";
            return false;
        }

        var normalizedHost = idnHost.TrimEnd('.');
        if (!allowPrivateNetworks && IsBlockedHostname(normalizedHost))
        {
            error = "Destination host is blocked by SSRF policy.";
            return false;
        }

        if (IPAddress.TryParse(normalizedHost, out var literalIp))
        {
            if (IsBlockedAddress(literalIp, allowPrivateNetworks, allowCloudMetadata))
            {
                error = "Destination IP address is blocked by SSRF policy.";
                return false;
            }
        }

        uri = parsed;
        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="address"/> is blocked under the given policy.
    /// </summary>
    internal static bool IsBlockedAddress(
        IPAddress address,
        bool allowPrivateNetworks = false,
        bool allowCloudMetadata = false)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
            return true;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (!allowCloudMetadata && IsCloudMetadataAddress(address))
            return true;

        if (allowPrivateNetworks)
            return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            if (!address.TryWriteBytes(b, out var written) || written != 4)
                return true;

            return IsBlockedIPv4(b);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            Span<byte> b = stackalloc byte[16];
            if (!address.TryWriteBytes(b, out var written) || written != 16)
                return true;

            return IsBlockedIPv6(b);
        }

        return true;
    }

    internal static bool IsCloudMetadataAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            if (!address.TryWriteBytes(b, out var written) || written != 4)
                return true;

            return IsCloudMetadataIPv4(b);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            Span<byte> b = stackalloc byte[16];
            if (!address.TryWriteBytes(b, out var written) || written != 16)
                return true;

            // fd00:ec2::254 (AWS IPv6 IMDS)
            if (b[0] == 0xFD && b[1] == 0x00 && b[2] == 0x0E && b[3] == 0xC2 &&
                b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0 &&
                b[12] == 0 && b[13] == 0 && b[14] == 0x02 && b[15] == 0x54)
            {
                return true;
            }

            // Check IPv4 addresses embedded inside IPv6 transition prefixes so
            // AllowPrivateNetworks = true cannot bypass cloud metadata blocking.
            // 64:ff9b::/96 (NAT64 well-known) and 64:ff9b:1::/48 (NAT64 local-use)
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)
            {
                if (b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                    b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0 &&
                    IsCloudMetadataIPv4(b.Slice(12, 4)))
                {
                    return true;
                }

                // Local-use NAT64 (RFC 8215) embeds IPv4 in bytes 12..15
                if (b[4] == 0x00 && b[5] == 0x01 && IsCloudMetadataIPv4(b.Slice(12, 4)))
                    return true;
            }

            // 2001::/32 (Teredo: client IPv4 is bitwise-inverted in bytes 12..15; server IPv4 in bytes 4..7)
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)
            {
                Span<byte> clientV4 = stackalloc byte[4];
                clientV4[0] = (byte)~b[12];
                clientV4[1] = (byte)~b[13];
                clientV4[2] = (byte)~b[14];
                clientV4[3] = (byte)~b[15];
                if (IsCloudMetadataIPv4(clientV4) || IsCloudMetadataIPv4(b.Slice(4, 4)))
                    return true;
            }

            // 2002::/16 (6to4 embeds IPv4 in bytes 2..5)
            if (b[0] == 0x20 && b[1] == 0x02 && IsCloudMetadataIPv4(b.Slice(2, 4)))
                return true;

            // ::/96 (deprecated IPv4-compatible) and ::ffff:0:0:0/96 (IPv4-translated RFC 2765)
            var first8Zero = true;
            for (var i = 0; i < 8; i++)
            {
                if (b[i] != 0)
                {
                    first8Zero = false;
                    break;
                }
            }
            if (first8Zero)
            {
                var isCompat = b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0;
                var isTranslated = b[8] == 0xFF && b[9] == 0xFF && b[10] == 0 && b[11] == 0;
                if ((isCompat || isTranslated) && IsCloudMetadataIPv4(b.Slice(12, 4)))
                    return true;
            }

            return false;
        }

        return true;
    }

    private static bool IsCloudMetadataIPv4(ReadOnlySpan<byte> b)
    {
        // 169.254.0.0/16 (AWS/GCP/Azure/Oracle IMDS 169.254.169.254, ECS 169.254.170.2, Time Sync 169.254.169.123)
        if (b[0] == 169 && b[1] == 254)
            return true;

        // 168.63.129.16/32 (Azure WireServer)
        if (b[0] == 168 && b[1] == 63 && b[2] == 129 && b[3] == 16)
            return true;

        // 100.100.100.200/32 (Alibaba Cloud IMDS)
        if (b[0] == 100 && b[1] == 100 && b[2] == 100 && b[3] == 200)
            return true;

        return false;
    }

    private static bool IsBlockedHostname(string host)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        if (host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool IsBlockedIPv4(ReadOnlySpan<byte> b)
    {
        // 0.0.0.0/8 ("this network" — routes to localhost on Linux)
        if (b[0] == 0) return true;

        // 10.0.0.0/8 (RFC 1918)
        if (b[0] == 10) return true;

        // 100.64.0.0/10 (RFC 6598 CGNAT)
        if (b[0] == 100 && (b[1] & 0xC0) == 64) return true;

        // 127.0.0.0/8 (Loopback)
        if (b[0] == 127) return true;

        // 168.63.129.16/32 (Azure WireServer)
        if (b[0] == 168 && b[1] == 63 && b[2] == 129 && b[3] == 16) return true;

        // 169.254.0.0/16 (Link-local / IMDS)
        if (b[0] == 169 && b[1] == 254) return true;

        // 172.16.0.0/12 (RFC 1918)
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;

        // 192.0.0.0/24 (IETF Protocol Assignments)
        if (b[0] == 192 && b[1] == 0 && b[2] == 0) return true;

        // 192.0.2.0/24 (TEST-NET-1)
        if (b[0] == 192 && b[1] == 0 && b[2] == 2) return true;

        // 192.168.0.0/16 (RFC 1918)
        if (b[0] == 192 && b[1] == 168) return true;

        // 198.18.0.0/15 (Benchmarking)
        if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return true;

        // 198.51.100.0/24 (TEST-NET-2)
        if (b[0] == 198 && b[1] == 51 && b[2] == 100) return true;

        // 203.0.113.0/24 (TEST-NET-3)
        if (b[0] == 203 && b[1] == 0 && b[2] == 113) return true;

        // 224.0.0.0/4 (Multicast) and 240.0.0.0/4 (Reserved + Broadcast 255.255.255.255)
        if (b[0] >= 224) return true;

        return false;
    }

    private static bool IsBlockedIPv6(ReadOnlySpan<byte> b)
    {
        // ::/96 (Unspecified ::, Loopback ::1, deprecated IPv4-compatible ::w.x.y.z)
        var first12Zero = true;
        for (var i = 0; i < 12; i++)
        {
            if (b[i] != 0)
            {
                first12Zero = false;
                break;
            }
        }
        if (first12Zero) return true;

        // ::ffff:0:0/96 (IPv4-mapped — defensive check even after MapToIPv4)
        var first10Zero = true;
        for (var i = 0; i < 10; i++)
        {
            if (b[i] != 0)
            {
                first10Zero = false;
                break;
            }
        }
        if (first10Zero && b[10] == 0xFF && b[11] == 0xFF)
            return IsBlockedIPv4(b.Slice(12, 4));

        // ::ffff:0:0:0/96 (IPv4-translated RFC 2765)
        var first8Zero = true;
        for (var i = 0; i < 8; i++)
        {
            if (b[i] != 0)
            {
                first8Zero = false;
                break;
            }
        }
        if (first8Zero && b[8] == 0xFF && b[9] == 0xFF && b[10] == 0x00 && b[11] == 0x00)
            return true;

        // 64:ff9b::/96 (NAT64 well-known) and 64:ff9b:1::/48 (NAT64 local-use)
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)
        {
            if (b[4] == 0x00 && b[5] == 0x01)
                return true;

            var mid8Zero = true;
            for (var i = 4; i < 12; i++)
            {
                if (b[i] != 0)
                {
                    mid8Zero = false;
                    break;
                }
            }
            if (mid8Zero) return true;
        }

        // 100::/64 (Discard-Only RFC 6666)
        if (b[0] == 0x01 && b[1] == 0x00 && b[2] == 0x00 && b[3] == 0x00 &&
            b[4] == 0x00 && b[5] == 0x00 && b[6] == 0x00 && b[7] == 0x00)
            return true;

        // 2001::/32 (Teredo)
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)
            return true;

        // 2001:db8::/32 (Documentation)
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)
            return true;

        // 2002::/16 (6to4 — embeds IPv4 in bytes 2..5)
        if (b[0] == 0x20 && b[1] == 0x02)
            return true;

        // fc00::/7 (Unique Local — includes fd00:ec2::254)
        if ((b[0] & 0xFE) == 0xFC)
            return true;

        // fe80::/10 (Link-local)
        if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
            return true;

        // fec0::/10 (Deprecated site-local)
        if (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0)
            return true;

        // ff00::/8 (Multicast)
        if (b[0] == 0xFF)
            return true;

        return false;
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Creates an SSRF-hardened <see cref="SocketsHttpHandler"/> with <c>AllowAutoRedirect = false</c>,
    /// <c>UseProxy = false</c>, <c>UseCookies = false</c>, <c>AutomaticDecompression = None</c>,
    /// and a resolve-once/validate-all <c>ConnectCallback</c>.
    /// </summary>
    internal static SocketsHttpHandler CreateProtectedHandler(
        bool allowPrivateNetworks = false,
        bool allowCloudMetadata = false)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(10),
            MaxResponseHeadersLength = 64,
            ConnectCallback = async (context, ct) =>
            {
                var host = context.DnsEndPoint.Host;
                if (host.IndexOf('%') >= 0)
                    throw new SsrfBlockedException("Destination IPv6 zone identifier is blocked by SSRF policy.");

                var normalizedHost = host.TrimEnd('.');
                if (!allowPrivateNetworks && IsBlockedHostname(normalizedHost))
                    throw new SsrfBlockedException("Destination host is blocked by SSRF policy.");

                IPAddress[] addresses;
                if (IPAddress.TryParse(normalizedHost, out var literalIp))
                {
                    addresses = [literalIp];
                }
                else
                {
                    addresses = await Dns.GetHostAddressesAsync(normalizedHost, ct).ConfigureAwait(false);
                }

                if (addresses.Length == 0)
                    throw new HttpRequestException($"DNS resolution returned no addresses for host '{normalizedHost}'.");

                // Validate EVERY returned IP before opening any socket (defeats mixed public/private DNS).
                for (var i = 0; i < addresses.Length; i++)
                {
                    if (IsBlockedAddress(addresses[i], allowPrivateNetworks, allowCloudMetadata))
                    {
                        throw new SsrfBlockedException(
                            "Destination resolved to an IP address blocked by SSRF policy.");
                    }
                }

                Exception? lastException = null;
                var totalBudgetMs = 10_000;
                var perAttemptBudgetMs = addresses.Length > 1
                    ? Math.Max(1500, totalBudgetMs / addresses.Length)
                    : totalBudgetMs;

                for (var i = 0; i < addresses.Length; i++)
                {
                    var ip = addresses[i];
                    var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                    {
                        NoDelay = true
                    };

                    using var attemptCts = addresses.Length > 1
                        ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                        : null;
                    if (attemptCts is not null)
                        attemptCts.CancelAfter(perAttemptBudgetMs);
                    var connectCt = attemptCts?.Token ?? ct;

                    try
                    {
                        await socket.ConnectAsync(ip, context.DnsEndPoint.Port, connectCt).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        socket.Dispose();
                        lastException = ex;
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                }

                throw lastException ?? new HttpRequestException($"Failed to connect to host '{normalizedHost}'.");
            }
        };
    }
#endif
}
