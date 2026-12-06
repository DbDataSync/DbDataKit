using System.Data.Common;
using DbDataKit.State;
using Microsoft.Data.SqlClient;
using Npgsql;
using Xunit;

namespace DbDataKit.Testing.State;

/// <summary>
/// A new, empty database on the shared server of one state engine, for one test, dropped by <see cref="Dispose"/>. The server is the one the test
/// environment names: <c>DBDATAKIT_TEST_POSTGRES</c> for PostgreSQL, <c>DBDATAKIT_TEST_SQLSERVER</c> for SQL Server
/// (<c>testenv/testenv.sh up postgres</c>, then <c>eval "$(testenv/testenv.sh env dbdatakit)"</c>). When the variable is not set the test is
/// skipped, or fails when <c>DBDATAKIT_TEST_REQUIRE_POSTGRES</c> (<c>DBDATAKIT_TEST_REQUIRE_SQLSERVER</c>) is <c>true</c>, as CI sets it.
/// <para>
/// <see cref="Connection"/> is the connection string a product's settings take: its password is a reference to the environment variable
/// <see cref="PasswordVariable"/>, set for the process while the database lives, so a settings file written from it holds no password and a host
/// built in the test resolves it the way it resolves an operator's.
/// </para>
/// </summary>
public sealed class TestStateDatabase : IDisposable
{
    private static readonly object Registration = new();
    private readonly string _admin;
    private readonly string _password;
    private bool _disposed;

    private TestStateDatabase(string engineId, string admin)
    {
        EngineId = engineId;
        _admin = admin;
        Name = $"dbdatakit_test_{Guid.NewGuid():N}";
        PasswordVariable = "DBDATAKIT_TEST_STATE_PASSWORD_" + Name[^12..].ToUpperInvariant();
        Execute(engineId, admin, engineId == StateEngineIds.MsSql ? $"CREATE DATABASE [{Name}];" : $"CREATE DATABASE {Name};");
        if (engineId == StateEngineIds.MsSql)
        {
            var builder = new SqlConnectionStringBuilder(admin) { InitialCatalog = Name };
            _password = builder.Password;
            RealConnection = builder.ConnectionString;
            builder.Password = "env:" + PasswordVariable;
            Connection = builder.ConnectionString;
        }
        else
        {
            // idle connections close within seconds: a suite that keeps many test databases until its run ends stays far below the server's
            // connection limit (100 in the test environment)
            var builder = new NpgsqlConnectionStringBuilder(admin) { Database = Name, ConnectionIdleLifetime = 2, ConnectionPruningInterval = 1 };
            _password = builder.Password ?? "";
            RealConnection = builder.ConnectionString;
            builder.Password = "env:" + PasswordVariable;
            Connection = builder.ConnectionString;
        }

        System.Environment.SetEnvironmentVariable(PasswordVariable, _password);
    }

    /// <summary>The engines a test may ask for, each with the variable that names its server and the one that makes it required.</summary>
    public static IReadOnlyList<(string EngineId, string Setting, string Variable, string RequireVariable)> Engines { get; } =
    [
        (StateEngineIds.Postgres, "postgres", "DBDATAKIT_TEST_POSTGRES", "DBDATAKIT_TEST_REQUIRE_POSTGRES"),
        (StateEngineIds.MsSql, "mssql", "DBDATAKIT_TEST_SQLSERVER", "DBDATAKIT_TEST_REQUIRE_SQLSERVER"),
    ];

    /// <summary>A new database on PostgreSQL, the engine a test of a service uses unless it is about another one.</summary>
    public static TestStateDatabase Create() => Create(StateEngineIds.Postgres);

    /// <summary>
    /// A new database on <paramref name="engine"/> (<see cref="StateEngineIds.Postgres"/> or <see cref="StateEngineIds.MsSql"/>, or the settings'
    /// names <c>postgres</c> and <c>mssql</c>). Skips the test when the engine's server is not named, or fails it when the engine is required.
    /// </summary>
    public static TestStateDatabase Create(string engine)
    {
        var entry = Entry(engine);
        var server = System.Environment.GetEnvironmentVariable(entry.Variable);
        if (string.IsNullOrWhiteSpace(server))
        {
            Assert.False(
                string.Equals(System.Environment.GetEnvironmentVariable(entry.RequireVariable), "true", StringComparison.OrdinalIgnoreCase),
                $"{entry.Setting} is required ({entry.RequireVariable}) but {entry.Variable} is not set: testenv/testenv.sh up {entry.Setting}, then eval \"$(testenv/testenv.sh env dbdatakit)\"");
            Assert.Skip($"set {entry.Variable} to run this test on {entry.Setting} (testenv/testenv.sh up {entry.Setting})");
        }

        return new TestStateDatabase(entry.EngineId, server!);
    }

    /// <summary>The engine's id (<see cref="StateEngineIds"/>).</summary>
    public string EngineId { get; }

    /// <summary>The engine as a product's <c>state:</c> section names it: <c>postgres</c> or <c>mssql</c>.</summary>
    public string Engine => EngineId == StateEngineIds.MsSql ? "mssql" : "postgres";

    /// <summary>The database's name, unique to this test.</summary>
    public string Name { get; }

    /// <summary>The connection string with the password as <c>env:</c><see cref="PasswordVariable"/>.</summary>
    public string Connection { get; }

