using DbDataKit.Sync.Core.Sql;

namespace DbDataKit.Sync.Core.Config;

/// <summary>
/// The built-in driver ids. A connection's <see cref="ConnectionConfig.DriverType"/> is a plain
/// string — not a closed enum — so a driver installed at runtime (a YAML descriptor or a compiled
/// plugin) is just another value of
/// it. These constants exist so the three built-ins stay greppable and a rename is one edit.
/// </summary>
public static class DriverIds
{
    public const string MsSql = "MsSql";
    public const string Postgres = "Postgres";

    /// <summary>MySQL and MariaDB, on MySqlConnector.</summary>
    public const string MySql = "MySql";

    /// <summary>Oracle, on Oracle.ManagedDataAccess.Core.</summary>
    public const string Oracle = "Oracle";

    /// <summary>
    /// DuckDB, embedded. Unlike the other two it is not a server: the "address" is a file path or
    /// <c>:memory:</c>, there is nothing to authenticate to, and there is no catalog worth browsing
    /// because what a DuckDB source reads is a query an operator wrote — see
    /// <c>DbDataKit.Sync.Drivers.DuckDb.DuckDbQueryReader</c>.
    /// </summary>
    public const string DuckDb = "DuckDb";

    /// <summary>
    /// Arrow Flight SQL, source only. One driver id per *SQL dialect* the server behind the
    /// protocol speaks, because a Flight SQL endpoint (usually a proxy) accepts whatever SQL the engine
    /// it fronts does, and the dialect is a property of the driver registration, not of a connection
    /// (readers are built with their dialect once). <see cref="ArrowFlightSql"/> is plain ANSI SQL; the
    /// others borrow a named engine's quoting, row limiting and type spellings.
    /// </summary>
    public const string ArrowFlightSql = "ArrowFlightSql";
    public const string ArrowFlightSqlMsSql = "ArrowFlightSqlMsSql";
    public const string ArrowFlightSqlPostgres = "ArrowFlightSqlPostgres";
    public const string ArrowFlightSqlMySql = "ArrowFlightSqlMySql";
    public const string ArrowFlightSqlOracle = "ArrowFlightSqlOracle";
    public const string ArrowFlightSqlDuckDb = "ArrowFlightSqlDuckDb";

    /// <summary>Every Arrow Flight SQL driver id — for the places that ask "is this one of ours" (the
    /// drivers list's built-in marker, the readiness check that every connection's driver resolves).</summary>
    /// <summary>
    /// An ODBC data source, source only, read through the ODBC proxy: the Runner opens it for a task, because the proxy runs the Windows-only or 32-bit driver, and the task reads it in
    /// ANSI SQL. A connection of this driver is the file's <c>engine: odbc</c>; Sync reads no ODBC data source with a driver of its own machine.
    /// </summary>
    public const string Odbc = "Odbc";

    /// <summary>The engine a connection of <paramref name="driverType"/> names in its file (<c>sqlserver</c> for <see cref="MsSql"/>, <c>flightsql</c> for every Flight SQL variant), which a bound connection's engine must be.</summary>
    public static string EngineOf(string driverType) => SyncConnectionFile.EngineFor(driverType).Engine;

    public static readonly IReadOnlyList<string> ArrowFlightSqlVariants =
    [
        ArrowFlightSql, ArrowFlightSqlMsSql, ArrowFlightSqlPostgres,
        ArrowFlightSqlMySql, ArrowFlightSqlOracle, ArrowFlightSqlDuckDb,
    ];
}

/// <summary>
/// What DbDataSync supplies when connecting. Deliberately not an enumeration of every engine's mechanism
/// — wallets, <c>.pgpass</c>, Kerberos ticket caches, DSN-stored credentials, auth plugins — because
/// that list would be wrong the day it was written and extended forever. Three members that describe
/// *our* side of it.
/// </summary>
public enum AuthMode
{
    /// <summary>A user id, and a credential resolved from the secret store at connect time.</summary>
    SqlAuth,

    /// <summary>The process's own OS identity — Windows integrated security, Kerberos.</summary>
    IntegratedAuth,

