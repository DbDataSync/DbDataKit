using System.Data.Common;
using DbDataKit.State;
using Microsoft.Data.SqlClient;
using Npgsql;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Testing.State;

/// <summary>
/// What a server engine shares: its server is named by an environment variable of the test environment, a missing server skips the test unless
/// its require variable (or <see cref="TestStateEngines.RequireVariable"/>, for the run's engine) is <c>true</c>, and each database gets a unique name
/// and a password variable of its own.
/// </summary>
public abstract class ServerTestEngine(string name, string id, string setting, string variable, string requireVariable, string testenvProfile) : ITestStateEngine
{
    public string Name { get; } = name;

    public string Id { get; } = id;

    public string Setting { get; } = setting;

    public bool IsServer => true;

    /// <summary>The variable that names the server, as a connection string with an administrator's login.</summary>
    public string Variable { get; } = variable;

    /// <summary>The variable that, set to <c>true</c>, makes a missing server fail the test.</summary>
    public string RequireVariable { get; } = requireVariable;

    public bool Required =>
        IsTrue(System.Environment.GetEnvironmentVariable(RequireVariable))
        || (IsTrue(System.Environment.GetEnvironmentVariable(TestStateEngines.RequireVariable)) && TestStateEngines.RunEngine.Name == Name);

    public string? Unavailable() => string.IsNullOrWhiteSpace(Server)
        ? $"{Name} is not available: {Variable} is not set (testenv/testenv.sh up {testenvProfile}, then eval \"$(testenv/testenv.sh env dbdatakit)\")"
        : null;

    /// <summary>The administrator's connection string of the server, or null.</summary>
    protected string? Server => System.Environment.GetEnvironmentVariable(Variable);

    public TestStateDatabase Create(string? folder)
    {
        var admin = Server ?? throw new InvalidOperationException(Unavailable());
        var name = $"dbdatakit_test_{Guid.NewGuid():N}";
        TestStateProviders.Register();
        Run(admin, CreateStatement(name));
        var (real, referenced, password) = Connections(admin, name, TestStateDatabase.PasswordVariableOf(name));
        return new TestStateDatabase(this, name, referenced, real, password, file: null, temporaryFolder: null);
    }

    public void Drop(TestStateDatabase database)
    {
        ClearPool(database.RealConnection);
        Run(Server ?? throw new InvalidOperationException(Unavailable()), DropStatement(database.Name));
    }

    public DbConnection Connect(TestStateDatabase database) => NewConnection(database.RealConnection);

    public TestStateLogin? Login(TestStateDatabase database) => LoginOf(database.RealConnection);

    public abstract string ConnectionWith(TestStateDatabase database, string? databaseName, string? user, string? password);

    public void CreateLogin(TestStateDatabase database, string login, string password)
    {
        foreach (var statement in CreateLoginStatements(login, password)) database.Execute(statement);
    }

    public void DropLogin(TestStateDatabase database, string login)
    {
        ClearPool(ConnectionWith(database, null, login, null));
        Run(Server ?? throw new InvalidOperationException(Unavailable()), DropLoginStatement(login));
    }

    /// <summary>The statements, run in the test database, that make the login and let it connect there.</summary>
    protected abstract IEnumerable<string> CreateLoginStatements(string login, string password);

    /// <summary>The statement, run on the server once the test database is gone, that drops the login.</summary>
    protected abstract string DropLoginStatement(string login);

    /// <summary>The address, database and login a connection string names.</summary>
    protected abstract TestStateLogin LoginOf(string connectionString);

    public abstract string CountTables(string like);

    protected abstract string CreateStatement(string name);

    protected abstract string DropStatement(string name);

    /// <summary>The connection strings of the database: with the real password, with the password as <c>env:</c><paramref name="passwordVariable"/>, and the password.</summary>
    protected abstract (string Real, string Referenced, string Password) Connections(string admin, string database, string passwordVariable);

    protected abstract DbConnection NewConnection(string connectionString);

    protected abstract void ClearPool(string connectionString);

    protected static string Quote(string like) => like.Replace("'", "''", StringComparison.Ordinal);

