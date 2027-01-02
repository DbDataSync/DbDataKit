using System.Collections.Concurrent;
using DbDataKit.Build.Models;
using DbDataKit.Jobs.Api;
using DbDataKit.Monitoring;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Scheduling;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Runner.Scheduler;

/// <summary>
/// A run that starts a task of another package and waits for it (<c>StartTask</c> of the runner protocol). The start is checked against the calling run's own published files, queued as an item of the started task in the
/// same deployment (so it takes the task's queue, lock, retries and labels like any run), and recorded with the run that started it. While the calling run waits, the started run may take its run slot: a loop that holds the
/// waiting run claims the started item past <see cref="RunnerSchedulerOptions.MaxConcurrentRuns"/>, so a group of one slot runs both. Cancelling the calling run cancels the started one.
/// Design: docs/channel-bindings.md#a-run-starts-a-task-of-another-package
/// </summary>
public sealed partial class RunnerScheduler
{
    /// <summary>The items each running run started and waits for, by the calling run's id, so the end of the calling run cancels what it left going.</summary>
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<long, byte>> _startedBy = new();

    /// <summary>How often a waiting run looks at the item it waits for: the tick, at most a second.</summary>
    private TimeSpan StartPoll => _options.Tick < TimeSpan.FromSeconds(1) ? _options.Tick : TimeSpan.FromSeconds(1);

    /// <summary>The runs going here that take a run slot: every run but one started on the slot a waiting run lent it.</summary>
    private int Occupied() => _running.Values.Count(r => !r.Borrowed);

    /// <summary>What a run of <paramref name="caller"/> (the item's run, its payload, the directory of its materialized version) may start, for the executor to give the run.</summary>
    private ITaskStarter StarterFor(Guid runId, TaskRef caller, WorkPayload payload, string packageDirectory) =>
        new Starter(this, runId, caller, payload, packageDirectory);

    private sealed class Starter(RunnerScheduler scheduler, Guid runId, TaskRef caller, WorkPayload payload, string packageDirectory) : ITaskStarter
    {
        public Task<StartedRun> StartAsync(string package, string task, IReadOnlyDictionary<string, string> inputs, Action<string> note, CancellationToken ct) =>
            scheduler.StartForAsync(runId, caller, payload, packageDirectory, package, task, inputs, note, ct);

        public string? Refusal(string package, string task, IReadOnlyDictionary<string, string> inputs)
        {
            try
            {
                scheduler.Allowed(caller, payload, packageDirectory, package, task, inputs);
                return null;
            }
            catch (TaskStartRefusedException ex)
            {
                // recovery: the refusal is the answer, in the words a start would fail with
                return ex.Message;
            }
        }
    }