    /// <summary>
    /// DbDataSync supplies nothing. What an Oracle wallet, a DSN with stored credentials, a
    /// <c>.pgpass</c> file and a credential-bearing JDBC URL all look like from here: the address or
    /// the environment provides it. Anything more specific is a per-engine detail and belongs in
    /// <see cref="ConnectionConfig.Properties"/>.
    /// </summary>
    None,
}

/// <summary>
/// Persisted, git-tracked representation of a connection. Never carries a plaintext credential —
/// <see cref="CredentialSecretRef"/> is a name in the encrypted secret store (<c>dbdatakit:sync:connection:&lt;name&gt;</c>), resolved at
/// connect time, never at config-load time.
/// </summary>
public sealed class ConnectionConfig
{
    /// <summary>The version of this file's format (plan 13, A03). Required: a file without it, or from an older format, is refused with a message rather than read as if it were current.</summary>
    public int SchemaVersion { get; set; } = ConfigSchema.ConnectionLegacy;

    public required string Name { get; set; }
    public required string DriverType { get; set; }

    /// <summary>Host-mode addressing. Null when <see cref="ConnectionString"/> is used instead —
    /// exactly one of the two, enforced at save (see <c>ConfigValidation.ValidateAddressing</c>).</summary>
    public string? Host { get; set; }

    public int? Port { get; set; }

    /// <summary>
    /// The engine-native address, for a connection that host and port cannot express: an ODBC DSN or
    /// full connection string, a JDBC URL, an Oracle EZConnect or TNS name — or a SQL Server string
    /// carrying a failover partner or <c>MultiSubnetFailover</c>.
    /// <para>
    /// **Never carries a credential.** Config is git-committed and diffed in the UI; a password here
    /// would be committed, pushed and visible in the Version Control tab forever. Save-time validation
    /// rejects one, and the driver splices the resolved credential in at connect time exactly as it
    /// does for host mode.
    /// </para>
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// The ODBC proxy and the source on it, for an <see cref="DriverIds.Odbc"/> connection (<c>odbc_proxy:</c> in its file): the connection has no address or login of its own, because the proxy holds them,
    /// and only a Runner task opens it (<see cref="Hosted"/>). Null for every other connection.
    /// </summary>
    [YamlDotNet.Serialization.YamlIgnore]
    public DbDataKit.Connections.OdbcProxySpec? OdbcProxy { get; set; }

    /// <summary>Which database to work in. Allowed with either addressing mode: "how do I connect" and
    /// "which database" are separate questions, and <c>SqlDialect.UseDatabaseAsync</c> already answers
    /// the second.</summary>
    public string? Database { get; set; }

    public required AuthMode AuthMode { get; set; }
    public string? UserId { get; set; }
    public string? CredentialSecretRef { get; set; }

    /// <summary>
    /// The login of the <see cref="CredentialRole.Run"/> role (plan 28c, E20), when the connection has a second one: the user it connects as (null: the same <see cref="UserId"/>) and the secret that holds its password (<c>dbdatakit:sync:connection:&lt;name&gt;:run</c>).
    /// <see cref="UserId"/> and <see cref="CredentialSecretRef"/> are the <see cref="CredentialRole.Read"/> login and serve the run role as well when no second login is set, so a connection with one login is what it always was.
    /// </summary>
    public string? RunUserId { get; set; }

    /// <inheritdoc cref="RunUserId"/>
    public string? RunCredentialSecretRef { get; set; }

    /// <summary>True when the connection has a login of its own for the run role.</summary>
    public bool HasRunLogin => RunCredentialSecretRef is not null;

    /// <summary>
    /// This connection as <paramref name="role"/> opens it: a copy whose <see cref="UserId"/> and <see cref="CredentialSecretRef"/> are that role's login (the run role without a second login of its own is the read login: one secret serves both).
    /// Everything that connects takes the copy, so which login is used is decided in one place and a caller cannot take the other role's secret by mistake.
    /// </summary>
    public ConnectionConfig ForRole(CredentialRole role)
    {
        var copy = (ConnectionConfig)MemberwiseClone();
        if (role == CredentialRole.Run && HasRunLogin)
        {
            copy.UserId = string.IsNullOrWhiteSpace(RunUserId) ? UserId : RunUserId;
            copy.CredentialSecretRef = RunCredentialSecretRef;
        }

        copy.RunUserId = null;
        copy.RunCredentialSecretRef = null;
        return copy;
    }

