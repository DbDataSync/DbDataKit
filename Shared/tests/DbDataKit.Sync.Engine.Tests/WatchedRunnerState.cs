using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.State;

namespace DbDataKit.Sync.Engine.Tests;

/// <summary>
/// A runner's state that hands every call to another and tells the test when a worker's change lane has found nothing to do: the first time it asks whether
/// work is outstanding and the answer is no, the worker is about to wait out its interval, so work the test enqueues from then on can only be claimed by that wait.
/// </summary>
internal sealed class WatchedRunnerState(IRunnerState inner) : IRunnerState
{
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when the change lane has first found its queue empty.</summary>
    public Task ChangeLaneIdle => _idle.Task;

    public bool HasOutstandingWork(string taskName, RunLane lane)
    {
        var outstanding = inner.HasOutstandingWork(taskName, lane);
        if (!outstanding && lane == RunLane.ChangeProcessing) _idle.TrySetResult();
        return outstanding;
    }

    public void UpsertTask(string taskName, bool enabled) => inner.UpsertTask(taskName, enabled);

    public bool IsCancelRequested(Guid runId) => inner.IsCancelRequested(runId);

    public WorkItem? TryClaimNext(string taskName, string workerId, RunLane lane) => inner.TryClaimNext(taskName, workerId, lane);

    public bool TryAcquireLock(string taskName, RunKind runKind, string mappingName, Guid runId) => inner.TryAcquireLock(taskName, runKind, mappingName, runId);

    public string? GetWatermark(string taskName, string mappingName, string sourceTable) => inner.GetWatermark(taskName, mappingName, sourceTable);

    public MappingReadState? GetReadState(string taskName, string mappingName, string sourceTable) => inner.GetReadState(taskName, mappingName, sourceTable);

    public void BeginRun(Guid runId, int? pid) => inner.BeginRun(runId, pid);

    public void SetRunSegment(Guid runId, string label) => inner.SetRunSegment(runId, label);

    public void RequestInitialLoad(string taskName, string mappingName, string sourceTable, string capturedPosition, DateTimeOffset? capturedPositionTimeUtc) =>
        inner.RequestInitialLoad(taskName, mappingName, sourceTable, capturedPosition, capturedPositionTimeUtc);

    public string? RequestSegmentedLoad(string taskName, string mappingName, string segmentsJson) => inner.RequestSegmentedLoad(taskName, mappingName, segmentsJson);

    public void MarkRunning(long workItemId) => inner.MarkRunning(workItemId);

    public void MarkDone(long workItemId) => inner.MarkDone(workItemId);

    public void MarkFailed(long workItemId) => inner.MarkFailed(workItemId);

    public void ReleaseClaim(long workItemId) => inner.ReleaseClaim(workItemId);

    public void ReleaseLock(string taskName, RunKind runKind, string mappingName) => inner.ReleaseLock(taskName, runKind, mappingName);

    public void CompleteRun(Guid runId, RunStatus status, long rowsRead, long rowsWritten, string? errorSummary, string? failureKind = null, RunTiming? timing = null,
        string? previousWatermark = null, string? newWatermark = null, string? errorDetail = null) =>
        inner.CompleteRun(runId, status, rowsRead, rowsWritten, errorSummary, failureKind, timing, previousWatermark, newWatermark, errorDetail);

    public void SetWatermark(string taskName, string mappingName, string sourceTable, string watermark, DateTimeOffset? watermarkTimeUtc = null) =>
        inner.SetWatermark(taskName, mappingName, sourceTable, watermark, watermarkTimeUtc);

    public void SetReadIntent(string taskName, string mappingName, string sourceTable, ReadIntent intent) => inner.SetReadIntent(taskName, mappingName, sourceTable, intent);

    public void SetReadHold(string taskName, string mappingName, string sourceTable, ReadHold hold) => inner.SetReadHold(taskName, mappingName, sourceTable, hold);

    public void RecordVerificationResult(VerificationResultRecord result) => inner.RecordVerificationResult(result);

    public void Log(Guid runId, LogSeverity level, string message) => inner.Log(runId, level, message);

    public void Flush() => inner.Flush();
}
