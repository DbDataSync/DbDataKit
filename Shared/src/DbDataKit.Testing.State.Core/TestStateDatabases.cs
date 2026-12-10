using DbDataKit.State;

namespace DbDataKit.Testing.State;

/// <summary>
/// The test databases of one test, each made on the run's engine the first time its name is asked for, for a test that keeps more than one state
/// (two instances, a second home) or opens the same one again. <see cref="Dispose"/> drops them all.
/// </summary>
public sealed class TestStateDatabases : IDisposable
{
    private readonly Dictionary<string, TestStateDatabase> _databases = new(StringComparer.Ordinal);

    /// <summary>The database of <paramref name="name"/>, made on the run's engine the first time.</summary>
    public TestStateDatabase this[string name] => _databases.TryGetValue(name, out var database) ? database : _databases[name] = TestStateDatabase.Create();

    /// <summary>A new database of <paramref name="name"/> on <paramref name="engine"/> (as <see cref="TestStateEngines.For"/> takes it), for a test that runs on each engine.</summary>
    public TestStateDatabase Add(string name, string? engine)
    {
        if (_databases.ContainsKey(name)) throw new ArgumentException($"The test database '{name}' was made already.", nameof(name));
        return _databases[name] = TestStateDatabase.Create(engine);
    }

    /// <summary>
    /// A new database on <paramref name="engine"/> (as <see cref="TestStateEngines.For"/> takes it; null is the run's engine), dropped with the others:
    /// for a theory over the engines whose test makes one or more databases.
    /// </summary>
    public TestStateDatabase Create(string? engine = null)
    {
        var database = TestStateDatabase.Create(engine);
        _databases[database.Name] = database;
        return database;
    }

    /// <summary>The state over the database of <paramref name="name"/> with <paramref name="modules"/>, migrated.</summary>
    public StateDatabase Open(string name, IEnumerable<StateModule> modules, StateScope? scope = null) => this[name].Open(modules, scope);

    /// <summary>The state over the database of <paramref name="name"/> with the older structure of one schema version.</summary>
    public StateDatabase Open(string name, StateSchema schema) => this[name].Open(schema);

    public void Dispose()
    {
        foreach (var database in _databases.Values) database.Dispose();
        _databases.Clear();
    }
}
