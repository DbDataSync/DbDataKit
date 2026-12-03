namespace DbDataKit.Jobs;

/// <summary>An item or a run an engine named is not one of the owner this run's token is bound to (the task named by its package, channel and task). The runner refuses it; nothing was changed.</summary>
public sealed class WorkNotOwnedException(string message) : UnauthorizedAccessException(message);

/// <summary>
/// The runner's durable queue of an engine's own items (plan 28c E11), bound to the run: every call is for the run's own owner (its package, channel and task, which the token names), so a task cannot claim,
/// start, finish or release an item of another. A claim belongs to the run that took it and is renewed by the run's heartbeat; what the run still holds when it ends goes back to the queue. For work that
/// outlives a process (a bulk load's segments, the queued passes of a replication); a job's ordinary steps and units are not queued here.
/// </summary>
public sealed class EngineWork : IWorkQueue
{
    private readonly RunContext _context;

    internal EngineWork(RunContext context) => _context = context;

    /// <summary>Queues an item for this run's owner; when an equal item (same kind, subject and part) is already in flight, nothing is added and its run id is returned.</summary>
    public Task<Guid> EnqueueAsync(string kind, string subject, string part = "", string resource = "", string lane = "", string? payload = null, CancellationToken ct = default) =>
        _context.Backend.EnqueueWorkAsync(kind, subject, part, resource, lane, payload, ct);

    /// <summary>Claims the next item this run's owner has that may run now (of one lane, or any), or null.</summary>
    public Task<RunnerWorkItem?> ClaimAsync(string? lane = null, CancellationToken ct = default) => _context.Backend.ClaimWorkAsync(lane, ct);

    /// <summary>The run begins the item it claimed. False when it no longer holds it (its lease ran out): the item must not be run.</summary>
    public Task<bool> StartAsync(long id, CancellationToken ct = default) => _context.Backend.StartWorkAsync(id, ct);

    /// <summary>The item is over. False when the run no longer holds it.</summary>
    public Task<bool> FinishAsync(long id, WorkFinish outcome, CancellationToken ct = default) => _context.Backend.FinishWorkAsync(id, outcome, ct);

    /// <summary>Gives a claimed item back to the queue without running it (or after stopping it at a boundary). False when the run no longer holds it.</summary>
    public Task<bool> ReleaseAsync(long id, CancellationToken ct = default) => _context.Backend.ReleaseWorkAsync(id, ct);

    /// <summary>True once somebody asked for the item with this run id to stop (an operator, or the runner).</summary>
    public Task<bool> IsCancelRequestedAsync(Guid itemRunId, CancellationToken ct = default) => _context.Backend.IsWorkCancelRequestedAsync(itemRunId, ct);

    /// <summary>What the queue knows of the owner's subjects for these kinds, and whether anything is in flight.</summary>
    public Task<WorkSnapshot> StateAsync(IReadOnlyList<string> kinds, CancellationToken ct = default) => _context.Backend.WorkStateAsync(kinds, ct);
}