    /// <summary>
    /// The database a table of this connection is in: <see cref="Database"/>, else the one the connection string names. Empty for an engine whose tables are not qualified by a database (Oracle's is a
    /// service name, DuckDB's a file), and when neither names one.
    /// </summary>
    public string TableDatabase()
    {
        if (DriverType is DriverIds.Oracle or DriverIds.DuckDb) return "";
        if (!string.IsNullOrWhiteSpace(Database)) return Database;
        if (string.IsNullOrWhiteSpace(ConnectionString)) return "";
        var builder = new System.Data.Common.DbConnectionStringBuilder();
        try { builder.ConnectionString = ConnectionString; }
        catch (ArgumentException) { return ""; }   // recovery: a JDBC URL or another form that is not key=value names its database in its own way
        foreach (var key in new[] { "database", "initial catalog", "dbname" })
            if (builder.TryGetValue(key, out var value) && value?.ToString() is { Length: > 0 } database)
                return database;
        return "";
    }

    /// <summary>
    /// How long to wait for the connection itself to open, in seconds. <c>null</c> means the default
    /// (<see cref="ConnectionTimeouts.DefaultConnectSeconds"/>); <c>0</c> means unlimited; a positive
    /// value is seconds.
    /// <para>
    /// <c>0</c> is not an invented sentinel — <c>Connect Timeout=0</c> is documented as infinite by
    /// both <c>Microsoft.Data.SqlClient</c> and Npgsql, so the configured value is passed straight to
    /// the connection-string builder with no translation in between.
    /// </para>
    /// </summary>
    public int? ConnectTimeoutSeconds { get; set; }

    /// <summary>
    /// Whether the segments of a reload of a mapping written to this connection take turns or run together; null inherits (the application default, one at a time). Chosen per reload when it is requested; this is only what is used
    /// when the request does not say. See <see cref="SegmentOrderResolution"/>.
    /// </summary>
    public SegmentOrder? SegmentOrder { get; set; }

    /// <summary>
    /// How long any one command against this connection may run, in seconds. Same shape as
    /// <see cref="ConnectTimeoutSeconds"/> — <c>null</c> is the default
    /// (<see cref="ConnectionTimeouts.DefaultCommandSeconds"/>), <c>0</c> is unlimited.
    /// <para>
    /// Unlike connect timeout there is no connection-string key for this on either provider: it is a
    /// runtime property on each <c>DbCommand</c>. <see cref="ConnectionTimeouts"/> is what carries the
    /// resolved value from here to every command issued against a source or target.
    /// </para>
    /// </summary>
    public int? CommandTimeoutSeconds { get; set; }

    public Dictionary<string, string> Properties { get; set; } = new();

    /// <summary>Scripts bound at this level, keyed by slot (see <c>ScriptSlots</c>). An absent key
    /// inherits from a broader level; a key present with a null value is "explicitly none" and
    /// overrides an inherited binding. See <see cref="ScriptResolution"/>.</summary>
    public Dictionary<string, ScriptBinding?> Scripts { get; set; } = new();

    /// <summary>Hooks bound at this level, keyed by point (see <c>HookPoints</c>). See
    /// <see cref="HookResolution"/> — this is the level every mapping against this connection inherits
    /// from unless it or its replication overrides.</summary>
    public Dictionary<string, List<HookConfig>?> Hooks { get; set; } = new();

    /// <summary>
    /// The connection a Runner's channel binds this one's slot to, as the shared connection code keeps it (its <c>connection/2</c> definition, secret references only). Null for a connection
    /// read from Sync's own file. When it is set, this connection's address, timeouts and properties are the bound connection's, and its access, dialect and (<see cref="BoundTls"/>) TLS section are
    /// read from here (<see cref="Sql.SharedConnection"/>); the file adds only Sync's own settings (scripts, hooks, segment order, test query). Never written to a file.
    /// Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore, YamlDotNet.Serialization.YamlIgnore]
    public DbDataKit.Connections.ConnectionDefinition? Bound { get; set; }

