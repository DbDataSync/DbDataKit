namespace DbDataKit.Testing.State;

/// <summary>
/// The state database of a service's folder for as long as the folder is used, for a suite whose hosts open their state from settings: the host on
/// a folder, a host started again on it, and a command or a program run on it all reach the same database. Each is on the run's engine
/// (<see cref="TestStateEngines.RunVariable"/>); on SQLite it is the folder's own <c>state.db</c>.
/// <para>
/// A folder's database is dropped when the test is done with the folder: by <see cref="Release"/>, or, for a folder that existed and has since been
/// deleted (as a test deletes its folders when it ends), by a sweep that runs in the background while the suite asks for other folders. A test
/// assembly makes this its assembly fixture (<c>[assembly: AssemblyFixture(typeof(TestFolderStates))]</c>), which drops what is left when the run
/// ends.
/// </para>
/// </summary>
public sealed class TestFolderStates : IDisposable
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(5);
    private static readonly Dictionary<string, Entry> Databases = new(StringComparer.Ordinal);
    private static DateTimeOffset _lastSweep = DateTimeOffset.UtcNow;
    private static bool _sweeping;

    /// <summary>The database of <paramref name="folder"/> (its full path is the key; a new database for null or empty), made the first time.</summary>
    public static TestStateDatabase For(string? folder)
    {
        SweepSoon();
        if (string.IsNullOrWhiteSpace(folder))
        {
            var database = TestStateDatabase.Create();
            lock (Databases) Databases[Guid.NewGuid().ToString("N")] = new Entry(database, Folder: null);
            return database;
        }

        var key = Key(folder);
        var exists = Directory.Exists(key);
        lock (Databases)
        {
            if (Databases.TryGetValue(key, out var found))
            {
                found.Seen |= exists;
                return found.Database;
            }

            var database = TestStateDatabase.CreateFor(key);
            Databases[key] = new Entry(database, key) { Seen = exists };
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
        var key = Key(to);
        lock (Databases) Databases[key] = new Entry(database, key);
    }

    /// <summary>
    /// The variables a program started on <paramref name="folder"/> needs to open the folder's database (<see cref="TestStateDatabase.ChildVariables"/>).
    /// </summary>
    public static IReadOnlyDictionary<string, string> ChildVariables(string folder) => For(folder).ChildVariables;

    /// <summary>
    /// An environment reader for a command on <paramref name="folder"/>: the state variables name the folder's database, every other name is read
    /// from <paramref name="others"/> (unset when none).
    /// <para>
    /// The folder's database is made here, before the reader is handed to the command, so a test whose engine is not available is skipped (or
    /// fails, when the engine is required) in the test itself. Made later, inside the command, the skip would end the command instead: a server
    /// started in the background would stop, and the test would report that rather than the skip. The reader still asks for the folder's database
    /// each time, so a folder released and used again gets its new one.
    /// </para>
    /// </summary>
    public static Func<string, string?> Environment(string folder, Func<string, string?>? others = null)
    {
        For(folder);
        return name => For(folder).Environment(name, others);
    }

    /// <summary>
    /// Drops the database of <paramref name="folder"/> and of every folder under it, when the test is done with them. A folder used again afterwards
    /// gets a new, empty database.
    /// </summary>
    public static void Release(string folder)
    {
        var root = Key(folder);
        var under = root + Path.DirectorySeparatorChar;
        Drop(key => key == root || key.StartsWith(under, StringComparison.Ordinal));
    }

    public void Dispose()
    {
        TestStateDatabase[] all;
        lock (Databases)
        {
            all = [.. Databases.Values.Select(e => e.Database).Distinct()];
            Databases.Clear();
        }

        Parallel.ForEach(all, new ParallelOptions { MaxDegreeOfParallelism = 4 }, database => database.Dispose());
    }

    /// <summary>Starts a sweep in the background when the last one is older than the interval and none is running.</summary>
    private static void SweepSoon()
    {
        lock (Databases)
        {
            if (_sweeping || DateTimeOffset.UtcNow - _lastSweep < SweepInterval) return;
            _sweeping = true;
        }

        _ = Task.Run(() =>
        {
            try
            {
                Drop(Gone);
            }
            finally
            {
                lock (Databases)
                {
                    _sweeping = false;
                    _lastSweep = DateTimeOffset.UtcNow;
                }
            }
        });
    }

    /// <summary>Whether the folder of <paramref name="key"/> existed once and has been deleted since; a folder seen to exist is marked so.</summary>
    private static bool Gone(string key)
    {
        if (!Databases.TryGetValue(key, out var entry) || entry.Folder is null) return false;
        if (Directory.Exists(entry.Folder))
        {
            entry.Seen = true;
            return false;
        }

        return entry.Seen;
    }

    /// <summary>Removes the entries <paramref name="matches"/> picks and drops each database no remaining entry names.</summary>
    private static void Drop(Func<string, bool> matches)
    {
        TestStateDatabase[] dropped;
        lock (Databases)
        {
            var keys = Databases.Keys.Where(matches).ToList();
            var databases = keys.Select(k => Databases[k].Database).Distinct().ToList();
            foreach (var key in keys) Databases.Remove(key);
            // a database moved to a folder that is still in use stays with it
            dropped = [.. databases.Where(d => !Databases.Values.Any(e => ReferenceEquals(e.Database, d)))];
        }

        foreach (var database in dropped) database.Dispose();
    }

    private static string Key(string folder) => Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private sealed record Entry(TestStateDatabase Database, string? Folder)
    {
        public bool Seen { get; set; }
    }
}
