using DbDataKit.Testing.State;

namespace DbDataKit.State.Tests;

/// <summary>
/// The state databases of one test, made by the test state library (<see cref="TestStateDatabase"/>) on the run's engine or the one a theory row
/// names, and dropped when the test ends. The suites that link this file keep their theories' shape: <see cref="Provision"/> returns a
/// <see cref="Location"/> that opens the database with the old structure or with modules.
/// </summary>
public sealed class StateEngines : IDisposable
{
    private readonly List<TestStateDatabase> _databases = [];

    /// <summary>
    /// The engines every theory of a store runs on. The state library's own suites (this one and the scheduling suite, which set <c>SQLITE_STATE_ROWS</c>) test the
    /// SQLite engine as long as the library has it; every other suite that links this file runs its theories on SQL Server and PostgreSQL.
    /// </summary>
    public static TheoryData<string> Engines =>
#if SQLITE_STATE_ROWS
        [.. TestEngines.AllIds];
#else
        [.. TestEngines.ServerIds];
#endif

    /// <summary>The previous release of each server engine (SQL Server 2022, PostgreSQL 16), for the theories of the support matrix.</summary>
    public static TheoryData<string> OlderEngines => [.. TestEngines.OlderServerNames];

    /// <summary>Whether a database can be made on <paramref name="engine"/> here, for a test that covers every engine that is up.</summary>
    public static bool Available(string engine) => TestEngines.For(engine).Unavailable() is null;

    /// <summary>The standard schema every shared store needs.</summary>
    public static StateSchema Schema { get; } = new([IdentitySchema.Accounts, IdentitySchema.Invites, NotificationSchema.Feed, IdentitySchema.AccountKeys]);

    /// <summary>A test database that can be opened more than once, with the old structure or with modules.</summary>
    public sealed class Location(TestStateDatabase database)
    {
        /// <summary>The test database behind it.</summary>
        public TestStateDatabase Database { get; } = database;

        /// <summary>The engine's id (<see cref="StateEngineIds"/>).</summary>
        public string Engine => Database.EngineId;

        /// <summary>The file, for SQLite; the connection string with the real password for the others.</summary>
        public string Target => Database.IsServer ? Database.RealConnection : Database.File!;

        public StateDatabase Open(StateSchema schema) => Database.Open(schema);

        /// <summary>The state with <paramref name="modules"/>; with no scope, the install's (what the state layer takes when none is given).</summary>
        public StateDatabase Open(IEnumerable<StateModule> modules, StateScope? scope = null, StateNamespaceSettings? settings = null, TimeProvider? time = null, string? appliedBy = null, IEngineFeatureProbe? featureProbe = null, IGroupInstanceSource? groupInstances = null) =>
            Database.Open(modules, scope ?? StateScope.Install, settings, time, appliedBy, featureProbe, groupInstances);

        /// <summary>Runs a statement on the database outside the state layer, to look at or damage what it wrote.</summary>
        public object? Scalar(string sql, object? parameters = null) => Database.Scalar(sql, parameters);
    }

    /// <summary>A new database on <paramref name="engine"/> (null is the run's engine) opened with <paramref name="schema"/> (<see cref="Schema"/> when none).</summary>
    public StateDatabase Open(string? engine = null, StateSchema? schema = null) => Provision(engine).Open(schema ?? Schema);

    /// <summary>A new database on an older server of <see cref="OlderEngines"/>.</summary>
    public Location ProvisionVariant(string variant) => Provision(variant);

    /// <summary>A new database on <paramref name="engine"/> (as <see cref="TestEngines.For"/> takes it; null is the run's engine).</summary>
    public Location Provision(string? engine = null)
    {
        var database = TestStateDatabase.Create(engine);
        _databases.Add(database);
        return new Location(database);
    }

    public void Dispose()
    {
        foreach (var database in _databases) database.Dispose();
    }
}

/// <summary>A clock a test moves: what the state layer reads as "now" (<see cref="StateDatabase.Time"/>).</summary>
public sealed class StateTestClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public void Advance(TimeSpan by) => _now += by;

    public override DateTimeOffset GetUtcNow() => _now;
}
