using System.Text.Json;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.Runner.Execution;
using DbDataKit.Runner.Scheduler;
using DbDataKit.State;

namespace DbDataKit.Runner;

/// <summary>Who asked for a change to a task, for the audit: <c>person</c> (a user of a console, or the operator on the machine) and what it came through.</summary>
/// <param name="Id">The subject id of the person (a console user), or <c>local:&lt;os user&gt;</c> for the command line.</param>
/// <param name="Name">The person's display name, when known.</param>
/// <param name="ViaKind"><c>console</c>, <c>api</c> or <c>command</c>.</param>
/// <param name="ViaId">The client that carried the call, when there is one.</param>
public sealed record RunnerActor(string Id, string? Name, string ViaKind, string? ViaId = null)
{
    public static RunnerActor Local() => new("local:" + Environment.UserName, Environment.UserName, "command");

    /// <summary>The name a pause shows as <c>paused by</c>.</summary>
    public string Display => string.IsNullOrWhiteSpace(Name) ? Id : Name!;
}

/// <summary>What <see cref="RunnerControl.RunNow"/> did: the run id of the item queued, or that one is queued or running already.</summary>
public sealed record RunNowResult(bool Queued, Guid? RunId);

/// <summary>The control service's approval a run of a DDL task carries, for the audit: the person who approved and the digest of the exact statements they approved.</summary>
public sealed record ControlApprovalRecord(string Approver, string StatementsSha256);

/// <summary>What <see cref="RunnerControl.CancelRun"/> did: <see cref="RunCancelOutcome.Unknown"/> (no such run on the queue), <see cref="RunCancelOutcome.Requested"/> (the loop that holds it is asked to stop it), <see cref="RunCancelOutcome.Cancelled"/> (it had not started) or <see cref="RunCancelOutcome.AlreadyEnded"/>.</summary>
public enum RunCancelOutcome { Unknown, Requested, Cancelled, AlreadyEnded }

/// <summary>The words the API, the operation <c>run cancel</c> and the command <c>runs cancel</c> say of a cancel's outcome.</summary>
public static class RunCancelText
{
    /// <summary>The refusal of a run that is not on the queue.</summary>
    public static string Unknown(Guid run) => $"There is no run {run} on the queue (it may have ended long ago, or a retry gave it a new id).";

    /// <summary>The refusal of a run that has ended.</summary>
    public static string AlreadyEnded(Guid run) => $"The run {run} ended already.";

    /// <summary>The state a run is left in: <c>cancelled</c> (it had not started) or <c>stopping</c> (its loop is asked to stop it).</summary>
    public static string State(RunCancelOutcome outcome) => outcome == RunCancelOutcome.Cancelled ? "cancelled" : "stopping";
}

/// <summary>What <see cref="RunnerControl.ResolveStep"/> did: whether the step was waiting for an answer, and the run queued afterwards when the operator asked for one (<see cref="RunId"/> is null when none was, or one is queued already).</summary>
public sealed record StepResolution(bool Resolved, Guid? RunId, bool RetryQueued);

/// <summary>What <see cref="RunnerControl.ReplayDeadLetter"/> did: <see cref="Replayed"/> false when the letter is not open (replayed or discarded already, or not the task's); otherwise the inbox item it became and whether the task was queued for it.</summary>
public sealed record DeadLetterReplay(bool Replayed, Guid? InboxItem, bool Queued, bool HadBody);

/// <summary>A task named in a call is not one this runner serves (not in the projection of a channel it serves, or its row cannot be read).</summary>
public sealed class UnknownTaskException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>
/// The acts on a runner's tasks that a person asks for (plan 28a R10): start one now, pause it, resume it, and what the scheduler says of every task. The management API and the command line (<c>tasks run|pause|resume</c>) both
/// go through here, so both are audited the same way (<c>runner.task.run</c>, <c>runner.task.pause</c>, <c>runner.task.resume</c>; the target is <c>package/channel/task</c>). A control built for the command line has no loop
/// of its own: what it queues is run by the server that shares the state, as soon as one is running.
/// </summary>
public sealed class RunnerControl
{
    public const string RunVerb = "runner.task.run";
    public const string PauseVerb = "runner.task.pause";
    public const string ResumeVerb = "runner.task.resume";
    public const string CancelVerb = "runner.run.cancel";
    public const string RewindVerb = "runner.checkpoint.rewind";
    public const string SetCheckpointVerb = "runner.checkpoint.set";
    public const string ResolveStepVerb = "runner.step.resolve";
    public const string ReplayVerb = "runner.deadletter.replay";
    public const string DiscardVerb = "runner.deadletter.discard";
    public const string TargetKind = "task";

