using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.State;

namespace DbDataKit.Sync.Engine.Tests;

/// <summary>
/// The bulk loads a <see cref="StoreRunnerState"/> enqueues when a pass asks for one: a <c>BulkLoadBatches</c> row and one <c>WorkQueue</c> row per segment, so
/// the same worker call that drains the Primary lane picks the segments up on its own lane and moves the rows. The mapping's <c>DefaultSegmenting</c> divides an
/// initial load (none means one full segment). No row estimate is made: it needs a live connection and only informs the person watching
/// (<c>BulkLoadBatchStore.CreateBatch</c> takes none).
/// </summary>
internal sealed class RealInitialLoadEnqueuer(
    ConfigRepository configRepository, WorkQueueStore workQueueStore, BulkLoadBatchStore batchStore) : IStoreBulkLoads
{
    public Task EnqueueForInitialLoadAsync(
        string replicationName, string mappingName, string batchId, CancellationToken cancellationToken)
    {
        var mapping = configRepository.LoadTableMapping(replicationName, mappingName);

        IReadOnlyList<BatchReloadSegment> segments = mapping.DefaultSegmenting.Count == 0
            ? [new FullSegment()]
            : mapping.DefaultSegmenting;

        batchStore.CreateBatch(batchId, replicationName, mappingName, segments.Count, estimatedRows: null, estimateCaveat: null);

        // EnqueueOrThrow: a load already enqueuing this mapping's segments (a reload racing this one) is another request, so a
        // collision is refused rather than joined to it.
        try
        {
            foreach (var segment in segments)
            {
                workQueueStore.EnqueueOrThrow(
                    replicationName, RunKind.BulkLoad, mappingName, segment.Describe(),
                    SegmentSerializer.Serialize(segment), WorkItemKinds.FromConfig, batchId);
            }
        }
        catch (WorkQueueCollisionException)
        {
            // a losing attempt leaves no batch behind
            batchStore.DeleteBatch(batchId);
            throw;
        }

        return Task.CompletedTask;
    }

    public Task<string> EnqueueSegmentsAsync(
        string replicationName, string mappingName, IReadOnlyList<BatchReloadSegment> segments,
        CancellationToken cancellationToken)
    {
        var batchId = Guid.NewGuid().ToString("N");
        batchStore.CreateBatch(batchId, replicationName, mappingName, segments.Count, estimatedRows: null, estimateCaveat: null);
        foreach (var segment in segments)
            workQueueStore.Enqueue(
                replicationName, RunKind.BulkLoad, mappingName, segment.Describe(),
                SegmentSerializer.Serialize(segment), WorkItemKinds.FromConfig, batchId);
        return Task.FromResult(batchId);
    }
}
