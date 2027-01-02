using DbDataKit.Odbc.Metadata;
using System.Data.Common;
using DbDataKit.Build.Core;
using DbDataKit.Connections;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Build.Models;
using Microsoft.Data.SqlClient;
using Npgsql;
using DbDataKit.Secrets;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Build.Execution;

public enum Login { Read, Write }

/// <summary>A connection string found in the environment. Never printed whole: <see cref="Describe"/> shows the variable and the user only.</summary>
public sealed class LoginSettings
{
    static LoginSettings() => DriverSettings.Apply();

    /// <summary>The connection this login is for (its name: `warehouse`, or `sqlserver` for a connection named after its engine).</summary>
    public string Connection { get; }

    /// <summary>The driver of that connection (sqlserver, fabric, postgres, duckdb): what decides how it is opened and, for the three engines, the SQL.</summary>
    public string Engine { get; }

    /// <summary>The connection is `readonly`: there is no write login for it (the overload that takes the connection refuses to make one).</summary>
    public bool ReadOnly { get; private init; }

    /// <summary>The SQL dialect of the connection: how a parameter is written and a name quoted when this login is read from as an origin.</summary>
    public DialectProfile Dialect { get; private init; } = DialectProfiles.Ansi;
    public Login Login { get; }
    public string Variable { get; }

    /// <summary>
    /// How the connection is secured, from the connection file's `tls:` block; null is the shared default (encrypt, verify the certificate). It is applied over what the login's string says, so a string that turns encryption off or
    /// trusts any certificate no longer does so by itself (plan 13, B02): the connection file says it, where a reader of the project can see it.
    /// </summary>
    public TlsSpec? Tls { get; private init; }

    /// <summary>For tests of a harness whose engines have self-signed certificates: the TLS settings of a connection that has no `tls:` block. Null (always, in the product) is the shared default.</summary>
    internal static TlsSpec? DefaultTls { get; set; }
    internal string ConnectionString { get; }

    /// <summary>Opens the connection a Runner task was given for a source behind the ODBC proxy; null for a login read from the environment.</summary>
    private Func<string, CancellationToken, Task<IDatabaseConnection>>? Proxy { get; init; }

    /// <summary>What <see cref="Variable"/> says of a login that is not a variable: the connection is the Runner's.</summary>
    private const string ProxyVariable = "the Runner's connection";

    private LoginSettings(string connection, string engine, Login login, string variable, string connectionString)
    {
        Connection = connection; Engine = engine; Login = login; Variable = variable; ConnectionString = connectionString;
        Dialect = DialectProfiles.OfEngine(engine) ?? DialectProfiles.Ansi;
    }

    /// <summary>`DBDATAKIT_BUILD_SQLSERVER_READ`, `DBDATAKIT_BUILD_WAREHOUSE_WRITE` and so on: the connection's name in capitals, anything but a letter or digit as an underscore (the rule every product shares).</summary>
    public static string VariableName(string connection, Login login) =>
        LoginEnvironment.Name("build", connection, login == Login.Read ? LoginRole.Read : LoginRole.Write);

    /// <summary>Reads the login from the environment. There is deliberately no fallback from one login to the other.</summary>
    public static (LoginSettings? Settings, Diagnostic? Error) FromEnvironment(string connection, string engine, Login login, Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var variable = VariableName(connection, login);
        var value = env(variable);
        if (string.IsNullOrWhiteSpace(value))
            return (null, new Diagnostic(DiagnosticCatalog.LoginNotConfigured, new($"env:{variable}", 0, 0),
                $"The {login.ToString().ToLowerInvariant()} login for connection `{connection}` is not configured: environment variable `{variable}` is not set."));
        return (new LoginSettings(connection, engine, login, variable, value), null);
    }

