using DbDataKit.Jobs.Api;
using DbDataKit.State;
using DbDataKit.State.Tracking;

namespace DbDataKit.Jobs;

/// <summary>Who a run is: its record, its attempt, the attempt chain it belongs to (a retry reuses the chain) and the task.</summary>
internal sealed record RunIdentity(Guid RunId, int Attempt, string Chain, TaskRef Task);

/// <summary>An inbox item as handed out: its body is a payload (<see cref="Body"/>), null for an empty one.</summary>
internal sealed record InboxTaken(Guid Id, string Source, bool SignatureOk, Guid? Body);

/// <summary>The write side of a streaming step: the stream the body fills, the call that commits the payload once the body returned normally, and the payload's id (read after the stream is disposed: a remote upload only learns it then).</summary>
internal sealed record StepStream(Stream Stream, Func<Guid> PayloadId, Action Complete);

/// <summary>
/// What a run needs from wherever the runner's state lives (plan 28b section 9). The DbDataKit.Jobs library's logic (recovery, units, typed progress, counts) sits above this interface and is the same for every implementation; the
/// in-process one (<see cref="InProcessRun"/>) calls the stores, and the protocol client (<see cref="GrpcRunBackend"/>, slice R03b) sends the messages of the same names.
/// </summary>
internal interface IRunBackend
{
    RunIdentity Identity { get; }

    /// <summary>Records that the run began.</summary>
    Task StartAsync(CancellationToken ct);

    // ---- progress (Start, Advance)
    Task<Checkpoint?> ReadCheckpointAsync(string name, string itemKey, CancellationToken ct);

    Task<(ProgressValue Value, long Version)?> ReadStateAsync(string name, string itemKey, CancellationToken ct);

    /// <summary>
    /// Writes the changed progress in one transaction, and with it the run's outcome when <paramref name="end"/> is given. False when a version moved (nothing is written, the run is not finished).
    /// </summary>
    Task<bool> CommitProgressAsync(IReadOnlyList<CheckpointWrite> checkpoints, IReadOnlyList<StateWrite> states, TaskEnd? end, CancellationToken ct);

    /// <summary>Records how the run ended, without progress.</summary>
    Task FinishAsync(TaskEnd end, CancellationToken ct);

    // ---- steps (BeginStep, CompleteStep)
    Task<StepBegin> BeginStepAsync(string name, string key, CancellationToken ct);

    Task<StepBegin.Run> RetakeStepAsync(string name, string key, CancellationToken ct);

    /// <summary>
    /// For an in-doubt streaming step: when the dead attempt left a complete payload owned by the step, takes the step over and completes it with that payload (plan 28b K14) and returns the payload's id; null when there
    /// is none (nothing is changed).
    /// </summary>
    Task<Guid?> AdoptStepPayloadAsync(string name, string key, CancellationToken ct);

    Task CompleteValueStepAsync(string name, string key, string resultJson, IReadOnlyDictionary<string, long>? counts, CancellationToken ct);

    Task CompleteStreamStepAsync(string name, string key, Guid payload, IReadOnlyDictionary<string, long>? counts, CancellationToken ct);

    Task FailStepAsync(string name, string key, string error, IReadOnlyDictionary<string, long>? counts, CancellationToken ct);

    Task<StepStream> OpenStepStreamAsync(StepBegin.Run run, string stepName, string key, string? mediaType, CancellationToken ct);

    // ---- units (BeginUnit, EndUnit)
    Task<UnitBegin> BeginUnitAsync(string name, string key, CancellationToken ct);

    Task CompleteUnitAsync(string name, string key, IReadOnlyDictionary<string, long>? counts, CancellationToken ct);

    Task FailUnitAsync(string name, string key, string error, IReadOnlyDictionary<string, long>? counts, CancellationToken ct);

    /// <summary>Records the unit skipped: not begun (the run stopped first), or begun and skipped by the job with <paramref name="reason"/>.</summary>
    Task SkipUnitAsync(string name, string key, string? reason, CancellationToken ct);

    // ---- files, inbox, dead letters (ClaimFile, TakeInbox, Reject)
    /// <summary>True when a file with this hash was already processed on the connection; otherwise the file is noted as seen.</summary>
    Task<bool> ClaimFileAsync(string connection, string path, long size, DateTimeOffset modified, string hash, CancellationToken ct);

    Task MarkFileProcessedAsync(string connection, string hash, string outcome, CancellationToken ct);

    Task<InboxTaken?> TakeInboxAsync(CancellationToken ct);

    /// <summary>The job finished with an item (the protocol's CompleteInbox). The in-process run has no completed state for an item, so it records nothing.</summary>
    Task CompleteInboxAsync(Guid id, CancellationToken ct);

