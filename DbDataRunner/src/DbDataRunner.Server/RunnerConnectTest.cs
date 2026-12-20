using DbDataKit.Connections;
using DbDataKit.Connections.MySql;
using DbDataKit.Connections.Oracle;
using DbDataKit.Connections.Postgres;
using DbDataKit.Connections.SqlServer;
using DbDataKit.Runner.Api;
using DbDataKit.Runner.Connections;
using DbDataKit.Jobs;
using DbDataKit.Secrets;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataRunner.Server;

/// <summary>
/// The connect step of a slot's binding test (UI08): opens the resolved grant with the engine's provider (<c>IDbProvider.TestAsync</c>) and answers null when it opened, else a fixed sentence naming the class of the failure
/// (<see cref="ConnectionFailure.PublicMessage"/>: text per kind plus the engine's error code), never a driver message and never a value. The grant's login is built into a <see cref="ResolvedLogin"/> that is disposed here. The
/// connection's own document supplies what the grant does not carry (TLS, timeouts, properties) when the runner's catalog has it. SQL Server, PostgreSQL, MySQL and MariaDB, and Oracle (every Sync engine, plan 33 SC22h); another engine
/// is answered as not tried, so the test says the connection was not opened rather than that it failed.
/// </summary>
public static class RunnerConnectTest
{
    // every engine a Sync set or a Build project runs on (plan 33 SC22h): MariaDB is the MySQL provider
    private static readonly ProviderRegistry Providers = new ProviderRegistry().Register(new SqlServerProvider()).Register(new PostgresProvider()).Register(new MySqlProvider(), EngineNames.MariaDb).Register(new OracleProvider());

    /// <summary>
    /// Checks where the connection goes before it opens. A whole connection string (the secret, or a string in the definition) is read with the engine's provider; when the connection also stores an address,
    /// the two must be the same, else the connection is refused and audited naming both. The address it goes to must be on the outbound list; while the list limits the server, a connection whose address
    /// cannot be read is refused too, so nothing connects blind.
    /// </summary>
    public static string? Refusal(DbDataKit.Outbound.OutboundGate outbound, ConnectionGrant grant, ConnectionDefinition definition)
    {
        var stored = RunnerOutbound.DestinationOf(definition)
            ?? (grant.Host is { Length: > 0 } host ? RunnerOutbound.DestinationOf(new ConnectionDefinition { Engine = grant.Engine, Address = new AddressSpec { Host = host, Port = grant.Port } }) : null);
        var text = grant.ConnectionStringSecret ?? definition.ConnectionString;
        var inString = text is null ? null : RunnerOutbound.DestinationOf(grant.Engine, text);
        try
        {
            if (stored is { } s && inString is { } a && s != a) outbound.RefuseMismatch(RunnerOutbound.ConnectionTestOperation, grant.Connection, s, a);
            if ((inString ?? stored) is { } destination) outbound.Check(RunnerOutbound.ConnectionTestOperation, destination);
            else if (text is not null && outbound.List.Restricted)
                return $"The connection '{grant.Connection}' was not opened: its connection string names no host and port the runner can read, so it cannot be checked against the outbound list. Give the connection an address.";
            return null;
        }
        catch (DbDataKit.Outbound.OutboundRefusedException ex) { return ex.Message; }
    }

    /// <param name="catalog">The connections the runner knows.</param>
    /// <param name="outbound">The server's outbound gate: a connection whose address is not on the list is refused before it is opened.</param>
    public static RunnerBindingTestApi.ConnectTest Create(IConnectionCatalog catalog, DbDataKit.Outbound.OutboundGate? outbound = null) => async (grant, ct) =>
    {
        if (!Providers.TryGet(grant.Engine, out var provider)) return $"The engine '{grant.Engine}' cannot be tried from this runner yet (sqlserver, postgres, mysql, mariadb and oracle can); the login resolved and no connection was opened.";
        var role = grant.Role switch { "read" => LoginRole.Read, "write" => LoginRole.Write, _ => LoginRole.Default };
        ConnectionDefinition definition;
        try { definition = catalog.Find(grant.Connection) ?? new ConnectionDefinition { Name = grant.Connection, Engine = grant.Engine }; }
        catch (InvalidDataException) { return "The connection's document cannot be read."; }
        // the grant is the truth for what the run would use: engine, address and string come from it
        definition.Engine = grant.Engine;
        definition.ConnectionString ??= grant.ConnectionString;
        if (outbound is not null && Refusal(outbound, grant, definition) is { } refused) return refused;
        var mode = Enum.TryParse<AuthMode>(grant.AuthMode, true, out var m) ? m : AuthMode.None;
        using var login = new ResolvedLogin(role, mode, "runner:" + grant.Connection)
        {
            UserName = grant.User,
            KerberosAccount = grant.KerberosAccount,
            Password = grant.Password is null ? null : SecretValue.From(grant.Password),
            ConnectionString = grant.ConnectionStringSecret is null ? null : SecretValue.From(grant.ConnectionStringSecret),
            Token = grant.Token is null ? null : SecretValue.From(grant.Token),
        };
        try
        {
            var result = await provider.TestAsync(new ConnectionContext { Definition = definition, Login = login, Role = role }, ct).ConfigureAwait(false);
            return result.Success ? null : result.Failure?.PublicMessage ?? "The connection could not be opened.";
        }
        catch (ConnectionFailureException ex) { return ex.Failure.PublicMessage; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return $"The connection could not be opened ({ex.GetType().Name})."; }
    };
}