    /// <summary>
    /// Reads the login of a connection of the project. A `readonly` connection has no write login: asking for one is DDB-455 and the environment is not looked at. <paramref name="dialect"/> is the profile of the
    /// connection when it is a project's own (the three engines, DuckDB and `ansi` are known without it).
    /// </summary>
    public static (LoginSettings? Settings, Diagnostic? Error) FromEnvironment(ConnectionConfig connection, Login login, Func<string, string?>? env = null, DialectProfile? dialect = null)
    {
        if (connection.ReadOnly && login == Login.Write)
            return (null, new Diagnostic(DiagnosticCatalog.ReadOnlyConnectionNotWritable, new($"connection:{connection.Name}", 0, 0),
                $"The connection `{connection.Name}` is `readonly` ({connection.Kind.Describe()}): it has no write login and the tool never writes there."));
        var kind = connection.Kind;
        var profile = dialect ?? connection.Profile ?? DialectProfiles.BuiltIn.GetValueOrDefault(kind.Dialect) ?? DialectProfiles.Ansi;
        if (connection.OdbcProxy is not null) return ThroughProxy(connection, login, env, profile);
        var (settings, error) = FromEnvironment(connection.Name, connection.Engine, login, env);
        if (settings == null) return (null, error);
        return (settings.With(kind.ReadOnly, profile, connection.Tls), null);
    }

    /// <summary>
    /// A source behind the ODBC proxy is read in a Runner task only. The channel may bind its slot to a connection with a login of its own instead (a sandbox with a local ODBC driver): the variable the Runner
    /// wrote is then used as for any connection; otherwise the task asks the Runner for the slot. Parameters go to the Runner's connection as `@name`.
    /// </summary>
    private static (LoginSettings? Settings, Diagnostic? Error) ThroughProxy(ConnectionConfig connection, Login login, Func<string, string?>? env, DialectProfile profile)
    {
        if (ProxySources.Opener is not { } open)
            return (null, new Diagnostic(DiagnosticCatalog.LoginNotConfigured, new($"connection:{connection.Name}", 0, 0),
                $"The connection `{connection.Name}` is read through the ODBC proxy, which holds the source's address and login, so it is opened only in a Runner task: publish the project and run the task there."));
        var (own, _) = FromEnvironment(connection.Name, connection.Engine, login, env);
        if (own != null) return (own.With(true, profile, connection.Tls), null);
        var settings = new LoginSettings(connection.Name, connection.Engine, login, ProxyVariable, "") { ReadOnly = true, Dialect = profile with { Parameters = ParameterStyle.NamedAt }, Proxy = open };
        return (settings, null);
    }

    private static readonly HashSet<string> AddressKeys = new(StringComparer.OrdinalIgnoreCase)
        { "server", "data source", "host", "address", "addr", "network address", "port", "database", "initial catalog", "dbname" };

