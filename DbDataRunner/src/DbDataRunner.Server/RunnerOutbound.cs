using DbDataKit.Connections;
using DbDataKit.Outbound;

namespace DbDataRunner.Server;

/// <summary>
/// The Runner server's outbound list: the <c>outbound:</c> setting of <c>server.yaml</c>. The server registers one <see cref="OutboundGate"/> for the code of its own process: the join to a console, the announcement,
/// the telemetry export, the data changes it tells its paired Gateways and the connection a binding test opens. A destination that is not listed is refused before anything connects, and the refusal is written
/// to the server's audit (<c>outbound.refused</c>). The console it joined and its telemetry endpoint are on the list without being listed. The tasks run in processes of their own, which the gate does not see.
/// </summary>
public static class RunnerOutbound
{
    /// <summary>The service a refusal names.</summary>
    public const string Service = "runner";

    public const string GatewayNotifyOperation = "gateway.notify";
    public const string ConnectionTestOperation = "connection.test";

    /// <summary>The list in <paramref name="serverYaml"/>; no file or no line: every destination. A value that is not valid fails naming the file and the entry.</summary>
    public static OutboundList Load(string serverYaml) => OutboundSettings.Load(serverYaml);

    /// <summary>
    /// The destination a connection's address names: its host (a SQL Server instance name after <c>\</c> is left out) and its port, or the engine's usual port. Null when the connection names no host
    /// (a whole connection string): the gate cannot see where that connection goes.
    /// </summary>
    public static OutboundDestination? DestinationOf(ConnectionDefinition definition)
    {
        if (definition.Address?.Host is not { Length: > 0 } host) return null;
        var slash = host.IndexOf('\\');
        if (slash > 0) host = host[..slash];
        int? port = definition.Address.Port ?? definition.Engine?.ToLowerInvariant() switch
        {
            "sqlserver" => 1433,
            "postgres" => 5432,
            "mysql" or "mariadb" => 3306,
            "oracle" => 1521,
            _ => null,
        };
        return port is { } p ? new OutboundDestination(host.Trim().ToLowerInvariant(), p) : null;
    }
}
