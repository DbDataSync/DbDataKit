using DbDataKit.Outbound;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Connectors;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using DbDataKit.Sql.Polyglot;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataRunner.Server;

/// <summary>
/// The Runner's connector runtime (<see cref="RunnerConnectorRuntime"/>): a task's slot typed as a connection API is opened here with the login the runner holds, every call is checked against the slot's binding and the group's
/// outbound list (the same gate as the server's own connections), and the calls are written to the runner's audit as <c>connection.&lt;operation&gt;</c>. The <c>connections:</c> section of <c>server.yaml</c>
/// (<see cref="HostedConnectionSettings"/>) says which calls the audit keeps, how many handles a run may hold and whether an HTTP connection that reaches any host may be opened. A statement on a read-only binding is checked by statement kind lexically, then parsed with
/// polyglot-sql (<see cref="PolyglotStatementParser"/>), whose native library ships beside the program. A connection reached through an ODBC proxy finds the
/// proxy it names in the console's list of joined proxies, which the runner's policy carries, presents the runner's suite certificate, and the proxy reads the source when the console's policy lets the runner's group read it.
/// A run started with recording on keeps each HTTP slot's exchanges in the group's state (<see cref="StateHttpRecordings"/>) for its page.
/// </summary>
public static class RunnerHostedConnections
{
    public static Func<IConnectionCatalog, ISecretResolver, ISlotResolver, IConnectorRuntime> Create(OutboundGate outbound, AuditLog audit, ILogger log, HostedConnectionSettings? settings = null, DbDataKit.Trust.SuiteClient? proxyClient = null,
        Func<IReadOnlyList<DbDataKit.Trust.JoinedProxy>?>? proxies = null, IHttpRecordingSink? recordings = null)
    {
        var parser = Parser(log);
        return (catalog, secrets, slots) => new RunnerConnectorRuntime(catalog, secrets, slots, new ConnectorRuntimeOptions
        {
            Outbound = outbound,
            Audit = new StateHostedCallAudit(audit, (settings ?? HostedConnectionSettings.Default).Audit),
            Log = log,
            Limits = (settings ?? HostedConnectionSettings.Default).Limits,
            SqlParser = parser,
            AllowAnyHost = (settings ?? HostedConnectionSettings.Default).AllowAnyHost,
            OdbcProxyClient = proxyClient,
            OdbcProxies = proxies,
            Recordings = recordings,
        });
    }

    /// <summary>
    /// The parser of read-only statements: polyglot-sql when its native library loads. A program without the library (a build from source that did not fetch it) checks the statements lexically only, and says so
    /// once in its log, so the person who runs it can fetch the library.
    /// </summary>
    public static PolyglotStatementParser? Parser(ILogger log)
    {
        if (PolyglotSql.IsAvailable()) return new PolyglotStatementParser();
        log.LogWarning("The polyglot-sql library (polyglot_sql_ffi) is not beside the program, so a statement on a read-only hosted connection is checked lexically only. A release carries the library; in a build from source, run scripts/fetch-polyglot.sh and build again.");
        return null;
    }
}
