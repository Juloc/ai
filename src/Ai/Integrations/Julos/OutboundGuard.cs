using System.Net;
using System.Net.Sockets;

namespace Ai.Integrations;

// Where this app may send a request to JulOS. The connect (the base's asking half) checked the address once; the tool calls check it again at EVERY call, after the name was resolved (a name that later points somewhere
// inner does not help). The rule is the base's: https to any address but link-local, metadata and the like; plain http only to this machine or the local network.

public static class OutboundGuard
{
    public static bool Allowed(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast)) return false;
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && (address.IsIPv6Multicast || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)) return false;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0 || b[0] >= 224) return false;
            if (b[0] == 169 && b[1] == 254) return false;                       // link-local, with the metadata of the cloud
            if (b[0] == 192 && b[1] == 0 && b[2] == 0) return false;
            if (IsPrivate4(b)) return true;
        }
        else if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0xfd && b[1] == 0x00 && b[2] == 0x0e && b[3] == 0xc2) return false;     // fd00:ec2::/32
            if ((b[0] & 0xfe) == 0xfc) return true;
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
        return (IPAddress.IsLoopback(address) || IsLocalNetwork(address)) && Allowed(address);
    }

    /// <summary>The client: no redirect, no proxy, short times, and the target is checked AFTER the name was resolved. Plain http only to loopback and the local network.</summary>
    public static HttpClient Create() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3),
        ConnectCallback = async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host;
            var all = IPAddress.TryParse(host.Trim('[', ']'), out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
            var plain = !string.Equals(context.InitialRequestMessage.RequestUri?.Scheme, "https", StringComparison.OrdinalIgnoreCase);
            var allowed = all.Where(a => plain ? InnerAllowed(a) : Allowed(a)).ToArray();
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
    public Func<HttpClient> Create { get; set; } = OutboundGuard.Create;
}