    Task ReleaseInboxAsync(Guid id, CancellationToken ct);

    Task AddDeadLetterAsync(string source, string error, byte[] body, Guid id, CancellationToken ct);

    // ---- payloads, log
    IPayload GetPayload(Guid id);

    void Log(string level, string message, string? item = null);

    /// <summary>
    /// Keeps the detail of one of the run's failures with the run, under the detail's id, for an administrator of the runner (KeepFailure). False when the runner keeps no more for this run.
    /// Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    Task<bool> KeepFailureAsync(DbDataKit.Failures.FailureDetail detail, CancellationToken ct);

    /// <summary>The connection the run's channel binds a slot of another package to (SlotBinding), or null when it binds none.</summary>
    Task<string?> SlotBindingAsync(string package, string slot, CancellationToken ct);

    /// <summary>Starts a task of another package in the run's channel and waits for its end (StartTask).</summary>
    Task<StartedRun> StartTaskAsync(string package, string task, IReadOnlyDictionary<string, string> inputs, CancellationToken ct);

    /// <summary>Why the runner would refuse <see cref="StartTaskAsync"/> with the same arguments now, or null when it would start it (CheckStart). Nothing is started.</summary>
    Task<string?> StartRefusalAsync(string package, string task, IReadOnlyDictionary<string, string> inputs, CancellationToken ct);

    // ---- engine work (EnqueueWork, ClaimWork, StartWork, FinishWork, ReleaseWork, IsCancelRequested, WorkState; plan 28c E11): the owner's queue, for the run's own owner only
    Task<Guid> EnqueueWorkAsync(string kind, string subject, string part, string resource, string lane, string? payload, CancellationToken ct);

    Task<RunnerWorkItem?> ClaimWorkAsync(string? lane, CancellationToken ct);

    Task<bool> StartWorkAsync(long id, CancellationToken ct);

    Task<bool> FinishWorkAsync(long id, WorkFinish outcome, CancellationToken ct);

    Task<bool> ReleaseWorkAsync(long id, CancellationToken ct);

    Task<bool> IsWorkCancelRequestedAsync(Guid itemRunId, CancellationToken ct);

    Task<WorkSnapshot> WorkStateAsync(IReadOnlyList<string> kinds, CancellationToken ct);

    // ---- Build's tracking copy (TrackingState, TrackingWrite, TrackingTail, TrackingRead, TrackingUnsettled, TrackingDivergence, TrackingSnapshot; plan 28c E16): the runner's build_tracking module, for the connections the run holds

    Task<TrackingCopyState> TrackingStateAsync(string identity, string stream, CancellationToken ct);

    Task<bool> TrackingWriteAsync(string identity, string stream, IReadOnlyList<TrackingRow> rows, bool advance, long expectedVersion, CancellationToken ct);

    Task<IReadOnlyList<TrackingPosition>> TrackingTailAsync(string identity, string stream, int count, CancellationToken ct);

    Task<IReadOnlyList<TrackingRow>> TrackingReadAsync(string identity, string stream, TrackingPosition? after, int limit, CancellationToken ct);

    Task<IReadOnlyList<(string Key, string Hash)>> TrackingUnsettledAsync(string identity, string stream, int limit, CancellationToken ct);

    Task<TrackingDivergence> TrackingDivergenceAsync(string identity, string stream, string reason, TrackingPosition? common, TrackingPosition? primaryHigh, TrackingPosition? copyHigh, CancellationToken ct);

    Task<int> TrackingSnapshotAsync(string identity, string table, IReadOnlyList<TrackingRow> rows, CancellationToken ct);

    // ---- data quality results (QualityBaseline, QualityStatus, QualityRecord, QualityBlocks; plan 35 I3): the runner's quality module, each result under the run's id

    Task<decimal?> QualityBaselineAsync(string dataset, string checkId, CancellationToken ct);

    Task<CheckStatusRow?> QualityStatusAsync(string dataset, string checkId, CancellationToken ct);

    Task<CheckStatusRow> QualityRecordAsync(CheckResultRecord result, CancellationToken ct);

    Task<IReadOnlyList<CheckStatusRow>> QualityBlocksAsync(CancellationToken ct);

    // ---- the answer a person waits for (Answer): held by the runner in memory for the console that started the run, never stored
    Task AnswerAsync(string json, CancellationToken ct);

    // ---- agents (ReadDefinition, OpenConnection with model/1, ModelChat, RecordEvaluation): the definitions the run was given and their models
    IRunAgents Agents { get; }

    // ---- one-way (the protocol batches them): counts, the status line, lineage
    void Count(string name, long n);

    void Status(string text);

    void Lineage(IReadOnlyList<string> reads, IReadOnlyList<string> writes);
}
