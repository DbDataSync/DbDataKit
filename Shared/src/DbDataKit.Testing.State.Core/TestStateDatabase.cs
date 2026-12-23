using System.Data.Common;
using System.Reflection;
using DbDataKit.State;

namespace DbDataKit.Testing.State;

/// <summary>
/// A new, empty state database for one test, on the run's engine (<see cref="TestStateEngines.RunVariable"/>, PostgreSQL when it is not set) or the
/// one the test asks for, dropped by <see cref="Dispose"/>. A server engine's server is the one the test environment names
/// (<c>testenv/testenv.sh up postgres</c>, then <c>eval "$(testenv/testenv.sh env dbdatakit)"</c>); when it is not named the test is skipped, or
/// fails when the engine is required (<see cref="TestStateEngineUnavailableException"/>). SQLite is a file and needs nothing.
/// <para>
/// <see cref="Connection"/> is the connection string a product's settings take: its password is a reference to the environment variable
/// <see cref="PasswordVariable"/>, set for the process while the database lives, so a settings file written from it holds no password and a host
/// built in the test resolves it the way it resolves an operator's.
/// </para>
/// </summary>
public sealed class TestStateDatabase : IDisposable
{
    private readonly string? _password;
    private readonly List<string> _logins = [];
    private bool _disposed;

    internal TestStateDatabase(ITestStateEngine engine, string name, string connection, string realConnection, string? password, string? file, string? temporaryFolder)
    {
        TestEngine = engine;
        Name = name;
        Connection = connection;
        RealConnection = realConnection;
        File = file;
        TemporaryFolder = temporaryFolder;
        _password = password;
        PasswordVariable = PasswordVariableOf(name);
        if (password is not null) System.Environment.SetEnvironmentVariable(PasswordVariable, password);
    }

    /// <summary>A new database on the run's engine.</summary>
    public static TestStateDatabase Create() => Create(null);

    /// <summary>
    /// A new database on <paramref name="engine"/> (as <see cref="TestStateEngines.For"/> takes it; null is the run's engine). Skips the test when the
    /// engine is not available here, or fails it when the engine is required.
    /// </summary>
    public static TestStateDatabase Create(string? engine) => Available(TestStateEngines.For(engine)).Create(null);

    /// <summary>
    /// A new database on <paramref name="engine"/>, or null when the engine is not available here and not required: for a test framework that
    /// cannot skip a test while it runs (xunit v2), whose test then returns. Throws when the engine is required and not available.
    /// </summary>
    public static TestStateDatabase? TryCreate(string? engine = null)
    {
        var found = TestStateEngines.For(engine);
        if (found.Unavailable() is not null && !found.Required) return null;
        return Available(found).Create(null);
    }

    /// <summary>
    /// The database of a service's <paramref name="folder"/> on <paramref name="engine"/> (null is the run's engine): on SQLite the folder's own
    /// <c>state.db</c>, which the service makes and which stays with the folder; on a server a new database.
    /// </summary>
    public static TestStateDatabase CreateFor(string folder, string? engine = null) => Available(TestStateEngines.For(engine)).Create(folder);

    /// <summary>The engine the database is on.</summary>
    public ITestStateEngine TestEngine { get; }

    /// <summary>The engine's id (<see cref="StateEngineIds"/>).</summary>
    public string EngineId => TestEngine.Id;

    /// <summary>The engine as a product's <c>state:</c> section names it: <c>postgres</c>, <c>sqlserver</c> or <c>sqlite</c>.</summary>
    public string Engine => TestEngine.Setting;

    /// <summary>Whether the database is on a server engine.</summary>
    public bool IsServer => TestEngine.IsServer;

    /// <summary>The database's name, unique to this test.</summary>
    public string Name { get; }

    /// <summary>On SQLite, the file; null on a server.</summary>
    public string? File { get; }

    /// <summary>On SQLite, the temporary folder the file was made in and that is deleted with it; null for a service's folder and on a server.</summary>
    public string? TemporaryFolder { get; }

    /// <summary>The connection string with the password as <c>env:</c><see cref="PasswordVariable"/> (on SQLite, the file's path).</summary>
    public string Connection { get; }

    /// <summary>The connection string with the real password (on SQLite, the file's path).</summary>
    public string RealConnection { get; }

    /// <summary>The environment variable that holds the password while the database lives.</summary>
    public string PasswordVariable { get; }

    /// <summary>
    /// The server's address, the database and its login, for a test that writes them into a file of another format or hands them to a program.
    /// Fails on SQLite, which has no server: such a test asks for <see cref="TestStateEngines.AnyServer"/>.
    /// </summary>
    public TestStateLogin Login => TestEngine.Login(this)
        ?? throw new InvalidOperationException($"The test database {Name} is on {TestEngine.Name}, which has no server and no login: create it on {TestStateEngines.AnyServer}.");

