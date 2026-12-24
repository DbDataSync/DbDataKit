using DbDataKit.Failures;
using DbDataKit.State;

namespace DbDataKit.Runner.Api;

/// <summary>
/// A Runner's failures, by id: those of its own requests, kept in its log as every service keeps them, and those kept with its runs in the state (a run's failure, a step's, a unit's, a
/// preflight finding's, the task host's), which last as long as the run is kept and are the same on every instance of the group.
/// Design: docs/error-handling.md#who-reads-a-failures-detail
/// </summary>
public sealed class RunFailureDetails(IFailureDetails? requests, StateDatabase state) : IFailureDetails
{
    public void Keep(FailureDetail detail) => requests?.Keep(detail);

    public FailureDetail? Find(string id)
    {
        if (requests?.Find(id) is { } own) return own;
        return new RunStore(state, RunnerNames.EngineService).Failure(id) is { } kept ? FailureDetailJson.Read(kept.Detail) : null;
    }

    public IReadOnlyList<FailureDetail> Recent(int count) => requests?.Recent(count) ?? [];
}
