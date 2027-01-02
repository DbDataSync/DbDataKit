using DbDataKit.Connections;
using DbDataKit.Connections.Descriptor;
using DbDataKit.Dialect;

namespace DbDataKit.Lineage;

/// <summary>
/// A dataset by the shape OpenLineage gives one: a <see cref="Namespace"/> (the engine and the server) and a <see cref="Name"/> (database, schema and table). <see cref="ToString"/> is the node id.
/// </summary>
public sealed record DatasetIdentity(string Namespace, string Name)
{
    public override string ToString() => $"{Namespace}/{Name}";
}

/// <summary>
/// Who a dataset or column is (plan 18, section 4), worked out from a <c>connection/1</c> definition and not from each product's own names, so Sync's target table, Build's source and Gateway's served table are one node. Two definitions of one server meet in
/// one identity: the host is lower-cased, the machine's own names (<c>.</c>, <c>(local)</c>, <c>localhost</c>, <c>127.0.0.1</c>, <c>::1</c>) are one, a port that is the engine's default is left out, and SQL Server's <c>tcp:</c> prefix and <c>host,port</c> form
/// are read. Names are taken as the engine stores them: a dialect that folds unquoted names folds them here; one that keeps the case keeps what it was given.
/// </summary>
public static class LineageIdentity
{
    private static readonly HashSet<string> ThisMachine = new(StringComparer.Ordinal) { ".", "(local)", "localhost", "127.0.0.1", "::1", "[::1]" };

    /// <summary>The dataset a table of this connection is.</summary>
    public static DatasetIdentity Dataset(ConnectionDefinition connection, string? schema, string table) => DatasetIn(connection, null, schema, table);

