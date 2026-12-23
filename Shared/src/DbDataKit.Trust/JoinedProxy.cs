using System.Text.Json.Serialization;

namespace DbDataKit.Trust;

/// <summary>
/// An ODBC proxy joined to the console, as the published policy lists it: the name the console lists it under, the peer its suite certificate names,
/// and where its Flight listener takes callers. A connection names the proxy by <see cref="Name"/> (or its instance id), and the caller takes the address
/// from here and only a proxy whose certificate names this peer.
/// Design: docs/odbc-proxy.md#reading-through-the-proxy
/// </summary>
/// <param name="Name">The name the console lists it under: the machine's name for the 64-bit program, the machine's name and <c>-x32</c> for the 32-bit one.</param>
/// <param name="Instance">Its instance id.</param>
/// <param name="Group">Its group.</param>
/// <param name="Address">Its Flight listener, <c>https://host:port</c>.</param>
public sealed record JoinedProxy(string Name, string Instance, string Group, Uri Address)
{
    /// <summary>The proxy's setting of its Flight listener, by which its join tells the console where it takes callers.</summary>
    public const string FlightListenSetting = "flight_listen";

    /// <summary>
    /// Where callers reach the Flight listener <paramref name="listen"/> of a proxy the console calls at <paramref name="managementAddress"/>: the
    /// listener's port on the management address's host when the listener names every address of the machine, else the listener's own host and port.
    /// Null when <paramref name="listen"/> is not an https address.
    /// </summary>
    public static Uri? FlightAddress(Uri managementAddress, string? listen)
    {
        ArgumentNullException.ThrowIfNull(managementAddress);
        if (!Uri.TryCreate(listen, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Port <= 0) return null;
        var host = uri.Host is "0.0.0.0" or "[::]" or "::" or "*" or "+" ? managementAddress.Host : uri.Host;
        return new UriBuilder(Uri.UriSchemeHttps, host, uri.Port).Uri;
    }

    /// <summary>The peer its suite certificate names.</summary>
    [JsonIgnore]
    public SuiteName Peer => SuiteName.Of(SuiteKinds.Proxy, Group, Instance);

    /// <summary>
    /// The proxy <paramref name="name"/> names in <paramref name="proxies"/>: the one whose instance id is <paramref name="name"/>, else the one listed
    /// under that name (ignoring case). Null with the words of why not when none is, or when two are listed under the name.
    /// </summary>
    public static (JoinedProxy? Proxy, string? Problem) Find(IReadOnlyList<JoinedProxy>? proxies, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (proxies is null)
            return (null, $"this server holds no policy from the console, so it does not know where the ODBC proxy '{name}' listens");
        if (proxies.FirstOrDefault(p => p.Instance == name) is { } byId) return (byId, null);
        var named = proxies.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return named.Count switch
        {
            1 => (named[0], null),
            0 => (null, $"no ODBC proxy named '{name}' has joined the console" + (proxies.Count == 0 ? " (none has)" : $" (the joined proxies are {string.Join(", ", proxies.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))})")),
            _ => (null, $"{named.Count} joined ODBC proxies are named '{name}' (instances {string.Join(", ", named.Select(p => p.Instance))}): name one by its instance id, or forget the one that is gone"),
        };
    }
}
