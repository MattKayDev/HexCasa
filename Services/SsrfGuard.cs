using System.Net;
using System.Net.Sockets;

namespace HexCasa.Services;

/// <summary>
/// Validates outbound HTTP(S) URLs against SSRF by resolving hostnames and blocking
/// loopback, link-local / cloud metadata, multicast, and (by default) private RFC1918 ranges.
/// </summary>
public static class SsrfGuard
{
    public static bool AllowPrivateWebhooks
    {
        get
        {
            var v = Environment.GetEnvironmentVariable("HEXCASA_ALLOW_PRIVATE_WEBHOOKS");
            return !string.IsNullOrWhiteSpace(v) &&
                   (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1");
        }
    }

    public static (bool Ok, string? Error) ValidateUrlSyntax(string? rawUrl, bool allowPrivate = false)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return (false, "URL is required.");

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.DnsSafeHost))
        {
            return (false, "URL must be a valid http:// or https:// address.");
        }

        var host = uri.DnsSafeHost.Trim().TrimEnd('.').ToLowerInvariant();
        if (host == "localhost" || host.EndsWith(".localhost") || host == "ip6-localhost")
            return (false, "Loopback addresses are blocked.");

        if (IPAddress.TryParse(host, out var literalIp) && IsBlockedAddress(literalIp, allowPrivate))
            return (false, $"Target IP address '{literalIp}' is blocked by SSRF policy.");

        return (true, null);
    }

    public static async Task<(bool Ok, Uri? Uri, string? Error)> ValidateOutboundUrlAsync(
        string? rawUrl,
        bool allowPrivate = false,
        CancellationToken ct = default)
    {
        var (syntaxOk, syntaxErr) = ValidateUrlSyntax(rawUrl, allowPrivate);
        if (!syntaxOk) return (false, null, syntaxErr);

        var uri = new Uri(rawUrl!.Trim(), UriKind.Absolute);
        var host = uri.DnsSafeHost.Trim();

        try
        {
            IPAddress[] addresses = IPAddress.TryParse(host, out var parsed)
                ? [parsed]
                : await Dns.GetHostAddressesAsync(host, ct);

            if (addresses.Length == 0)
                return (false, null, $"Could not resolve host '{host}'.");

            foreach (var addr in addresses)
            {
                if (IsBlockedAddress(addr, allowPrivate))
                    return (false, null, $"Target host '{host}' resolved to a blocked address.");
            }

            return (true, uri, null);
        }
        catch (Exception ex)
        {
            return (false, null, $"DNS resolution failed for '{host}': {ex.Message}");
        }
    }

    public static SocketsHttpHandler CreateSafeHandler(bool allowPrivate = false) => new()
    {
        AllowAutoRedirect = false,
        ConnectCallback = async (context, cancellationToken) =>
        {
            var host = context.DnsEndPoint.Host;
            IPAddress[] addresses = IPAddress.TryParse(host, out var parsed)
                ? [parsed]
                : await Dns.GetHostAddressesAsync(host, cancellationToken);

            if (addresses.Length == 0)
                throw new HttpRequestException($"Could not resolve host '{host}'.");

            var allowed = new List<IPAddress>(addresses.Length);
            foreach (var addr in addresses)
            {
                if (IsBlockedAddress(addr, allowPrivate))
                    throw new HttpRequestException($"Target host '{host}' resolved to a blocked address.");
                allowed.Add(addr);
            }

            Exception? lastEx = null;
            foreach (var addr in allowed)
            {
                var socket = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };
                try
                {
                    await socket.ConnectAsync(addr, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception ex)
                {
                    socket.Dispose();
                    lastEx = ex;
                }
            }

            throw new HttpRequestException($"Failed to connect to '{host}'.", lastEx);
        }
    };

    public static bool IsBlockedAddress(IPAddress address, bool allowPrivate = false)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address)) return true;
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;
        if (address.Equals(IPAddress.Broadcast)) return true;

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            // 0.0.0.0/8 ("This" network)
            if (bytes[0] == 0) return true;
            // 127.0.0.0/8 (Loopback)
            if (bytes[0] == 127) return true;
            // 169.254.0.0/16 (Link-local & Cloud Metadata 169.254.169.254)
            if (bytes[0] == 169 && bytes[1] == 254) return true;
            // 224.0.0.0/4 (Multicast) & 240.0.0.0/4 (Reserved)
            if (bytes[0] >= 224) return true;

            if (!allowPrivate)
            {
                // 10.0.0.0/8
                if (bytes[0] == 10) return true;
                // 172.16.0.0/12
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
                // 192.168.0.0/16
                if (bytes[0] == 192 && bytes[1] == 168) return true;
                // 100.64.0.0/10 (CGNAT / Tailscale)
                if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true;
            }
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            // Link-local fe80::/10
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
                return true;
            // Unique Local fc00::/7
            if (!allowPrivate && (bytes[0] & 0xFE) == 0xFC)
                return true;
            return false;
        }

        return true;
    }
}
