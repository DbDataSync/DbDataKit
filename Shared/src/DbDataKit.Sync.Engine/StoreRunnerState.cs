using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.State;

namespace DbDataKit.Sync.Engine;

/// <summary>Enqueues the bulk loads a pass on <see cref="StoreRunnerState"/> asks for.</summary>
public interface IStoreBulkLoads
{
    Task EnqueueForInitialLoadAsync(string replicationName, string mappingName, string batchId, CancellationToken cancellationToken);

    Task<string> EnqueueSegmentsAsync(string replicationName, string mappingName, IReadOnlyList<BatchReloadSegment> segments, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IRunnerState"/> over Sync's state stores in one database, for a pass run with <see cref="RunExecutor"/> in the caller's own process, with no runner around it: the
/// Workspace's sample run of a replication (in a SQLite file of a temporary folder) and the engine's tests. The caller reads the runs, positions and logs from the stores afterwards.
/// A Runner's drain uses <c>ProtocolRunnerState</c>.
/// <para>
/// A bulk load the pass asks for (<see cref="RequestInitialLoad"/>, <see cref="RequestSegmentedLoad"/>) is enqueued by <c>bulkLoads</c>; a state made without it
/// throws when a pass asks for one.
/// </para>
/// </summary>
public sealed class StoreRunnerState(
    TaskRunStore taskRuns,
    WorkQueueStore workQueue,
    RunLockStore runLocks,
    ChangeWatermarkStore watermarks,
    VerificationResultStore verificationResults,
    LogWriter logs,
    BulkLoadBatchStore bulkLoadBatches,
    IStoreBulkLoads? bulkLoads = null) : IRunnerState
{
    private IStoreBulkLoads BulkLoads => bulkLoads ?? throw new InvalidOperationException(
        "This state was not expected to start a bulk load: it was made without one to enqueue it.");

    public void UpsertTask(string taskName, bool enabled) => taskRuns.UpsertTask(taskName, enabled);

    public bool HasOutstandingWork(string taskName, RunLane lane) => workQueue.HasOutstandingWork(taskName, lane);

    public bool IsCancelRequested(Guid runId) => workQueue.IsCancelRequested(runId);

    public WorkItem? TryClaimNext(string taskName, string workerId, RunLane lane) =>
        workQueue.TryClaimNext(taskName, workerId, lane);

    public bool TryAcquireLock(string taskName, RunKind runKind, string mappingName, Guid runId) =>
        runLocks.TryAcquire(taskName, runKind, mappingName, runId);

    public string? GetWatermark(string taskName, string mappingName, string sourceTable) =>
        watermarks.GetWatermark(taskName, mappingName, sourceTable);

    public MappingReadState? GetReadState(string taskName, string mappingName, string sourceTable) =>
        watermarks.GetReadState(taskName, mappingName, sourceTable);

    public void BeginRun(Guid runId, int? pid) => taskRuns.BeginRun(runId, pid);

    public void SetRunSegment(Guid runId, string label) => taskRuns.SetSegmentLabel(runId, label);

    /// <summary>
    /// Enqueues the load first and stores the pending position and the loading hold only once the load's work exists, as the drain does: a pass that loses
    /// the race for the mapping's load throws <see cref="WorkQueueCollisionException"/> and leaves the mapping's hold as it was, so no mapping is held for a
    /// batch that nothing will finish.
    /// </summary>
    public void RequestInitialLoad(
        string taskName, string mappingName, string sourceTable,
        string capturedPosition, DateTimeOffset? capturedPositionTimeUtc)
    {
        var batchId = Guid.NewGuid().ToString("N");

        BulkLoads.EnqueueForInitialLoadAsync(taskName, mappingName, batchId, CancellationToken.None)
            .GetAwaiter().GetResult();

        watermarks.SetPendingLoad(taskName, mappingName, sourceTable, capturedPosition, capturedPositionTimeUtc, batchId);
    }

    public string? RequestSegmentedLoad(string taskName, string mappingName, string segmentsJson)
    {
        if (workQueue.HasInFlightBulkLoad(taskName, mappingName))
            return null;

        var segments = SegmentSerializer.DeserializeMany(segmentsJson);
        return BulkLoads.EnqueueSegmentsAsync(taskName, mappingName, segments, CancellationToken.None)
            .GetAwaiter().GetResult();
    }

    public void MarkRunning(long workItemId) => workQueue.MarkRunning(workItemId);

    public void MarkDone(long workItemId) => workQueue.MarkDone(workItemId);

    public void MarkFailed(long workItemId) => workQueue.MarkFailed(workItemId);

    public void ReleaseClaim(long workItemId) => workQueue.ReleaseClaim(workItemId);

    public void ReleaseLock(string taskName, RunKind runKind, string mappingName) =>
        runLocks.Release(taskName, runKind, mappingName);

    public void CompleteRun(
        Guid runId, RunStatus status, long rowsRead, long rowsWritten, string? errorSummary,
        string? failureKind = null,
        RunTiming? timing = null,
        string? previousWatermark = null,
        string? newWatermark = null,
        string? errorDetail = null)
    {
        taskRuns.CompleteRun(
            runId, status, rowsRead, rowsWritten, errorSummary, failureKind, timing,
            previousWatermark, newWatermark, errorDetail);

        // A completed bulk load segment may be the last one of the batch a mapping's pending initial load waits on; which segment is last is not known in
        // advance, so every completed segment checks its batch.
        if (taskRuns.GetRunKindAndBatch(runId) is (RunKind.BulkLoad, { } batchId, _))
        {
            var batch = bulkLoadBatches.GetBatch(batchId);
            // a batch completed with failures promotes nothing: the mapping stays held for loading
            if (batch?.State == BulkLoadState.Completed)
                watermarks.PromotePendingLoad(batchId);
        }
    }

    public void SetWatermark(
        string taskName,
        string mappingName,
        string sourceTable,
        string watermark,
        DateTimeOffset? watermarkTimeUtc = null) =>
        watermarks.SetWatermark(taskName, mappingName, sourceTable, watermark, watermarkTimeUtc);

    public void SetReadIntent(string taskName, string mappingName, string sourceTable, ReadIntent intent) =>
        watermarks.SetReadIntent(taskName, mappingName, sourceTable, intent);

    public void SetReadHold(string taskName, string mappingName, string sourceTable, ReadHold hold) =>
        watermarks.SetReadHold(taskName, mappingName, sourceTable, hold);

    public void RecordVerificationResult(VerificationResultRecord result) => verificationResults.Record(result);

    public void Log(Guid runId, LogSeverity level, string message) => logs.Log(runId, level, message);

    public void Flush() => logs.Flush();
}
