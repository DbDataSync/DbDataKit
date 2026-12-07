namespace DbDataKit.Testing.State;

/// <summary>
/// The state database of a service's folder for as long as the folder is used, for a suite whose hosts open their state from settings: the host on
/// a folder, a host started again on it, and a command or a program run on it all reach the same database. Each is on the run's engine
/// (<see cref="TestEngines.RunVariable"/>); on SQLite it is the folder's own <c>state.db</c>. <see cref="Release"/> drops a folder's database when
/// the test is done with the folder; a test assembly makes this its assembly fixture
/// (<c>[assembly: AssemblyFixture(typeof(TestFolderStates))]</c>), which drops what is left when the run ends.
/// </summary>
public sealed class TestFolderStates : IDisposable
{
    private static readonly Dictionary<string, TestStateDatabase> Databases = new(StringComparer.Ordinal);

    /// <summary>The database of <paramref name="folder"/> (its full path is the key; a new database for null or empty), made the first time.</summary>
    public static TestStateDatabase For(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            var database = TestStateDatabase.Create();
            lock (Databases) Databases[Guid.NewGuid().ToString("N")] = database;
            return database;
        }

        var key = Key(folder);
        lock (Databases)
        {
            if (Databases.TryGetValue(key, out var found)) return found;
            var database = TestStateDatabase.CreateFor(key);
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
        lock (Databases) Databases[Key(to)] = database;
    }

    /// <summary>
    /// The variables a program started on <paramref name="folder"/> needs to open the folder's database (<see cref="TestStateDatabase.ChildVariables"/>).
    /// </summary>
    public static IReadOnlyDictionary<string, string> ChildVariables(string folder) => For(folder).ChildVariables;

    /// <summary>
    /// An environment reader for a command on <paramref name="folder"/>: the state variables name the folder's database, every other name is read
    /// from <paramref name="others"/> (unset when none).
    /// </summary>
    public static Func<string, string?> Environment(string folder, Func<string, string?>? others = null) =>
        name => For(folder).Environment(name, others);

    /// <summary>
    /// Drops the database of <paramref name="folder"/> and of every folder under it, when the test is done with them (the folders are being
    /// deleted). A folder used again afterwards gets a new, empty database.
    /// </summary>
    public static void Release(string folder)
    {
        var root = Key(folder);
        var under = root + Path.DirectorySeparatorChar;
        TestStateDatabase[] released;
        lock (Databases)
        {
            var keys = Databases.Keys.Where(k => k == root || k.StartsWith(under, StringComparison.Ordinal)).ToList();
            released = [.. keys.Select(k => Databases[k]).Distinct()];
            foreach (var key in keys) Databases.Remove(key);
            // a database moved to a folder that is not released stays with it
            released = [.. released.Where(d => !Databases.Values.Contains(d))];
        }

        foreach (var database in released) database.Dispose();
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

    private static string Key(string folder) => Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