    /// <summary>The connection string with the real password, for a test that opens the database itself.</summary>
    public string RealConnection { get; }

    /// <summary>The environment variable that holds the password while the database lives.</summary>
    public string PasswordVariable { get; }

    /// <summary>The settings a product's state takes for this database.</summary>
    public StateSettings Settings => new(Engine, Connection);

    /// <summary>The same settings with the real password in the connection string, for a host given no secret resolver.</summary>
    public StateSettings ResolvedSettings => new(Engine, RealConnection);

    /// <summary>The <c>state:</c> section of a product's settings file for this database, ending with a line break.</summary>
    public string Yaml => $"state:\n  engine: {Engine}\n  connection: \"{Connection.Replace("\"", "\\\"", StringComparison.Ordinal)}\"\n";

    /// <summary>
    /// An environment reader for code that takes one in place of the process's (a product's command line, a host's settings): the state variables
    /// every product reads, <c>DBDATAKIT_STATE_ENGINE</c> and <c>DBDATAKIT_STATE_CONNECTION</c>, name this database, the password variable answers
    /// its password, and every other name is unset.
    /// </summary>
    public string? Environment(string name) => Environment(name, null);

    /// <summary>As <see cref="Environment(string)"/>, with every other name read from <paramref name="others"/>.</summary>
    public string? Environment(string name, Func<string, string?>? others) => name switch
    {
        SuiteEnvironment.StateEngineVariable => Engine,
        SuiteEnvironment.StateConnectionVariable => Connection,
        _ when name == PasswordVariable => _password,
        _ => others?.Invoke(name),
    };

    /// <summary>
    /// An environment reader that answers the password variable alone and leaves every other name unset: for a test of which layer (a file, the
    /// environment, a flag) names the state, where the state variables must stay unset.
    /// </summary>
    public string? PasswordOnly(string name) => name == PasswordVariable ? _password : null;

    /// <summary>The state over this database with <paramref name="modules"/>, migrated; the scope is <see cref="StateScope.Standalone"/> unless one is given.</summary>
    public StateDatabase Open(IEnumerable<StateModule> modules, StateScope? scope = null, StateNamespaceSettings? namespaces = null, TimeProvider? time = null, string? appliedBy = null)
    {
        Register();
        return new StateDatabase(EngineId, RealConnection, StateLayout.Create(EngineId, modules, scope ?? StateScope.Standalone, namespaces), appliedBy, time);
    }

    /// <summary>The state over this database with the older structure of one schema version for the whole database.</summary>
    public StateDatabase Open(StateSchema schema)
    {
        Register();
        return new StateDatabase(EngineId, RealConnection, schema);
    }

    /// <summary>Runs a statement outside the state layer and returns the first value: to look at or damage what a test wrote.</summary>
    public object? Scalar(string sql)
    {
        using var connection = CreateConnection(EngineId, RealConnection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    /// <summary>The number of tables, in any schema but the engine's own catalogs, whose name is like <paramref name="like"/> (a SQL <c>LIKE</c> pattern).</summary>
    public long Tables(string like) => Convert.ToInt64(Scalar(EngineId == StateEngineIds.MsSql
        ? $"SELECT COUNT(*) FROM sys.tables WHERE name LIKE '{like.Replace("'", "''", StringComparison.Ordinal)}'"
        : $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog', 'information_schema') AND table_name LIKE '{like.Replace("'", "''", StringComparison.Ordinal)}'"));

    /// <summary>Drops the database (closing what is still connected to it) and removes the password variable.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        System.Environment.SetEnvironmentVariable(PasswordVariable, null);
        try
        {
            if (EngineId == StateEngineIds.MsSql)
            {
                SqlConnection.ClearAllPools();
                Execute(EngineId, _admin, $"ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}];");
            }
            else
            {
                NpgsqlConnection.ClearAllPools();
                Execute(EngineId, _admin, $"DROP DATABASE IF EXISTS {Name} WITH (FORCE);");
            }
        }
        catch (DbException ex)
        {
            // a database left behind is untidy, not wrong: its name is unique, so nothing collides; the test's own result stands
            Console.Error.WriteLine($"The test database {Name} was not dropped: {ex}");
        }
    }

    private static (string EngineId, string Setting, string Variable, string RequireVariable) Entry(string engine) =>
        Engines.FirstOrDefault(e => string.Equals(e.EngineId, engine, StringComparison.OrdinalIgnoreCase) || string.Equals(e.Setting, engine, StringComparison.OrdinalIgnoreCase)) is { EngineId: not null } found
            ? found
            : throw new ArgumentException($"'{engine}' is not a state engine a test database is made on: use postgres or mssql.", nameof(engine));

    private static void Register()
    {
        lock (Registration)
            StateDialectRegistry.Default.RegisterLibraryBackedEngines(libraryId => libraryId switch
            {
                MsSqlStateDialect.LibraryId => SqlClientFactory.Instance,
                PostgresStateDialect.LibraryId => NpgsqlFactory.Instance,
                _ => throw new InvalidOperationException($"No provider for '{libraryId}' in the test state library."),
            });
    }

    private static DbConnection CreateConnection(string engineId, string connectionString) =>
        engineId == StateEngineIds.MsSql ? new SqlConnection(connectionString) : new NpgsqlConnection(connectionString);

    private static void Execute(string engineId, string connectionString, string sql)
    {
        using var connection = CreateConnection(engineId, connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
