using System.Text.Json;
using DbDataKit.Connections;
using DbDataKit.Outbound;
using DbDataKit.Runner.Connections;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataRunner.Server;

/// <summary>
/// The Runner group's outbound list, kept in the group's state (<see cref="GroupOutboundList"/>): the destinations the server's own process may connect to. The server registers one <see cref="OutboundGate"/> over it for
/// the join to a console, the announcement, the telemetry export, the data changes it tells its paired Gateways and the connection a binding test opens. A destination that is not listed is refused before
/// anything connects, and the refusal is written to the server's audit (<c>outbound.refused</c>). Each instance adds the console it joined, the console it announces itself to and its telemetry endpoint to its
/// own gate. The tasks run in processes of their own, which the gate does not see.
/// </summary>
public static class RunnerOutbound
{
    /// <summary>The service a refusal names.</summary>
    public const string Service = "runner";

    public const string GatewayNotifyOperation = "gateway.notify";
    public const string ConnectionTestOperation = "connection.test";
    public const string ConnectionCopyOperation = "connection.copy";

    /// <summary>The verb a connection the list leaves out is audited as when the server checks its connections.</summary>
    public const string ConnectionCheckVerb = "outbound.connection.check";

    /// <summary>Where an administrator edits the list, for a refusal of an <c>outbound:</c> line left in <c>server.yaml</c>.</summary>
    public const string WhereEdited = "in the list `outbound` of the group's runner.yaml (the Runner's Packages page in the console, or `dbdatakit-runner outbound set`)";

    // every engine the binding test opens: the providers read the host and port of a whole connection string
    internal static readonly ProviderRegistry Providers = new ProviderRegistry()
        .Register(new DbDataKit.Connections.SqlServer.SqlServerProvider()).Register(new DbDataKit.Connections.Postgres.PostgresProvider())
        .Register(new DbDataKit.Connections.MySql.MySqlProvider(), EngineNames.MariaDb).Register(new DbDataKit.Connections.Oracle.OracleProvider());

    /// <summary>
    /// The destination stored with a connection: the host of its <c>address:</c> (a SQL Server instance name after <c>\</c> is left out) and its port, or the engine's usual port. Null when the connection
    /// stores no host.
    /// </summary>
    public static OutboundDestination? DestinationOf(ConnectionDefinition definition)
    {
        if (definition.Address?.Host is not { Length: > 0 } host) return null;
        var slash = host.IndexOf('\\');
        if (slash > 0) host = host[..slash];
        int? port = definition.Address.Port ?? definition.Engine?.ToLowerInvariant() switch
        {
            EngineNames.SqlServer => 1433,
            EngineNames.Postgres => 5432,
            EngineNames.MySql or EngineNames.MariaDb => 3306,
            EngineNames.Oracle => 1521,
            _ => null,
        };
        return port is { } p ? new OutboundDestination(host.Trim().ToLowerInvariant(), p) : null;
    }

    /// <summary>The destination a whole connection string names, read with the engine's provider; null when the engine cannot tell.</summary>
    public static OutboundDestination? DestinationOf(string? engine, string connectionString) =>
        engine is not null && Providers.TryGet(engine, out var provider) && provider.Composer.ReadEndpoint(connectionString) is { } e ? new OutboundDestination(e.Host, e.Port) : null;

    /// <summary>The names of the connections the runner has: the files of its connections folder and the copies the console handed over.</summary>
    public static IReadOnlyList<string> Names(StateDatabase state, string? connectionsDirectory)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (connectionsDirectory is not null && Directory.Exists(connectionsDirectory))
            foreach (var file in Directory.EnumerateFiles(connectionsDirectory).Where(f => f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)))
                names.Add(Path.GetFileNameWithoutExtension(file));
        foreach (var copy in new ConnectionCopies(state).List()) names.Add(copy.Name);
        return [.. names];
    }

    /// <summary>
    /// The connections of a database engine that <paramref name="list"/> leaves out: each with the address it stores, or a sentence when it stores none while the list limits the server. A connection that
    /// does not load is left to its own screens.
    /// </summary>
    public static IReadOnlyList<OutboundConnectionProblem> Problems(IConnectionCatalog catalog, IEnumerable<string> names, OutboundList list)
    {
        if (!list.Restricted) return [];
        var problems = new List<OutboundConnectionProblem>();
        foreach (var name in names)
        {
            ConnectionDefinition? definition;
            try { definition = catalog.Find(name); }
            catch (InvalidDataException) { continue; }
            if (definition?.Engine is null || !Providers.TryGet(definition.Engine, out _)) continue;
            var destination = DestinationOf(definition) ?? (definition.ConnectionString is { } inline ? DestinationOf(definition.Engine, inline) : null);
            if (destination is { } d)
            {
                if (!list.Allows(d)) problems.Add(new OutboundConnectionProblem(name, d.ToString(), $"{d} is not on the outbound list, so the connection is refused."));
            }
            else problems.Add(new OutboundConnectionProblem(name, null, "The connection stores no host and port, so the runner cannot tell where it goes; save it again so its address is read from its secret."));
        }

        return problems;
    }
}

/// <summary>
/// The checks of the runner's connections against its outbound list: at the start, and after every change of the list (on this instance or read from the group's state). The connections the list leaves out
/// are kept for the settings card and the status's problems, and each one newly found is written to the audit.
/// </summary>
public sealed class RunnerConnectionChecks(Func<IReadOnlyList<OutboundConnectionProblem>> check, AuditLog audit, Microsoft.Extensions.Logging.ILogger? log = null)
{
    private IReadOnlyList<OutboundConnectionProblem> current = [];

    public IReadOnlyList<OutboundConnectionProblem> Current => Volatile.Read(ref current);

    public void Run()
    {
        IReadOnlyList<OutboundConnectionProblem> found;
        try { found = check(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Data.Common.DbException)
        {
            // the state did not answer: the problems found before stay shown, and the next change of the list checks again
            if (log is not null) Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log, ex, "The runner's connections could not be checked against its outbound list.");
            return;
        }

        var before = Current.ToHashSet();
        Volatile.Write(ref current, found);
        foreach (var problem in found.Where(p => !before.Contains(p)))
            audit.Record(new AuditEvent("system", RunnerSettings.Product, RunnerOutbound.ConnectionCheckVerb, AuditEvent.Refused, TargetKind: "connection", TargetId: problem.Connection,
                Detail: JsonSerializer.Serialize(new { destination = problem.Destination, problem = problem.Problem })));
    }
}
