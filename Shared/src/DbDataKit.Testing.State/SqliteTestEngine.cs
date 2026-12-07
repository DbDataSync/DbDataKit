using System.Data.Common;
using DbDataKit.State;

namespace DbDataKit.Testing.State;

/// <summary>
/// SQLite: a file, so it needs nothing on the machine and never skips. A database of its own is <c>state.db</c> in a new temporary folder, deleted
/// with it; the database of a service's folder is that folder's own <c>state.db</c>, which the service makes and the test's folder keeps.
/// </summary>
public sealed class SqliteTestEngine : ITestStateEngine
{
    /// <summary>The file a service keeps its SQLite state in, in its folder.</summary>
    public const string FileName = "state.db";

    public string Name => "sqlite";

    public string Id => StateEngineIds.Sqlite;

    public string Setting => "sqlite";

    public bool IsServer => false;

    public bool Required => false;

    public string? Unavailable() => null;

    public TestStateDatabase Create(string? folder)
    {
        var temporary = folder is null ? Directory.CreateTempSubdirectory("dbdatakit-test-state-").FullName : null;
        var file = Path.Combine(folder ?? temporary!, FileName);
        var name = "sqlite_" + Guid.NewGuid().ToString("N");
        return new TestStateDatabase(this, name, file, file, password: null, file, temporary);
    }

    public void Drop(TestStateDatabase database)
    {
        // the state layer opens SQLite without pooling, so nothing keeps the file open once its connections are closed
        if (database.TemporaryFolder is { } folder && Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    public DbConnection Connect(TestStateDatabase database) =>
        StateDialect.For(Id).CreateConnection($"Data Source={database.File};Pooling=False");

    public string CountTables(string like) => $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name LIKE '{like.Replace("'", "''", StringComparison.Ordinal)}'";
}
