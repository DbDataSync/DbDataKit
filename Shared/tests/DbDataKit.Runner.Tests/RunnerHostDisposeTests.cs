using DbDataKit.State;
using DbDataKit.Testing.State;

namespace DbDataKit.Runner.Tests;

/// <summary>A runner host disposed without being stopped stops its loops, so none keeps reading a state database after its owner is done with it.</summary>
public sealed class RunnerHostDisposeTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("runner-dispose-").FullName;

    public void Dispose()
    {
        _engines.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task A_host_disposed_without_a_stop_ends_its_scheduler_and_its_staging_follower()
    {
        var state = _engines.Create().Open([.. RunnerNames.EngineModules], new StateScope(Group: RunnerNames.DefaultGroup, Service: RunnerNames.ServiceId));
        var host = new RunnerHost(new RunnerHostSettings(Path.Combine(_dir, "runner")) { Channels = ["dev"], Tick = TimeSpan.FromMilliseconds(20), TaskHostPath = typeof(RunnerHost).Assembly.Location }, state);
        await host.StartAsync(CancellationToken.None);
        using (var started = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            while (host.SchedulerTicks < 2 || host.StagingPasses < 2)
                await Task.Delay(20, started.Token);

        await host.DisposeAsync();
        var (ticks, passes) = (host.SchedulerTicks, host.StagingPasses);
        // on purpose: a loop that still ran would tick every 20 ms during this wait; nothing can be awaited for a loop that does not run
        await Task.Delay(500);

        Assert.Equal(ticks, host.SchedulerTicks);
        Assert.Equal(passes, host.StagingPasses);
    }
}
