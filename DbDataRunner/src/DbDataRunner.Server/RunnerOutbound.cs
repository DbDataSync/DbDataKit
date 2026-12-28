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
/// the join to a console, the telemetry export, the data changes it tells its linked Gateways and the connection a binding test opens. A destination that is not listed is refused before
/// anything connects, and the refusal is written to the server's audit (<c>outbound.refused</c>). Each instance adds the console it joined and its telemetry endpoint to its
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

    /// <summary>The engines the runner opens itself (the binding test, a hosted connection): their providers read the host and port of a whole connection string.</summary>
    public static readonly ProviderRegistry Providers = new ProviderRegistry()
        .Register(new DbDataKit.Connections.SqlServer.SqlServerProvider()).Register(new DbDataKit.Connections.Postgres.PostgresProvider())
        .Register(new DbDataKit.Connections.MySql.MySqlProvider(), EngineNames.MariaDb).Register(new DbDataKit.Connections.Oracle.OracleProvider());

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
    /// The runner's connections that do not fit <paramref name="list"/> (<see cref="ConnectionDestinations.Problems"/>): an address the list leaves out, no address while the list limits the runner, and,
    /// when <paramref name="secretString"/> is given, a secret connection string that names another address than the one stored. A connection that does not load is left to its own screens.
    /// </summary>
    public static IReadOnlyList<OutboundConnectionProblem> Problems(IConnectionCatalog catalog, IEnumerable<string> names, OutboundList list, Func<ConnectionDefinition, string?>? secretString = null) =>
        ConnectionDestinations.Problems(Providers, names, name =>
        {
            try { return catalog.Find(name); }
            catch (InvalidDataException) { return null; }   // recovery: a connection that does not load is shown as such on its own screens
        }, list, "the runner", secretString);

    /// <summary>
    /// The secret connection strings of the runner's connections, read through the engine's slot resolver (the runner's own secret providers and vaults) once the engine has started; before that, and
    /// for a secret no provider holds now, none, so the connection is checked by the address it stores.
    /// </summary>
    public static Func<ConnectionDefinition, string?> SecretStrings(Func<RunnerSlotResolver?> resolver, Microsoft.Extensions.Logging.ILogger? log = null) => definition =>
    {
        if (resolver() is not { } slots) return null;
        try { return slots.WholeStringAsync(definition, CancellationToken.None).GetAwaiter().GetResult(); }
        catch (DbDataKit.Secrets.SecretNotFoundException ex)
        {
            // recovery: the secret cannot be read now: the connection is checked by its stored address, and a run that opens it reads the secret itself
            if (log is not null) Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log, ex, "The secret of the connection {Connection} could not be read to compare its address.", definition.Name);
            return null;
        }
    };
}

/// <summary>The checks of the runner's connections against its outbound list (<see cref="OutboundConnectionChecks"/>); each connection newly found is written to the runner's audit.</summary>
public static class RunnerConnectionChecks
{
    public static OutboundConnectionChecks Create(Func<IReadOnlyList<OutboundConnectionProblem>> check, AuditLog audit, Microsoft.Extensions.Logging.ILogger? log = null) =>
        new(check, problem => audit.Record(new AuditEvent("system", RunnerSettings.Product, RunnerOutbound.ConnectionCheckVerb, AuditEvent.Refused, TargetKind: "connection", TargetId: problem.Connection,
            Detail: JsonSerializer.Serialize(new { destination = problem.Destination, problem = problem.Problem }))), "The runner's connections", log);
}