    /// <summary>
    /// The connection string of this database with another database on the same server (<paramref name="database"/>), another user or another
    /// password (a reference such as <c>env:NAME</c>, say), each left as it is when null; the real password unless one is given. Fails on SQLite.
    /// </summary>
    public string ConnectionWith(string? database = null, string? user = null, string? password = null) => TestEngine.ConnectionWith(this, database, user, password);

    /// <summary>
    /// A new login with <paramref name="password"/> that may connect to this database and holds no rights in it yet, dropped with the database. Its
    /// connection string is <c>ConnectionWith(user: login, password: password)</c>. Fails on SQLite.
    /// </summary>
    public string CreateLogin(string password)
    {
        var login = "test_" + Guid.NewGuid().ToString("N")[..12];
        TestEngine.CreateLogin(this, login, password);
        lock (_logins) _logins.Add(login);
        return login;
    }

    /// <summary>The settings a product's state takes for this database; on SQLite the engine alone, so the product opens the file in its folder.</summary>
    public StateSettings Settings => IsServer ? new(Engine, Connection) : new(Engine);

    /// <summary>The same settings with the real password in the connection string, for a host given no secret resolver.</summary>
    public StateSettings ResolvedSettings => IsServer ? new(Engine, RealConnection) : new(Engine);

    /// <summary>The <c>state:</c> section of a product's settings file for this database, ending with a line break.</summary>
    public string Yaml => IsServer
        ? $"state:\n  engine: {Engine}\n  connection: \"{Connection.Replace("\"", "\\\"", StringComparison.Ordinal)}\"\n"
        : $"state:\n  engine: {Engine}\n";

    /// <summary>
    /// The variables a program started by the test needs to open this database: the state variables every product reads
    /// (<c>DBDATAKIT_STATE_ENGINE</c>, and <c>DBDATAKIT_STATE_CONNECTION</c> on a server) and the password variable.
    /// </summary>
    public IReadOnlyDictionary<string, string> ChildVariables
    {
        get
        {
            var variables = new Dictionary<string, string>(StringComparer.Ordinal) { [SuiteEnvironment.StateEngineVariable] = Engine };
            if (IsServer) variables[SuiteEnvironment.StateConnectionVariable] = Connection;
            if (_password is not null) variables[PasswordVariable] = _password;
            return variables;
        }
    }

    /// <summary>
    /// An environment reader for code that takes one in place of the process's (a product's command line, a host's settings): the state variables
    /// every product reads name this database, the password variable answers its password, and every other name is unset.
    /// </summary>
    public string? Environment(string name) => Environment(name, null);

    /// <summary>As <see cref="Environment(string)"/>, with every other name read from <paramref name="others"/>.</summary>
    public string? Environment(string name, Func<string, string?>? others) => name switch
    {
        SuiteEnvironment.StateEngineVariable => Engine,
        SuiteEnvironment.StateConnectionVariable => IsServer ? Connection : null,
        _ when name == PasswordVariable => _password,
        _ => others?.Invoke(name),
    };

    /// <summary>
    /// An environment reader that answers the password variable alone and leaves every other name unset: for a test of which layer (a file, the
    /// environment, a flag) names the state, where the state variables must stay unset.
    /// </summary>
    public string? PasswordOnly(string name) => name == PasswordVariable ? _password : null;

    /// <summary>The state over this database with <paramref name="modules"/>, migrated; the scope is <see cref="StateScope.Standalone"/> unless one is given.</summary>
    public StateDatabase Open(IEnumerable<StateModule> modules, StateScope? scope = null, StateNamespaceSettings? namespaces = null, TimeProvider? time = null, string? appliedBy = null,
        IEngineFeatureProbe? featureProbe = null, IGroupInstanceSource? groupInstances = null)
    {
        var layout = StateLayout.Create(EngineId, modules, scope ?? StateScope.Standalone, namespaces, featureProbe, groupInstances);
        if (!IsServer) return new StateDatabase(File!, layout, appliedBy, time);
        TestStateProviders.Register();
        return new StateDatabase(EngineId, RealConnection, layout, appliedBy, time);
    }

    /// <summary>
    /// Makes this database one that the older structure made, which kept one schema version for the whole database: runs <paramref name="statements"/> (its tables, in the
    /// engine's own SQL) and leaves the old structure's marker, <c>PRAGMA user_version</c> on SQLite or the table <c>SchemaVersion</c> on a server. Opening it with modules is then
    /// refused, naming the database. For the tests of that refusal.
    /// </summary>
    public void MakeLegacy(params string[] statements)
    {
        if (!IsServer && Path.GetDirectoryName(Path.GetFullPath(RealConnection)) is { } folder) Directory.CreateDirectory(folder);
        using var connection = OpenConnection();
        foreach (var statement in statements) Run(connection, statement);
        if (IsServer)
        {
            Run(connection, "CREATE TABLE SchemaVersion (Version INT NOT NULL)");
            Run(connection, $"INSERT INTO SchemaVersion (Version) VALUES ({Math.Max(1, statements.Length)})");
        }
        else
        {
            Run(connection, $"PRAGMA user_version = {Math.Max(1, statements.Length)}");
        }
    }

    private static void Run(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>An open connection to the database outside the state layer, for a test that reads or damages what it wrote.</summary>
    public DbConnection OpenConnection()
    {
        var connection = TestEngine.Connect(this);
        connection.Open();
        return connection;
    }

    /// <summary>
    /// An open connection to the database as another login (one <see cref="CreateLogin"/> made, say), for a test of what that login may read.
    /// Fails on SQLite.
    /// </summary>
    public DbConnection OpenConnection(string user, string password)
    {
        TestStateProviders.Register();
        var connection = StateDialect.For(EngineId).CreateConnection(ConnectionWith(user: user, password: password));
        connection.Open();
        return connection;
    }

    /// <summary>
    /// An open connection on the database's engine with <paramref name="connectionString"/>, a connection string the test made from this
    /// database's own (<see cref="RealConnection"/> with a setting added, such as PostgreSQL's <c>SSL Mode=Require</c>), for a test that checks the
    /// server takes such a connection before it hands the string to the code under test. Fails on SQLite.
    /// </summary>
    public DbConnection OpenConnection(string connectionString)
    {
        if (!IsServer) throw new InvalidOperationException("A connection string of its own opens a server test database only; this one is SQLite.");
        TestStateProviders.Register();
        var connection = StateDialect.For(EngineId).CreateConnection(connectionString);
        try { connection.Open(); }
        catch
        {
            connection.Dispose();
            throw;
        }
        return connection;
    }

    /// <summary>
    /// Runs <paramref name="sql"/> outside the state layer and returns the first value. Each public property of <paramref name="parameters"/> (an
    /// anonymous object, say) is a parameter <c>@name</c>.
    /// </summary>
    public object? Scalar(string sql, object? parameters = null)
    {
        using var connection = OpenConnection();
        using var command = Command(connection, sql, parameters);
        return command.ExecuteScalar();
    }

    /// <summary>Runs <paramref name="sql"/> outside the state layer and returns the number of rows it changed; parameters as for <see cref="Scalar"/>.</summary>
    public int Execute(string sql, object? parameters = null)
    {
        using var connection = OpenConnection();
        using var command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    /// <summary>The number of tables, outside the engine's own catalogs, whose name is like <paramref name="like"/> (a SQL <c>LIKE</c> pattern).</summary>
    public long Tables(string like)
    {
        if (!IsServer && !System.IO.File.Exists(File)) return 0;   // the service has not made its file yet, and opening it would make it
        return Convert.ToInt64(Scalar(TestEngine.CountTables(like)));
    }

    /// <summary>Drops the database (closing what is still connected to it) and removes the password variable.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        System.Environment.SetEnvironmentVariable(PasswordVariable, null);
        try
        {
            TestEngine.Drop(this);
            string[] logins;
            lock (_logins) logins = [.. _logins];
            foreach (var login in logins) TestEngine.DropLogin(this, login);
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException)
        {
            // a database left behind is untidy, not wrong: its name is unique, so nothing collides; the test's own result stands
            Console.Error.WriteLine($"The test database {Name} was not dropped: {ex}");
        }
    }

    /// <summary>The environment variable that holds the password of the database <paramref name="name"/>.</summary>
    internal static string PasswordVariableOf(string name) => "DBDATAKIT_TEST_STATE_PASSWORD_" + name[^12..].ToUpperInvariant();

    private static ITestStateEngine Available(ITestStateEngine engine)
    {
        if (engine.Unavailable() is not { } why) return engine;
        throw new TestStateEngineUnavailableException(engine.Name, why, engine.Required);
    }

    private static DbCommand Command(DbConnection connection, string sql, object? parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        if (parameters is null) return command;
        IEnumerable<KeyValuePair<string, object?>> values = parameters is IEnumerable<KeyValuePair<string, object?>> pairs
            ? pairs
            : parameters.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => new KeyValuePair<string, object?>(p.Name, p.GetValue(parameters)));
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@" + name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return command;
    }
}
