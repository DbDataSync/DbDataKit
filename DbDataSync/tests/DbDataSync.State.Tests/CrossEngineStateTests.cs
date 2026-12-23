using DbDataKit.Sync.Core.Config;

namespace DbDataSync.State.Tests;

/// <summary>
/// The state store, against a real SQL Server and a real PostgreSQL — phase 63.
/// <para>
/// Every test runs on all three engines, SQLite included. That is the point: the value of these is
/// not "MSSQL works" but "MSSQL, Postgres and SQLite answer identically", and a suite that only ran
/// on the new engines could not say that. SQLite needs no server, so it is covered even when the
/// containers are not running.
/// </para>
/// <para>
/// Category=Integration: the other two need the servers <c>tools/dev-harness</c> and
/// <c>docker-compose.yml</c> stand up, the same ones every other integration test here uses.
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public sealed class CrossEngineStateTests : IClassFixture<LibraryInstallFixture>, IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("dbdatasync-xengine-").FullName;
    private readonly List<StateEngineFixture> _fixtures = [];
    private readonly DbDataKit.Sync.Libraries.LibraryRegistry _libraries;

    public CrossEngineStateTests(LibraryInstallFixture libraries) => _libraries = libraries.Registry;

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
        Directory.Delete(_tempDir, recursive: true);
    }

    private StateDatabase Open(string engine)
    {
        if (engine == StateEngineIds.Sqlite)
            return new StateDatabase(Path.Combine(_tempDir, $"{Guid.NewGuid():N}.db"));

        var fixture = new StateEngineFixture(engine, _libraries);
        _fixtures.Add(fixture);
        return fixture.Database;
    }

    public static TheoryData<string> Engines => [StateEngineIds.Sqlite, StateEngineIds.SqlServer, StateEngineIds.Postgres];

    /// <summary>
    /// The DDL renders and applies. Nothing else in this file can pass if this does not, but it fails
    /// with a readable message about the statement rather than about a missing table.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void TheSchemaIsCreated(string engine)
    {
        var database = Open(engine);

        // Every table, reached through a query rather than a catalog read — the catalog is spelled
        // differently on each engine, and "can I select from it" is the question that matters.
        foreach (var table in new[]
        {
            "sync_state.run_detail", "sync_state.change_check", "sync_state.verification_result", "sync_state.bulk_load_batch",
            "runs.run", "runs.run_log", "scheduling.work_item", "scheduling.run_lock", "scheduling.job_pause", "notifications.notification", "audit.entry",
            "runner_progress.checkpoint_head", "runner_progress.checkpoint_part", "runner_progress.checkpoint_history",
        })
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(connection, $"SELECT COUNT(*) FROM {{table:{table}}};");
            Assert.Equal(0, Convert.ToInt32(cmd.ExecuteScalar()));
        }
    }

    /// <summary>
    /// Phase 133: the bulk-load batch table, and the column of a run that names its batch, exist on a freshly created database on every engine (E14: <c>sync_state.bulk_load_batch</c> and
    /// <c>sync_state.run_detail.bulk_load_batch_id</c>).
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void BulkLoadBatchesAndItsColumnExistUnderTheirRenamedNames(string engine)
    {
        var database = Open(engine);

        using (var connection = database.OpenConnection())
        using (var cmd = database.Command(connection, "SELECT COUNT(*) FROM {table:sync_state.bulk_load_batch};"))
            Assert.Equal(0, Convert.ToInt32(cmd.ExecuteScalar()));

        using (var connection = database.OpenConnection())
        using (var cmd = database.Command(connection, "SELECT bulk_load_batch_id FROM {table:sync_state.run_detail};"))
            cmd.ExecuteScalar();
    }

    /// <summary>Reopening applies nothing twice — the version is recorded, wherever each engine keeps
    /// it (a pragma on one, a table on the other two).</summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void ReopeningDoesNotReapplyMigrations(string engine)
    {
        var database = Open(engine);
        var store = new TaskRunStore(database);
        store.UpsertTask("crm-sync", enabled: true);

        // OpenConnection re-verifies the schema on every call; if that re-ran the migrations, this row
        // would be gone with the table it lives in.
        using (var _ = database.OpenConnection()) { }
        using (var _ = database.OpenConnection()) { }

        Assert.False(store.IsPaused("crm-sync"));
        Assert.Equal((false, null), store.GetPauseState("crm-sync"));
    }

    /// <summary>The upsert idiom: insert, then overwrite, never two rows and never an error.</summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void UpsertOverwritesRatherThanDuplicating(string engine)
    {
        var database = Open(engine);
        var watermarks = new ChangeWatermarkStore(database);

        watermarks.SetWatermark("crm-sync", "orders", "dbo.Orders", "100");
        watermarks.SetWatermark("crm-sync", "orders", "dbo.Orders", "200");

        Assert.Equal("200", watermarks.GetWatermark("crm-sync", "orders", "dbo.Orders"));
        Assert.Null(watermarks.GetWatermark("crm-sync", "orders", "dbo.Customers"));
    }

    /// <summary>
    /// Insert-or-ignore, which is what makes a lock a lock: the second caller is refused rather than
    /// given a second row, and is not thrown at either.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void ALockIsGrantedOnceAndRefusedAfterwards(string engine)
    {
        var database = Open(engine);
        var locks = new RunLockStore(database);

        Assert.True(locks.TryAcquire("crm-sync", RunKind.Primary, "orders", Guid.NewGuid()));
        Assert.False(locks.TryAcquire("crm-sync", RunKind.Primary, "orders", Guid.NewGuid()));

        // A different mapping is a different lock — the whole reason the key is composite.
        Assert.True(locks.TryAcquire("crm-sync", RunKind.Primary, "customers", Guid.NewGuid()));

        locks.Release("crm-sync", RunKind.Primary, "orders");
        Assert.True(locks.TryAcquire("crm-sync", RunKind.Primary, "orders", Guid.NewGuid()));
    }

    /// <summary>
    /// The partial unique index, which is the one construct that had no direct equivalent on all three
    /// engines. Enqueuing the same work twice while the first is in flight returns the first's RunId;
    /// once it is finished, the same work can be queued again.
    /// <para>
    /// The second half is what a naive port gets wrong: an insert-or-ignore that ignores the index's
    /// predicate reads as "one row per mapping for all time", and a mapping that had ever run could
    /// never be queued again. That failure is silent, and this is what catches it.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void TheQueueAllowsOneInFlightRow_AndAnotherOnceItIsDone(string engine)
    {
        var database = Open(engine);
        var queue = new WorkQueueStore(database);

        var first = queue.Enqueue("crm-sync", RunKind.Primary, "orders");
        var second = queue.Enqueue("crm-sync", RunKind.Primary, "orders");
        Assert.Equal(first, second);

        var claimed = queue.TryClaimNext("crm-sync", "worker-1");
        Assert.NotNull(claimed);
        queue.MarkDone(claimed!.Id);

        var third = queue.Enqueue("crm-sync", RunKind.Primary, "orders");
        Assert.NotEqual(first, third);
    }

    /// <summary>Row limiting — <c>LIMIT</c> on two engines and <c>OFFSET/FETCH</c> on the third, which
    /// also has to agree about which rows are the most recent.</summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void HistoryRespectsItsLimit_AndItsOrder(string engine)
    {
        var database = Open(engine);
        var store = new TaskRunStore(database);

        for (var i = 0; i < 5; i++)
            store.SetPaused("crm-sync", paused: i % 2 == 0, note: $"note {i}", performedBy: "ada");

        var all = store.GetPauseHistory("crm-sync");
        Assert.Equal(5, all.Count);

        var limited = store.GetPauseHistory("crm-sync", limit: 2);
        Assert.Equal(2, limited.Count);
        Assert.Equal("note 4", limited[0].Note);
        Assert.Equal("note 3", limited[1].Note);
    }

    /// <summary>
    /// The auto-assigned key — <c>AUTOINCREMENT</c>, <c>IDENTITY</c> and <c>GENERATED ALWAYS</c> — has
    /// to produce an increasing sequence on all three, because the pause history is ordered by it
    /// rather than by a timestamp precisely so that two actions in the same tick keep their order.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void GeneratedKeysIncrease(string engine)
    {
        var database = Open(engine);
        var store = new TaskRunStore(database);

        store.SetPaused("crm-sync", paused: true, note: "first", performedBy: "ada");
        store.SetPaused("crm-sync", paused: false, note: "second", performedBy: "ada");
        store.SetPaused("crm-sync", paused: true, note: "third", performedBy: "ada");

        var ids = store.GetPauseHistory("crm-sync").Select(e => e.Id).ToList();
        Assert.Equal(ids.OrderByDescending(id => id), ids);
        Assert.Equal(3, ids.Distinct().Count());
    }

    /// <summary>A run's full lifecycle, including the seven nullable timing columns and the GUID key
    /// round-tripping as each engine's text type.</summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void ARunRoundTrips(string engine)
    {
        var database = Open(engine);
        var queue = new WorkQueueStore(database);
        var store = new TaskRunStore(database);

        var runId = queue.Enqueue("crm-sync", RunKind.Primary, "orders");
        store.BeginRun(runId, pid: 4242);
        store.CompleteRun(
            runId, RunStatus.Succeeded, rowsRead: 10, rowsWritten: 9, errorSummary: null,
            timing: new RunTiming("MsSqlChangeTracking", 12, 340, "StagingTable", 400, "Merge", 55));

        var run = store.GetRun(runId);
        Assert.NotNull(run);
        Assert.Equal(runId, run!.RunId);
        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(10, run.RowsRead);
        Assert.Equal(9, run.RowsWritten);
        Assert.Equal(4242, run.Pid);
        Assert.NotNull(run.Timing);
        Assert.Equal(12, run.Timing!.ReaderTimeToFirstRowMs);
        Assert.Equal("Merge", run.Timing.WriterKind);
    }

    /// <summary>An untraced run keeps every timing column null, which is the distinction the columns
    /// were made nullable for — and null is the one thing engines most often disagree about.</summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void AnUntracedRunHasNoTiming(string engine)
    {
        var database = Open(engine);
        var queue = new WorkQueueStore(database);
        var store = new TaskRunStore(database);

        var runId = queue.Enqueue("crm-sync", RunKind.Primary, "orders");
        store.BeginRun(runId, pid: null);
        store.CompleteRun(runId, RunStatus.Succeeded, 0, 0, errorSummary: null);

        var run = store.GetRun(runId);
        Assert.Null(run!.Timing);
        Assert.Null(run.Pid);
        Assert.Null(run.ErrorSummary);
    }

    /// <summary>
    /// Logs go through a batched writer with its own insert-or-ignore against a partial index, and
    /// carry the longest free text in the schema — which on SQL Server is the column type that cannot
    /// be indexed, and is why the schema distinguishes the two.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void LogsAreWrittenAndReadBack(string engine)
    {
        var database = Open(engine);
        var queue = new WorkQueueStore(database);
        using var logs = new LogWriter(database);

        var runId = queue.Enqueue("crm-sync", RunKind.Primary, "orders");
        logs.Log(runId, LogSeverity.Info, "started");
        logs.Log(runId, LogSeverity.Error, new string('x', 5000));
        logs.Flush();

        var written = logs.GetLogs(runId);
        Assert.Equal(2, written.Count);
        Assert.Equal("started", written[0].Message);
        Assert.Equal(5000, written[1].Message.Length);
    }

    /// <summary>
    /// A journal replay writes the same line twice and must store it once — the idempotency the
    /// partial unique index on SourceKey exists for, and the second construct with no direct SQL
    /// Server equivalent.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void AReplayedLogLineIsStoredOnce_ButTwoLiveOnesAreTwo(string engine)
    {
        var database = Open(engine);
        var queue = new WorkQueueStore(database);
        using var logs = new LogWriter(database);

        var runId = queue.Enqueue("crm-sync", RunKind.Primary, "orders");
        logs.Log(runId, LogSeverity.Info, "replayed", DateTimeOffset.UtcNow, sourceKey: $"{runId}:1");
        logs.Log(runId, LogSeverity.Info, "replayed", DateTimeOffset.UtcNow, sourceKey: $"{runId}:1");
        // Two identical lines with no source key are two lines: NULL never conflicts.
        logs.Log(runId, LogSeverity.Info, "live");
        logs.Log(runId, LogSeverity.Info, "live");
        logs.Flush();

        var written = logs.GetLogs(runId);
        Assert.Equal(3, written.Count);
        Assert.Single(written, l => l.Message == "replayed");
        Assert.Equal(2, written.Count(l => l.Message == "live"));
    }

    /// <summary>Pruning uses a window function and a subquery shared by two deletes — the most complex
    /// single statement in the store.</summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void PruningRemovesRunsAndTheirLogs(string engine)
    {
        var database = Open(engine);
        var queue = new WorkQueueStore(database);
        var store = new TaskRunStore(database);
        using var logs = new LogWriter(database);

        for (var i = 0; i < 5; i++)
        {
            var runId = queue.Enqueue("crm-sync", RunKind.Primary, "orders", segmentLabel: $"seg-{i}");
            store.BeginRun(runId, pid: null);
            logs.Log(runId, LogSeverity.Info, $"run {i}");
            store.CompleteRun(runId, RunStatus.Succeeded, 0, 0, null);
        }

        logs.Flush();
        Assert.Equal(5, store.GetRunHistory("crm-sync").Count);

        var pruned = store.PruneRuns(maxAge: null, maxPerMapping: 2);

        Assert.Equal(3, pruned);
        Assert.Equal(2, store.GetRunHistory("crm-sync").Count);
    }

    /// <summary>
    /// The run-history keyset, on all three engines — phase 104's own reason for existing in this
    /// file. The expanded predicate
    /// (<c>EnqueuedAtUtc &lt; $cursorTime OR (EnqueuedAtUtc = $cursorTime AND RunId &lt; $cursorRunId)</c>)
    /// is what makes this portable at all: the row-value-constructor spelling reads better, passes on
    /// SQLite and PostgreSQL, and SQL Server rejects it outright — exactly the class of bug a
    /// SQLite-only run of this suite would not catch, which is why this is here rather than only in
    /// <c>TaskRunStoreTests</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void RunHistoryKeysetPages_WithoutRepeatingOrDroppingARow(string engine)
    {
        var database = Open(engine);
        var queue = new WorkQueueStore(database);
        var store = new TaskRunStore(database);

        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var runId = queue.Enqueue("crm-sync", RunKind.Primary, $"mapping-{i}");
            store.BeginRun(runId, pid: null);
            ids.Add(runId);
            Thread.Sleep(5);
        }

        var whole = store.GetRunHistory("crm-sync", limit: 10);
        Assert.Equal(5, whole.Count);
        Assert.Equal(ids[4], whole[0].RunId); // newest first

        var page1 = store.GetRunHistory("crm-sync", limit: 2);
        Assert.Equal(2, page1.Count);
        Assert.NotNull(page1.NextCursor);

        var page2 = store.GetRunHistory("crm-sync", cursor: page1.NextCursor, limit: 2);
        Assert.Equal(2, page2.Count);
        Assert.NotNull(page2.NextCursor);

        var page3 = store.GetRunHistory("crm-sync", cursor: page2.NextCursor, limit: 2);
        Assert.Single(page3);
        Assert.Null(page3.NextCursor);

        var pagedIds = page1.Concat(page2).Concat(page3).Select(r => r.RunId).ToList();
        Assert.Equal(whole.Select(r => r.RunId), pagedIds);
    }

    /// <summary>Every filter the endpoint offers, each on the general query rather than a second call
    /// path — see <c>TaskRunStore.GetMappingRunHistory</c>'s own doc comment for why that matters.</summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void RunHistoryFiltersByKindMappingAndStatus_OnEveryEngine(string engine)
    {
        var database = Open(engine);
        var queue = new WorkQueueStore(database);
        var store = new TaskRunStore(database);

        var match = queue.Enqueue("crm-sync", RunKind.BulkLoad, "orders");
        store.BeginRun(match, pid: null);
        store.CompleteRun(match, RunStatus.Failed, 0, 0, "boom");

        var wrongMapping = queue.Enqueue("crm-sync", RunKind.BulkLoad, "customers");
        store.BeginRun(wrongMapping, pid: null);
        store.CompleteRun(wrongMapping, RunStatus.Failed, 0, 0, "boom");

        var combined = store.GetRunHistory(
            "crm-sync", runKind: RunKind.BulkLoad, mappingName: "orders", status: RunStatus.Failed);
        Assert.Single(combined);
        Assert.Equal(match, combined[0].RunId);

        var noMatch = store.GetRunHistory("crm-sync", mappingName: "does-not-exist");
        Assert.Empty(noMatch);
        Assert.Null(noMatch.NextCursor);
    }

    /// <summary>
    /// Plan 13a, X06: Sync keeps no sign-in of its own, so the users, credentials, sessions, invitations and passkey challenges of the older schema are not in the state (E14: none of the modules has them), on every engine.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void TheSignInTablesAreGone(string engine)
    {
        var database = Open(engine);

        foreach (var table in new[] { "Users", "UserCredentials", "Sessions", "Invites", "OneTimeValues" })
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(connection, $"SELECT COUNT(*) FROM {table};");
            Assert.ThrowsAny<Exception>(() => cmd.ExecuteScalar());
        }
    }
    /// <summary>
    /// A pass that loses the initial-load race is not a failure (owner decision 2026-11-09). Two passes for one mapping ask for the initial load: exactly one load results (one batch, one queued
    /// segment, the winner's pending position), the second request is refused with the collision, and the pass that lost is recorded the way <c>RunExecutor</c> records it: Succeeded, nothing moved,
    /// the reason in the summary and no failure kind. The shared model reads it as Succeeded, so Monitoring has no finding and the notification feed gets no run-failed entry. On every engine.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public async Task TwoPassesRacingForOneInitialLoad_GiveOneLoad_AndTheLostPassIsNotReportedAsAFailure(string engine)
    {
        const string task = "crm-sync";
        const string mapping = "orders";
        const string table = "orders-db/App/dbo.Orders";
        var database = Open(engine);
        var queue = new WorkQueueStore(database);
        var runs = new TaskRunStore(database);
        var watermarks = new ChangeWatermarkStore(database);
        var batches = new BulkLoadBatchStore(database);
        using var logs = new LogWriter(database);
        var state = new LocalRunnerState(
            runs, queue, new RunLockStore(database), watermarks, new VerificationResultStore(database), logs, batches,
            new Lazy<IInitialLoadEnqueuer>(() => new FullSegmentEnqueuer(queue, batches)));

        state.RequestInitialLoad(task, mapping, table, "100", null);
        Assert.Throws<WorkQueueCollisionException>(() => state.RequestInitialLoad(task, mapping, table, "200", null));

        Assert.Single(batches.GetHistory(task).Batches);
        Assert.True(queue.HasInFlightBulkLoad(task, mapping));
        var read = watermarks.GetReadState(task, mapping, table)!;
        Assert.Equal(ReadHold.Loading, read.Hold);

        var lostPass = queue.Enqueue(task, RunKind.Primary, mapping);
        runs.BeginRun(lostPass, pid: null);
        const string reason = "Not run: an initial load for mapping 'orders' is already in progress, requested by another pass or a reload.";
        runs.CompleteRun(lostPass, RunStatus.Succeeded, 0, 0, errorSummary: reason);

        var run = runs.GetRun(lostPass)!;
        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Null(run.FailureKind);
        Assert.Equal(reason, run.ErrorSummary);
        Assert.Empty(new DbDataKit.State.NotificationFeedStore(database, SyncState.ServiceId).List());

        var last = (await new SyncRunHistory(runs).LastRunAsync(task))!;
        Assert.Equal(DbDataKit.Monitoring.RunOutcome.Succeeded, last.Outcome);
        Assert.Null(last.Failure);
        var health = new DbDataKit.Monitoring.HealthEvaluator().Evaluate(new DbDataKit.Monitoring.JobExpectation(task), last);
        Assert.True(health.Healthy, string.Join("; ", health.Findings.Select(f => f.Message)));
    }

    /// <summary>The initial-load enqueue of the Api's <c>BulkLoadService</c>, minimal: one full segment, and a collision throws.</summary>
    private sealed class FullSegmentEnqueuer(WorkQueueStore queue, BulkLoadBatchStore batches) : IInitialLoadEnqueuer
    {
        public Task EnqueueForInitialLoadAsync(string replicationName, string mappingName, string batchId, CancellationToken cancellationToken)
        {
            batches.CreateBatch(batchId, replicationName, mappingName, segmentCount: 1, estimatedRows: null, estimateCaveat: null);
            try
            {
                queue.EnqueueOrThrow(replicationName, RunKind.BulkLoad, mappingName, "full", segmentJson: null, kinds: null, batchId);
            }
            catch (WorkQueueCollisionException)
            {
                batches.DeleteBatch(batchId);   // as BulkLoadService does: a losing attempt leaves no batch behind
                throw;
            }
            return Task.CompletedTask;
        }

        public Task<string> EnqueueSegmentsAsync(string replicationName, string mappingName, IReadOnlyList<DbDataKit.Sync.Core.Config.BatchReloadSegment> segments, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