    /// <summary>
    /// The connection as lineage names a table's home (`LineageIdentity`): the engine and only the address keys of the connection string (server, port, database). The login's user and password are left out, so nothing secret is held
    /// by what the identity is worked out from.
    /// </summary>
    public ConnectionDefinition AddressOnlyDefinition() => new()
    {
        Name = Connection, Engine = Engine,
        ConnectionString = string.Join(';', ConnectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Split('=', 2) is [var key, _] && AddressKeys.Contains(key.Trim()))),
    };

    private LoginSettings With(bool readOnly, DialectProfile dialect, TlsSpec? tls) => new(Connection, Engine, Login, Variable, ConnectionString) { ReadOnly = readOnly, Dialect = dialect, Tls = tls };

    /// <summary>Reads the read or write login of a connection by name: the project's own connection (with its dialect) when it has one, else the connection named after an engine.</summary>
    public static (LoginSettings? Settings, Diagnostic? Error) FromEnvironment(ProjectConfig project, string connection, Login login, Func<string, string?>? env = null) =>
        project.Connections.TryGetValue(connection, out var declared) ? FromEnvironment(declared, login, env, project.Dialects.GetValueOrDefault(declared.Kind.Dialect))
            : FromEnvironment(connection, project.EngineOf(connection) ?? connection, login, env);

    /// <summary>For a connection named after its engine (`sqlserver`, `postgres`, `fabric`), which needs no declaration.</summary>
    public static (LoginSettings? Settings, Diagnostic? Error) FromEnvironment(string connection, Login login, Func<string, string?>? env = null) =>
        FromEnvironment(connection, connection, login, env);

    /// <summary>For the command header (DESIGN.md 9.1): which variable and which user, never the password or the rest of the string.</summary>
    public string Describe() => Proxy != null ? $"ODBC through the ODBC proxy ({Variable})" : $"{(Engine == EngineNames.DuckDb ? "DuckDB file, read-only" : Engine == EngineNames.Odbc ? $"ODBC, {User ?? "the driver's own credentials"}" : Engine == EngineNames.FlightSql ? FlightSqlDescription() : User ?? "integrated/default")} ({Variable})";

    /// <summary>Where the login goes, when it is a network address that is safe to show (`host:port` of a Flight SQL login); null otherwise, and when the value cannot be read.</summary>
    public string? Target
    {
        get
        {
            if (Engine != EngineNames.FlightSql) return null;
            try { return FlightSqlLogin.Parse(ConnectionString).HostAndPort; }
            catch (FlightSqlLoginException) { return null; }
        }
    }

    // the host and port and how the login signs in (a user's name, or the kind of token); the value itself is never shown
    private string FlightSqlDescription()
    {
        try { var login = FlightSqlLogin.Parse(ConnectionString); return $"Flight SQL {login.HostAndPort}, {login.AuthenticationDescription}"; }
        catch (FlightSqlLoginException ex) { return $"Flight SQL (the login value is not a valid Flight SQL URI: {ex.Message})"; }                // the sentence is ours and repeats no part of the value
    }

    public string? User
    {
        get
        {
            try
            {
                if (Engine == EngineNames.DuckDb) return null;                              // a file has no user
                if (Engine == EngineNames.Odbc) return OdbcLogin.UserOf(ConnectionString);
                if (Engine == EngineNames.FlightSql) return FlightSqlLogin.UserOf(ConnectionString);
                if (Engine == EngineNames.Postgres) return new NpgsqlConnectionStringBuilder(ConnectionString).Username;
                var b = new SqlConnectionStringBuilder(ConnectionString);
                return string.IsNullOrEmpty(b.UserID) ? null : b.UserID;
            }
            catch (ArgumentException) { return null; }
        }
    }

    /// <summary>Opens the read side of this login as a row source. Internal on purpose: the way to it is <see cref="ReadSession"/>.</summary>
    internal async Task<IRowSource> OpenRowSourceAsync(CancellationToken ct)
    {
        if (Proxy is { } open)
        {
            var hosted = new DatabaseApiDbConnection(token => open(Connection, token), EngineNames.Odbc);
            try { await hosted.OpenAsync(ct); }
            catch { await hosted.DisposeAsync(); throw; }
            return new ProxyRowSource(hosted, Dialect);
        }
        if (Engine == EngineNames.FlightSql)
        {
            if (Login == Login.Write) throw new InvalidOperationException("A Flight SQL connection is only read.");
            var flight = await FlightSqlRowSource.ConnectAsync(ConnectionString, ct);
            flight.Dialect = Dialect;
            return flight;
        }
        var connection = await OpenAsync(ct);
        return Engine switch
        {
            EngineNames.DuckDb => new DuckDbRowSource(connection, Dialect.Parameters),
            EngineNames.Odbc => new OdbcRowSource((System.Data.Odbc.OdbcConnection)connection, Dialect.Parameters, ConnectionString, Dialect),
            _ => new AdoRowSource(connection, Dialect.Parameters),
        };
    }

    /// <summary>Opens a connection of the right provider. Internal on purpose: the write side is reached only through <see cref="MutationGate"/>, the read side through <see cref="ReadSession"/>.</summary>
    internal async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        if (Login == Login.Write && Engine is EngineNames.DuckDb or EngineNames.Odbc)
            throw new InvalidOperationException($"{(Engine == EngineNames.DuckDb ? "A DuckDB" : "An ODBC")} connection is only read.");
        // The connection string is composed by the engine's shared provider: the login's string with the connection file's TLS settings over it, and for a read login the session-level read-only recipe (a second layer; the login's
        // permissions are the real one). The provider makes the connection; it is opened here so a failure reaches the tool's own failure sentences as the driver raised it.
        var (provider, role, context, login) = Prepare();
        using var _ = login;
        var c = provider.Create(context);
        // an ODBC driver is given the time the tool has always given it to connect; the shared default is for a query, not a Windows driver's first sign-in
        if (c is System.Data.Odbc.OdbcConnection odbc) odbc.ConnectionTimeout = OdbcConnectSeconds;
        try
        {
            await c.OpenAsync(ct);
            // a DuckDB origin is a file opened read-only by its string; the recipe's statements would also turn off the reads of Parquet and CSV files a native query makes
            if (Login == Login.Read && Engine != EngineNames.DuckDb) await provider.ReadOnly.ApplyAsync(c, ct);
        }
        catch { await c.DisposeAsync(); throw; }
        return c;
    }

    private const int OdbcConnectSeconds = 30;

    /// <summary>
    /// The provider of the login's engine and what it composes from: the connection as the login's own string, TLS and properties over it, and the string as a whole-string login.
    /// <list type="bullet">
    /// <item>SQL Server (and Fabric) and PostgreSQL: the connection file's TLS settings over the string, and an application name for SQL Server.</item>
    /// <item>An ODBC origin: the login's value goes to the driver manager as written (unixODBC on Linux and macOS, the system's on Windows) and the vendor's driver it names, or <c>DSN=name</c> when it is only a name; the tool ships
    /// neither. There is no write side. A missing driver manager or driver surfaces as an exception that <see cref="Failures"/> turns into a sentence that says which is missing.</item>
    /// <item>A DuckDB origin: the login's value is the <b>path of a .duckdb file</b>, opened read-only (<c>access_mode=READ_ONLY</c>: a file that is not there is an error, never created, and nothing can be written to it), or
    /// <c>:memory:</c>, a database with no file, for a native query that reads a Parquet or CSV file. There is no write side and no login.</item>
    /// </list>
    /// </summary>
    private (IDbProvider Provider, LoginRole Role, ConnectionContext Context, ResolvedLogin? Login) Prepare()
    {
        var role = Login == Login.Read ? LoginRole.Read : LoginRole.Write;
        var access = ReadOnly || Engine is EngineNames.DuckDb or EngineNames.Odbc ? AccessMode.Readonly : AccessMode.Readwrite;
        if (Engine == EngineNames.DuckDb)
        {
            var path = ConnectionString.Trim();
            var file = new ConnectionDefinition { Name = Connection, Engine = EngineNames.DuckDb, Access = access, Address = new AddressSpec { Database = path } };
            return (DuckDb, role, new ConnectionContext { Definition = file, Role = role }, null);
        }

        var (provider, engine, properties) = Engine switch
        {
            EngineNames.Postgres => (Postgres, EngineNames.Postgres, new Dictionary<string, string>()),
            EngineNames.Odbc => (Odbc, EngineNames.Odbc, new Dictionary<string, string>()),
            _ => (SqlServer, EngineNames.SqlServer, new Dictionary<string, string> { ["Application Name"] = Login == Login.Read ? $"{ProductInfo.Cli}-read" : $"{ProductInfo.Cli}-write" }),
        };
        var definition = new ConnectionDefinition { Name = Connection, Engine = engine, Access = access, Tls = Tls ?? DefaultTls ?? new TlsSpec(), Properties = properties };
        var text = Engine == EngineNames.Odbc ? OdbcConnectionString.Normalize(ConnectionString) : ConnectionString;
        var login = new ResolvedLogin(role, AuthMode.Sql, "env:" + Variable) { ConnectionString = SecretValue.From(text) };
        return (provider, role, new ConnectionContext { Definition = definition, Login = login, Role = role }, login);
    }

    /// <summary>The connection string the provider composes for this login (for a test of what TLS settings reach the driver). A secret: never logged.</summary>
    internal string ComposedConnectionString()
    {
        var (provider, _, context, login) = Prepare();
        using var _l = login;
        return provider.Composer.Compose(context);
    }

    private static readonly IDbProvider SqlServer = new DbDataKit.Connections.SqlServer.SqlServerProvider();
    private static readonly IDbProvider Postgres = new DbDataKit.Connections.Postgres.PostgresProvider();
    private static readonly IDbProvider Odbc = new DbDataKit.Connections.Odbc.OdbcProvider();
    private static readonly IDbProvider DuckDb = new DbDataKit.Connections.DuckDb.DuckDbProvider();
}
