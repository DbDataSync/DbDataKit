namespace DbDataKit.Build.Apply;

/// <summary>How a mapping run ended: whether it succeeded, and what the refresh says about it (the started run's id and outcome, or the Runner's refusal).</summary>
public sealed record MappingRunEnd(bool Succeeded, string Detail);

/// <summary>
/// Who runs the replication mappings a refresh reads before the loads that read them: the Runner, through the refresh task that holds the run (<see cref="Use"/>). A refresh with no one to run them (the command line on its own)
/// runs no mapping: its loads read the rows the mapping's tables hold, and the command says which mappings it did not run.
/// Design: DbDataBuild/DESIGN.md#107-mapping-runs-in-a-refresh
/// </summary>
public static class MappingRuns
{
    /// <summary>The load name a mapping run has in a refresh's results, beside the models' loads.</summary>
    public const string LoadName = "mapping";

    private static readonly AsyncLocal<Func<DbDataKit.Build.Planning.RefreshReplication, CancellationToken, Task<MappingRunEnd>>?> Current = new();

    /// <summary>The runner of mapping runs of this call's flow, or null.</summary>
    public static Func<DbDataKit.Build.Planning.RefreshReplication, CancellationToken, Task<MappingRunEnd>>? Runner => Current.Value;

    /// <summary>Runs the mappings of the refreshes run on this call's flow with <paramref name="run"/>, until the result is disposed.</summary>
    public static IDisposable Use(Func<DbDataKit.Build.Planning.RefreshReplication, CancellationToken, Task<MappingRunEnd>> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var before = Current.Value;
        Current.Value = run;
        return new Restore(before);
    }

    private sealed class Restore(Func<DbDataKit.Build.Planning.RefreshReplication, CancellationToken, Task<MappingRunEnd>>? before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}
