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

/// <summary>
/// One call that a caller with a good credential made for a source, as the proxy records it: when, who (the console that signed the credential, the
/// group it names and the credential's id), the source, the call (<see cref="OdbcProxyCalls"/>), the run or person the caller says it reads for, and how
/// it ended: <c>ok</c>, <c>refused: &lt;rule&gt;</c> or <c>failed: &lt;kind&gt;</c>. Never a statement, a parameter or a row.
/// </summary>
public sealed record OdbcProxyRead(DateTimeOffset At, OdbcProxyCaller Caller, string Call, string? OnBehalfOf, string Outcome);

/// <summary>Where a proxy records each call that reaches a source (<see cref="OdbcProxyServerOptions.Audit"/>).</summary>
public interface IOdbcProxyAudit
{
    void Record(OdbcProxyRead read);
}

/// <summary>The calls a read is recorded as.</summary>
public static class OdbcProxyCalls
{
    public const string Query = "query";
    public const string Catalog = OdbcProxyProtocol.CatalogAction;
    public const string ServerFacts = OdbcProxyProtocol.ServerFactsAction;
}
