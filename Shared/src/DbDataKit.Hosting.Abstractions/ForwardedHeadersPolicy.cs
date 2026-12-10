using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace DbDataKit.Hosting;

/// <summary>
/// Forwarded-headers guidance as data. Rule: never trust <c>X-Forwarded-*</c> from arbitrary peers (it lets any
/// client spoof its address and scheme, defeating network-trust checks such as Sync 9.6). Trust only listed proxies
/// and do not enable it at all unless a gateway is configured.
/// </summary>
public sealed class ForwardedHeadersPolicy
{
    /// <summary>Exact proxy addresses to trust (usually loopback or one reverse proxy).</summary>
    public IList<IPAddress> TrustedProxies { get; } = [];

    /// <summary>Trusted proxy networks as (prefix, prefix length).</summary>
    public IList<(IPAddress Prefix, int PrefixLength)> TrustedNetworks { get; } = [];

    /// <summary>Number of gateway hops honoured. Default 1.</summary>
    public int ForwardLimit { get; set; } = 1;

    public bool Enabled => TrustedProxies.Count > 0 || TrustedNetworks.Count > 0;

    public const string Guidance =
        "Forwarded headers are OFF unless TrustedProxies/TrustedNetworks are configured. When on, only those peers are " +
        "believed, ForwardLimit bounds hops, and RemoteIpAddress/Scheme then reflect the original client. Never add " +
        "0.0.0.0/0 or clear the trusted lists; use the proxy's own authentication for anything security relevant.";

    /// <summary>Whether <paramref name="peer"/>, the address a connection came from, is a listed proxy or in a listed network. An IPv4 address carried as IPv6 (<c>::ffff:10.0.0.5</c>) is compared as IPv4.</summary>
    public bool Trusts(IPAddress? peer)
    {
        if (peer is null) return false;
        if (peer.IsIPv4MappedToIPv6) peer = peer.MapToIPv4();
        foreach (var proxy in TrustedProxies)
            if ((proxy.IsIPv4MappedToIPv6 ? proxy.MapToIPv4() : proxy).Equals(peer)) return true;
        foreach (var (prefix, length) in TrustedNetworks)
            if (prefix.AddressFamily == peer.AddressFamily && new IPNetwork(prefix, length).Contains(peer)) return true;
        return false;
    }

    /// <summary>Parse "10.0.0.5" or "10.0.0.0/24" entries. A /0 network is refused.</summary>
    public static ForwardedHeadersPolicy Parse(IEnumerable<string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var policy = new ForwardedHeadersPolicy();
        foreach (var raw in entries)
        {
            var entry = raw.Trim();
            if (entry.Length == 0) continue;
            var slash = entry.IndexOf('/');
            if (slash < 0)
            {
                policy.TrustedProxies.Add(IPAddress.Parse(entry));
                continue;
            }

            var prefix = IPAddress.Parse(entry[..slash]);
            var len = int.Parse(entry[(slash + 1)..], CultureInfo.InvariantCulture);
            var max = prefix.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            if (len < 0 || len > max) throw new FormatException($"Invalid prefix length in '{entry}'.");
            if (len == 0) throw new FormatException("A /0 network would trust every peer and is refused.");
            policy.TrustedNetworks.Add((NetworkOf(prefix, len), len));
        }

        return policy;
    }

    /// <summary>The network's own address: the bits after the prefix length cleared, so <c>10.4.5.6/8</c> is read as <c>10.0.0.0/8</c>.</summary>
    private static IPAddress NetworkOf(IPAddress address, int length)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var keep = Math.Clamp(length - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - keep));
        }
        return new IPAddress(bytes);
    }
}