    private readonly RunnerScheduler _scheduler;
    private readonly AuditLog _audit;
    private readonly RetentionSettings _retention;
    private readonly Func<DbDataKit.Dialect.ReleaseChannelList> _channels;

    /// <param name="state">The Runner group's state.</param>
    /// <param name="scheduler">The scheduler whose tasks this control acts on.</param>
    /// <param name="serviceId">The service the audit records name.</param>
    /// <param name="retention">The Runner's <c>state.retention</c>, for the age a recording's warning names; null: the suite's default ages.</param>
    /// <param name="channels">The install's channels list, which says which channels are production; null: <see cref="DbDataKit.Dialect.ReleaseChannelList.Default"/>.</param>
    public RunnerControl(StateDatabase state, RunnerScheduler scheduler, string serviceId = RunnerNames.ServiceId, RetentionSettings? retention = null, Func<DbDataKit.Dialect.ReleaseChannelList>? channels = null)
    {
        _channels = channels ?? (() => DbDataKit.Dialect.ReleaseChannelList.Default);
        State = state;
        _scheduler = scheduler;
        _audit = new AuditLog(state, serviceId);
        _retention = retention ?? RetentionSettings.Defaults;
    }

    public StateDatabase State { get; }

    /// <summary>The warning a recorded run of <paramref name="task"/> carries (<see cref="RunnerScheduler.RecordingWarning"/>), with the age this Runner's retention keeps a recording; null outside production or without recording.</summary>
    public string? RecordingWarning(TaskRef task, bool recordHttp) => RunnerScheduler.RecordingWarning(task, recordHttp, _retention, _channels());

    /// <summary>The warning a run of <paramref name="task"/> carries when a read slot its channel leaves unbound reads production's connection (<see cref="RunnerScheduler.ProductionReadWarningAsync"/>); null when none does.</summary>
    public Task<string?> ProductionReadWarningAsync(TaskRef task, string? version = null, CancellationToken ct = default) => _scheduler.ProductionReadWarningAsync(task, version, ct);

    /// <summary>What the answer to a run queued by hand warns of: production's data read through an unbound read slot, then a recording in production; null when neither applies.</summary>
    public async Task<string?> RunWarningAsync(TaskRef task, string? version, bool recordHttp, CancellationToken ct = default)
    {
        var warnings = new[] { await ProductionReadWarningAsync(task, version, ct).ConfigureAwait(false), RecordingWarning(task, recordHttp) }.OfType<string>().ToList();
        return warnings.Count == 0 ? null : string.Join(" ", warnings);
    }

    /// <summary>A control with no running loop, for the command line: the scheduler is built to read and to queue, with an executor that refuses to run anything.</summary>
    public static RunnerControl ForCommands(StateDatabase state, IReadOnlyCollection<string> channels, string cacheDirectory) =>
        new(state, new RunnerScheduler(state, new NoExecutor(), new ArtifactCache(cacheDirectory, new PayloadArtifactSource(new PayloadStore(state))),
            new DefinitionVersionSource(new DefinitionStore(state), new DefinitionPublisher(state, RunnerPackages.Kinds(), new PayloadStore(state), "runner")),
            new RunnerSchedulerOptions { Channels = channels, Service = RunnerNames.EngineService }));

    public SchedulerStatus Status() => _scheduler.Status();

    /// <summary>The triggers of this runner's tasks (plan 28a R13): what a webhook arrival asks to queue, and what the status reports.</summary>
    public DbDataKit.Runner.Triggers.TriggerEngine Triggers => _scheduler.Triggers;

