using System.Globalization;
using DbDataKit.Config.Yaml;
using DbDataKit.Outbound;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Connections;

/// <summary>
/// Where a database connection goes, as an outbound list sees it: the address stored with it (<c>address:</c>), the address its connection string names (read with the engine's provider), and the
/// connections a list leaves out. The console, the Gateway, the Runner and the Workspace all use these, so a connection is judged the same way wherever it is checked.
/// Design: Shared/src/DbDataKit.Outbound/README.md#connections-and-data-sources
/// </summary>
public static class ConnectionDestinations
{
    /// <summary>The port an engine listens on when a connection names none; null for an engine that has no usual port (a file, a name resolved elsewhere).</summary>
    public static int? UsualPort(string? engine) => engine?.ToLowerInvariant() switch
    {
        EngineNames.SqlServer => 1433,
        EngineNames.Postgres => 5432,
        EngineNames.MySql or EngineNames.MariaDb => 3306,
        EngineNames.Oracle => 1521,
        _ => null,
    };

    /// <summary>
    /// The destination stored with a connection: the host of its <c>address:</c> (a SQL Server instance name after <c>\</c> is left out) and its port, or the engine's usual port. Null when the connection
    /// stores no host, or its engine has no usual port and the address names none.
    /// </summary>
    public static OutboundDestination? Stored(ConnectionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Address?.Host is not { Length: > 0 } host) return null;
        var slash = host.IndexOf('\\');
        if (slash > 0) host = host[..slash];
        host = host.Trim().Trim('[', ']').ToLowerInvariant();
        return (definition.Address.Port ?? UsualPort(definition.Engine)) is { } port && host.Length > 0 ? new OutboundDestination(host, port) : null;
    }

    /// <summary>The destination a whole connection string names, read with the engine's provider; null when the engine has no provider here or the string names no address it can tell.</summary>
    public static OutboundDestination? InString(ProviderRegistry providers, string? engine, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(providers);
        return engine is not null && providers.TryGet(engine, out var provider) && provider.Composer.ReadEndpoint(connectionString) is { } e ? new OutboundDestination(e.Host, e.Port) : null;
    }

    /// <summary>
    /// The <c>address:</c> a connection should store for the connection string it is given: the host and port the string names, with the database the definition already stores. Null when the string
    /// names no address the engine's provider can read (a DSN, a file, an Oracle TNS alias); the definition is then left as it is.
    /// </summary>
    public static AddressSpec? AddressFor(ProviderRegistry providers, ConnectionDefinition definition, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return InString(providers, definition.Engine, connectionString) is { } found
            ? new AddressSpec { Host = found.Host, Port = found.Port, Database = definition.Address?.Database }
            : null;
    }

    /// <summary>
    /// A connection's file as it is saved: when it is given by a connection string (<c>connection_string</c>, or <paramref name="secretString"/>, the value of its secret string when the service can read
    /// it), the host and port the string names are written into its <c>address:</c>, visible, so the outbound list can be checked against them and a secret that later names another address is caught.
    /// The rest of the file is kept as it is. The text comes back unchanged when it does not load, names no string, the engine cannot read an address from the string, or the address is already there.
    /// </summary>
    /// <example><c>connection_string: Host=pg01.internal;Database=sales</c> gains <c>address: { host: pg01.internal, port: 5432 }</c> (written as a block under <c>address:</c>).</example>
    public static string WithAddress(ProviderRegistry providers, string text, string? secretString = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(text);
        if (ConnectionDefinitionLoader.LoadDatabaseConnection(text, addressRequired: false).Definition is not { } definition) return text;
        if ((secretString ?? definition.ConnectionString) is not { } whole || InString(providers, definition.Engine, whole) is not { } found) return text;
        if (Stored(definition) == found) return text;
        var host = YamlEditor.Set(text, "address.host", found.Host);
        if (!host.Ok) return text;
        var port = YamlEditor.Set(host.Text!, "address.port", YamlValue.Raw(found.Port.ToString(CultureInfo.InvariantCulture)));
        return port.Ok ? port.Text! : text;
    }

    /// <summary>
    /// The connections a service has that do not fit its outbound list: a database connection whose address the list leaves out, one that stores no address while the list limits the service (it cannot
    /// be checked, so it is refused when it opens), and, when <paramref name="secretString"/> is given, one whose secret connection string names another host or port than the one it stores. A mismatch
    /// is a problem whatever the list, because the connection is refused when it opens. A connection whose engine has no provider in <paramref name="providers"/> (a file store, an HTTP connection) and
    /// one that does not load (<paramref name="find"/> answers null) are left to their own screens, and an engine that opens a local file (DuckDB) connects nowhere.
    /// </summary>
    /// <param name="providers">The engines the service opens; each reads the address of a connection string.</param>
    /// <param name="names">The connections to check.</param>
    /// <param name="find">The definition under a name, or null when there is none or it does not load.</param>
    /// <param name="list">The outbound list to check against.</param>
    /// <param name="service">What the sentences call the service ("the runner", "the Gateway").</param>
    /// <param name="secretString">The whole connection string a connection's secret holds, revealed, or null when it has none or it cannot be read now.</param>
    public static IReadOnlyList<OutboundConnectionProblem> Problems(ProviderRegistry providers, IEnumerable<string> names, Func<string, ConnectionDefinition?> find, OutboundList list, string service,
        Func<ConnectionDefinition, string?>? secretString = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(find);
        ArgumentNullException.ThrowIfNull(list);
        var problems = new List<OutboundConnectionProblem>();
        foreach (var name in names)
        {
            if (find(name) is not { Engine: { } engine } definition || !providers.TryGet(engine, out var provider) || provider.Composer.OpensLocalFile) continue;
            var stored = Stored(definition);
            var text = secretString?.Invoke(definition);
            var inSecret = text is null ? null : InString(providers, engine, text);
            if (stored is { } s && inSecret is { } a && s != a)
            {
                problems.Add(new OutboundConnectionProblem(name, a.ToString(),
                    $"Its secret connection string goes to {a}, and the connection stores {s}, so the connection is refused. Save the connection again so its address is read from the string, or correct the secret."));
                continue;
            }
            if (!list.Restricted) continue;
            var destination = inSecret ?? stored ?? (definition.ConnectionString is { } inline ? InString(providers, engine, inline) : null);
            if (destination is { } d)
            {
                if (!list.Allows(d)) problems.Add(new OutboundConnectionProblem(name, d.ToString(), $"{d} is not on the outbound list, so the connection is refused."));
            }
            else problems.Add(new OutboundConnectionProblem(name, null, $"The connection stores no host and port, so {service} cannot tell where it goes; save it again so its address is read from its connection string."));
        }

        return problems;
    }
}