    private async Task<StartedRun> StartForAsync(Guid callerRun, TaskRef caller, WorkPayload payload, string packageDirectory, string package, string task, IReadOnlyDictionary<string, string> inputs,
        Action<string> note, CancellationToken ct)
    {
        var (target, served, depth) = Allowed(caller, payload, packageDirectory, package, task, inputs);
        string Refused(string why) => $"{caller} may not start {target}: {why}.";

        var source = $"run {callerRun:D} of {caller}";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var started = TryEnqueue(served, WorkPayload.StartedTrigger, inputs, payload.RequestedBy, part: served.AllowOverlap ? Guid.CreateVersion7().ToString("D") : null,
                triggerDepth: depth, triggerSource: source, parentRun: callerRun, priority: RequestedRunPriority);
            if (started is { } runId && _queue.FindByRun(runId) is { } item)
            {
                note($"Started run {runId:D} of {target}; waiting for its end.");
                var mine = _startedBy.GetOrAdd(callerRun, _ => new ConcurrentDictionary<long, byte>());
                mine[item.Id] = 0;
                try
                {
                    var ended = await WaitForEndAsync(item, callerRun, ct).ConfigureAwait(false);
                    note($"Run {ended.RunId:D} of {target} ended {ended.Outcome}.");
                    return ended;
                }
                catch (OperationCanceledException)
                {
                    CancelStarted(item.Id);
                    throw;
                }
                finally
                {
                    mine.TryRemove(item.Id, out _);
                }
            }

            // a run of the task is queued or going already: this start waits for its end and then runs its own pass, so what it reads is at least as new as the moment it asked
            var other = _queue.ListInFlight(OwnerOf(target)).Select(w => w.Item).FirstOrDefault(i => i.Subject == task);
            if (other is null) continue;   // it ended in between: queue again
            if (other.RunId == callerRun) throw new TaskStartRefusedException(Refused("it is this run's own task, and the run would wait for itself"));
            if (AncestorsOf(callerRun).Contains(other.RunId))
                throw new TaskStartRefusedException(Refused($"its run {other.RunId:D} is going and waits for this run, so each would wait for the other"));
            note($"Run {other.RunId:D} of {target} is queued or going; waiting for its end before starting one.");
            await WaitForEndAsync(other, callerRun, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The checks a start passes before anything is queued: the caller's record allows it, the group serves the package and the channel serves the task, and the chain of starts stays within its depth. Throws
    /// <see cref="TaskStartRefusedException"/> with the sentence that names both tasks and why; answers the task, where it is served, and the depth the started run would have.
    /// </summary>
    private (TaskRef Target, Served Served, int Depth) Allowed(TaskRef caller, WorkPayload payload, string packageDirectory, string package, string task, IReadOnlyDictionary<string, string> inputs)
    {
        var target = new TaskRef(package, caller.Channel, task) { Deployment = caller.Deployment };
        var deployment = TaskDeployments.FindKeyOf(_database, caller);
        string Refused(string why) => $"{caller} may not start {target}: {why}.";

        // what the package may start is what its own published files say its models read; nothing a run sends widens it
        if (ReplicationStarts.Refusal(RecordedReplications.Read(packageDirectory), package, task, inputs) is { } refusal) throw new TaskStartRefusedException(Refused(refusal));
        if (_options.Packages is not null && !_options.Packages.Contains(package))
            throw new TaskStartRefusedException(Refused($"the package '{package}' is not served by this Runner group"));
        if (_projections.Get(package, deployment, task) is null)
            throw new TaskStartRefusedException(Refused(_projections.ListByDeployment(deployment).Any(r => r.Package == package)
                ? $"the version of '{package}' served in '{caller.Channel}' has no task '{task}'"
                : $"the package '{package}' is not served in the channel '{caller.Channel}'"));
        Served served;
        try { served = Find(target); }
        catch (InvalidOperationException ex) { throw new TaskStartRefusedException(Refused(ex.Message), ex); }

        // a start is a link of the chain a trigger is: the same guard bounds both, so a loop of starts ends
        var depth = payload.TriggerDepth + 1;
        if (depth > _options.Triggers.MaxChainDepth)
            throw new TaskStartRefusedException(Refused($"it would run at depth {depth} of a chain of triggered and started runs, deeper than the limit of {_options.Triggers.MaxChainDepth}"));
        return (target, served, depth);
    }

    /// <summary>
    /// Waits until the item has ended and answers how its last attempt ended. While it waits, it starts the item here on the slot the waiting run <paramref name="lender"/> lends it, as soon as the item may be claimed.
    /// </summary>
    private async Task<StartedRun> WaitForEndAsync(WorkItem item, Guid lender, CancellationToken ct)
    {
        while (true)
        {
            var now = _queue.Get(item.Id);
            if (now is null || now.Status is WorkItemStatus.Done or WorkItemStatus.Failed or WorkItemStatus.Cancelled)
                return Ended(now ?? item);
            if (now.Status == WorkItemStatus.Pending) TryStartLent(now, lender);
            await Task.Delay(StartPoll, ct).ConfigureAwait(false);
        }
    }

    /// <summary>How the item's last attempt ended, from its run record; an item cancelled before it ran has none, and ended stopped.</summary>
    private StartedRun Ended(WorkItem item)
    {
        if (_runs.Get(item.RunId) is not { } run)
            return new StartedRun(item.RunId, RunOutcomeNames.Of(RunOutcome.Stopped), false, "The run was cancelled before it started.");
        var outcome = run.Run.Outcome;
        return new StartedRun(run.Id, RunOutcomeNames.Of(outcome), outcome == RunOutcome.Succeeded, run.Run.Failure?.Message);
    }

    /// <summary>
    /// Claims the pending item and starts it here on a lent slot, when the waiting run <paramref name="lender"/> holds a slot of this loop and this runner may serve the task. Another runner of the group may claim it first;
    /// then this loop only waits.
    /// </summary>
    private void TryStartLent(WorkItem item, Guid lender)
    {
        if (_stop.IsCancellationRequested || Draining || SuspendHeartbeats) return;
        if (!_running.Values.Any(r => r.RunId == lender && !r.Done.Task.IsCompleted)) return;
        if (WorkPayload.TryParse(item.PayloadJson, out _) is not { } payload) return;
        var task = TaskOfItem(item, payload);
        if (_projections.Get(task.Package, TaskDeployments.FindKeyOf(_database, task), task.Task) is not { } row || !RoutingCheck.Serves(row.RequiredLabels, MyLabels())) return;
        if (_holds.IsHeld(DefinitionVersionSource.Kind, task.Package, task.Channel)) return;
        if (_queue.TryClaimNext(item.Owner, _options.WorkerId, runId: item.RunId) is { } claimed) Start(claimed, borrowed: true);
    }

    /// <summary>Cancels a started item that is still going: its run, or the item when it is still queued.</summary>
    private void CancelStarted(long itemId)
    {
        if (_queue.Get(itemId) is not { } item || item.Status is WorkItemStatus.Done or WorkItemStatus.Failed or WorkItemStatus.Cancelled) return;
        var (outcome, task) = CancelRun(item.RunId);
        if (outcome is RunCancelOutcome.Cancelled or RunCancelOutcome.Requested) _log?.LogInformation("Run {Run} of {Task} is cancelled with the run that started it.", item.RunId, task);
    }

    /// <summary>Cancels what the run <paramref name="runId"/> started and left going, once it has ended however it ended.</summary>
    private void CancelStartedBy(Guid runId)
    {
        if (!_startedBy.TryRemove(runId, out var items)) return;
        foreach (var id in items.Keys) CancelStarted(id);
    }

    /// <summary>The runs that started <paramref name="runId"/>, its own id first, up its chain of starts.</summary>
    private HashSet<Guid> AncestorsOf(Guid runId)
    {
        var seen = new HashSet<Guid>();
        for (Guid? at = runId; at is { } id && seen.Add(id);)
            at = _queue.FindByRun(id) is { } item ? WorkPayload.TryParse(item.PayloadJson, out _)?.ParentRun : null;
        return seen;
    }
}
