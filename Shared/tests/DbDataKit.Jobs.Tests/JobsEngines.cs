using DbDataKit.State;
using DbDataKit.Testing.State;

namespace DbDataKit.Jobs.Tests;

/// <summary>The state databases of one test with the modules a job's protocol writes, made by the test state library on the run's engine or the one a theory row names.</summary>
public sealed class JobsEngines : IDisposable
{
    private readonly List<TestStateDatabase> _databases = [];

    public static TheoryData<string> Engines => [.. TestEngines.ServerIds];

    /// <summary>A new database with the progress, runs, scheduling, tracking and quality modules; null is the run's engine.</summary>
    public StateDatabase Open(string? engine = null, TimeProvider? time = null)
    {
        var database = TestStateDatabase.Create(engine);
        _databases.Add(database);
        return database.Open([ProgressModule.Module, RunsModule.Module, DbDataKit.Scheduling.SchedulingModule.Module, DbDataKit.Tracking.Build.BuildTrackingModule.Module, DbDataKit.State.Tracking.TrackingModule.Module, QualityModule.Module], StateScope.Standalone, time: time);
    }

    public void Dispose()
    {
        foreach (var database in _databases) database.Dispose();
    }
}
