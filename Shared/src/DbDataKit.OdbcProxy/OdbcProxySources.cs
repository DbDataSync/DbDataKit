namespace DbDataKit.OdbcProxy;

/// <summary>
/// A source the proxy serves: its name, the connection it opens (definition and login, as the shared providers take them) and the provider that opens
/// it; with no provider, the shipped one of the definition's engine (ODBC for every source the proxy is configured with).
/// </summary>
public sealed record OdbcProxySource(string Name, ConnectionContext Context, IDbProvider? Provider = null);

/// <summary>The sources a proxy serves, by name.</summary>
public interface IOdbcProxySources
{
    OdbcProxySource? Find(string name);
}

/// <summary>A fixed set of sources.</summary>
public sealed class OdbcProxySourceList(IEnumerable<OdbcProxySource> sources) : IOdbcProxySources
{
    private readonly Dictionary<string, OdbcProxySource> _sources = sources.ToDictionary(s => s.Name, StringComparer.Ordinal);

    public OdbcProxySource? Find(string name) => _sources.GetValueOrDefault(name);
}
