using System.Net;
using System.Net.Sockets;

namespace Ai.Integrations;

// STOPGAP until base 1.1's asking half (CODE-07, C-14) for what the asking half needs of the network: where this app may send a request to JulOS. Ported in spirit from JulOS (OidcNet, OidcHttp): the addresses of JulOS
// are entered by the owner, but they are checked at EVERY call after the name was resolved (a name that later points somewhere inner does not help).

/// <summary>Which addresses a call to JulOS may reach. Dev: this app itself runs on a loopback address (development), then loopback and the local network are allowed.</summary>
public readonly record struct OutboundPolicy(bool AllowPrivate, bool Dev);

public static class OutboundGuard
{
    public static bool Allowed(IPAddress address, OutboundPolicy policy)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast)) return false;
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && (address.IsIPv6Multicast || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)) return false;
        if (IPAddress.IsLoopback(address)) return policy.Dev;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0 || b[0] >= 224) return false;
            if (b[0] == 169 && b[1] == 254) return false;                       // link-local, with the metadata of the cloud
            if (b[0] == 192 && b[1] == 0 && b[2] == 0) return false;
            if (IsPrivate4(b)) return policy.AllowPrivate || policy.Dev;
        }
        else if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0xfd && b[1] == 0x00 && b[2] == 0x0e && b[3] == 0xc2) return false;     // fd00:ec2::/32
            if ((b[0] & 0xfe) == 0xfc) return policy.AllowPrivate || policy.Dev;
        }
        return true;
    }

    private static bool IsPrivate4(byte[] b) => b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and <= 127;

    public static bool IsLocalNetwork(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == AddressFamily.InterNetwork ? IsPrivate4(b) : (b[0] & 0xfe) == 0xfc;
    }

    /// <summary>A plain http INNER address: only loopback and the local network (the name of a container in the Docker network, an address at home), never public, link-local or metadata.</summary>
    public static bool InnerAllowed(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return (IPAddress.IsLoopback(address) || IsLocalNetwork(address)) && Allowed(address, new OutboundPolicy(true, true));
    }

    public static bool IsLoopbackName(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip);

    public static bool IsPublicLookingName(string host)
    {
        var h = host.TrimEnd('.').ToLowerInvariant();
        return h.Contains('.') && !new[] { ".local", ".lan", ".internal", ".localhost", ".home.arpa", ".docker" }.Any(h.EndsWith);
    }

    /// <summary>The client: no redirect, no proxy, short times, and the target is checked AFTER the name was resolved. inner: the plain-http INNER path (loopback and local network only).</summary>
    public static HttpClient Create(OutboundPolicy policy, bool inner) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3),
        ConnectCallback = async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host;
            var all = IPAddress.TryParse(host.Trim('[', ']'), out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
            var allowed = all.Where(a => inner ? InnerAllowed(a) : Allowed(a, policy)).ToArray();
            if (allowed.Length == 0) throw new HttpRequestException("target not allowed");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        },
    }, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(15) };
}

/// <summary>The client the calls to JulOS use. Tests replace <see cref="Create"/> (the fake tool door of JulOS).</summary>
public sealed class ToolHttp
{
    public Func<OutboundPolicy, bool, HttpClient> Create { get; set; } = OutboundGuard.Create;
}
