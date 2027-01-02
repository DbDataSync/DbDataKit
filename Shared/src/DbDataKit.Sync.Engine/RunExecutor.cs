using DbDataKit.Sync.Packaging;
using System.Runtime.ExceptionServices;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data.Common;
using System.Diagnostics;
using System.Threading.Channels;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Drivers.MsSql;
using DbDataKit.Sync.Drivers.Postgres;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.Scripting;
using DbDataKit.Sync.Scripting.Abstractions;
using DbDataKit.Sync.State;
using DbDataKit.Sync.Verification;
using DbDataKit.Sync.Core.Sql;

namespace DbDataKit.Sync.Engine;

/// <summary>
/// The read -> stage -> apply -> watermark-update pipeline,
/// driven by a durable work queue rather than a fixed, up-front list of mappings. One process (spawned by
/// the Runner) claims and drains a replication's pending WorkQueue items
/// with bounded internal concurrency, rather than one process being spawned per triggered run: a
/// replication can have hundreds of table mappings, and bulk loads for many of them can be queued
/// continuously, so a fixed-collection fan-out (Parallel.ForEach/Task.WhenAll over an enumerated list)
/// doesn't fit — new work keeps arriving while the queue is being drained.
/// <para>
/// Each table mapping's own entry of work (a Primary pass, or one segment of a BulkLoad) is independent
/// — its own RunId, its own (TaskName, RunKind, MappingName) lock, its own TaskRuns row — not one
/// shared run/lock/row for the whole replication. This is what lets one slow or locked mapping stop
/// blocking every other mapping.
/// </para>
/// </summary>
public sealed class RunExecutor(
    ConfigRepository configRepository,
    DriverRegistry driverRegistry,
    SecretStore secretStore,
    /// <summary>Lets <see cref="OpenAsync"/> auto-seed a built-in driver's library the same
    /// way <c>DriverConnectionFactory</c> (<c>DbDataKit.Sync.Scripting</c>) does for its own connections —
    /// see <see cref="BuiltInDriverLibraries"/>'s own doc comment for why this process needs its own
    /// copy of that check rather than assuming the API already ran it.</summary>
    LibraryRegistry libraryRegistry,
    string repoRoot,
    IRunnerState state,
    /// <summary>How the one config write a run can make — its provisioning report — reaches
    /// the process that owns the repository. Never a <see cref="ConfigRepository"/> write of its own:
    /// this process reads config and reports to the owner, for the reason it does the same with
    /// state.</summary>
    IRunnerConfig runnerConfig,
    ScriptHost scriptHost,
    /// <summary>Not opened — this process never touches the state file. It is here because
    /// a verification result is written beside it, which is the one directory every process in a
    /// deployment already agrees on.</summary>
    string stateDbPath,
    /// <summary>Keeps a failed pass's exception with the run (the job's <c>Run.KeepFailure</c>): the Runner keeps its detail and writes it
    /// to its log with the id the pass's record names. Null where no run keeps failures.</summary>
    Func<Exception, string, DbDataKit.Jobs.Api.KeptFailure>? keepFailure = null,
    /// <summary>The most rows a pass stages and writes, over all its segments (a trial run's limit); the read stops once the pass has them. Null: no limit.</summary>
    long? rowLimit = null)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);


    /// <summary>
    /// When this worker last did something that counts as finding changes — a pass that read at
    /// least one row. Written by consumers on any thread, read by the producer, so it is a tick count
    /// swapped atomically rather than a <see cref="DateTimeOffset"/> field.
    /// </summary>
    private long _lastProductiveTicks = DateTimeOffset.UtcNow.UtcTicks;

    private void MarkProductive() =>
        Interlocked.Exchange(ref _lastProductiveTicks, DateTimeOffset.UtcNow.UtcTicks);

    private TimeSpan IdleFor() =>
        DateTimeOffset.UtcNow - new DateTimeOffset(Interlocked.Read(ref _lastProductiveTicks), TimeSpan.Zero);

    /// <summary>
    /// Claims and processes this replication's pending WorkQueue items until the queue is drained,
    /// running <b>two independent lanes</b> — <see cref="RunLane.ChangeProcessing"/>
    /// (<c>RunKind.Primary</c>) and <see cref="RunLane.BulkLoad"/> (<c>RunKind.BulkLoad</c> +
    /// <c>RunKind.Verification</c>) — each with its own bounded channel and its own pool of consumers,
    /// sized by <paramref name="lanes"/>. A long-running reload in one lane can never occupy a slot the
    /// other lane needs. Per-item outcomes live in TaskRuns/WorkQueue, not this method's return value —
    /// the process exit code only distinguishes "the worker ran and drained cleanly" from "the worker
    /// itself failed to start".
    /// <para>
    /// The change-processing lane owns the process lifetime — it runs today's continuous idle-timeout
    /// / periodic-drain logic. The bulk load lane rides the process: under a continuous replication it
    /// keeps polling for reloads rather than exiting on its own, and winds down only once the
    /// change-processing lane has (its producer's <c>finally</c> cancels <c>winddown</c>). That is
    /// what keeps a bulk load enqueued mid-life from sitting unclaimed until the worker respawns.
    /// </para>
    /// </summary>
    public async Task<ExitCode> ExecuteWorkerAsync(string taskName, WorkerLanes lanes, CancellationToken cancellationToken)
    {
        ReplicationTaskConfig task;
        try
        {
            task = configRepository.LoadReplicationTask(taskName);
        }
        catch (FileNotFoundException ex)
        {
            Console.Error.WriteLine($"Config error: {ex.Message}");
            return ExitCode.ConfigError;
        }

        state.UpsertTask(task.Name, task.Enabled);

        var workerId = Guid.NewGuid().ToString("N");
        using var winddown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        async Task ChangeLane()
        {
            try
            {
                await RunLaneAsync(
                    taskName, task.Scheduling, RunLane.ChangeProcessing, lanes.ChangeProcessing,
                    workerId, winddown: cancellationToken, hardStop: cancellationToken);
            }
            finally
            {
                // The process's lifetime is the change lane's. Whether it drained cleanly or crashed,
                // the bulk load lane — which otherwise rides a continuous replication's process
                // forever — is now free to do its last drain and stop.
                winddown.Cancel();
            }
        }

        var change = ChangeLane();
        var bulkLoad = RunLaneAsync(
            taskName, task.Scheduling, RunLane.BulkLoad, lanes.BulkLoad,
            workerId, winddown: winddown.Token, hardStop: cancellationToken);

        // WhenAll waits for both even if one faults, so a lane failing still lets the other finish
        // recording what it was mid-way through — the journal-vs-lost-work line the single-lane
        // version drew for producer-vs-consumers, now drawn between the lanes too. Awaited (not
        // .Wait()ed) so cancellation surfaces as OperationCanceledException, which is exactly what
        // Program.cs and the tests expect on Ctrl+C.
        ExceptionDispatchInfo? failure = null;
        try
        {
            await Task.WhenAll(change, bulkLoad);
        }
        catch (Exception ex)
        {
            failure = ExceptionDispatchInfo.Capture(ex);
        }

        state.Flush();
        failure?.Throw();

        return ExitCode.Success;
    }

    /// <summary>
    /// Runs one item that something else planned and claimed (plan 28c E03): the runner's drain plans a pass per mapping itself and runs each as an entry of its run, so there is no queue to claim from and no lane to
    /// feed. The outcome is recorded through <see cref="IRunnerState"/> exactly as for a claimed item (the state's <c>CompleteRun</c> says how it ended); only the claiming loop above is not used.
    /// </summary>
    public Task RunPlannedItemAsync(WorkItem item, CancellationToken cancellationToken) =>
        ProcessWorkItemAsync(item, cancellationToken);

    /// <summary>One lane: its own bounded channel, one producer claiming only that lane's
    /// <see cref="RunKind"/>s, and <paramref name="degreeOfParallelism"/> consumers. Mirrors what
    /// <see cref="ExecuteWorkerAsync"/> used to do for the whole worker — await the producer (capturing
    /// its failure), then await every consumer so nothing in flight is lost, then rethrow.</summary>
    private async Task RunLaneAsync(
        string taskName, SchedulingConfig scheduling, RunLane lane, int degreeOfParallelism,
        string workerId, CancellationToken winddown, CancellationToken hardStop)
    {
        var channel = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(Math.Max(1, degreeOfParallelism) * 2)
        {
            SingleWriter = true,
            SingleReader = degreeOfParallelism == 1,
        });

        // What this lane has claimed and not yet finished — see ProduceAsync's wind-down check.
        var inFlight = new LaneInFlight();
        var producer = ProduceAsync(taskName, scheduling, lane, workerId, channel.Writer, inFlight, winddown, hardStop);
        var consumers = Enumerable.Range(0, Math.Max(1, degreeOfParallelism))
            .Select(_ => ConsumeAsync(channel.Reader, inFlight, hardStop))
            .ToArray();

        ExceptionDispatchInfo? producerFailure = null;
        try
        {
            await producer;
        }
        catch (Exception ex)
        {
            producerFailure = ExceptionDispatchInfo.Capture(ex);
        }

        await Task.WhenAll(consumers);
        producerFailure?.Throw();
    }

    /// <summary>Empty polls (queue observed to have no outstanding work) required before a
    /// <see cref="ScheduleMode.Periodic"/> worker actually exits. Without this grace period, a worker
    /// that happens to finish draining at almost exactly the moment
    /// ProcessSupervisor.EnsureWorkerRunning is called (it no-ops if a tracked process is still alive,
    /// cheaper than always spawning fresh) can exit a moment before claiming newly-enqueued work — and
    /// nothing else re-triggers a worker for a one-off manual trigger that didn't come from
    /// SchedulerService's own due-ness check. This narrows that race to needing an enqueue to land
    /// during this specific window, rather than eliminating it structurally — a full fix (e.g. a worker
    /// heartbeat EnsureWorkerRunning can check against, not just OS process liveness) is real
    /// follow-on work, not built here.
    /// <para>
    /// A <see cref="ScheduleMode.Continuous"/> worker uses the idle timeout instead, which subsumes
    /// this: it is measured in tens of seconds rather than in polls.
    /// </para>
    /// </summary>
    private const int EmptyPollsBeforeExit = 5;

    /// <summary>Claims the next available item for one lane in a loop, feeding it to that lane's
    /// bounded channel (which applies backpressure once consumers fall behind), until the lane has
    /// nothing left to do.
    /// <para>
    /// The <b>change-processing lane</b> exits on today's rules: a periodic worker after
    /// <see cref="EmptyPollsBeforeExit"/> empty polls, a continuous one once it has gone a whole idle
    /// timeout without a <c>Primary</c> pass reading anything.
    /// </para>
    /// <para>
    /// The <b>bulk load lane</b> follows the change lane. Under a periodic replication it drains and
    /// exits the same way. Under a continuous one it never exits on its own — an empty bulk load queue
    /// is the normal state and the process is staying up for the change lane anyway — so it keeps
    /// polling until <paramref name="winddown"/> is cancelled (the change lane's producer finished),
    /// then does one last drain and stops. Without that, a bulk load enqueued while the worker is alive
    /// would sit unclaimed until the worker respawned.
    /// </para></summary>
    private async Task ProduceAsync(
        string taskName, SchedulingConfig scheduling, RunLane lane, string workerId,
        ChannelWriter<WorkItem> writer, LaneInFlight inFlight, CancellationToken winddown, CancellationToken hardStop)
    {
        var runsContinuously = scheduling.Mode == ScheduleMode.Continuous;
        // The bulk load lane rides the process under either schedule mode. A periodic worker used to let
        // it exit after a few empty polls, which is before a long Primary pass has queued the segments of
        // a segmented load — they would sit until the next scheduled tick.
        var ridesTheProcess = lane == RunLane.BulkLoad;
        var consecutiveEmptyPolls = 0;
        try
        {
            while (!hardStop.IsCancellationRequested)
            {
                var item = state.TryClaimNext(taskName, workerId, lane);
                if (item is not null)
                {
                    consecutiveEmptyPolls = 0;
                    inFlight.Started();
                    await writer.WriteAsync(item, hardStop);
                    continue;
                }

                // The bulk load lane winds down with the process. Checked here — after one last claim
                // sweep, before anything that could wait — so a Running row we do not own (an orphan
                // the reconciler will release, or the other lane's item) cannot keep this lane alive
                // past the change lane's own exit.
                //
                // Not while this lane still has work of its own in hand, though: the segments of one
                // mapping run one after another, so the next is not claimable until the running one
                // finishes, and leaving now would strand it. Only this lane's own claims
                // count, so an orphan somebody else left Running still cannot hold the lane open.
                if (ridesTheProcess && winddown.IsCancellationRequested && inFlight.Count == 0)
                    break;

                if (state.HasOutstandingWork(taskName, lane))
                {
                    // Consumers are still busy. Poll quickly — this is not idleness, it is waiting for
                    // a colleague.
                    consecutiveEmptyPolls = 0;
                    await Task.Delay(PollInterval, hardStop);
                    continue;
                }

                if (ridesTheProcess)
                {
                    // Nothing to reload right now, and the change lane has not wound down — stay with
                    // the process, which is up for that lane.
                    await Task.Delay(PollInterval, hardStop);
                    continue;
                }

                if (!runsContinuously)
                {
                    if (++consecutiveEmptyPolls >= EmptyPollsBeforeExit)
                        break;
                    await Task.Delay(PollInterval, hardStop);
                    continue;
                }

                // Continuous change-processing lane: an empty queue is the normal state between
                // passes, not a reason to go. It leaves only once it has gone a whole idle timeout
                // without a Primary pass reading anything — under a live load that never arrives, so
                // the process stays up instead of being respawned several times a minute.
                if (IdleFor() >= scheduling.IdleTimeout)
                    break;

                await WaitForWorkAsync(taskName, lane, scheduling.Frequency, hardStop);
            }
        }
        finally
        {
            writer.Complete();
        }
    }

    /// <summary>
    /// Waits out one interval between passes, and stops early the moment there is something to claim
    /// in this lane.
    /// <para>
    /// The interval is the configured frequency because that is when the next pass is due; sleeping
    /// straight through it would be right if nothing else could enqueue work, and something can — a
    /// person pressing Run Now. A manual trigger no-ops
    /// <c>ProcessSupervisor.EnsureWorkerRunning</c> while this process is alive, so if this slept the
    /// full minute, so would they.
    /// </para>
    /// </summary>
    private async Task WaitForWorkAsync(string taskName, RunLane lane, TimeSpan interval, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + interval;
        while (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            await Task.Delay(remaining < PollInterval ? remaining : PollInterval, cancellationToken);
            // Nothing is in flight at this point — the queue was empty when we got here — so anything
            // outstanding is something to claim.
            if (state.HasOutstandingWork(taskName, lane))
                return;
        }
    }

    private async Task ConsumeAsync(ChannelReader<WorkItem> reader, LaneInFlight inFlight, CancellationToken cancellationToken)
    {
        await foreach (var item in reader.ReadAllAsync(cancellationToken))
        {
            try
            {
                await ProcessWorkItemAsync(item, cancellationToken);
            }
            catch (StateOwnerUnavailableException)
            {
                // Stop taking work rather than starting what cannot be recorded. Whatever is still
                // buffered stays claimed; the API releases it when it finds this process gone.
                return;
            }
            finally
            {
                inFlight.Finished();
            }
        }
    }

    /// <summary>How many items one lane has claimed and not finished.</summary>
    private sealed class LaneInFlight
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Started() => Interlocked.Increment(ref _count);
        public void Finished() => Interlocked.Decrement(ref _count);
    }

    private async Task ProcessWorkItemAsync(WorkItem item, CancellationToken workerToken)
    {
        // This item's own token: the worker's, plus the operator asking this one run to stop. Shadows the
        // worker's under the name everything below already uses, so a cancel reaches every reader,
        // staging provider and writer the pass is in the middle of — and only this item's.
        using var itemCancellation = CancellationTokenSource.CreateLinkedTokenSource(workerToken);
        var cancellationToken = itemCancellation.Token;
        var operatorCancelled = false;
        using var watcherStop = new CancellationTokenSource();
        Task? watcher = null;

        if (!state.TryAcquireLock(item.TaskName, item.RunKind, item.MappingName, item.RunId))
        {
            // Lost the real RunLocks race despite the queue's own NOT EXISTS pre-filter (rare) — give
            // the claim back so a later poll retries it, rather than recording a spurious failure.
            state.ReleaseClaim(item.Id);
            return;
        }

        state.MarkRunning(item.Id);
        state.BeginRun(item.RunId, Environment.ProcessId);
        watcher = WatchForCancelAsync(item, itemCancellation, () => operatorCancelled = true, watcherStop.Token);
        var scope = item.SegmentLabel == WorkQueueStore.NoSegment ? "" : $", segment {item.SegmentLabel}";
        Log(item.RunId, LogSeverity.Info, $"Run started for mapping '{item.MappingName}' ({item.RunKind}{scope}).");

        try
        {
            var task = configRepository.LoadReplicationTask(item.TaskName);
            var mapping = configRepository.LoadTableMapping(item.TaskName, item.MappingName);
            if (mapping.Sources.Count == 0 || mapping.Targets.Count == 0)
                throw new ConfigValidationException(
                    $"Table mapping '{mapping.Name}' has {mapping.Sources.Count} source(s) and " +
                    $"{mapping.Targets.Count} target(s); a mapping is run with one or more sources and one or more targets.");

            long rowsRead;
            long rowsWritten;
            // A verification run reads both sides and writes nothing, so the reader/staging/writer
            // stages this traces do not exist for it. Null rather than zeros: it was not measured.
            RunTiming? timing = null;
            // Null for anything that did not advance a durable position — a Verification, a BulkLoad,
            // or a pass that found nothing new. See WatermarkChange.
            WatermarkChange? watermark = null;
            if (item.RunKind == RunKind.Verification)
                (rowsRead, rowsWritten) = await RunVerificationAsync(task, mapping, item, cancellationToken);
            else
                (rowsRead, rowsWritten, timing, watermark) =
                    await RunMappingAsync(task, mapping, item, cancellationToken);

            Log(item.RunId, LogSeverity.Info, item.RunKind == RunKind.Verification
                ? $"Verification finished: {rowsRead} group(s) compared."
                : $"Run succeeded: {rowsRead} row(s) read, {rowsWritten} row(s) written.");
            // Flush before CompleteRun, not after: one worker process now handles many runs over its
            // lifetime, so a run's TaskRuns row can go terminal (and RunMonitorService stop watching
            // it) long before the process itself exits — unlike the old one-run-per-process model,
            // where a single end-of-process Flush() was always guaranteed to happen first. Log lines
            // must be durable before the status that makes a poller stop looking for them.
            state.Flush();
            state.CompleteRun(
                item.RunId, RunStatus.Succeeded, rowsRead, rowsWritten, errorSummary: null, timing: timing,
                previousWatermark: watermark?.Previous, newWatermark: watermark?.New);
            state.MarkDone(item.Id);

            // Idle is "looked for changes and found none", not "the queue is empty" — the queue is
            // empty for a moment after every single pass, which is why the worker used to exit
            // straight through a live load. A pass that read nothing leaves the clock running.
            //
            // Only a Primary pass counts: the idle timeout is the *change-processing* lane's, and a
            // bulk load or a verification reading rows says nothing about whether incremental changes
            // are still arriving. A continuous worker held up purely by bulk loads running is exactly
            // the coupling this avoids.
            if (rowsRead > 0 && item.RunKind == RunKind.Primary)
                MarkProductive();
        }
        // After an operator asked this run to stop, whatever the interrupted work throws (a cancelled
        // command surfaces as a provider-specific exception as often as an OperationCanceledException)
        // is the cancellation, not a failure. The work item is closed as Failed — it did not complete —
        // with the run itself recorded Cancelled.
        catch (Exception ex) when (operatorCancelled && ex is not StateOwnerUnavailableException)
        {
            Log(item.RunId, LogSeverity.Warning, "Run cancelled by user request.");
            state.Flush();
            state.CompleteRun(item.RunId, RunStatus.Cancelled, 0, 0, "Cancelled by user request.");
            state.MarkFailed(item.Id);
        }
        catch (Exception ex) when (ex is FileNotFoundException or ConfigValidationException)
        {
            Log(item.RunId, LogSeverity.Error, $"Config error: {ex.Message}");
            state.Flush();
            state.CompleteRun(item.RunId, RunStatus.Failed, 0, 0, ex.Message, errorDetail: ex.ToString());
            state.MarkFailed(item.Id);
        }
        catch (SourceMismatchException ex)
        {
            // recovery: the run ends failed with the message that names the source and what it lacks, and the worker goes on with its other items
            Log(item.RunId, LogSeverity.Error, ex.Message);
            state.Flush();
            state.CompleteRun(item.RunId, RunStatus.Failed, 0, 0, ex.Message, errorDetail: ex.ToString());
            state.MarkFailed(item.Id);
        }
        catch (PositionExpiredException ex)
        {
            // A failure with a known fix, so it is recorded as one. The status stays Failed — the pass
            // did not happen, and a separate status would have dropped it out of every "how many
            // failed" count — and FailureKind is what lets the Runs tab offer the reload instead of
            // leaving an operator to work out that a reload is what this needs.
            Log(item.RunId, LogSeverity.Error, ex.Message);
            state.Flush();
            state.CompleteRun(
                item.RunId, RunStatus.Failed, 0, 0, ex.Message, RunFailureKinds.PositionExpired,
                errorDetail: ex.ToString());
            state.MarkFailed(item.Id);
        }
        catch (MetadataNotCachedException ex)
        {
            // A missing column cache, on the same footing as PositionExpiredException just above: a
            // known cause with a known fix (Refresh metadata, not a reload), so it gets its own
            // FailureKind rather than falling into the generic catch below and reading like a mystery.
            Log(item.RunId, LogSeverity.Error, ex.Message);
            state.Flush();
            state.CompleteRun(
                item.RunId, RunStatus.Failed, 0, 0, ex.Message, RunFailureKinds.MetadataNotCached,
                errorDetail: ex.ToString());
            state.MarkFailed(item.Id);
        }
        catch (TargetTableMissingException ex)
        {
            Log(item.RunId, LogSeverity.Error, ex.Message);
            state.Flush();
            state.CompleteRun(
                item.RunId, RunStatus.Failed, 0, 0, ex.Message, RunFailureKinds.TargetTableMissing,
                errorDetail: ex.ToString());
            state.MarkFailed(item.Id);
        }
        catch (ConnectivityException ex)
        {
            var shown = WithFailureId(ex.Message, ex, item);   // already the classified text, with the connection's name
            Log(item.RunId, LogSeverity.Error, $"Run failed: {shown}");
            state.Flush();
            state.CompleteRun(item.RunId, RunStatus.Failed, 0, 0, shown, errorDetail: DriverFailures.Detail(ex));
            state.MarkFailed(item.Id);
        }
        catch (Exception ex) when (ex is WorkQueueCollisionException or MappingLoadingException)
        {
            // A pass that lost the initial-load race did nothing wrong and leaves nothing to fix: an
            // initial load for this mapping is already in flight (requested by another pass of the same
            // mapping, or by an operator's reload), and the mapping's next ordinary pass runs once it
            // completes. Recorded as a Succeeded pass that moved nothing — the same shape as the pass
            // that wins the race, which also reads and writes nothing and ends Succeeded after asking
            // for the load — with the reason in the summary, so Monitoring, notifications and the
            // failure counts see no failure. An earlier version recorded these as Failed with the kinds
            // ConcurrentLoadInProgress / MappingStillLoading (kept in RunFailureKinds: old rows carry them).
            var reason = ex is WorkQueueCollisionException
                ? $"Not run: an initial load for mapping '{item.MappingName}' is already in progress, requested by another pass or a reload."
                : $"Not run: mapping '{item.MappingName}' is still loading — an initial load is in flight and its watermark is not durable yet.";
            Log(item.RunId, LogSeverity.Info, $"{reason} Nothing to do; the mapping's next pass runs once the load completes.");
            state.Flush();
            state.CompleteRun(item.RunId, RunStatus.Succeeded, 0, 0, errorSummary: reason);
            state.MarkDone(item.Id);
        }
        // Deliberately not caught: the owner being gone is not this item failing. Recording it as
        // Failed would be this process asserting an outcome it is in no position to observe — and it
        // is the one exception that must reach ConsumeAsync, which stops rather than starting more.
        catch (Exception ex) when (ex is not StateOwnerUnavailableException)
        {
            var shown = WithFailureId(DriverFailures.Describe(ex), ex, item);
            Log(item.RunId, LogSeverity.Error, $"Run failed: {shown}");
            state.Flush();
            state.CompleteRun(item.RunId, RunStatus.Failed, 0, 0, shown, errorDetail: DriverFailures.Detail(ex));
            state.MarkFailed(item.Id);
        }
        finally
        {
            watcherStop.Cancel();
            if (watcher is not null)
                await watcher.ConfigureAwait(false);
            state.ReleaseLock(item.TaskName, item.RunKind, item.MappingName);
        }
    }

    /// <summary>
    /// The words of a failed pass with the id of its failure, once the run has kept the whole exception (and the Runner has written it to its log);
    /// the words alone where nothing keeps failures.
    /// Design: docs/error-handling.md#one-path-for-every-failure
    /// </summary>
    private string WithFailureId(string shown, Exception ex, WorkItem item) =>
        keepFailure is null ? shown : $"{shown} (failure {keepFailure(ex, $"the pass of the mapping '{item.MappingName}'").Id})";

    private static readonly TimeSpan CancelPollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Polls the state owner for an operator's cancel request on this item and, when it arrives, cancels
    /// the item's own token. Best effort and quiet: if the owner can't be asked the watcher stops (the
    /// run carries on, and the worker's own shutdown still cancels it), and it ends with the item.
    /// </summary>
    private async Task WatchForCancelAsync(
        WorkItem item, CancellationTokenSource itemCancellation, Action markCancelled, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(CancelPollInterval, stop).ConfigureAwait(false);
                if (!state.IsCancelRequested(item.RunId))
                    continue;

                markCancelled();
                Log(item.RunId, LogSeverity.Warning, "Cancel requested — stopping this run.");
                itemCancellation.Cancel();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // The item finished first.
        }
        catch (Exception)
        {
            // StateOwnerUnavailableException or a transient read failure: stop watching, never fail the run.
        }
    }

    /// <summary>
    /// Compares this mapping's source and target and writes each check's result to disk.
    /// <para>
    /// The parquet goes **straight to the filesystem**, not through the state channel: a result is a
    /// standalone artifact, possibly large, and the channel exists to serialise writes to
    /// shared mutable state — which this is not. What goes through it is the index record saying where
    /// the file is, reported as an outcome like any other.
    /// </para>
    /// <para>
    /// A check that fails does not stop the others. An operator running five checks wants five
    /// answers, and one unrunnable check is a fact about that check.
    /// </para>
    /// </summary>
    /// <summary>
    /// Tells a reader that cares that this position is durable, so its source can prune behind it.
    /// <para>
    /// A failure here is logged and does not fail the run. The rows are already at the target and the
    /// watermark is already stored; what is left undone is housekeeping at the source, and failing a
    /// successful pass over unpruned history would be reporting a disk-space problem as data loss.
    /// </para>
    /// </summary>
    private async Task AcknowledgeAsync(
        IChangeReader reader,
        DbConnection sourceConnection,
        SourceTableRef source,
        string watermark,
        IReadOnlyDictionary<string, string> options,
        Guid runId,
        CancellationToken cancellationToken)
    {
        if (reader is not IPositionAcknowledging acknowledging)
            return;

        try
        {
            await acknowledging.AcknowledgeAsync(sourceConnection, source, watermark, options, cancellationToken);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            Log(runId, LogSeverity.Warning,
                $"Could not tell the source that position '{watermark}' is durable: {DriverFailures.Describe(ex)} " +
                "The pass itself succeeded; the source keeps history it could have discarded.");
        }
    }

    private async Task<(long RowsRead, long RowsWritten)> RunVerificationAsync(
        ReplicationTaskConfig task, TableMappingConfig mapping, WorkItem item, CancellationToken cancellationToken)
    {
        if (mapping.Verification.Count == 0)
        {
            Log(item.RunId, LogSeverity.Info, $"'{mapping.Name}' has no verification checks configured.");
            return (0, 0);
        }

        // a check compares one source's rows with the whole target, which holds every source's rows
        if (mapping.Sources.Count != 1)
            throw new ConfigValidationException(
                $"Table mapping '{mapping.Name}' reads {mapping.Sources.Count} source(s) into one table; a verification check compares a mapping of one source with its target.");
        // a check's results are kept by mapping and check, one comparison each
        if (mapping.Targets.Count != 1)
            throw new ConfigValidationException(
                $"Table mapping '{mapping.Name}' writes into {mapping.Targets.Count} targets; a verification check compares a mapping of one target with its source.");

        var source = EndpointResolution.ResolveSource(task, mapping.Sources[0], configRepository.LoadConnection);
        var target = EndpointResolution.ResolveTarget(task, mapping.Targets[0], configRepository.LoadConnection);

        DbConnection? sourceConnection = null;
        DbConnection? targetConnection = null;
        try
        {
            (sourceConnection, var sourceDriver) = await OpenConnectionAsync(source.ConnectionName, cancellationToken);
            (targetConnection, var targetDriver) = await OpenConnectionAsync(target.ConnectionName, cancellationToken);

            var sourceDialect = ResolveDialect(sourceDriver);
            var targetDialect = ResolveDialect(targetDriver);
            await sourceDialect.UseDatabaseAsync(sourceConnection, source.Database, cancellationToken);
            await targetDialect.UseDatabaseAsync(targetConnection, target.Database, cancellationToken);

            // Fetched once, and only when a script check needs it: a built-in derives everything it
            // asks from the mapping and should not pay a catalog round trip to learn what it knows.
            var needsCatalog = mapping.Verification.Any(c => c.Kind == VerificationCheckKind.Script);
            var sourceColumns = needsCatalog
                ? await sourceDriver.ListColumnsAsync(sourceConnection, source.Database, source.Schema, source.Table, cancellationToken)
                : [];
            var targetColumns = needsCatalog
                ? await targetDriver.ListColumnsAsync(targetConnection, target.Database, target.Schema, target.Table, cancellationToken)
                : [];

            var sourceSide = new VerificationEndpoint(
                sourceConnection, sourceDialect, source.Schema, source.Table,
                ScriptDialectFor(sourceDriver), sourceColumns, source);
            var targetSide = new VerificationEndpoint(
                targetConnection, targetDialect, target.Schema, target.Table,
                ScriptDialectFor(targetDriver), targetColumns, target);

            long compared = 0;
            long differing = 0;

            foreach (var check in mapping.Verification)
            {
                try
                {
                    var result = await VerificationExecutor.RunAsync(
                        check, mapping.ColumnMappings, sourceSide, targetSide, cancellationToken,
                        // Bound by name from the check, never through the hierarchy: which script
                        // answers a particular question is a property of that question.
                        check.Kind == VerificationCheckKind.Script && check.ScriptName is { } name
                            ? scriptHost.Resolve<IVerificationQueryBuilder>(name)
                            : null);

                    var path = VerificationPaths.For(stateDbPath, task.Name, item.RunId, check.Name);
                    await VerificationResultFile.WriteAsync(path, result, cancellationToken);

                    state.RecordVerificationResult(new VerificationResultRecord(
                        Id: 0, item.RunId, task.Name, mapping.Name, check.Name,
                        DateTimeOffset.UtcNow, result.SourceReadAtUtc, result.TargetReadAtUtc,
                        result.Rows.Count, result.DifferingGroups, path));

                    compared += result.Rows.Count;
                    differing += result.DifferingGroups;

                    Log(item.RunId, result.DifferingGroups == 0 ? LogSeverity.Info : LogSeverity.Warning,
                        $"'{check.Name}': {result.Rows.Count} group(s) compared, {result.DifferingGroups} differing " +
                        $"(the two sides were read {result.ReadGap.TotalSeconds:F1}s apart).");
                }
                catch (Exception ex) when (ex is DbException or ConfigValidationException)
                {
                    // Reported and moved past. Five checks should give five answers, and one that
                    // cannot run is a fact about that check rather than about the run.
                    Log(item.RunId, LogSeverity.Error, $"'{check.Name}' could not run: {DriverFailures.Describe(ex)}");
                }
            }

            if (differing > 0)
                Log(item.RunId, LogSeverity.Warning, $"{differing} group(s) differ by more than their threshold.");

            return (compared, 0);
        }
        finally
        {
            sourceConnection?.Dispose();
            targetConnection?.Dispose();
        }
    }

    /// <summary>
    /// A pass of the mapping. A mapping of one source and one target with no source column is one pass of that source. A mapping with a source column runs a pass of each
    /// source in turn, each from its own position (the position is kept per source table), each writing only the rows that carry its name. A mapping of several targets runs a
    /// pass of each pair of a source and a target, each from the pair's own position. A source or a target that fails does not stop the others, and the run fails afterwards
    /// naming each one that failed.
    /// Design: DbDataSync/docs/replication-concepts.md#many-sources-into-one-table, DbDataSync/docs/replication-concepts.md#one-source-into-several-targets
    /// </summary>
    private async Task<(long RowsRead, long RowsWritten, RunTiming? Timing, WatermarkChange? Watermark)> RunMappingAsync(
        ReplicationTaskConfig task, TableMappingConfig mapping, WorkItem item, CancellationToken cancellationToken)
    {
        var severalTargets = mapping.Targets.Count > 1;
        if (!severalTargets && mapping.SourceColumn is null && mapping.Sources.Count == 1)
            return await RunSourceAsync(task, mapping, null, item, cancellationToken);

        if (severalTargets && item.RunKind == RunKind.Primary)
            RefuseConsumingReader(task, mapping, item);

        var targets = MappingTargets.Of(task, mapping, configRepository.LoadConnection);
        long read = 0, written = 0;
        var failed = new List<(string Unit, Exception Error)>();
        foreach (var source in MappingSources.Of(task, mapping, configRepository.LoadConnection))
        {
            for (var index = 0; index < targets.Count; index++)
            {
                var target = targets[index];
                var single = mapping.WithOnlySource(source.Spec).WithOnlyTarget(target.Spec);
                // the mapping's column cache is its first target's; a target past the first reads its own from its catalog
                if (index > 0)
                    single.TargetColumns = [];
                var unit = new PassUnit(mapping.SourceColumn is null ? null : source.Name, severalTargets ? target.Name : null, index == 0);
                var label = !severalTargets ? $"the source '{source.Name}'"
                    : mapping.Sources.Count == 1 ? $"the target '{target.Name}'"
                    : $"the source '{source.Name}' into the target '{target.Name}'";
                try
                {
                    var (unitRead, unitWritten, _, _) = await RunSourceAsync(task, single, unit, item, cancellationToken);
                    read += unitRead;
                    written += unitWritten;
                }
                catch (Exception ex) when (ex is not (StateOwnerUnavailableException or OperationCanceledException or ConfigValidationException or SourceMismatchException))
                {
                    // recovery: one source's or one target's failure is its own; the other passes go on, and the run fails afterwards with every failure as an inner exception
                    Log(item.RunId, LogSeverity.Error, $"'{mapping.Name}': {label} failed: {DriverFailures.Describe(ex)} " +
                        (severalTargets ? "The mapping's other targets go on." : "The mapping's other sources go on."));
                    failed.Add((label, ex));
                }
                finally
                {
                    // what a pass learnt of the first target (its column cache, once provisioning looked) is the whole mapping's
                    if (index == 0)
                        mapping.TargetColumns = single.TargetColumns;
                }
            }
        }

        if (failed.Count > 0)
            throw new AggregateException(
                $"Table mapping '{mapping.Name}': {failed.Count} of {mapping.Sources.Count * targets.Count} " + (severalTargets ? "pairs of a source and a target" : "sources") +
                $" failed ({string.Join("; ", failed.Select(f => $"{f.Unit}: {DriverFailures.Describe(f.Error)}"))}); the others wrote {written} row(s).",
                failed.Select(f => f.Error));
        return (read, written, null, null);
    }

    /// <summary>
    /// One pass of a mapping that runs in parts: <see cref="SourceName"/> is the source's name when the mapping declares a source column, <see cref="TargetName"/> the
    /// target's name when the mapping writes several targets (its position is then the pair's), and <see cref="FirstTarget"/> whether the target is the one whose columns
    /// the mapping's cache holds.
    /// </summary>
    private sealed record PassUnit(string? SourceName, string? TargetName, bool FirstTarget);

    /// <summary>
    /// A mapping of several targets keeps a position for each target, so a change reader that discards what is behind a position (asked of the reader itself, so a driver
    /// loaded at run time is asked too) would lose the changes the other targets have not read. Refused before anything is read, naming the mapping.
    /// Design: DbDataSync/docs/replication-concepts.md#one-source-into-several-targets
    /// </summary>
    private void RefuseConsumingReader(ReplicationTaskConfig task, TableMappingConfig mapping, WorkItem item)
    {
        var configured = PipelineResolution.Reader(task, mapping);
        var readerKind = item.Kinds.ReaderKind ?? configured.Kind;
        foreach (var spec in mapping.Sources)
        {
            var driver = driverRegistry.Get(configRepository.LoadConnection(EndpointResolution.SourceConnectionName(task, spec)).DriverType);
            if (driverRegistry.FindReader(driver.DriverType, readerKind) is IPositionAcknowledging acknowledging && acknowledging.Consumes(configured.Options))
                throw new ConfigValidationException(ConfigValidation.ConsumingReaderMessage(
                    mapping.Name, mapping.Targets.Count, readerKind, ConfigValidation.ConsumingOption(readerKind, configured.Options)));
        }
    }

    /// <summary>How a log line names the part of a mapping a pass runs: its source, or its source and target.</summary>
    private static string PassLabel(ReplicationTaskConfig task, TableMappingConfig mapping, PassUnit? unit)
    {
        var source = unit?.SourceName ?? MappingSources.NameOf(task, mapping.Sources[0]);
        return unit?.TargetName is { } target ? $"the source '{source}' into the target '{target}'" : $"the source '{source}'";
    }

    /// <summary>
    /// A pass of the one source of <paramref name="mapping"/> into its one target. A pass of a mapping that runs in parts (<paramref name="unit"/>) loads a source with no
    /// position in the pass itself; its source name, when it has one, goes in the source column of every row read, and a writer that replaces a scope replaces only the rows
    /// with that name.
    /// </summary>
    private async Task<(long RowsRead, long RowsWritten, RunTiming? Timing, WatermarkChange? Watermark)> RunSourceAsync(
        ReplicationTaskConfig task, TableMappingConfig mapping, PassUnit? unit, WorkItem item, CancellationToken cancellationToken)
    {
        var sourceName = unit?.SourceName;
        var source = EndpointResolution.ResolveSource(task, mapping.Sources[0], configRepository.LoadConnection);
        var target = EndpointResolution.ResolveTarget(task, mapping.Targets[0], configRepository.LoadConnection);

        // Two levels of override, resolved in order. First the mapping's own stage config, if it
        // has one — Kind *and* Options together, since reading one stage's Kind from the mapping
        // and its options from the replication is how an option set for a Kind nobody selected
        // ends up being passed to the one they did.
        //
        // A BulkLoad run resolves against BulkLoadConfig, not ChangeProcessingConfig —
        // its whole point is a reader/cache/writer independent of the mapping's incremental pipeline
        // (BatchReload by default, not whatever reads "changes since a watermark"). Primary,
        // Verification and ReconcileDeletes are unaffected: Verification/ReconcileDeletes always
        // carry an explicit item.Kinds below anyway, and Primary was never in scope for this change.
        var effectiveReader = item.RunKind == RunKind.BulkLoad
            ? PipelineResolution.BulkLoadReader(task, mapping) : PipelineResolution.Reader(task, mapping);
        var effectiveCache = item.RunKind == RunKind.BulkLoad
            ? PipelineResolution.BulkLoadCache(task, mapping) : PipelineResolution.Cache(task, mapping);
        var effectiveWriter = item.RunKind == RunKind.BulkLoad
            ? PipelineResolution.BulkLoadWriter(task, mapping) : PipelineResolution.Writer(task, mapping);

        // Then the entry of work's own, which is the most specific. It's how a BulkLoad of an
        // incrementally-synced replication reloads a segment at all: the configured reader reports
        // changes since a watermark, which is not what reloading a segment means.
        var readerKind = item.Kinds.ReaderKind ?? effectiveReader.Kind;
        var cacheKind = item.Kinds.CacheKind ?? effectiveCache.Kind;
        var writerKind = item.Kinds.WriterKind ?? effectiveWriter.Kind;

        // Resolved from config alone, before any connection is opened — the driver registry lookup and
        // WatermarkKey.Build need only the source's *configuration*, never a live connection. That is
        // what lets an unsupported read intent (below) fail before a network connection is even spent
        // on a pass that was never going to run.
        var sourceConnectionConfig = configRepository.LoadConnection(source.ConnectionName);
        var sourceDriverForResolution = driverRegistry.Get(sourceConnectionConfig.DriverType);

        // Through the registry rather than the driver, so a host-supplied reader (the
        // ScriptedQuery) is as visible to the pipeline as it is to the capability endpoint.
        var reader = driverRegistry.FindReader(sourceDriverForResolution.DriverType, readerKind)
            ?? throw new InvalidOperationException($"Source driver does not support reader kind '{readerKind}'.");

        // A reader that captures its own position (IPositionCapturing) has no full-load branch for a null
        // previousWatermark — its initial load runs through the Bulk Load
        // pipeline instead now (see the capture-and-request block below). But nothing stops one of them
        // being configured as a mapping's own Bulk Load reader override (BulkLoadReaderOverride /
        // PipelineResolution.BulkLoadReader) — a real, if unusual, surface unrelated to what the
        // mapping's incremental reader is, reachable through the SPA's own pipeline editor (its reader
        // dropdown is not filtered by this). A RunKind.BulkLoad pass always dispatches with (null
        // watermark, InitialLoad) — the one case these readers no longer have anywhere to go with — so
        // without this check the failure would be whatever ReadChangesAsync's own internals do with a
        // null they were never written to expect, unrelated to what actually went wrong.
        if (item.RunKind == RunKind.BulkLoad && reader is IPositionCapturing)
            throw new InvalidOperationException(
                $"Table mapping '{mapping.Name}' has its Bulk Load reader set to '{reader.Kind}', which " +
                "reads changes and can no longer perform a full load. Remove the Bulk Load reader " +
                "override, or point it at a reader built for reloading a table (BatchReload, or this " +
                "driver's own equivalent).");

        // Only a Primary pass ever reads or advances the incremental cursor — a BulkLoad must never be
        // able to disturb the watermark or the intent a replication's ongoing incremental sync depends
        // on, regardless of which reader/writer Kind it happens to use internally. A BulkLoad's reader
        // is asked for an InitialLoad — a reload's own definition — since it never consults the cursor
        // either way; it is not a live ReadIntent so much as the closest description of what a reload
        // pass does.
        var watermarkKey = WatermarkKey.Build(source, ResolveDialect(sourceDriverForResolution));
        // each target of a mapping of several targets keeps a position of its own
        if (unit?.TargetName is not null)
            watermarkKey = WatermarkKey.ForTarget(watermarkKey, target, ResolveDialect(sourceDriverForResolution));
        var readState = item.RunKind == RunKind.Primary
            ? state.GetReadState(task.Name, mapping.Name, watermarkKey)
            : null;
        var previousWatermark = readState?.Watermark;
        var intent = item.RunKind == RunKind.Primary
            ? readState?.Intent ?? ReadIntentResolution.Default(task, mapping)
            : ReadIntent.InitialLoad;

        // A manual "Run Now" is deliberately not stopped by SchedulerService.FilterHeld (that's the
        // scheduled path's own enforcement point for ReadHold) — but nothing about that design means
        // this pass should actually run while the mapping is Loading: no watermark is durable yet, only
        // a PendingWatermark, and dispatching to a reader's Changes branch against that is the mystery
        // ArgumentNullException this exists to replace with a named, expected failure. BulkLoad passes
        // are exempt — this hold is protecting the load this check would otherwise be blocking.
        if (item.RunKind == RunKind.Primary && readState?.Hold == ReadHold.Loading)
            throw new MappingLoadingException(task.Name, mapping.Name);

        // An intent the reader cannot honour is never quietly downgraded to InitialLoad. Save-time
        // validation cannot close this — the reader can change, or a replication-level default can be
        // set, after the mapping was last saved — so the run-time outcome is a loud failure here,
        // before this reader's ReadChangesAsync is ever called: nothing is read, let alone the whole
        // table. Same posture as everywhere else: refusing to fall back to a live catalog query.
        //
        // InitialLoad itself is exempt, and always will be: the bulk-load retarget made it
        // universally available regardless of reader — no reader declares it any more (see
        // IReadIntentDeclaring), so without this exemption every mapping resolving to InitialLoad would
        // be refused here, which is exactly backwards. The rule below still applies in full to
        // Changes/ChangesFromEarliest/ChangesFromLatest, which remain genuinely per-reader.
        if (item.RunKind == RunKind.Primary
            && intent != ReadIntent.InitialLoad
            && reader is IReadIntentDeclaring declaring
            && !declaring.SupportedIntents.Contains(intent))
        {
            throw new InvalidOperationException(
                $"Table mapping '{mapping.Name}' has read intent '{intent}', but its reader " +
                $"('{reader.Kind}') does not support it. Supported: " +
                $"{string.Join(", ", declaring.SupportedIntents.OrderBy(i => i))}. Set a different read " +
                "intent on the mapping, or change its reader.");
        }

        // A reconciling writer replaces its scope with what was staged; behind a reader that stages only
        // changes (every IReadIntentDeclaring reader, on any intent but InitialLoad) that deletes every
        // unchanged target row. Save-time validation names the built-in Kinds
        // (ConfigValidation.ValidateIncrementalReconcilePairing); this asks the reader and the writer
        // themselves, so a loaded driver's own Kinds, and a mapping saved before that rule, are refused
        // too — like the intent check above, before any connection is opened. The writer is judged by its
        // Kind across every registered driver rather than through the target connection, which is not
        // loaded yet: a Kind names one writer implementation (the generic ones are shared by Kind), and a
        // missing target connection keeps failing the way it always has, below.
        if (item.RunKind == RunKind.Primary && intent != ReadIntent.InitialLoad && reader is IReadIntentDeclaring
            && driverRegistry.All.Any(d => d.Writers.Any(w => w.Kind == writerKind && w.SupportsReconciliation)))
            throw new InvalidOperationException(
                ConfigValidation.IncrementalReconcileMessage(mapping.Name, readerKind, writerKind));

        DbConnection? sourceConnection = null;
        DbConnection? targetConnection = null;
        CapturedPosition? sourceInitialLoad = null;
        try
        {
            sourceConnection = await OpenAsync(sourceConnectionConfig, sourceDriverForResolution, cancellationToken);
            var sourceDriver = sourceDriverForResolution;

            // What the source's table lacks of the mapping, decided before anything is read or captured, once in this run.
            // Design: DbDataSync/docs/replication-concepts.md#a-source-that-does-not-match
            var shape = await MatchSourceAsync(task, mapping, sourceName, source, sourceDriver, sourceConnection, item, cancellationToken);
            if (shape is { Matches: false })
                return (0, 0, null, null);

            // An initial load runs the Bulk Load pipeline, not this reader — but only when
            // the reader can honestly report its own position ahead of reading a row
            // (IPositionCapturing). A reader with no such story (BatchReloadReader,
            // MsSqlBatchReloadReader, DuckDbQueryReader, ScriptedQueryReader — see
            // PositionCapturingContractTests' Exempt list) keeps today's behaviour exactly: it falls
            // through to the ordinary dispatch below, called with intent InitialLoad as always.
            //
            // Captured here, before anything else touches the table — before even the target
            // connection opens, since nothing about the target matters if this pass is not going to
            // write. A change committed after this point but before the Bulk Load actually reads the
            // table must still replay on this mapping's first ordinary Changes pass afterward, which is
            // exactly what handing the state owner *this* position — rather than one read any later —
            // guarantees.
            // A source of a mapping with a source column loads in this pass instead: the mapping's bulk load is one batch waiting on one position, and each source keeps
            // its own. Its position is captured first, as for a queued load, its rows are read by the Bulk Load reader, and the captured position becomes its watermark
            // once they are written.
            // Design: DbDataSync/docs/replication-concepts.md#many-sources-into-one-table
            if (item.RunKind == RunKind.Primary && intent == ReadIntent.InitialLoad
                && unit is not null && reader is IPositionCapturing sourceCapturing)
            {
                await ThrowIfTargetTableMissingAsync(task, sourceDriver, sourceConnection, source, target, mapping, cancellationToken);
                sourceInitialLoad = await sourceCapturing.CapturePositionAsync(sourceConnection, source, effectiveReader.Options, cancellationToken);
                var loadReader = PipelineResolution.BulkLoadReader(task, mapping);
                reader = driverRegistry.FindReader(sourceDriverForResolution.DriverType, loadReader.Kind)
                    ?? throw new InvalidOperationException($"Source driver does not support reader kind '{loadReader.Kind}'.");
                if (reader is IPositionCapturing)
                    throw new InvalidOperationException(
                        $"Table mapping '{mapping.Name}' has its Bulk Load reader set to '{reader.Kind}', which reads changes and cannot load {PassLabel(task, mapping, unit)} " +
                        "that has no position yet. Point the Bulk Load reader at a reader built for reloading a table (BatchReload, or this driver's own equivalent).");
                Log(item.RunId, LogSeverity.Info,
                    $"'{mapping.Name}': {PassLabel(task, mapping, unit)} has no position; position captured ('{sourceInitialLoad.Position}'). Its rows are read with '{loadReader.Kind}' " +
                    "in this pass, and the captured position becomes its watermark once they are written.");
                effectiveReader = loadReader;
                readerKind = loadReader.Kind;
            }
            else if (item.RunKind == RunKind.Primary && intent == ReadIntent.InitialLoad
                && reader is IPositionCapturing capturing)
            {
                // Plan 33 SC22l: a target that is not there yet (a set activated before anyone applied its setup) refuses this pass now, before a position is captured and a
                // load is queued. Queued first, the load's segments would fail on the missing table and leave the mapping held as loading until someone forced a fresh
                // attempt; refused here, the mapping keeps no position and no hold, and its next pass after the set's `provision` starts the initial load afresh.
                await ThrowIfTargetTableMissingAsync(task, sourceDriver, sourceConnection, source, target, mapping, cancellationToken);

                var captured = await capturing.CapturePositionAsync(
                    sourceConnection, source, effectiveReader.Options, cancellationToken);

                Log(item.RunId, LogSeverity.Info,
                    $"'{mapping.Name}': position captured ('{captured.Position}') ahead of an initial " +
                    "load — starting a Bulk Load for this mapping instead of reading this reader " +
                    "directly. This pass reads and writes nothing; the captured position becomes this " +
                    "mapping's watermark once the load completes.");

                // A Prerequisite call (see IRunnerState.RequestInitialLoad's own doc) — its failure
                // (StateOwnerUnavailableException) is deliberately not caught here, the same as every
                // other prerequisite this method calls.
                state.RequestInitialLoad(
                    task.Name, mapping.Name, watermarkKey, captured.Position, captured.PositionTimeUtc);

                // No rows read or written by this mechanism, and no watermark change of its own — the
                // pending position this just requested is promoted to the live one only once the batch
                // it started reaches BulkLoadState.Completed (the state's CompleteRun does it).
                return (0, 0, null, null);
            }

            (targetConnection, var targetDriver) = await OpenConnectionAsync(target.ConnectionName, cancellationToken);

            var stagingProvider = targetDriver.StagingProviders.FirstOrDefault(p => p.Kind == cacheKind)
                ?? throw new InvalidOperationException($"Target driver does not support staging kind '{cacheKind}'.");
            var writer = targetDriver.Writers.FirstOrDefault(w => w.Kind == writerKind)
                ?? throw new InvalidOperationException($"Target driver does not support writer kind '{writerKind}'.");

            // A pass-through cache stages nothing, so only a writer that loads the stream itself can use
            // it — and such a writer has no staging table to read. Refused here, before anything is read.
            var passThroughCache = stagingProvider is PassThroughStagingProvider;
            if (passThroughCache != writer is IPassThroughWriter)
                throw new InvalidOperationException(passThroughCache
                    ? $"Cache '{cacheKind}' stages nothing, so it only works with a writer that loads rows straight " +
                      $"into the target; '{writerKind}' reads from a staging table. Choose a cache that stages " +
                      "(e.g. the engine's staging table), or a direct-load writer."
                    : $"Writer '{writerKind}' loads straight into the target and needs the '{cacheKind}' cache " +
                      $"replaced by '{GenericDriverKinds.PassThrough}'.");

            if (item.Kinds != WorkItemKinds.FromConfig)
                Log(item.RunId, LogSeverity.Info,
                    $"Using reader '{readerKind}', cache '{cacheKind}', writer '{writerKind}' for this {item.RunKind} " +
                    $"(this mapping is configured for '{effectiveReader.Kind}'/'{effectiveCache.Kind}'/'{effectiveWriter.Kind}').");

            // Resolved once per pass, not per statement: the script generates an expression in exactly
            // the form a hand-written transform takes, and the projection does the rest —
            // including the {{column}} substitution that makes it correct in a reader whose statement
            // aliases the source table.
            var sourceScriptDialect = ScriptDialectFor(sourceDriver);
            var columnMappings = ApplyScriptedTransforms(
                task, mapping, sourceConnectionConfig, sourceScriptDialect, item.RunId);

            // KeyReconcile projects only the source's primary-key columns — it filters
            // this internally from whatever columnMappings it's handed (KeyReconcileReader.
            // KeyColumnMappings), so the reader call below needs no change. The staging table it feeds
            // does need to agree on that same subset, though, or it tries to bind columns the reader
            // never selected into its result set — staging has no idea "KeyReconcile" exists, so this
            // filters on its behalf rather than teaching it to. The writer still gets the mapping's
            // full columns unfiltered (its own call, below): a reload's segment can scope on any
            // column, not only a key one, so SegmentScope.Build there still needs the whole mapping.
            var lacked = shape?.Filled.Select(c => c.SourceColumn).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var readColumnMappings = lacked is { Count: > 0 }
                ? columnMappings.Where(c => c.Relationship is not null || !lacked.Contains(c.SourceColumn)).ToList()
                : columnMappings;
            IReadOnlyList<ColumnMapping> stagingColumnMappings = readerKind == GenericDriverKinds.KeyReconcile
                ? KeyReconcileReader.KeyColumnMappings(
                    mapping.ColumnMappings, mapping.SourceColumns.WithKey(mapping.PrimaryKey).RequireAll(mapping.Name, "source"), mapping.Name)
                : mapping.ColumnMappings;
            // the source column is staged and written with the mapped ones; the reader never reads it, the pass adds it to each row
            var writtenColumnMappings = MappingSources.Written(mapping);
            if (sourceName is not null && mapping.SourceColumn is { } sourceColumn)
                stagingColumnMappings = [.. stagingColumnMappings, writtenColumnMappings[^1]];

            // The hierarchy's "connection" level is always the target's — see HookResolution's doc.
            var targetConnectionConfig = configRepository.LoadConnection(target.ConnectionName);
            var hooksByPoint = HookPoints.All.ToDictionary(
                point => point, point => HookResolution.Resolve(point, targetConnectionConfig, task, mapping));

            // The in-process half of the transform story. Built once per pass — each script is asked
            // what it wants before any row arrives, so the per-row path stays as narrow as it can be.
            var transforms = TransformPipeline.Build(
                scriptHost, sourceConnectionConfig, task, mapping, columnMappings, sourceScriptDialect,
                message => Log(item.RunId, LogSeverity.Info, $"[{mapping.Name}] {message}"));

            // a target past the first of a mapping of several targets has no cache in the file: its columns are read from its catalog once in this run
            if (unit is { FirstTarget: false } && mapping.TargetColumns.Count == 0)
                mapping.TargetColumns = await OtherTargetColumnsAsync(task, mapping, targetDriver, targetConnection, target, cancellationToken);

            await EnsureTargetTableProvisionedAsync(
                task, sourceDriver, sourceConnection, source, targetDriver, targetConnection, target,
                mapping, item.RunId, cancellationToken, reportColumns: unit is not { FirstTarget: false });

            // Resolved once per pass, before the segment loop, for the same reason WithSegment builds a
            // copy rather than mutating: the configured options dictionary is shared config, and a run
            // must not write its own derivation into it.
            var passWriterOptions = await WithDerivedNaturalKeyAsync(
                writerKind, effectiveWriter.Options, sourceDriver, sourceConnection, source, mapping,
                item.RunId, cancellationToken);
            // An operator's per-sweep guard override, carried on the work item itself
            // exactly the way item.SegmentJson already is — see WithGuard.
            passWriterOptions = WithGuard(passWriterOptions, item.DeleteGuardJson);

            // Plan 28c E17: a replication that keeps its state on the target writes each entry's state row in the entry's own transaction (the writer calls the hook
            // before its commit) and resumes from the target's position when the target is the primary. Only a Primary pass has a position to keep.
            PositionLogTracking? positionLogTracking = null;
            if (item.RunKind == RunKind.Primary)
            {
                positionLogTracking = PositionLogTracking.For(task, targetDriver, writer, (level, text) => Log(item.RunId, level, text));
                if (positionLogTracking is not null)
                {
                    var started = await positionLogTracking.StartAsync(targetConnection, task.Name, mapping.Name, watermarkKey, previousWatermark, cancellationToken);
                    if (started.Message is not null) Log(item.RunId, LogSeverity.Warning, started.Message);
                    previousWatermark = started.Resume;
                }
            }

            // the values that fill what the source lacks, read once the target's columns are known (provisioning above may just have recorded them)
            var defaults = shape is { Filled.Count: > 0 } ? DefaultValues(mapping, shape.Filled, source, sourceDriver, targetDriver) : null;

            var segments = await ResolveSegmentsAsync(
                reader, sourceConnection, targetConnection, source, item, task, mapping, sourceScriptDialect,
                cancellationToken);

            // A pass of a reader with no position of its own (it re-reads the table, so every
            // pass is an InitialLoad) that resolved to several segments does not loop over them here. It
            // hands them to the state owner to run as a batch — one work item each — so they show up the
            // way a backfill's do: every segment pending, running or done, cancellable and retryable on
            // its own. A single segment stays inline; a batch of one adds nothing.
            if (item.RunKind == RunKind.Primary && intent == ReadIntent.InitialLoad
                && segments.Count > 1 && segments.All(s => s is not null))
            {
                var batchId = state.RequestSegmentedLoad(
                    task.Name, mapping.Name, SegmentSerializer.SerializeMany([.. segments.Select(s => s!)]));

                Log(item.RunId, LogSeverity.Info, batchId is null
                    ? $"'{mapping.Name}': a bulk load of this mapping is still in flight, so this pass is skipped " +
                      $"and its {segments.Count} segments were not queued again."
                    : $"'{mapping.Name}': queued {segments.Count} segments as batch {batchId}, one run each. " +
                      "This pass reads and writes nothing itself; the segment runs carry the rows and the batch shows their progress.");
                return (0, 0, null, null);
            }

            // A pass that reads exactly one segment inline (the mapping's own, not one the request
            // carried) records which on its run as soon as it is known, so the history says what the
            // run covers while it is still running.
            if (segments.Count == 1 && segments[0] is { } only && string.IsNullOrWhiteSpace(item.SegmentJson))
                state.SetRunSegment(item.RunId, only.Describe());

            if (segments.Count > 1)
                Log(item.RunId, LogSeverity.Info, $"Processing {segments.Count} configured segment(s) in this pass.");

            long totalRead = 0;
            long totalWritten = 0;
            string? newWatermark = null;
            DateTimeOffset? newWatermarkTime = null;
            WatermarkChange? watermarkChange = null;

            // Resolved once per pass. Off means the row stream is never wrapped and no stopwatch is
            // started — a mapping that did not ask pays nothing, which is the difference between an
            // opt-in trace and a metric that is always collected and usually discarded.
            var trace = mapping.TraceTiming;
            long? timeToFirstRowMs = null;
            long readerLifetimeMs = 0;
            long stagingMs = 0;
            long writerMs = 0;

            var targetDialect = ResolveDialect(targetDriver);
            var sourceDialect = ResolveDialect(sourceDriver);
            var targetQualified = targetDialect.QualifyTable(target.Schema, target.Table);
            var targetSchemaQuoted = targetDialect.QuoteIdentifier(target.Schema);
            var targetTableQuoted = targetDialect.QuoteIdentifier(target.Table);
            var sourceQualified = sourceDialect.QualifyTable(source.Schema, source.Table);

            // The C#-generated hooks: one slot, bound at whatever level ScriptResolution finds
            // it (the same "connection" level as HookResolution's — the target's). Declared once per
            // pass, before the first read, so the host never even builds a LifecycleHookContext — let
            // alone calls the script — for a mapping with nothing bound.
            var targetScriptDialect = ScriptDialectFor(targetDriver);
            var lifecycleHookBinding = scriptHost.ResolveBinding<ILifecycleHook>(
                ScriptSlots.LifecycleHook, targetConnectionConfig, task, mapping);
            IReadOnlySet<string> declaredHookPoints = ImmutableHashSet<string>.Empty;
            if (lifecycleHookBinding is { } binding)
            {
                var declareFacts = new HookRunFacts(
                    item.RunId, task.Name, mapping.Name, item.RunKind.ToString(),
                    Segment: null, SegmentIndex: 0, SegmentCount: segments.Count, IsLastSegment: false,
                    RowsStaged: null, RowsWritten: null, StagingLocation: null, previousWatermark);
                var declareContext = await BuildLifecycleHookContextAsync(
                    "(declare)", sourceDriver, sourceConnection, source, targetDriver, targetConnection, target,
                    columnMappings, sourceScriptDialect, targetScriptDialect, declareFacts, binding.Parameters,
                    item.RunId, mapping.Name, cancellationToken);
                declaredHookPoints = binding.Script.DeclarePoints(declareContext).ToImmutableHashSet(StringComparer.Ordinal);
            }

            for (var segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
            {
                if (rowLimit is { } limit && totalRead >= limit)
                {
                    Log(item.RunId, LogSeverity.Info, $"'{mapping.Name}': the pass has its {limit} row(s); the {segments.Count - segmentIndex} segment(s) left are not read.");
                    break;
                }

                var segment = segments[segmentIndex];
                var readerOptions = WithSegment(effectiveReader.Options, segment);
                var cacheOptions = WithSegment(effectiveCache.Options, segment);
                var writerOptions = WithSegment(passWriterOptions, SourceScope(mapping, sourceName, segment));
                var isLastSegment = segmentIndex == segments.Count - 1;

                HookRenderContext Context(string? stagingQualified, long? rowsStaged, long? rowsWritten) => new(
                    targetQualified, targetSchemaQuoted, targetTableQuoted, sourceQualified, stagingQualified,
                    task.Name, mapping.Name, item.RunId, item.RunKind.ToString(), segment?.Describe(),
                    segmentIndex, segments.Count, isLastSegment, rowsStaged, rowsWritten, previousWatermark);

                // The escape hatch runs last: only reached for a point the script itself declared, and
                // only after the configured list above has already run.
                async Task RunGeneratedAsync(string point, string? stagingLocation, long? rowsStaged, long? rowsWritten)
                {
                    if (lifecycleHookBinding is not { } b || !declaredHookPoints.Contains(point))
                        return;

                    var facts = new HookRunFacts(
                        item.RunId, task.Name, mapping.Name, item.RunKind.ToString(), segment?.Describe(),
                        segmentIndex, segments.Count, isLastSegment, rowsStaged, rowsWritten, stagingLocation, previousWatermark);
                    var context = await BuildLifecycleHookContextAsync(
                        point, sourceDriver, sourceConnection, source, targetDriver, targetConnection, target,
                        columnMappings, sourceScriptDialect, targetScriptDialect, facts, b.Parameters,
                        item.RunId, mapping.Name, cancellationToken);
                    await RunLifecycleHookStatementsAsync(
                        point, b.Script, context, targetConnection, targetDialect, mapping.Name, item.RunId, cancellationToken);
                }

                var scope = segment?.Describe() ?? "whole table";
                Log(item.RunId, LogSeverity.Info,
                    $"Reading changes for '{mapping.Name}' ({scope}, intent: {intent}, " +
                    $"watermark: {previousWatermark ?? "<none>"}).");

                // Started before the call, not after: how long the source takes to *begin* answering
                // is part of what the reader cost, and a stopwatch started once it returned would
                // silently exclude it.
                var passTiming = trace ? new ReaderTimingRecorder() : null;

                await LogPlannedStatementsAsync(
                    item.RunId, mapping.Name, scope, reader, sourceConnection, readerOptions,
                    stagingProvider, cacheOptions, writer, writerOptions, targetConnection, source, target,
                    readColumnMappings, stagingColumnMappings, writtenColumnMappings, mapping, previousWatermark, cancellationToken);

                ReadResult read;
                try
                {
                    read = await reader.ReadChangesAsync(
                        sourceConnection, source, previousWatermark, intent, readColumnMappings, mapping.Name,
                        mapping.SourceColumns.WithKey(mapping.PrimaryKey),
                        mapping.Relationships,
                        mapping.RelationshipColumns.ToDictionary(
                            kv => kv.Key, IReadOnlyList<CachedColumn> (kv) => kv.Value, StringComparer.OrdinalIgnoreCase),
                        readerOptions, cancellationToken);
                }
                catch (PositionExpiredException)
                {
                    // Caught and re-thrown rather than handled at ProcessWorkItemAsync's own catch site:
                    // this is where task.Name/mapping.Name/watermarkKey are in scope, and setting the
                    // hold is the one extra thing a refused intent adds to what was already a Failed run with
                    // RunFailureKinds.PositionExpired. The hold, not the run's own outcome, is what stops
                    // the next scheduling tick from dispatching this mapping again — see SchedulerService.
                    if (item.RunKind == RunKind.Primary)
                        state.SetReadHold(task.Name, mapping.Name, watermarkKey, ReadHold.PositionExpired);
                    throw;
                }
                var readRows = passTiming is null ? read.Rows : read.Rows.WithTiming(passTiming, cancellationToken);
                if (defaults is not null)
                    readRows = SourceDefaultRows.With(readRows, defaults, cancellationToken);
                var transformed = transforms.IsEmpty
                    ? readRows
                    : transforms.ApplyAsync(
                        readRows,
                        dropped => Log(item.RunId, LogSeverity.Info,
                            $"'{mapping.Name}': {dropped} row(s) dropped by a transform script."),
                        cancellationToken);
                // the limit counts the rows that reach the stage, after the transforms dropped theirs: those are the rows the writer can write
                var named = sourceName is not null && mapping.SourceColumn is { } column
                    ? SourceNameRows.With(transformed, column.Name, sourceName, cancellationToken)
                    : transformed;
                var rows = rowLimit is { } cap ? named.AtMost(cap - totalRead, cancellationToken) : named;

                await RunHooksAsync(
                    HookPoints.BeforeStage, hooksByPoint[HookPoints.BeforeStage], Context(null, null, null),
                    targetConnection, targetDialect, source.ConnectionName, sourceDialect, mapping.Name, item.RunId, cancellationToken);
                await RunGeneratedAsync(HookPoints.BeforeStage, null, null, null);

                // The whole call, not just the part that consumes rows. For today's providers those
                // are nearly the same span; for a file-based one that moves or uploads what it staged
                // after the stream is exhausted, the difference from the reader's lifetime is that
                // provider's own work — which is the number worth having.
                var stagingClock = trace ? Stopwatch.StartNew() : null;
                var staged = await stagingProvider.StageAsync(
                    targetConnection, target, rows, stagingColumnMappings, mapping.Name, mapping.TargetColumns,
                    cacheOptions, cancellationToken);
                if (stagingClock is not null)
                    stagingMs += stagingClock.ElapsedMilliseconds;

                await RunHooksAsync(
                    HookPoints.AfterStage, hooksByPoint[HookPoints.AfterStage], Context(staged.StagingLocation, staged.RowCount, null),
                    targetConnection, targetDialect, source.ConnectionName, sourceDialect, mapping.Name, item.RunId, cancellationToken);
                await RunGeneratedAsync(HookPoints.AfterStage, staged.StagingLocation, staged.RowCount, null);

                // Only meaningful now that staging has drained the reader's stream. A run that skipped
                // rows is a run whose source was changing under it — worth surfacing next to a mapping
                // that looks slow or keeps retrying, rather than leaving it invisible.
                if (read.Diagnostics is { RowsSkippedSourceRowGone: > 0 } diagnostics)
                    Log(item.RunId, LogSeverity.Warning,
                        $"{diagnostics.RowsSkippedSourceRowGone} row(s) skipped: the source row was deleted while " +
                        "this pass was reading it. Each one's deletion is applied on a later pass.");

                try
                {
                    await RunHooksAsync(
                        HookPoints.BeforeLoad, hooksByPoint[HookPoints.BeforeLoad], Context(staged.StagingLocation, staged.RowCount, null),
                        targetConnection, targetDialect, source.ConnectionName, sourceDialect, mapping.Name, item.RunId, cancellationToken);
                    await RunGeneratedAsync(HookPoints.BeforeLoad, staged.StagingLocation, staged.RowCount, null);

                    var writerClock = trace ? Stopwatch.StartNew() : null;
                    // The entry's state row goes in with the data: the scope hands the writer the row to write before it commits (E17). An entry that read no new position has none.
                    PositionLogScope.Scope? positionLogScope = null;
                    PositionLogDraft? positionLogDraft = null;
                    if (positionLogTracking is not null && read.WatermarkAfterRead is not null)
                    {
                        positionLogDraft = PositionLogTracking.Draft(item.RunId, task.Name, mapping.Name, watermarkKey, previousWatermark, read, staged.RowCount);
                        positionLogScope = PositionLogScope.Begin(positionLogTracking.State.CommitOf(positionLogDraft));
                    }

                    WriteResult written;
                    try
                    {
                        written = await writer.ApplyAsync(
                            targetConnection, target, staged, writtenColumnMappings, mapping.Name, mapping.TargetColumns,
                            writerOptions, cancellationToken);
                        if (positionLogScope is not null)
                            await positionLogTracking!.FinishAsync(targetConnection, positionLogScope, positionLogDraft!, writerKind, cancellationToken);
                    }
                    finally
                    {
                        positionLogScope?.Dispose();
                    }
                    if (writerClock is not null)
                        writerMs += writerClock.ElapsedMilliseconds;

                    totalRead += staged.RowCount;
                    totalWritten += written.RowsWritten;
                    Log(item.RunId, LogSeverity.Info,
                        $"'{mapping.Name}' ({scope}): {staged.RowCount} row(s) read, {written.RowsWritten} row(s) written.");

                    // Inside the try, before CleanupAsync drops the staged set — otherwise {{staging}}
                    // refers to a table that no longer exists.
                    await RunHooksAsync(
                        HookPoints.AfterLoad, hooksByPoint[HookPoints.AfterLoad],
                        Context(staged.StagingLocation, staged.RowCount, written.RowsWritten),
                        targetConnection, targetDialect, source.ConnectionName, sourceDialect, mapping.Name, item.RunId, cancellationToken);
                    await RunGeneratedAsync(HookPoints.AfterLoad, staged.StagingLocation, staged.RowCount, written.RowsWritten);
                }
                finally
                {
                    // One pass can stage several times, so the staged set has to be discarded as it
                    // goes rather than left for connection teardown to deal with.
                    await stagingProvider.CleanupAsync(targetConnection, staged, CancellationToken.None);
                }

                if (passTiming is not null)
                {
                    // Lifetimes add up across segments; time-to-first-row does not. The first row of
                    // the pass is the one that says how long the source took to start answering, and
                    // a later segment's first row is measured from its own read, not from the pass's.
                    readerLifetimeMs += passTiming.LifetimeMs ?? 0;
                    timeToFirstRowMs ??= passTiming.TimeToFirstRowMs;
                }

                // After the stream is drained, and WatermarkAfterRead rather than NewWatermark: a
                // row-bounded read only knows where it got to once its rows have been through. See
                // ReadResult.
                newWatermark = read.WatermarkAfterRead;

                // Taken from the same ReadResult as the position above, and never from anywhere
                // else: the reader mapped this exact position to a time on the connection this pass
                // already had open, which is the whole reason a lag report can later cost the source
                // nothing. Null for every reader that has no such mapping.
                newWatermarkTime = read.WatermarkTimeAfterRead;
            }

            // Retention of the state table on the target (plan 28c E17): what is older than the setting and not among the mapping's newest entries goes, in a transaction of its own.
            // A failure here is said and does not fail a pass whose data is already committed.
            if (positionLogTracking is not null)
                await positionLogTracking.PruneAsync(targetConnection, task, mapping.Name, TimeProvider.System.GetUtcNow(), (level, text) => Log(item.RunId, level, text), cancellationToken);

            // a source that loaded in this pass starts from the position captured before it was read
            if (sourceInitialLoad is not null)
                (newWatermark, newWatermarkTime) = (sourceInitialLoad.Position, sourceInitialLoad.PositionTimeUtc);

            // Segmented passes only ever happen with a reload reader, which has no watermark of its
            // own and echoes back whatever it was given — so taking the last segment's value is the
            // same as taking any of them. An ordinary incremental pass has exactly one segment (none).
            if (item.RunKind == RunKind.Primary)
            {
                // Records the watermark and, in the same write, transitions the intent to Changes —
                // whatever it was before, this pass just applied its changes under it. See
                // PrimaryPassOutcome.
                watermarkChange = PrimaryPassOutcome.Apply(
                    state, task.Name, mapping.Name, watermarkKey, previousWatermark, newWatermark, newWatermarkTime);

                if (watermarkChange is not null)
                {
                    // After the write committed and after the watermark is durable, never before. A
                    // reader that acknowledges is telling its source it may discard the history behind
                    // this position — do that early and a failed run stops being retryable, which turns
                    // a bad pass into permanent data loss. See IPositionAcknowledging.
                    await AcknowledgeAsync(
                        reader, sourceConnection!, source, newWatermark!, effectiveReader.Options,
                        item.RunId, cancellationToken);
                }
            }

            // Summed across segments, because a pass over several segments is one run and one row in
            // TaskRuns — reporting only the last segment's numbers would understate every one of them.
            var timing = trace
                ? new RunTiming(
                    readerKind, timeToFirstRowMs, readerLifetimeMs, cacheKind, stagingMs, writerKind, writerMs)
                : null;

            return (totalRead, totalWritten, timing, watermarkChange);
        }
        finally
        {
            sourceConnection?.Dispose();
            targetConnection?.Dispose();
        }
    }

    /// <summary>
    /// What this entry of work should read, in order. Either exactly one segment carried on the work
    /// item itself (a BulkLoad — the API expanded and enqueued one item per segment), or the static
    /// segment list a standalone reload replication configures on its reader (iterated within this
    /// one pass), or a single null meaning "no segment, read the whole thing" — every ordinary
    /// incremental pass.
    /// </summary>
    /// <summary>
    /// The mapping's columns with any bound <c>sqlColumnExpression</c> script's output folded into
    /// <see cref="ColumnMapping.Transform"/>.
    /// <para>
    /// Only the reader is given these. Staging and the writer keep the *configured* mappings, because a
    /// transform changes a value on its way out of the source and has nothing to say about which target
    /// column it lands in.
    /// </para>
    /// </summary>
    private IReadOnlyList<ColumnMapping> ApplyScriptedTransforms(
        ReplicationTaskConfig task, TableMappingConfig mapping, ConnectionConfig connection,
        IScriptDialect dialect, Guid runId)
    {
        var binding = scriptHost.ResolveBinding<ISqlColumnExpression>(
            ScriptSlots.SqlColumnExpression, connection, task, mapping);

        if (binding is null)
            return mapping.ColumnMappings;

        // Cache-only, like every other reader/writer consumer — never a live catalog
        // call mid-run. A schema change is always possible and a cache can always go stale; that is the
        // operator's own responsibility (Refresh metadata), not something a run should compensate for by
        // calling the catalog itself. mapping.SourceColumns covers a primary-sourced column;
        // mapping.RelationshipColumns[relationship] covers a relationship-sourced one.
        var sourceColumns = mapping.SourceColumns.Select(c => c.ToColumnMetadata()).ToList().WithKey(mapping.PrimaryKey);
        var relationshipColumns = mapping.RelationshipColumns.ToDictionary(
            kv => kv.Key,
            IReadOnlyList<ColumnMetadata> (kv) => kv.Value.Select(c => c.ToColumnMetadata()).ToList(),
            StringComparer.OrdinalIgnoreCase);

        var generated = new List<string>();
        var result = ScriptedColumnTransforms.Apply(
            mapping.ColumnMappings,
            binding.Value.Script,
            binding.Value.Parameters,
            dialect,
            sourceColumns,
            relationshipColumns,
            log: (column, expression) => generated.Add($"{column} → {expression}"));

        if (generated.Count > 0)
            Log(runId, LogSeverity.Info,
                $"Column-expression script generated {generated.Count} source transform(s): {string.Join("; ", generated)}");

        return result;
    }

    /// <summary>
    /// The one provisioning action DbDataSync ever runs unattended: additive-only, and only
    /// when the target table does not exist at all. Off by default (<see cref="ProvisioningConfig.CreateTargetTableIfMissing"/>);
    /// when the table already exists this is a no-op — no ALTER, no column reconciliation, and a
    /// mapped column missing from an existing table still fails with the ordinary staging error.
    /// <para>
    /// It is also the one thing in a run that writes config, through
    /// <see cref="CacheProvisionedTargetColumnsAsync"/>: a table this method creates has a shape
    /// nothing else in the system has ever seen, and the writers read that shape from the
    /// mapping's cache and nowhere else. Provisioning the table without recording what it provisioned
    /// left every such mapping failing its own first pass.
    /// </para>
    /// <para>
    /// Which is why an empty cache is a third reason to run this method at all, alongside the two
    /// permissions. A mapping with both settings off and a target already in shape has a
    /// picture to take and no DDL to run, and it is the commonest such mapping there is — anything
    /// provisioned by hand. That inspection is a <c>PlanAsync</c> and a catalog read, both
    /// side-effect-free and both things the Setup card's preview already does; nothing here issues
    /// <c>CREATE</c> or <c>ALTER</c> without the setting that authorises it.
    /// </para>
    /// </summary>
    /// <summary>
    /// Refuses an initial load whose target table is missing and may not be created by a pass (create-if-missing off) and has no cached picture: the case of a set published
    /// before its setup was applied (plan 28c E21, plan 33 SC22l). Asked before the load is queued, so nothing is held: the pass fails with <see cref="TargetTableMissingException"/>
    /// and the next pass, once the set's <c>provision</c> has created the table, starts the load. A target that may be created, or whose shape is cached, is the load's own business.
    /// </summary>
    /// <summary>What each source of this run was found to lack, for the ones that go on (a source that stops the run is looked at again at the next pass).</summary>
    private readonly ConcurrentDictionary<string, SourceShape> _sourceShapes = new(StringComparer.Ordinal);

    /// <summary>
    /// What the source's table lacks of the mapping, or null when there is no table to read the columns of (a query source). A source that does not match stops the run with
    /// <see cref="SourceMismatchException"/>, or, when the mapping skips, is returned as not matching with a warning and reads nothing.
    /// </summary>
    private async Task<SourceShape?> MatchSourceAsync(
        ReplicationTaskConfig task, TableMappingConfig mapping, string? sourceName, SourceTableRef source,
        IDriver sourceDriver, DbConnection sourceConnection, WorkItem item, CancellationToken cancellationToken)
    {
        SourceMismatch.ValidateValue(mapping);
        if (source.Query is not null || source.Table.Length == 0)
            return null;

        var name = sourceName ?? MappingSources.NameOf(task, mapping.Sources[0]);
        var table = $"{source.Schema}.{source.Table}";
        var key = string.Join('\u0000', task.Name, mapping.Name, name, source.ConnectionName, source.Database, table, mapping.OnMismatch,
            string.Join('\u0001', mapping.ColumnMappings.Select(c => $"{c.SourceColumn}\u0002{c.Relationship}\u0002{c.Default}\u0002{c.DefaultNull}")));
        var known = _sourceShapes.TryGetValue(key, out var shape);
        if (!known)
        {
            var columns = await sourceDriver.ListColumnsAsync(sourceConnection, source.Database, source.Schema, source.Table, cancellationToken);
            shape = SourceMismatch.Compare(mapping, columns.Select(c => c.Name));
        }

        // A load a single source's position waits on cannot be left out: finishing it with nothing loaded would keep a position for rows that are not there.
        var skips = SourceMismatch.Skips(mapping) && !(item.RunKind == RunKind.BulkLoad && sourceName is null);
        if (!shape!.Matches && !skips)
            throw new SourceMismatchException(
                $"Table mapping '{mapping.Name}': the source '{name}' does not match: {shape.Why(table)}. Correct the source's table, "
                + (shape.TableMissing ? "" : "give the column a default, ")
                + (SourceMismatch.Skips(mapping) ? "then load it again." : $"or set onMismatch: {SourceMismatch.Skip} to leave the source out."));

        _sourceShapes[key] = shape;
        if (!shape.Matches)
            Log(item.RunId, LogSeverity.Warning,
                $"'{mapping.Name}': the source '{name}' is left out: {shape.Why(table)} (onMismatch: {SourceMismatch.Skip}).");
        else if (!known && shape.Filled.Count > 0)
            Log(item.RunId, LogSeverity.Info, $"'{mapping.Name}': {table} of the source '{name}' lacks columns the mapping copies; they are filled: {shape.Filling}.");
        return shape;
    }

    /// <summary>The value of each column a source lacks, read as the target column's type (the source column's when the target's is not known).</summary>
    private static IReadOnlyList<(string Column, object? Value)> DefaultValues(
        TableMappingConfig mapping, IReadOnlyList<ColumnMapping> filled, SourceTableRef source, IDriver sourceDriver, IDriver targetDriver)
    {
        var values = new List<(string, object?)>(filled.Count);
        foreach (var column in filled)
        {
            try
            {
                values.Add((column.SourceColumn, SourceDefaults.Value(mapping, column, ResolveDialect(sourceDriver), ResolveDialect(targetDriver))));
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
            {
                throw new SourceMismatchException(
                    $"Table mapping '{mapping.Name}': {source.Schema}.{source.Table} lacks the column '{column.SourceColumn}', and its default '{column.Default}' is not a value of the column's type ({ex.Message}).", ex);
            }
        }

        return values;
    }

    private async Task ThrowIfTargetTableMissingAsync(
        ReplicationTaskConfig task, IDriver sourceDriver, DbConnection sourceConnection, SourceTableRef source, TableRef target, TableMappingConfig mapping, CancellationToken cancellationToken)
    {
        if (ProvisioningResolution.CreateTargetTableIfMissing(task, mapping) || mapping.TargetColumns.Count > 0 || string.IsNullOrWhiteSpace(source.Table))
            return;

        var (targetConnection, targetDriver) = await OpenConnectionAsync(target.ConnectionName, cancellationToken);
        await using (targetConnection)
        {
            if (targetDriver is not IProvisioner provisioner)
                return;
            var sourceColumns = await sourceDriver.ListColumnsAsync(sourceConnection, source.Database, source.Schema, source.Table, cancellationToken);
            var (columns, _) = ProvisioningColumnBuilder.Build(ResolveDialect(sourceDriver), ProvisioningColumnBuilder.WithLacking(sourceColumns, mapping).WithKey(mapping.PrimaryKey), mapping.ColumnMappings);
            var writerKind = PipelineResolution.Writer(task, mapping).Kind;
            var plan = await provisioner.PlanAsync(targetConnection, new ProvisioningRequest(
                ProvisioningActions.CreateTargetTable, target, ReaderKind: null, ReaderOptions: new Dictionary<string, string>(), HistorizedProvisioning.Extend(ProvisioningColumnBuilder.WithSourceColumn(columns, mapping.SourceColumn), writerKind), writerKind), cancellationToken);
            if (plan.State == ProvisioningState.Missing)
                throw new TargetTableMissingException(mapping.Name, $"{target.Database}.{target.Schema}.{target.Table}");
        }
    }

    private async Task EnsureTargetTableProvisionedAsync(
        ReplicationTaskConfig task,
        IDriver sourceDriver, DbConnection sourceConnection, SourceTableRef source,
        IDriver targetDriver, DbConnection targetConnection, TableRef target,
        TableMappingConfig mapping, Guid runId, CancellationToken cancellationToken, bool reportColumns = true)
    {
        var mayCreate = ProvisioningResolution.CreateTargetTableIfMissing(task, mapping);
        var mayAlter = ProvisioningResolution.AlterTargetTableColumns(task, mapping);

        // The third reason to be here, and it is not a provisioning permission. A mapping
        // with an empty cache has something to learn from the target whether or not it may change it —
        // and a mapping provisioned by hand has both settings off, which is *why* it was provisioned by
        // hand, so the recovery below could never once fire for the case that needed it most.
        // This inspects; it never provisions. See `mayRunDdl`, which is what keeps that true.
        //
        // Tested first so the steady state pays nothing: a mapping whose cache is populated returns
        // here exactly as it always did, without a plan, a catalog read or a connection round trip.
        //
        // Not for a source that names no table. Planning needs the source's catalog, and a query
        // source has none to read — the same condition MappingColumnReader states in words. Such a
        // mapping cannot run on an empty cache either way; what
        // this avoids is answering it with a catalog error instead.
        var uncached = mapping.TargetColumns.Count == 0 && !string.IsNullOrWhiteSpace(source.Table);
        if ((!mayCreate && !mayAlter && !uncached) || targetDriver is not IProvisioner provisioner)
            return;

        // Said out loud, because it is the one case where a pass looks at catalogs nothing in its
        // configuration asked it to look at. It happens once — the next pass finds the cache filled and
        // returns at the gate above — and an operator reading "why did my provisioning-off run touch
        // the target's catalog" deserves the answer in the log rather than in this file.
        if (!mayCreate && !mayAlter)
            Log(runId, LogSeverity.Info,
                $"'{mapping.Name}': no target column metadata is cached, so this pass is inspecting the " +
                "target to recover it. Provisioning stays off — nothing will be created or altered.");

        var sourceColumns = await sourceDriver.ListColumnsAsync(
            sourceConnection, source.Database, source.Schema, source.Table, cancellationToken);
        var (columns, identityWarnings) = ProvisioningColumnBuilder.Build(
            ResolveDialect(sourceDriver), ProvisioningColumnBuilder.WithLacking(sourceColumns, mapping).WithKey(mapping.PrimaryKey), mapping.ColumnMappings);

        // The same extension the Setup card applies, so what an unattended pass creates and what an
        // operator previewed are one answer rather than two. The mapping's *effective* writer: a
        // mapping that overrides its way onto Scd2 needs the version columns provisioned, and one that
        // overrides its way off them must not get them.
        var writerKind = PipelineResolution.Writer(task, mapping).Kind;
        var provisioned = HistorizedProvisioning.Extend(ProvisioningColumnBuilder.WithSourceColumn(columns, mapping.SourceColumn), writerKind);

        ProvisioningRequest Request(string action) => new(
            action, target, ReaderKind: null, ReaderOptions: new Dictionary<string, string>(), provisioned,
            writerKind);

        // Create if the table is missing, alter if it is there and out of shape — the two are mutually
        // exclusive, and each is gated by its own resolved setting. A replication that creates missing
        // tables but does not want columns changed underneath it gets exactly that. Planned when there
        // is DDL to consider *or* a shape to learn: a create plan's Satisfied is precisely "the table
        // is there", which is the question an empty cache needs answered.
        var create = mayCreate || uncached
            ? await provisioner.PlanAsync(targetConnection, Request(ProvisioningActions.CreateTargetTable), cancellationToken)
            : null;

        var plan = create is { State: ProvisioningState.Missing or ProvisioningState.Unsupported }
            ? create
            // A satisfied create plan and no alter permission still leaves something to say — see the
            // cache decision below — so it is the create plan that stands rather than nothing.
            : mayAlter
                ? await provisioner.PlanAsync(targetConnection, Request(ProvisioningActions.AlterTargetTable), cancellationToken)
                : create;

        if (plan is null)
            return;

        var what = plan.Action == ProvisioningActions.CreateTargetTable ? "created" : "altered";

        // Which permission this particular plan's steps would need. Since `uncached` can now bring a
        // plan back that no setting authorised, the authorisation is asked of the plan in hand rather
        // than inferred from having got this far — a mapping with both settings off reaches a Missing
        // create plan and runs none of it.
        var mayRunDdl = plan.Action == ProvisioningActions.CreateTargetTable ? mayCreate : mayAlter;

        if (plan.State == ProvisioningState.Unsupported)
        {
            // Only where DDL was actually wanted. "Cannot be auto-created" is a non-sequitur to a
            // mapping that never asked for anything to be created.
            if (!mayRunDdl)
                return;

            foreach (var warning in plan.Warnings)
                Log(runId, LogSeverity.Warning, $"'{mapping.Name}': target table cannot be auto-{what} — {warning}");
            return;
        }

        // Whether this pass has DDL to run and whether it has something to record about the target's
        // shape are two questions. DDL having run is one reason to record; the other is a
        // target already in shape whose shape has never been cached — which is the state that made
        // this gap survive into a *second* pass, and the reason a report that fails to land costs one
        // more pass rather than an operator's manual Refresh. Nothing to record when the plan could
        // not be worked out at all: there is no table this pass can vouch for.
        // A table that is not there, a mapping with no picture of it and no permission to create it: nothing this pass can do will work, and the cause is not a stale cache but a setup nobody
        // applied yet (plan 28c E21, owner 2026-11-15). Refused in those words, naming the table, rather than with the cache's "Refresh metadata", which cannot help.
        if (plan.State == ProvisioningState.Missing && !mayRunDdl && uncached && plan.Action == ProvisioningActions.CreateTargetTable)
            throw new TargetTableMissingException(mapping.Name, $"{target.Database}.{target.Schema}.{target.Table}");

        var ddlRan = plan.State == ProvisioningState.Missing && mayRunDdl;
        var uncachedButInShape = plan.State == ProvisioningState.Satisfied && mapping.TargetColumns.Count == 0;
        if (!ddlRan && !uncachedButInShape)
            return;

        if (ddlRan)
        {
            foreach (var warning in identityWarnings.Concat(plan.Warnings))
                Log(runId, LogSeverity.Warning, $"'{mapping.Name}': {warning}");

            foreach (var step in plan.Steps)
            {
                using var cmd = targetConnection.CreateTimedCommand();
                cmd.CommandText = step.CommandText;
                await cmd.ExecuteNonQueryAsync(cancellationToken);
                Log(runId, LogSeverity.Info, $"'{mapping.Name}': target table {what} — {step.CommandText}");
            }
        }

        await CacheProvisionedTargetColumnsAsync(
            task, targetDriver, targetConnection, target, mapping, runId, cancellationToken, reportColumns);
    }

    /// <summary>The columns of each target past the first of a mapping of several targets, as its catalog gave them in this run, by replication, mapping and table.</summary>
    private readonly ConcurrentDictionary<string, List<CachedColumn>> _otherTargetColumns = new(StringComparer.Ordinal);

    /// <summary>
    /// The columns of a target past the first of a mapping of several targets: the mapping file caches its first target's, and another target, on another engine perhaps,
    /// has types of its own. Read from the target's catalog once in a run; empty when the table is not there yet, which provisioning then creates or reports.
    /// Design: DbDataSync/docs/replication-concepts.md#one-source-into-several-targets
    /// </summary>
    private async Task<List<CachedColumn>> OtherTargetColumnsAsync(
        ReplicationTaskConfig task, TableMappingConfig mapping, IDriver targetDriver, DbConnection targetConnection, TableRef target, CancellationToken cancellationToken)
    {
        var key = string.Join('\u0000', task.Name, mapping.Name, target.ConnectionName, target.Schema, target.Table);
        if (_otherTargetColumns.TryGetValue(key, out var known))
            return known;

        var columns = await targetDriver.ListColumnsAsync(targetConnection, target.Database, target.Schema, target.Table, cancellationToken);
        var cached = columns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity, c.KeyOrdinal)).ToList();
        if (cached.Count > 0)
            _otherTargetColumns[key] = cached;
        return cached;
    }

    /// <summary>
    /// Puts the target's shape into the mapping's column cache (<c>TargetColumns</c>), now that provisioning can vouch for
    /// it — in memory for this pass, and reported to the config owner for every pass after it.
    /// <para>
    /// **Read back from the catalog, not taken from the plan.** The plan's <c>provisioned</c> list is
    /// what was asked for; the cache's contract (see <see cref="CachedColumn"/>) is what somebody saw
    /// when they last looked, and only the catalog can answer the three things that differ. A
    /// <see cref="ProvisioningColumn"/> carries a <c>DbDataKit.Dialect.CanonicalType</c> rather than the native
    /// type the target rendered it to, which is the string staging builds its own DDL from; it carries
    /// no identity flag, which is what a writer decides <c>IDENTITY_INSERT</c> on; and on the alter
    /// path it names only the mapped columns, so caching it would report a narrower table than the one
    /// that is there. Reading the catalog is also, exactly, what Refresh metadata does — so the cache
    /// has one answer in it rather than two that can disagree.
    /// </para>
    /// <para>
    /// This is a live introspection inside a run, which the cache-only pipeline otherwise has none of. It is the same
    /// exemption provisioning already takes: this method's caller reads the *source* catalog on every
    /// pass it runs, because provisioning cannot be planned without looking. The exemption is
    /// provisioning's, not the pipeline's.
    /// </para>
    /// </summary>
    private async Task CacheProvisionedTargetColumnsAsync(
        ReplicationTaskConfig task, IDriver targetDriver, DbConnection targetConnection, TableRef target,
        TableMappingConfig mapping, Guid runId, CancellationToken cancellationToken, bool reportColumns = true)
    {
        IReadOnlyList<ColumnMetadata> columns;
        try
        {
            columns = await targetDriver.ListColumnsAsync(
                targetConnection, target.Database, target.Schema, target.Table, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            // Warned, not thrown. Whatever this leaves the pass unable to do it will say for itself a
            // moment later, in MetadataNotCachedException's own words — which name the mapping and the
            // action to take. Failing here would replace that with this.
            Log(runId, LogSeverity.Warning,
                $"'{mapping.Name}': the target's shape could not be read back after provisioning it — " +
                $"{ex.Message}");
            return;
        }

        if (columns.Count == 0)
            return;

        var cached = columns
            .Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity, c.KeyOrdinal))
            .ToList();

        // This pass first, and without waiting on anything: every consumer after this point reads the
        // object this method was handed, and a table this run created itself is not a table it should
        // need a round trip's permission to write to.
        mapping.TargetColumns = cached;

        // Then the durable half, which is what fixes every pass after this one — those load the mapping
        // fresh and would otherwise find the same empty cache. Best-effort by design: see
        // IRunnerConfig.ReportProvisionedTargetColumns.
        // (a target past the first of a mapping of several targets is not the one the file caches)
        if (reportColumns)
            runnerConfig.ReportProvisionedTargetColumns(task.Name, mapping.Name, cached);

        Log(runId, LogSeverity.Info,
            $"'{mapping.Name}': cached the provisioned target's {cached.Count} column(s) — " +
            $"{string.Join(", ", cached.Select(c => c.Name))}.");
    }

    /// <summary>
    /// Runs one point's hook list, in declared order. Target hooks run on the pipeline's own
    /// <paramref name="targetConnection"/>; a source hook opens its own connection, lazily and only
    /// once even if several hooks in the list want it, and disposes it before returning — the
    /// <c>MsSqlChangeTrackingReader</c>'s doc comment is the reason (MARS does not help a second
    /// command issued on the connection a streaming reader is mid-read on).
    /// </summary>
    private async Task RunHooksAsync(
        string point,
        IReadOnlyList<HookConfig>? hooks,
        HookRenderContext context,
        DbConnection targetConnection,
        SqlDialect targetDialect,
        string sourceConnectionName,
        SqlDialect sourceDialect,
        string mappingName,
        Guid runId,
        CancellationToken cancellationToken)
    {
        if (hooks is null || hooks.Count == 0)
            return;

        DbConnection? sourceHookConnection = null;
        try
        {
            foreach (var hook in hooks)
            {
                var (sql, declaredParameterValues) = ResolveHookBody(hook);
                DbConnection connection;
                SqlDialect dialect;
                if (hook.Connection == HookConnectionSide.Source)
                {
                    sourceHookConnection ??= (await OpenConnectionAsync(sourceConnectionName, cancellationToken)).Connection;
                    connection = sourceHookConnection;
                    dialect = sourceDialect;
                }
                else
                {
                    connection = targetConnection;
                    dialect = targetDialect;
                }

                var statement = HookRenderer.Render(dialect, sql, declaredParameterValues, context);
                var label = hook.Name ?? hook.Hook ?? "inline";
                await ExecuteHookStatementAsync(
                    connection, dialect, statement, label, point, hook.Connection.ToString(), hook.OnError,
                    mappingName, runId, cancellationToken);
            }
        }
        finally
        {
            if (sourceHookConnection is not null)
                await sourceHookConnection.DisposeAsync();
        }
    }

    /// <summary>The SQL and the declared-parameter values behind one hook entry: <see cref="HookConfig.Sql"/>
    /// verbatim for an inline entry, or a named hook's own code plus the values its binding supplied.</summary>
    private (string Sql, IReadOnlyDictionary<string, string> DeclaredParameterValues) ResolveHookBody(HookConfig hook) =>
        hook.Sql is { } inline
            ? (inline, new Dictionary<string, string>())
            : (configRepository.LoadScript(hook.Hook!).Code, hook.Parameters);

    /// <summary>
    /// Runs one already-rendered statement and logs it, at Info, every time — a generated hook logs the
    /// statement text as well as the count/elapsed every config-driven hook logs, because a script
    /// emitting DDL nobody can read after the fact is precisely the failure this exists to prevent.
    /// <paramref name="onError"/> is always <see cref="HookErrorMode.Fail"/> for a C#-generated
    /// statement — there is no config knob for a script's own statements to opt into Warn.
    /// </summary>
    private async Task ExecuteHookStatementAsync(
        DbConnection connection, SqlDialect dialect, HookStatement statement, string label, string point,
        string side, HookErrorMode onError, string mappingName, Guid runId, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var cmd = connection.CreateTimedCommand();
            cmd.CommandText = statement.CommandText;
            foreach (var parameter in statement.Parameters)
                cmd.AddParameter(dialect.ParameterName(parameter.Name), parameter.Value);

            var rowsAffected = await cmd.ExecuteNonQueryAsync(cancellationToken);
            Log(runId, LogSeverity.Info,
                $"'{mappingName}' hook '{label}' ({point}, {side}): {rowsAffected} row(s) affected, " +
                $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}ms. {statement.CommandText}");
        }
        catch (DbException ex)
        {
            var message = $"'{mappingName}' hook '{label}' ({point}) failed: {DriverFailures.Describe(ex)}";
            if (onError == HookErrorMode.Warn)
                Log(runId, LogSeverity.Warning, message);
            else
                throw new InvalidOperationException(message, ex);
        }
    }

    /// <summary>
    /// Fetches both sides' columns fresh on every call, deliberately not cached across a pass: a
    /// schema-evolution hook's whole point is to react to the source having gained a column, and
    /// caching this lookup would be exactly the thing that silently breaks it later.
    /// </summary>
    private async Task<LifecycleHookContext> BuildLifecycleHookContextAsync(
        string point,
        IDriver sourceDriver, DbConnection sourceConnection, SourceTableRef source,
        IDriver targetDriver, DbConnection targetConnection, TableRef target,
        IReadOnlyList<ColumnMapping> columnMappings,
        IScriptDialect sourceScriptDialect, IScriptDialect targetScriptDialect,
        HookRunFacts facts, ScriptParameters parameters,
        Guid runId, string mappingName, CancellationToken cancellationToken)
    {
        var sourceColumns = await sourceDriver.ListColumnsAsync(
            sourceConnection, source.Database, source.Schema, source.Table, cancellationToken);
        var targetColumns = await targetDriver.ListColumnsAsync(
            targetConnection, target.Database, target.Schema, target.Table, cancellationToken);

        return new LifecycleHookContext(
            point, source, target, columnMappings, sourceColumns, targetColumns,
            sourceScriptDialect, targetScriptDialect, facts, parameters,
            message => Log(runId, LogSeverity.Info, $"[{mappingName}] {message}"));
    }

    /// <summary>
    /// The escape hatch runs last: at a point with both a configured list and a bound
    /// <see cref="ILifecycleHook"/>, the configured statements already ran (visible in the config diff
    /// and git log) before this is called. Only invoked for a point the script actually
    /// <see cref="ILifecycleHook.DeclarePoints"/>d, so a mapping with no bound script — the overwhelming
    /// majority — never builds a <see cref="LifecycleHookContext"/> at all.
    /// </summary>
    private async Task RunLifecycleHookStatementsAsync(
        string point, ILifecycleHook hook, LifecycleHookContext context,
        DbConnection targetConnection, SqlDialect targetDialect, string mappingName, Guid runId, CancellationToken cancellationToken)
    {
        IReadOnlyList<HookStatement> statements;
        try
        {
            statements = hook.BuildStatements(point, context);
        }
        catch (Exception ex) when (ex is not ScriptExecutionException)
        {
            throw new ScriptExecutionException($"The lifecycle-hook script threw building statements for '{point}': {ex.Message}", ex);
        }

        foreach (var statement in statements)
            await ExecuteHookStatementAsync(
                targetConnection, targetDialect, statement, "generated", point, "Target", HookErrorMode.Fail,
                mappingName, runId, cancellationToken);
    }

    /// <summary>
    /// The dialect a driver speaks. Was a per-engine switch here (and a second one in the script
    /// adapter below it) until a driver could name its own through <see cref="IDialectProvider"/>
    /// — two switches in two processes that every new driver had to remember to extend.
    /// </summary>
    private static SqlDialect ResolveDialect(IDriver driver) =>
        (driver as IDialectProvider)?.Dialect
        ?? throw new InvalidOperationException(
            $"The '{driver.DriverType}' driver does not name a SQL dialect.");

    /// <summary>
    /// What this pass processes, in order: the one segment a BulkLoad work item carries, or the
    /// mapping's own configured default segmenting, or a single null meaning "the whole thing".
    /// <para>
    /// **Read from the mapping, not from <c>readerOptions["segments"]</c>.** That option is no longer
    /// consulted at all — segmenting is a property of the table mapping, and it lives on
    /// one with a real editor rather than leaving it as hand-typed JSON in a stringly-typed bag. A
    /// config still carrying the old option behaves as if it had none; this is a documented breaking
    /// change, deliberately without a migration.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyList<BatchReloadSegment?>> ResolveSegmentsAsync(
        IChangeReader reader,
        DbConnection sourceConnection,
        DbConnection targetConnection,
        SourceTableRef source,
        WorkItem item,
        ReplicationTaskConfig task,
        TableMappingConfig mapping,
        IScriptDialect sourceDialect,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(item.SegmentJson))
        {
            var requested = SegmentSerializer.Deserialize(item.SegmentJson);
            Log(item.RunId, LogSeverity.Info,
                $"'{mapping.Name}': this {item.RunKind} request carries its own segment ({requested?.Describe() ?? "whole table"}); " +
                "the mapping's default segmenting is not used.");
            return [requested];
        }

        if (mapping.DefaultSegmenting.Count == 0)
        {
            Log(item.RunId, LogSeverity.Info,
                $"'{mapping.Name}': no default segmenting is configured, so this {item.RunKind} pass reads the whole table in one query.");
            return [null];
        }

        IReadOnlyList<BatchReloadSegment> segments = mapping.DefaultSegmenting;
        Log(item.RunId, LogSeverity.Info,
            $"'{mapping.Name}': default segmenting has {segments.Count} entr{(segments.Count == 1 ? "y" : "ies")}: " +
            $"{DescribeSegments(segments)}.");

        // Custom markers first, and every pass, because that is the whole point of one: a strategy
        // flagging "the last three months" has to be re-evaluated against today, not against the day
        // somebody configured it. Only its selected candidates run — an unattended pass takes what the
        // strategy decided, not everything it could imagine.
        segments = await CustomSegments.ExpandAsync(
            task, mapping, segments,
            new SegmentingConnections(sourceConnection, targetConnection, SourceColumnsOrNull: null, sourceDialect),
            cancellationToken,
            message => Log(item.RunId, LogSeverity.Info, $"'{mapping.Name}': {message}"));

        // Auto segments are resolved against the source's actual value range, so they're expanded
        // here rather than at config-save time — the range moves as the table does. The column's *type*
        // (as opposed to the value range, which still samples live) comes from mapping.SourceColumns —
        // already loaded here, previously unused for this call.
        if (reader is ISegmentExpandingReader expanding)
            segments = await expanding.ExpandAutoSegmentsAsync(
                sourceConnection, source, segments, mapping.SourceColumns, mapping.Name, mapping.ColumnMappings,
                mapping.Relationships,
                mapping.RelationshipColumns.ToDictionary(
                    kv => kv.Key, IReadOnlyList<CachedColumn> (kv) => kv.Value, StringComparer.OrdinalIgnoreCase),
                cancellationToken);

        // Said every pass, not only when there is more than one: "this pass resolved to nothing" and
        // "this pass is one query" are both invisible otherwise, and both look like a slow run.
        if (segments.Count == 0)
            Log(item.RunId, LogSeverity.Warning,
                $"'{mapping.Name}': segmenting resolved to no segments (a custom strategy selected none of its candidates), " +
                "so this pass reads and writes nothing.");
        else
            Log(item.RunId, LogSeverity.Info,
                $"'{mapping.Name}': segmenting resolved to {segments.Count} segment(s) to run in order: {DescribeSegments(segments)}.");

        return [.. segments];
    }

    private static string DescribeSegments(IReadOnlyList<BatchReloadSegment> segments)
    {
        const int shown = 20;
        var text = string.Join("; ", segments.Take(shown).Select(s => s.Describe()));
        return segments.Count > shown ? $"{text}; … and {segments.Count - shown} more" : text;
    }

    /// <summary>
    /// Logs the statements this segment's reader, staging provider and writer are about to run, taken
    /// from their own <see cref="IStatementPreview"/> — the same descriptions the Preview screen shows,
    /// built from the same inputs, so the run log says what ran rather than what someone reconstructed.
    /// Best effort: a component that cannot describe itself, or a failure while describing, is logged
    /// and never stops the pass.
    /// </summary>
    private async Task LogPlannedStatementsAsync(
        Guid runId, string mappingName, string scope,
        IChangeReader reader, DbConnection sourceConnection, IReadOnlyDictionary<string, string> readerOptions,
        IStagingProvider stagingProvider, IReadOnlyDictionary<string, string> cacheOptions,
        IChangeWriter writer, IReadOnlyDictionary<string, string> writerOptions,
        DbConnection targetConnection, SourceTableRef source, TableRef target,
        IReadOnlyList<ColumnMapping> columnMappings, IReadOnlyList<ColumnMapping> stagedColumnMappings, IReadOnlyList<ColumnMapping> writtenColumnMappings,
        TableMappingConfig mapping, string? previousWatermark, CancellationToken cancellationToken)
    {
        try
        {
            var sourceColumns = mapping.SourceColumns.Select(c => c.ToColumnMetadata()).ToList().WithKey(mapping.PrimaryKey);
            var targetColumns = mapping.TargetColumns.Select(c => c.ToColumnMetadata()).ToList();
            var relationshipColumns = mapping.RelationshipColumns.ToDictionary(
                kv => kv.Key, IReadOnlyList<ColumnMetadata> (kv) => kv.Value.Select(c => c.ToColumnMetadata()).ToList(),
                StringComparer.OrdinalIgnoreCase);

            // each stage described with the columns it is given: the staging and the write carry the source column the reader does not read
            PreviewRequest Request(DbConnection connection, IReadOnlyDictionary<string, string> options, IReadOnlyList<ColumnMapping> columns) => new(
                connection, source, target, columns, options, previousWatermark,
                sourceColumns, targetColumns, mapping.Relationships, relationshipColumns);

            var stages = new (string Stage, object Component, PreviewRequest Request)[]
            {
                ("source read", reader, Request(sourceConnection, readerOptions, columnMappings)),
                ("staging", stagingProvider, Request(targetConnection, cacheOptions, stagedColumnMappings)),
                ("write", writer, Request(targetConnection, writerOptions, writtenColumnMappings)),
            };

            foreach (var (stage, component, request) in stages)
            {
                if (component is not IStatementPreview describable)
                {
                    Log(runId, LogSeverity.Info, $"'{mappingName}' ({scope}) {stage}: this component does not describe its statements.");
                    continue;
                }

                foreach (var statement in await describable.DescribeAsync(request, cancellationToken))
                {
                    if (string.IsNullOrWhiteSpace(statement.Sql))
                        continue;
                    Log(runId, LogSeverity.Info, $"'{mappingName}' ({scope}) {stage} — {statement.Title}:\n{statement.Sql}");
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log(runId, LogSeverity.Warning, $"'{mappingName}' ({scope}): the statements could not be listed — {DriverFailures.Describe(ex)}");
        }
    }

    /// <summary>Built from the script host this executor already has, rather than injected: a worker
    /// that never meets a custom segment never runs anything through it.</summary>
    private CustomSegmentExpansion CustomSegments => field ??= new(new SegmentingStrategyRunner(scriptHost), configRepository.LoadConnection);

    /// <summary>Injects the work item's segment into a per-iteration copy of one role's options under
    /// the well-known key. All three roles get it: the reader needs it to scope what it reads, and a
    /// reconciling writer needs the same scope to know which target rows the reload is accountable
    /// for. The configured options dictionary is never mutated — it's shared across every item this
    /// worker processes.</summary>
    /// <summary>
    /// The writer's options with a <c>naturalKey</c> derived from the source's primary key, when the
    /// SCD Type 2 writer is running and nobody stated one.
    /// <para>
    /// A per-call copy, never a write into the configured dictionary, for the reason
    /// <see cref="WithSegment"/> copies: that dictionary is loaded config shared by everything reading
    /// this mapping, and a derivation belongs to this pass.
    /// </para>
    /// <para>
    /// Deriving nothing injects nothing. <c>Scd2Writer.ApplyAsync</c> then fails on its own required-option
    /// check with a message naming what is missing, which is a better failure than one invented here —
    /// and is exactly what happened before this existed.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> WithDerivedNaturalKeyAsync(
        string writerKind, IReadOnlyDictionary<string, string> options,
        IDriver sourceDriver, DbConnection sourceConnection, SourceTableRef source,
        TableMappingConfig mapping, Guid runId, CancellationToken cancellationToken)
    {
        if (writerKind != GenericDriverKinds.Scd2 && writerKind != GenericDriverKinds.KeyReconcileScd2Close)
            return options;

        // A stated key wins outright — at either level, since the mapping's override has already
        // replaced the replication's stage by the time this sees it.
        if (options.TryGetValue(Scd2Writer.NaturalKeyOption, out var stated) && !string.IsNullOrWhiteSpace(stated))
            return options;

        var sourceColumns = await sourceDriver.ListColumnsAsync(
            sourceConnection, source.Database, source.Schema, source.Table, cancellationToken);
        var derived = NaturalKeyDerivation.Derive(sourceColumns.WithKey(mapping.PrimaryKey), mapping.ColumnMappings);
        if (derived.Count == 0)
            return options;

        Log(runId, LogSeverity.Info,
            $"'{mapping.Name}': natural key derived from the source's primary key — {NaturalKeyDerivation.Format(derived)}.");

        return new Dictionary<string, string>(options, StringComparer.Ordinal)
        {
            [Scd2Writer.NaturalKeyOption] = NaturalKeyDerivation.Format(derived),
        };
    }

    /// <summary>
    /// The scope a source's pass writes in: the rows that carry the source's name, so a writer that replaces its scope replaces that source's rows and leaves the other sources'.
    /// A pass with no source name keeps its own segment. A source's pass is never divided further: the mapping's validation refuses segmenting with a source column.
    /// </summary>
    private static BatchReloadSegment? SourceScope(TableMappingConfig mapping, string? sourceName, BatchReloadSegment? segment)
    {
        if (sourceName is null || mapping.SourceColumn is not { } column)
            return segment;
        if (segment is not (null or FullSegment))
            throw new ConfigValidationException(
                $"Table mapping '{mapping.Name}' declares the source column '{column.Name}', and this pass asks for the segment '{segment.Describe()}'; a pass of one source reads and replaces that whole source.");
        return new ListSegment(column.Name, [sourceName]);
    }

    private static IReadOnlyDictionary<string, string> WithSegment(
        IReadOnlyDictionary<string, string> options, BatchReloadSegment? segment) =>
        segment is null
            ? options
            : new Dictionary<string, string>(options, StringComparer.Ordinal)
            {
                [SegmentSerializer.SegmentOptionKey] = SegmentSerializer.Serialize(segment),
            };

    /// <summary>Injects a work item's <c>DeleteGuard</c> override into a per-iteration copy
    /// of the writer's options, mirroring <see cref="WithSegment"/> exactly — null (no override, the
    /// overwhelming majority of items, including every Primary/BulkLoad/Verification one) leaves the
    /// options untouched, so <see cref="DeleteGuardOption.Read"/> falls back to whatever the writer's
    /// own configured/default guard is.</summary>
    private static IReadOnlyDictionary<string, string> WithGuard(
        IReadOnlyDictionary<string, string> options, string? deleteGuardJson) =>
        deleteGuardJson is null
            ? options
            : new Dictionary<string, string>(options, StringComparer.Ordinal)
            {
                [DeleteGuardOption.OptionKey] = deleteGuardJson,
            };

    /// <summary>A connection the drain's planner asks the source a question over (the polling gate's change counter, plan 28c E11): opened the way a pass opens its own, so a login, a library and a failure read the same.</summary>
    public async Task<DbConnection> OpenPlanningConnectionAsync(string connectionName, CancellationToken cancellationToken) =>
        (await OpenConnectionAsync(connectionName, cancellationToken)).Connection;

    /// <summary>A connection and the driver that speaks to it, for what divides a segment or estimates a table (plan 28c E11b): the same way a pass opens one.</summary>
    public Task<(DbConnection Connection, IDriver Driver)> OpenPlanningConnectionWithDriverAsync(string connectionName, CancellationToken cancellationToken) =>
        OpenConnectionAsync(connectionName, cancellationToken);

    private async Task<(DbConnection Connection, IDriver Driver)> OpenConnectionAsync(
        string connectionName, CancellationToken cancellationToken)
    {
        var config = configRepository.LoadConnection(connectionName);
        var driver = driverRegistry.Get(config.DriverType);
        var connection = await OpenAsync(config, driver, cancellationToken);
        return (connection, driver);
    }

    /// <summary>
    /// The second half of <see cref="OpenConnectionAsync"/>, split out for the one caller that has
    /// already had to resolve <paramref name="driver"/> from <paramref name="config"/> itself — to
    /// decide a reader and a read intent before spending a connection on a pass that turns out not to
    /// be allowed to run.
    /// </summary>
    private Task<DbConnection> OpenAsync(
        ConnectionConfig config, IDriver driver, CancellationToken cancellationToken) =>
        OpenWithRunLoginAsync(config, driver, libraryRegistry, repoRoot, secretStore, cancellationToken);

    /// <summary>A connection opened with the connection's run login (plan 28c, E20), the way a pass opens one; the provisioning task on a runner opens its connections the same way (E21).</summary>
    internal static async Task<DbConnection> OpenWithRunLoginAsync(
        ConnectionConfig config, IDriver driver, LibraryRegistry libraryRegistry, string repoRoot, SecretStore secretStore, CancellationToken cancellationToken)
    {
        // This process is spawned fresh per replication and may be the very first thing to
        // ever touch a given built-in driver — nothing guarantees the API already opened a connection
        // for it first. See BuiltInDriverLibraries's own doc comment.
        await BuiltInDriverLibraries.EnsureInstalledAsync(libraryRegistry, repoRoot, config.DriverType, cancellationToken);

        // A pass reads the source and writes the target with the connection's run login (plan 28c, E20); the read login is the server's own, for browsing, and a runner never holds it.
        config = config.ForRole(CredentialRole.Run);
        var credential = config.AuthMode == AuthMode.SqlAuth
            ? secretStore.Resolve(config.CredentialSecretRef!)
            : null;

        var connection = driver.CreateConnection(config, credential);
        try
        {
            await connection.OpenAsync(cancellationToken);
        }
        catch (DbException ex)
        {
            connection.Dispose();
            throw new ConnectivityException(config.Name, ex, config.DriverType);
        }

        return connection;
    }

    private void Log(Guid runId, LogSeverity level, string message) => state.Log(runId, level, message);

    /// <summary>
    /// What a script generating SQL for this engine is told about it. A driver that names no dialect —
    /// an ODBC or JDBC driver reaching an arbitrary engine — cannot support the slots that generate
    /// SQL, and says so here rather than at the point a script tries to quote something.
    /// </summary>
    private static IScriptDialect ScriptDialectFor(IDriver driver) =>
        ScriptDialectAdapter.For(driver)
        ?? throw new InvalidOperationException(
            $"The '{driver.DriverType}' driver does not name a SQL dialect, so scripts cannot generate SQL for it.");

    private sealed class ConnectivityException(string connectionName, Exception inner, string driverType)
        : Exception($"Failed to open connection '{connectionName}': {DriverFailures.Describe(inner, driverType)}", inner);
}