    /// <summary>
    /// The bound connection's text writes a <c>tls</c> section, so its TLS is <see cref="Bound"/>'s. False when it writes none: a connection in Sync's own form says TLS in its properties
    /// (<c>TrustServerCertificate</c>, <c>sslmode</c>), which are read as for a connection of Sync's own file.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore, YamlDotNet.Serialization.YamlIgnore]
    public bool BoundTls { get; set; }

    /// <summary>
    /// Opens the connection the Runner opened for the task in its place, as the database connection API: a bound connection the Runner routes itself, such as an <c>odbc</c> connection with an
    /// <c>odbc_proxy</c> section, which the Runner reads through the ODBC proxy with its own suite certificate. Null for every other connection. Never written to a file.
    /// Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore, YamlDotNet.Serialization.YamlIgnore]
    public Func<CancellationToken, Task<DbDataKit.Connections.Api.Database.IDatabaseConnection>>? Hosted { get; set; }

    /// <summary>
    /// The query a "Test Connection" run executes to show a small sample of live data, capped at 5
    /// columns and 20 rows for display. Null falls back to the driver's own default test query — an
    /// operator sets this only to override that default for this one connection (a real table to
    /// sample, say, rather than the driver's generic reachability probe).
    /// </summary>
    public string? TestQuery { get; set; }
}

/// <summary>
/// Caller-supplied input for creating/updating a connection. Distinct from <see cref="ConnectionConfig"/>
/// so the type that ever touches a plaintext password is never the type that gets YAML-serialized.
/// </summary>
public sealed class ConnectionInput
{
    public required string Name { get; set; }
    public required string DriverType { get; set; }
    public string? Host { get; set; }
    public int? Port { get; set; }

    /// <inheritdoc cref="ConnectionConfig.ConnectionString"/>
    public string? ConnectionString { get; set; }

    /// <inheritdoc cref="ConnectionConfig.OdbcProxy"/>
    public DbDataKit.Connections.OdbcProxySpec? OdbcProxy { get; set; }

    public string? Database { get; set; }
    public required AuthMode AuthMode { get; set; }
    public string? UserId { get; set; }

    /// <summary>Plaintext password. Null when not changing an existing SqlAuth connection's credential, or when AuthMode is IntegratedAuth.</summary>
    public string? Password { get; set; }

    /// <summary>The second login (plan 28c, E20), the one a drain uses: null when the connection has one login for both roles. With a login, a null <see cref="RunLoginInput.UserId"/> is the user of the first, and a null <see cref="RunLoginInput.Password"/> keeps the password already stored. Only with <see cref="AuthMode.SqlAuth"/>.</summary>
    public RunLoginInput? RunLogin { get; set; }

    /// <inheritdoc cref="ConnectionConfig.ConnectTimeoutSeconds"/>
    public int? ConnectTimeoutSeconds { get; set; }

    /// <inheritdoc cref="ConnectionConfig.CommandTimeoutSeconds"/>
    public int? CommandTimeoutSeconds { get; set; }

    /// <inheritdoc cref="ConnectionConfig.SegmentOrder"/>
    public SegmentOrder? SegmentOrder { get; set; }

    public Dictionary<string, string> Properties { get; set; } = new();

    /// <inheritdoc cref="ConnectionConfig.Scripts"/>
    public Dictionary<string, ScriptBinding?> Scripts { get; set; } = new();

    /// <inheritdoc cref="ConnectionConfig.Hooks"/>
    public Dictionary<string, List<HookConfig>?> Hooks { get; set; } = new();

    /// <inheritdoc cref="ConnectionConfig.TestQuery"/>
    public string? TestQuery { get; set; }
}

/// <summary>The login a connection's run role uses when it is not the one of the read role (plan 28c, E20). Plaintext password: like <see cref="ConnectionInput.Password"/>, never serialized to a file.</summary>
public sealed class RunLoginInput
{
    public string? UserId { get; set; }
    public string? Password { get; set; }
}

/// <summary>Which of a connection's logins is used (plan 28c, E20). <see cref="Read"/> is what the server itself does with a connection (browsing metadata, tests, previews, planning what a provisioning step would do); <see cref="Run"/> is what a replication does (reading the source and writing the target in a pass, and the steps a provisioning apply writes). The runner holds the run login only.</summary>
public enum CredentialRole
{
    Read,
    Run,
}