    /// <summary><see cref="Dataset"/> with <paramref name="otherDatabase"/> in place of the connection's database, for a definition that names another database of the same server; null keeps the connection's.</summary>
    public static DatasetIdentity DatasetIn(ConnectionDefinition connection, string? otherDatabase, string? schema, string table)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        var engine = connection.Engine.Trim().ToLowerInvariant();
        var (host, port, database) = Parts(connection);
        if (otherDatabase is not null) database = otherDatabase.Trim();
        var rules = Rules(engine);
        string Fold(string? name) => name is null ? "" : rules.FoldCase(name);
        var name = string.Join('.', new[] { Fold(database), Fold(schema), Fold(table) }.Where(p => p.Length > 0));
        var server = host.Length == 0 ? "" : port is { } p && EngineRegistry.Builtin.Find(engine)?.DefaultPort != p ? $"{host}:{p}" : host;
        return new DatasetIdentity($"{engine}://{server}", name);
    }

    /// <summary>A column of a dataset, as the engine stores its name.</summary>
    public static string Column(ConnectionDefinition connection, DatasetIdentity dataset, string column)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        return $"{dataset}#{Rules(connection.Engine.Trim().ToLowerInvariant()).FoldCase(column)}";
    }

    /// <summary>
    /// An object of the suite that belongs to no project (a data source, a served semantic model, a deployment node): <c>dbdatakit://&lt;deployment&gt;/&lt;kind&gt;/&lt;name&gt;</c>.
    /// <paramref name="deployment"/> is where it runs; until deployments exist it is the implicit one <see cref="ImplicitDeployment"/> gives.
    /// </summary>
    public static string SuiteObject(string deployment, string kind, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deployment);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return $"{LineageSchemes.Suite}{deployment}/{kind}/{name}";
    }

    /// <summary>An object of the suite that a project defines (a Build model, a task of a package): <c>dbdatakit://&lt;deployment&gt;/&lt;kind&gt;/&lt;project&gt;/&lt;name&gt;</c>.</summary>
    public static string SuiteObject(string deployment, string kind, string project, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        return SuiteObject(deployment, kind, $"{project}/{name}");
    }

    /// <summary>The parts of a <see cref="SuiteObject(string, string, string)"/> id: its deployment, kind and name (which holds the project where there is one); false for any other id.</summary>
    public static bool TrySuiteObject(string id, out string deployment, out string kind, out string name)
    {
        deployment = kind = name = "";
        if (!id.StartsWith(LineageSchemes.Suite, StringComparison.Ordinal) || id[LineageSchemes.Suite.Length..].Split('/', 3) is not [var d, var k, var n]) return false;
        if (d.Length == 0 || k.Length == 0 || n.Length == 0) return false;
        (deployment, kind, name) = (d, k, n);
        return true;
    }

    /// <summary>
    /// The deployment a service group serves a node in while deployments do not exist: the group's id alone for a node of no channel (a data source, a package's
    /// deployment nodes), <c>&lt;group&gt;~&lt;channel&gt;</c> for a node of one channel (a dashboard, a report, a package's design lineage as a channel serves it).
    /// A deployment name has no <c>~</c>, so an implicit deployment never names a real one.
    /// </summary>
    public static string ImplicitDeployment(string group, string? channel = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        return string.IsNullOrWhiteSpace(channel) ? group : $"{group}{ChannelSeparator}{channel}";
    }

    /// <summary>The kind of a semantic member's node (a measure or an attribute of a semantic model), as Build's design lineage and the Gateway's graph name it.</summary>
    public const string SemanticMemberKind = "semantic";

    /// <summary>
    /// The one node of a semantic model a Gateway group serves in a channel: <c>dbdatakit://&lt;group&gt;~&lt;channel&gt;/semantic-model/&lt;project&gt;/&lt;name&gt;</c>, the project being the one whose build published the version
    /// (the <c>project</c> of the version's <c>lineage/design.json</c>). A version that carries no node (a model set up in the Gateway's configuration, or published without a build's node) has no project:
    /// <c>dbdatakit://&lt;group&gt;~&lt;channel&gt;/semantic-model/&lt;name&gt;</c>. The Gateway's graph and its <c>definitions</c> both name the model by it.
    /// Design: docs/lineage.md#nodes-of-what-a-gateway-serves
    /// </summary>
    public static string SemanticModel(string group, string channel, string? project, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        var deployment = ImplicitDeployment(group, channel);
        return string.IsNullOrWhiteSpace(project) ? SuiteObject(deployment, DbDataKit.State.DefinitionKindNames.SemanticModel, name) : SuiteObject(deployment, DbDataKit.State.DefinitionKindNames.SemanticModel, project, name);
    }

    /// <summary>
    /// A measure or an attribute of a semantic model a Gateway group serves, beside the model's node (<see cref="SemanticModel"/>): <c>dbdatakit://&lt;group&gt;~&lt;channel&gt;/semantic/&lt;project&gt;/&lt;model&gt;/&lt;member&gt;</c>,
    /// the id Build's design lineage gives the member in a Runner's channel, with the Gateway group in place of the Runner's; without a project, <c>.../semantic/&lt;model&gt;/&lt;member&gt;</c>.
    /// </summary>
    public static string SemanticMember(string group, string channel, string? project, string model, string member)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var deployment = ImplicitDeployment(group, channel);
        return string.IsNullOrWhiteSpace(project) ? SuiteObject(deployment, SemanticMemberKind, model, member) : SuiteObject(deployment, SemanticMemberKind, project, $"{model}/{member}");
    }

    /// <summary>What separates the group and the channel of an implicit deployment.</summary>
    public const char ChannelSeparator = '~';

    /// <summary>
    /// How a package names a node of its own project, which holds no deployment: <c>&lt;project&gt;/&lt;kind&gt;:&lt;name&gt;</c>, such as <c>sales-dw/build-model:fct_orders</c>.
    /// The Runner turns it into <see cref="SuiteObject(string, string, string, string)"/> with the deployment that serves the package (<see cref="PackageLineage.Resolve"/>).
    /// </summary>
    public static string PackageReference(string project, string kind, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return $"{project}/{kind}:{name}";
    }

    /// <summary>The project, kind and name of a package reference; false for any other id (one with a scheme, or without the two separators).</summary>
    public static bool TryPackageReference(string id, out string project, out string kind, out string name)
    {
        project = kind = name = "";
        if (id.Contains("://", StringComparison.Ordinal)) return false;
        var slash = id.IndexOf('/');
        if (slash <= 0) return false;
        var colon = id.IndexOf(':', slash + 1);
        if (colon <= slash + 1 || colon == id.Length - 1) return false;
        (project, kind, name) = (id[..slash], id[(slash + 1)..colon], id[(colon + 1)..]);
        return true;
    }

    /// <summary>
    /// A system outside the suite that a task reads from or writes to (an API, a file share, a message queue; plan 27a IX12): <c>external://&lt;kind&gt;/&lt;name&gt;</c>, both lower-cased and trimmed, so the same system named twice, or by a rerun, is one node.
    /// </summary>
    public static string ExternalSystem(string kind, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return $"external://{kind.Trim().ToLowerInvariant()}/{name.Trim().ToLowerInvariant()}";
    }

    private static IdentifierRules Rules(string engine)
    {
        // an engine with no dialect of its own (flightsql, jdbc, odbc) keeps the case it is given. The engine registry says which dialect an engine
        // speaks: flightsql's says ansi, so the flightsql dialect, which only Sync's Flight SQL driver reads types with, never folds a name here
        var preserve = new IdentifierRules(IdentifierCase.Preserve, 128, new HashSet<string>());
        if (EngineRegistry.Builtin.Find(engine) is { } descriptor && !string.Equals(descriptor.Dialect, engine, StringComparison.OrdinalIgnoreCase)) return preserve;
        return DialectCatalog.Builtin.TryGet(new EngineId(engine), out var dialect) && dialect is not null ? dialect.Identifiers : preserve;
    }

    private static (string Host, int? Port, string Database) Parts(ConnectionDefinition connection)
    {
        string? host = connection.Address?.Host, database = connection.Address?.Database;
        int? port = connection.Address?.Port;
        if (host is null && database is null && connection.ConnectionString is { } text)
        {
            var pairs = text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                .ToDictionary(p => p[0].Trim().ToLowerInvariant(), p => p[1].Trim(), StringComparer.Ordinal);
            string? Pick(params string[] keys) => keys.Select(k => pairs.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrEmpty(v));
            host = Pick("server", "data source", "host", "address", "addr", "network address");
            database = Pick("database", "initial catalog", "dbname");
            if (Pick("port") is { } p && int.TryParse(p, out var parsed)) port = parsed;
        }
        return Normalize(host, port, database, connection.Engine.Trim().ToLowerInvariant());
    }

    private static (string Host, int? Port, string Database) Normalize(string? host, int? port, string? database, string engine)
    {
        var text = (host ?? "").Trim();
        foreach (var prefix in new[] { "tcp:", "np:", "lpc:" })
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) text = text[prefix.Length..];
        // SQL Server writes the port after a comma: host,1433
        if (text.Split(',') is [var before, var after] && int.TryParse(after, out var comma)) (text, port) = (before, comma);
        // host:port, unless it is an IPv6 address
        else if (!text.StartsWith('[') && text.Count(c => c == ':') == 1 && int.TryParse(text[(text.IndexOf(':') + 1)..], out var colon)) (text, port) = (text[..text.IndexOf(':')], colon);
        text = text.ToLowerInvariant();
        if (text.Length > 1) text = text.TrimEnd('.');       // a fully qualified name may end in a dot; a lone dot is the machine itself
        var instance = "";
        if (text.IndexOf('\\') is var slash and >= 0) (text, instance) = (text[..slash], text[slash..]);     // a named instance: the host and the instance are the server, the port is the instance's to choose
        if (ThisMachine.Contains(text)) text = "localhost";
        if (instance.Length > 0) port = null;
        // a file database (DuckDB) is its path
        var db = (database ?? "").Trim();
        if (engine == EngineNames.DuckDb) db = db.Replace('\\', '/');
        return (text + instance, port, db);
    }
}
