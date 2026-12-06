namespace DbDataKit.Testing.State;

/// <summary>
/// Test databases on PostgreSQL that belong to a service's directory for the whole test run, for a suite whose hosts open their state from
/// settings: the host on a directory, a host started again on it, and a command run on it all reach the same database. A test assembly makes
/// this its assembly fixture (<c>[assembly: AssemblyFixture(typeof(TestRunStates))]</c>), which drops every database when the run ends.
/// </summary>
public sealed class TestRunStates : IDisposable
{
    private static readonly Dictionary<string, TestStateDatabase> Databases = new(StringComparer.Ordinal);

    /// <summary>The database of <paramref name="directory"/> (its full path is the key; a new database for null or empty), made the first time.</summary>
    public static TestStateDatabase For(string? directory)
    {
        var key = string.IsNullOrWhiteSpace(directory) ? Guid.NewGuid().ToString("N") : Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        lock (Databases)
        {
            if (Databases.TryGetValue(key, out var found)) return found;
            var database = TestStateDatabase.Create();
            Databases[key] = database;
            return database;
        }
    }

    /// <summary>
    /// Makes the database of <paramref name="from"/> the one of <paramref name="to"/>: a service whose folder is moved keeps naming the database it
    /// used (the state stays on the server; only the folder moves).
    /// </summary>
    public static void Move(string from, string to)
    {
        var database = For(from);
        lock (Databases) Databases[Path.GetFullPath(to).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)] = database;
    }

    public void Dispose()
    {
        TestStateDatabase[] all;
        lock (Databases)
        {
            all = [.. Databases.Values.Distinct()];
            Databases.Clear();
        }

        Parallel.ForEach(all, new ParallelOptions { MaxDegreeOfParallelism = 4 }, database => database.Dispose());
    }
}
