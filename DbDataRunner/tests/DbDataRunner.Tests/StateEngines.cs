using DbDataKit.State;
using DbDataKit.Testing.State;

namespace DbDataRunner.Tests;

/// <summary>
/// A throwaway state per test on PostgreSQL or SQL Server (<see cref="TestStateDatabase"/>): <c>testenv/testenv.sh up mssql postgres</c>, then
/// <c>eval "$(testenv/testenv.sh env dbdatakit)"</c>. An engine whose server is not named skips its rows, unless its <c>DBDATAKIT_TEST_REQUIRE_*</c>
/// variable is true. SQLite is asked for only by the tests of what the runner does on a SQLite state (one runner per file).
/// </summary>
public sealed class StateEngines : IDisposable
{
    private readonly List<TestStateDatabase> _databases = [];

    public static TheoryData<string> Engines => [StateEngineIds.MsSql, StateEngineIds.Postgres];

    /// <summary>The settings of a new, empty state: a new database on the engine's server, or no setting at all for SQLite (the file in the server's directory).</summary>
    public StateSettings Provision(string engine)
    {
        if (engine == StateEngineIds.Sqlite) return new StateSettings();
        var database = TestStateDatabase.Create(engine);
        _databases.Add(database);
        return database.ResolvedSettings;
    }

    public void Dispose()
    {
        foreach (var database in _databases) database.Dispose();
    }
}