    private void Run(string connectionString, string sql)
    {
        using var connection = NewConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}

/// <summary>PostgreSQL: a database per test, dropped with <c>FORCE</c>.</summary>
public sealed class PostgresTestEngine(string name, string variable, string requireVariable, string testenvProfile)
    : ServerTestEngine(name, StateEngineIds.Postgres, EngineNames.Postgres, variable, requireVariable, testenvProfile)
{
    public override string CountTables(string like) =>
        $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog', 'information_schema') AND table_name LIKE '{Quote(like)}'";

    protected override string CreateStatement(string name) => $"CREATE DATABASE {name};";

    protected override string DropStatement(string name) => $"DROP DATABASE IF EXISTS {name} WITH (FORCE);";

    protected override (string Real, string Referenced, string Password) Connections(string admin, string database, string passwordVariable)
    {
        // idle connections close within seconds: a suite that keeps many test databases at once stays far below the server's connection limit
        // (100 in the test environment)
        var builder = new NpgsqlConnectionStringBuilder(admin) { Database = database, ConnectionIdleLifetime = 2, ConnectionPruningInterval = 1 };
        var password = builder.Password ?? "";
        var real = builder.ConnectionString;
        builder.Password = "env:" + passwordVariable;
        return (real, builder.ConnectionString, password);
    }

    protected override DbConnection NewConnection(string connectionString) => new NpgsqlConnection(connectionString);

    public override string ConnectionWith(TestStateDatabase database, string? databaseName, string? user, string? password)
    {
        var builder = new NpgsqlConnectionStringBuilder(database.RealConnection);
        if (databaseName is not null) builder.Database = databaseName;
        if (user is not null) builder.Username = user;
        if (password is not null) builder.Password = password;
        return builder.ConnectionString;
    }

    protected override IEnumerable<string> CreateLoginStatements(string login, string password) => [$"CREATE ROLE {login} LOGIN PASSWORD '{Quote(password)}';"];

    // the role's rights and objects went with the database
    protected override string DropLoginStatement(string login) => $"DROP ROLE IF EXISTS {login};";

    protected override TestStateLogin LoginOf(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        return new TestStateLogin(builder.Host ?? "localhost", builder.Port, builder.Database ?? "", builder.Username ?? "", builder.Password ?? "");
    }

    protected override void ClearPool(string connectionString)
    {
        using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }
}

/// <summary>SQL Server: a database per test, dropped after every other session on it is rolled back.</summary>
public sealed class MsSqlTestEngine(string name, string variable, string requireVariable, string testenvProfile)
    : ServerTestEngine(name, StateEngineIds.SqlServer, EngineNames.SqlServer, variable, requireVariable, testenvProfile)
{
    public override string CountTables(string like) => $"SELECT COUNT(*) FROM sys.tables WHERE name LIKE '{Quote(like)}'";

    protected override string CreateStatement(string name) => $"CREATE DATABASE [{name}];";

    protected override string DropStatement(string name) =>
        $"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";

    protected override (string Real, string Referenced, string Password) Connections(string admin, string database, string passwordVariable)
    {
        var builder = new SqlConnectionStringBuilder(admin) { InitialCatalog = database };
        var password = builder.Password;
        var real = builder.ConnectionString;
        builder.Password = "env:" + passwordVariable;
        return (real, builder.ConnectionString, password);
    }

    protected override DbConnection NewConnection(string connectionString) => new SqlConnection(connectionString);

    public override string ConnectionWith(TestStateDatabase database, string? databaseName, string? user, string? password)
    {
        var builder = new SqlConnectionStringBuilder(database.RealConnection);
        if (databaseName is not null) builder.InitialCatalog = databaseName;
        if (user is not null) builder.UserID = user;
        if (password is not null) builder.Password = password;
        return builder.ConnectionString;
    }

    protected override IEnumerable<string> CreateLoginStatements(string login, string password) =>
        [$"CREATE LOGIN [{login}] WITH PASSWORD = '{Quote(password)}', CHECK_POLICY = OFF;", $"CREATE USER [{login}] FOR LOGIN [{login}];"];

    // the user went with the database; the login is the server's
    protected override string DropLoginStatement(string login) => $"IF SUSER_ID('{login}') IS NOT NULL DROP LOGIN [{login}];";

    protected override TestStateLogin LoginOf(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        var source = builder.DataSource.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase) ? builder.DataSource[4..] : builder.DataSource;
        var comma = source.LastIndexOf(',');
        var (host, port) = comma > 0 && int.TryParse(source[(comma + 1)..], out var p) ? (source[..comma], (int?)p) : (source, null);
        return new TestStateLogin(host, port, builder.InitialCatalog, builder.UserID, builder.Password);
    }

    protected override void ClearPool(string connectionString)
    {
        using var connection = new SqlConnection(connectionString);
        SqlConnection.ClearPool(connection);
    }
}

/// <summary>Makes the server engines' providers known to the state layer, which asks for them by library id.</summary>
internal static class TestStateProviders
{
    private static readonly object Registration = new();

    public static void Register()
    {
        lock (Registration)
            StateDialectRegistry.Default.RegisterLibraryBackedEngines(libraryId => libraryId switch
            {
                MsSqlStateDialect.LibraryId => SqlClientFactory.Instance,
                PostgresStateDialect.LibraryId => NpgsqlFactory.Instance,
                _ => throw new InvalidOperationException($"No provider for '{libraryId}' in the test state library."),
            });
    }
}