    /// <summary>Queues a run of the task apart from its schedule (also when it is paused). With <paramref name="dryRun"/> it is a dry run, for a task that declares one (<see cref="PackageTask.SupportsDryRun"/>; any other throws <see cref="DryRunNotSupportedException"/> and nothing is queued): the job reads and nothing it keeps changes, DbDataKit.Jobs refuses writes and lists what it would have sent (plan 27a IX16), and the run does not start the tasks that follow it. With <paramref name="recordHttp"/> the run keeps what each HTTP slot sent and got, for its page, in every channel (<see cref="RecordingWarning"/> is what a run in production carries). Throws <see cref="UnknownTaskException"/> for a task this runner does not serve.</summary>
    public RunNowResult RunNow(TaskRef task, IReadOnlyDictionary<string, string>? inputs, RunnerActor actor, bool dryRun = false, string? onBehalfOf = null, ControlApprovalRecord? approval = null, bool recordHttp = false)
    {
        var requestedBy = RequestedBy(actor, onBehalfOf);
        var runId = Translate(() => _scheduler.RunNow(task, inputs, requestedBy, dryRun, recordHttp, approval?.StatementsSha256));
        Record(RunVerb, task, actor, new { run_id = runId, queued = runId is not null, dry_run = dryRun, record_http = recordHttp, inputs = inputs?.Keys.Order(StringComparer.Ordinal).ToArray() ?? [], on_behalf_of = onBehalfOf, approved_by = approval?.Approver, statements_sha256 = approval?.StatementsSha256 });
        return new RunNowResult(runId is not null, runId);
    }

    /// <summary>
    /// Queues a run a linked server asked for (<see cref="RunnerScheduler.RunRequested"/>) under the id it chose, for the person it names. Audited as
    /// <c>runner.task.run</c> with the request's id and who sent it. Throws <see cref="UnknownTaskException"/> for a task this runner does not serve.
    /// </summary>
    public RunNowResult RunRequested(TaskRef task, IReadOnlyDictionary<string, string>? inputs, RunnerActor actor, string? onBehalfOf, Guid requestId, string source)
    {
        var requestedBy = RequestedBy(actor, onBehalfOf);
        var runId = Translate(() => _scheduler.RunRequested(task, inputs, requestedBy, requestId, source));
        Record(RunVerb, task, actor, new { run_id = runId, queued = runId is not null, request = requestId, requested_from = source, inputs = inputs?.Keys.Order(StringComparer.Ordinal).ToArray() ?? [], on_behalf_of = onBehalfOf });
        return new RunNowResult(runId is not null, runId);
    }

    /// <summary>
    /// Queues a manual run of a version the channel holds but does not serve, such as a staged one (plan 28c E21, step e); a manual-only task only. Audited as <c>runner.task.run</c> with the version. Throws <see cref="UnknownTaskException"/>
    /// when the version or the task is not there, or the task has a schedule or a trigger.
    /// </summary>
    public async Task<RunNowResult> RunVersionAsync(TaskRef task, string version, IReadOnlyDictionary<string, string>? inputs, RunnerActor actor, bool dryRun = false, string? onBehalfOf = null, CancellationToken ct = default, ControlApprovalRecord? approval = null, bool recordHttp = false)
    {
        var requestedBy = RequestedBy(actor, onBehalfOf);
        Guid? runId;
        try { runId = await _scheduler.RunVersionAsync(task, version, inputs, requestedBy, dryRun, ct, recordHttp, approval?.StatementsSha256).ConfigureAwait(false); }
        catch (InvalidOperationException ex) { throw new UnknownTaskException(ex.Message, ex); }
        Record(RunVerb, task, actor, new { run_id = runId, queued = runId is not null, version, dry_run = dryRun, record_http = recordHttp, inputs = inputs?.Keys.Order(StringComparer.Ordinal).ToArray() ?? [], on_behalf_of = onBehalfOf, approved_by = approval?.Approver, statements_sha256 = approval?.StatementsSha256 });
        return new RunNowResult(runId is not null, runId);
    }

