using System.Net;
using System.Net.Sockets;

namespace BBTech.Api;

/// <summary>
/// Every request the Hub makes to another system goes through this guard (2.9.0). The address is checked when the
/// connection is opened, against the addresses the name resolves to at that moment, so a name that points (or is later
/// pointed) at this server, the local network or a cloud metadata address is refused unless the connection was
/// explicitly authorised as an internal service by a Super Admin. Redirects are never followed, so a key is never
/// carried to another address. Answers are read up to a limit.
/// </summary>
public static class Outbound
{
    /// <summary>Request option: this connection was authorised for internal addresses.</summary>
    public static readonly HttpRequestOptionsKey<bool> AllowInternal = new("bbtech.allow-internal");
    public const int MaxAnswerBytes = 64 * 1024;
    public const string BlockedMessage = "BLOCKED_ADDRESS";

    /// <summary>True for addresses that are not on the public internet: this machine, private and shared networks, link-local, multicast, documentation and reserved ranges.</summary>
    public static bool IsInternal(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6None)) return true;
        byte[] b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return b[0] is 0 or 10 or 127 || b[0] >= 224                                  // this network, private, loopback, multicast, reserved, broadcast
                || b[0] == 100 && (b[1] & 0xC0) == 64                                    // 100.64.0.0/10 shared address space (carrier NAT, Tailscale)
                || b[0] == 169 && b[1] == 254                                            // link-local, cloud metadata
                || b[0] == 172 && (b[1] & 0xF0) == 16                                    // 172.16.0.0/12
                || b[0] == 192 && b[1] == 168                                            // 192.168.0.0/16
                || b[0] == 192 && b[1] == 0 && b[2] is 0 or 2                            // IETF protocol assignments, TEST-NET-1
                || b[0] == 198 && (b[1] & 0xFE) == 18                                    // 198.18.0.0/15 benchmarking
                || b[0] == 198 && b[1] == 51 && b[2] == 100 || b[0] == 203 && b[1] == 0 && b[2] == 113;   // TEST-NET-2, -3
        if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
        if ((b[0] & 0xFE) == 0xFC) return true;                                           // fc00::/7 unique local
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return true;   // 2001:db8::/32 documentation
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)                 // 64:ff9b::/96 NAT64: judge the IPv4 inside
            return IsInternal(new IPAddress(b[12..16]));
        return false;
    }

    /// <summary>Null when the address may be saved for this connection; otherwise why not. The full check happens again at every connection.</summary>
    public static string SaveProblem(string baseUrl, bool allowInternal)
    {
        if (!Uri.TryCreate(baseUrl ?? "", UriKind.Absolute, out var u)) return null;   // the syntax rules report this
        if (allowInternal) return null;
        if (u.Scheme != Uri.UriSchemeHttps) return "The address must use HTTPS.";
        string host = u.IdnHost.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || IPAddress.TryParse(host, out var ip) && IsInternal(ip))
            return "This address is on this server or an internal network. Only addresses on the internet are allowed, unless a Super Admin authorises this connection as an internal service.";
        return null;
    }

    /// <summary>The client for all outgoing integration requests: guarded connect, no redirects, no cookies, no proxy.</summary>
    public static HttpClient Client(TimeSpan timeout) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = ConnectAsync,
    }) { Timeout = timeout, MaxResponseContentBufferSize = MaxAnswerBytes * 4 };

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        bool allow = context.InitialRequestMessage.Options.TryGetValue(AllowInternal, out bool a) && a;
        string host = context.DnsEndPoint.Host;
        IPAddress[] addresses = IPAddress.TryParse(host, out var literal) ? new[] { literal } : await Dns.GetHostAddressesAsync(host, ct);
        if (!allow && addresses.Any(IsInternal))
            // Refused before a single byte is sent. Any internal answer blocks the name, so mixing a public and an internal address does not slip through.
            throw new HttpRequestException(HttpRequestError.ConnectionError, BlockedMessage);
        Exception last = null;
        foreach (var ip in addresses)
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(new IPEndPoint(ip, context.DnsEndPoint.Port), ct); return new NetworkStream(socket, ownsSocket: true); }
            catch (Exception ex) when (ex is SocketException) { socket.Dispose(); last = ex; }
        }
        throw new HttpRequestException(HttpRequestError.ConnectionError, "could not connect", last);
    }

    /// <summary>The answer's text, at most <see cref="MaxAnswerBytes"/>; the rest is not read.</summary>
    public static async Task<string> ReadAnswerAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        var buf = new byte[MaxAnswerBytes]; int n = 0, r;
        while (n < buf.Length && (r = await s.ReadAsync(buf.AsMemory(n), ct)) > 0) n += r;
        return System.Text.Encoding.UTF8.GetString(buf, 0, n);
    }

    /// <summary>
    /// What a failed request means for delivery. NOT_DELIVERED: the request certainly did not reach the other system
    /// (no connection, name unknown, TLS refused, address blocked), so sending it elsewhere cannot create a duplicate.
    /// Anything else (timeout, connection dropped) is ambiguous: the other system may have received it.
    /// </summary>
    public static (string Category, bool CertainlyNotDelivered) Classify(Exception ex)
    {
        if (ex is HttpRequestException h)
        {
            // The guard's refusal comes back wrapped by the handler: look through the whole chain.
            for (Exception e = h; e != null; e = e.InnerException) if (e.Message == BlockedMessage) return ("BLOCKED_ADDRESS", true);
            if (h.HttpRequestError is HttpRequestError.NameResolutionError) return ("UNREACHABLE", true);
            if (h.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError) return ("UNREACHABLE", true);
            if (h.InnerException is SocketException) return ("UNREACHABLE", true);
            return ("UNREACHABLE", false);
        }
        if (ex is OperationCanceledException) return ("TIMEOUT", false);
        return ("UNREACHABLE", false);
    }
}
