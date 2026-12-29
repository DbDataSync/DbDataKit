using DbDataKit.State;
using DbDataKit.Testing.State;

namespace DbDataKit.Runner.Execution.Tests;

/// <summary>The state databases of one test with the modules the executor writes, made by the test state library on the run's engine or the one a theory row names.</summary>
public sealed class ExecutionEngines : IDisposable
{
    private readonly List<TestStateDatabase> _databases = [];

    public static TheoryData<string> Engines => [.. TestEngines.ServerIds];

    /// <summary>A new database with the progress, runs, scheduling, runner, definitions and audit modules and <paramref name="more"/>; null is the run's engine.</summary>
    public StateDatabase Open(string? engine = null, IReadOnlyList<StateModule>? more = null)
    {
        var database = TestStateDatabase.Create(engine);
        _databases.Add(database);
        return database.Open([ProgressModule.Module, RunsModule.Module, DbDataKit.Scheduling.SchedulingModule.Module, RunnerModule.Module, DefinitionsModule.Module, AuditModule.Module, .. more ?? []], StateScope.Standalone);
    }

    public void Dispose()
    {
        foreach (var database in _databases) database.Dispose();
    }
}