    /// <summary>Whether the task (of <paramref name="version"/>, or of the version the channel serves) is a DDL task (<see cref="PackageTask.IsDdl"/>); null when the runner has no such task or version.</summary>
    public Task<bool?> IsDdlAsync(TaskRef task, string? version = null, CancellationToken ct = default) => _scheduler.IsDdlAsync(task, version, ct);

    /// <summary>Whether the task (of <paramref name="version"/>, or of the version the channel serves) declares a dry run (<see cref="PackageTask.SupportsDryRun"/>); null when the runner has no such task or version.</summary>
    public Task<bool?> SupportsDryRunAsync(TaskRef task, string? version = null, CancellationToken ct = default) => _scheduler.SupportsDryRunAsync(task, version, ct);

    /// <summary>The longest name of a person a caller may start a run for.</summary>
    public const int MaxOnBehalfOf = 200;

    /// <summary>
    /// Who a manual run is for, as the run records it and as a task that writes under a person's name reads it: the caller's own name, or, when a paired server starts the run for a person it signed in
    /// (plan 28c E21, <paramref name="onBehalfOf"/> such as "Ada via Main console"), that person with the caller after them ("Ada via Main console (sent by deploy-bot)"), so the record names both and a caller cannot pass for a person without
    /// being named beside them. Control characters and anything past <see cref="MaxOnBehalfOf"/> characters are dropped.
    /// </summary>
    public static string RequestedBy(RunnerActor actor, string? onBehalfOf)
    {
        var person = new string((onBehalfOf ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (person.Length > MaxOnBehalfOf) person = person[..MaxOnBehalfOf];
        return person.Length == 0 ? actor.Display : $"{person} (sent by {actor.Display})";
    }

    /// <summary>Stops one run (plan 28c E12g): an item not started is cancelled, one that runs is asked to stop and is never retried. Audited as <c>runner.run.cancel</c> with the task when the run is known; an unknown run is audited as refused with no target task, so nothing is recorded for a task that is not there.</summary>
    public (RunCancelOutcome Outcome, TaskRef? Task) CancelRun(Guid runId, RunnerActor actor)
    {
        var result = _scheduler.CancelRun(runId);
        if (result.Task is { } task)
            Record(CancelVerb, task, actor, new { run_id = runId, outcome = result.Outcome.ToString().ToLowerInvariant() }, result.Outcome is RunCancelOutcome.Requested or RunCancelOutcome.Cancelled ? AuditEvent.Ok : AuditEvent.Failed);
        return result;
    }

    public void Pause(TaskRef task, RunnerActor actor)
    {
        Translate(() => { _scheduler.Pause(task, actor.Display); return 0; });
        Record(PauseVerb, task, actor, null);
    }

    public void Resume(TaskRef task, RunnerActor actor)
    {
        Translate(() => { _scheduler.Resume(task); return 0; });
        Record(ResumeVerb, task, actor, null);
    }

    /// <summary>
    /// Rewinds a checkpoint of the task to what it was before the change <paramref name="historyId"/> of its history (plan 29a Q20, plan 28a R25): a new version under the actor's name, written to the audit as <c>runner.checkpoint.rewind</c>
    /// (what it was, what it became, the change it went back past). False, and a failure on record, when the checkpoint moved meanwhile (a run advanced it) or the change is not that checkpoint's. Throws
    /// <see cref="InvalidOperationException"/> when going back would leave it with no part.
    /// </summary>
    public bool RewindCheckpoint(TaskRef task, string name, string itemKey, long historyId, RunnerActor actor)
    {
        var store = new ProgressStore(State, new ProgressKey(task.Package, task.Channel, task.Task));
        var before = store.GetCheckpoint(name, itemKey);
        var rewound = store.Rewind(name, historyId, actor.Display, itemKey);
        var after = rewound ? store.GetCheckpoint(name, itemKey) : null;
        static object? Parts(Checkpoint? c) => c?.Parts.ToDictionary(p => p.Key, p => p.Value.Canonical());
        Record(RewindVerb, task, actor, new { checkpoint = name, key = itemKey, history_id = historyId, from_version = before?.Version, to_version = after?.Version, from = Parts(before), to = Parts(after) },
            rewound ? AuditEvent.Ok : AuditEvent.Failed);
        return rewound;
    }

    /// <summary>
    /// Changes some parts of one item of a task's checkpoint by hand (plan 28c E12g: a product's recovery actions, such as setting a mapping's read intent and hold, continuing from a captured position, or leaving a loading hold): the parts
    /// in <paramref name="set"/> are written, those named in <paramref name="remove"/> are dropped and the rest stay, as one new version under the actor's name, only if the item is still at <paramref name="expectedVersion"/> (0: it does not
    /// exist yet). False, and a failure on record, when a run moved it meanwhile: the caller reads it again. Audited as <c>runner.checkpoint.set</c> with what each part was and became. Throws <see cref="InvalidOperationException"/> when nothing would be left.
    /// </summary>
    public bool SetCheckpointParts(TaskRef task, string name, string itemKey, long expectedVersion, IReadOnlyDictionary<string, ProgressValue> set, IReadOnlyCollection<string> remove, RunnerActor actor)
    {
        var store = new ProgressStore(State, new ProgressKey(task.Package, task.Channel, task.Task));
        var before = store.GetCheckpoint(name, itemKey);
        static object? Parts(IReadOnlyDictionary<string, ProgressValue>? parts) => parts?.ToDictionary(p => p.Key, p => p.Value.Canonical());
        if ((before?.Version ?? 0) != expectedVersion)
        {
            Record(SetCheckpointVerb, task, actor, new { checkpoint = name, key = itemKey, expected_version = expectedVersion, found_version = before?.Version ?? 0 }, AuditEvent.Failed);
            return false;
        }

        var parts = new Dictionary<string, ProgressValue>(before?.Parts ?? new Dictionary<string, ProgressValue>(), StringComparer.Ordinal);
        foreach (var part in remove) parts.Remove(part);
        foreach (var (part, value) in set) parts[part] = value;
        if (parts.Count == 0) throw new InvalidOperationException($"The checkpoint '{name}' would be left with no part.");
        var moved = store.Advance(name, parts, expectedVersion, itemKey: itemKey, actor: actor.Display);
        Record(SetCheckpointVerb, task, actor, new { checkpoint = name, key = itemKey, from_version = before?.Version ?? 0, from = Parts(before?.Parts), to = Parts(parts), removed = remove.Order(StringComparer.Ordinal).ToArray() }, moved ? AuditEvent.Ok : AuditEvent.Failed);
        return moved;
    }

    /// <summary>
    /// The operator's answer for a step an earlier attempt left in doubt (plan 28a R25): it <paramref name="happened"/> (then <paramref name="resultJson"/> is its result, JSON, <c>null</c> for no value) or it did not; the step is then
    /// complete or failed, so the next attempt of the chain reuses the result or runs the step. With <paramref name="retry"/> a run of the task is queued as well. Audited as <c>runner.step.resolve</c> (the names of what was answered, never the result).
    /// Throws <see cref="ArgumentException"/> when the result is not allowed (too large, not JSON).
    /// </summary>
    public StepResolution ResolveStep(TaskRef task, string chain, string name, string stepKey, bool happened, string? resultJson, bool retry, RunnerActor actor)
    {
        var steps = new StepStore(State, new ProgressKey(task.Package, task.Channel, task.Task));
        bool resolved;
        try { resolved = steps.Get(chain, name, stepKey) is { State: StepState.InDoubt or StepState.Started } && steps.Resolve(chain, name, stepKey, happened, resultJson, null, actor.Display); }
        catch (Exception ex) when (ex is ArgumentException or StepResultTooLargeException or JsonException)
        {
            Record(ResolveStepVerb, task, actor, new { chain, step = name, key = stepKey, happened, reason = ex.Message }, AuditEvent.Failed);
            throw new ArgumentException(ex.Message, ex);
        }

        Guid? runId = null;
        if (resolved && retry)
        {
            var started = Translate(() => _scheduler.RunNow(task, new Dictionary<string, string>(), actor.Display));
            runId = started;
        }

        Record(ResolveStepVerb, task, actor, new { chain, step = name, key = stepKey, happened, retry, run_id = runId }, resolved ? AuditEvent.Ok : AuditEvent.Failed);
        return new StepResolution(resolved, runId, runId is not null);
    }

    /// <summary>
    /// Sends a dead letter again (plan 28a R25): its body becomes an inbox item of the same task (the letter's id is the item's id, so it is one item however often this is called), the letter is marked replayed and a run of the task is
    /// queued to take it. A letter that is not open is not replayed. Audited as <c>runner.deadletter.replay</c>.
    /// </summary>
    public DeadLetterReplay ReplayDeadLetter(TaskRef task, Guid id, RunnerActor actor)
    {
        var progress = new ProgressStore(State, new ProgressKey(task.Package, task.Channel, task.Task));
        if (progress.DeadLetters(DeadLetter.Open).FirstOrDefault(l => l.Id == id) is not { } letter)
        {
            Record(ReplayVerb, task, actor, new { dead_letter = id, reason = "not open" }, AuditEvent.Failed);
            return new DeadLetterReplay(false, null, false, false);
        }

        if (progress.InboxRecords(1000).All(i => i.Id != id))
        {
            Guid? body = null;
            if (letter.BodyPayload is { } original)
            {
                var payloads = new PayloadStore(State);
                using var read = payloads.OpenRead(original);
                using var writer = payloads.OpenWrite(new PayloadOptions("application/octet-stream", ProgressModule.Name, id.ToString("D"), "dead-letter-replay"));
                read.CopyTo(writer);
                writer.Complete();
                body = writer.Id;
            }

            progress.Receive(letter.Source, signatureOk: true, id, body);
        }

        progress.MarkDeadLetterReplayed(id);
        var queued = Triggers.TriggerWebhook(task);
        Record(ReplayVerb, task, actor, new { dead_letter = id, source = letter.Source, attempts = letter.Attempts, queued }, AuditEvent.Ok);
        return new DeadLetterReplay(true, id, queued, letter.BodyPayload is not null);
    }

    /// <summary>An operator decides a dead letter is not worth sending (plan 28a R25). False when it is not open. Audited as <c>runner.deadletter.discard</c>.</summary>
    public bool DiscardDeadLetter(TaskRef task, Guid id, RunnerActor actor)
    {
        var discarded = new ProgressStore(State, new ProgressKey(task.Package, task.Channel, task.Task)).DiscardDeadLetter(id);
        Record(DiscardVerb, task, actor, new { dead_letter = id }, discarded ? AuditEvent.Ok : AuditEvent.Failed);
        return discarded;
    }

    /// <summary>The task's position, pause and in-flight items.</summary>
    public TaskScheduleState ScheduleState(TaskRef task) => Translate(() => _scheduler.ScheduleStateOf(task));

    /// <summary>Notes that an actor was refused (the role was not enough): the call changed nothing.</summary>
    public void Refused(string verb, TaskRef task, RunnerActor actor, string reason) =>
        Record(verb, task, actor, new { reason }, AuditEvent.Refused);

    private static T Translate<T>(Func<T> act)
    {
        try { return act(); }
        catch (InvalidOperationException ex) { throw new UnknownTaskException(ex.Message, ex); }
    }

    private void Record(string verb, TaskRef task, RunnerActor actor, object? detail, string outcome = AuditEvent.Ok) =>
        _audit.Record(new AuditEvent("person", actor.Id, verb, outcome, ViaKind: actor.ViaKind, ViaId: actor.ViaId, TargetKind: TargetKind, TargetId: task.ToString(),
            Detail: detail is null ? null : JsonSerializer.Serialize(detail)));

    private sealed class NoExecutor : ITaskRunner
    {
        public Task<TaskRunResult> RunAsync(TaskRunRequest request, CancellationToken ct = default) =>
            throw new InvalidOperationException("This control only queues and reads; the running server executes tasks.");
    }
}
