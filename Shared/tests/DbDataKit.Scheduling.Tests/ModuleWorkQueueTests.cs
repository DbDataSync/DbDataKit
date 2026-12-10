using DbDataKit.Testing.State;
using DbDataKit.State;
using DbDataKit.State.Tests;

namespace DbDataKit.Scheduling.Tests;

/// <summary>The shared work queue on the scheduling module (plan 29a Q11), the older store's tests carried over: what may run together, leases, cancellation, and that one state database can hold two services' queues.</summary>
public sealed class ModuleWorkQueueTests : IDisposable
{
    private const string Sync = "dbdatasync";
    private readonly TestStateDatabases _engines = new();
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _engines.Dispose();

    private StateDatabase Open(string engine) => _engines.Create(engine).Open([SchedulingModule.Module], StateScope.Install, time: _clock);

    private ModuleWorkQueueStore Queue(StateDatabase database, string service = Sync) => new(database, service);

    public static TheoryData<string> Engines => [.. TestEngines.AllIds];

    [Theory, MemberData(nameof(Engines))]
    public void Enqueueing_the_same_work_twice_is_one_item_and_the_same_run(string engine)
    {
        var queue = Queue(Open(engine));

        var first = queue.Enqueue("orders-sync", "Primary", "dbo.Orders");
        var second = queue.Enqueue("orders-sync", "Primary", "dbo.Orders");

        Assert.Equal(first, second);
        Assert.Throws<WorkQueueCollisionException>(() => queue.EnqueueOrThrow("orders-sync", "Primary", "dbo.Orders"));
        Assert.NotEqual(first, queue.Enqueue("orders-sync", "Primary", "dbo.Customers"));
        Assert.NotEqual(first, queue.Enqueue("orders-sync", "BulkLoad", "dbo.Orders"));
        Assert.NotEqual(first, queue.Enqueue("orders-sync", "BulkLoad", "dbo.Orders", part: "seg-1"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Finished_work_can_be_queued_again(string engine)
    {
        var queue = Queue(Open(engine));
        var first = queue.Enqueue("o", "Primary", "s");
        var item = queue.TryClaimNext("o", "w1")!;
        queue.MarkDone(item.Id);

        var again = queue.Enqueue("o", "Primary", "s");

        Assert.NotEqual(first, again);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_claim_takes_the_highest_priority_then_the_oldest_and_carries_the_payload(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "Primary", "old");
        _clock.Advance(TimeSpan.FromSeconds(1));
        queue.Enqueue("o", "Primary", "urgent", priority: 5, payloadJson: """{"reader":"reload"}""");
        _clock.Advance(TimeSpan.FromSeconds(1));
        queue.Enqueue("o", "Primary", "new");

        var first = queue.TryClaimNext("o", "w1")!;
        var second = queue.TryClaimNext("o", "w1")!;
        var third = queue.TryClaimNext("o", "w1")!;

        Assert.Equal(["urgent", "old", "new"], new[] { first.Subject, second.Subject, third.Subject });
        Assert.Equal("""{"reader":"reload"}""", first.PayloadJson);
        Assert.Equal(WorkItemStatus.Claimed, first.Status);
        Assert.Null(queue.TryClaimNext("o", "w1"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Work_is_not_claimable_before_it_is_available_and_only_by_its_owner(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("a", "Primary", "s", availableAt: _clock.GetUtcNow().AddMinutes(10));

        Assert.Null(queue.TryClaimNext("a", "w1"));
        Assert.Null(queue.TryClaimNext("b", "w1"));
        _clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Null(queue.TryClaimNext("b", "w1"));
        Assert.NotNull(queue.TryClaimNext("a", "w1"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_whole_subject_item_and_a_part_of_it_exclude_each_other_but_two_parts_do_not(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "BulkLoad", "dbo.Orders", part: "seg-1");
        queue.Enqueue("o", "BulkLoad", "dbo.Orders", part: "seg-2");
        queue.Enqueue("o", "BulkLoad", "dbo.Orders"); // the whole subject
        queue.Enqueue("o", "BulkLoad", "dbo.Customers");

        var seg1 = queue.TryClaimNext("o", "w1")!;
        var seg2 = queue.TryClaimNext("o", "w2")!;
        var other = queue.TryClaimNext("o", "w3")!;
        var whole = queue.TryClaimNext("o", "w4");

        Assert.Equal(["seg-1", "seg-2", ""], new[] { seg1.Part, seg2.Part, other.Part });
        Assert.Equal("dbo.Customers", other.Subject);
        Assert.Null(whole); // parts of dbo.Orders are running

        queue.MarkDone(seg1.Id);
        Assert.Null(queue.TryClaimNext("o", "w4")); // seg-2 still is
        queue.MarkDone(seg2.Id);
        Assert.Equal("dbo.Orders", queue.TryClaimNext("o", "w4")!.Subject);
    }

    [Theory, MemberData(nameof(Engines))]
    public void While_the_whole_subject_runs_no_part_of_it_may_start(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "Refresh", "daily");
        var whole = queue.TryClaimNext("o", "w1")!;
        queue.Enqueue("o", "Refresh", "daily", part: "2026-10-24");

        Assert.Null(queue.TryClaimNext("o", "w2"));
        queue.MarkDone(whole.Id);
        Assert.Equal("2026-10-24", queue.TryClaimNext("o", "w2")!.Part);
    }

    [Theory, MemberData(nameof(Engines))]
    public void Different_kinds_of_work_on_one_subject_may_run_together(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "Primary", "dbo.Orders");
        queue.Enqueue("o", "BulkLoad", "dbo.Orders");

        Assert.NotNull(queue.TryClaimNext("o", "w1"));
        Assert.NotNull(queue.TryClaimNext("o", "w2"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_resource_with_a_limit_of_two_lets_two_items_run_and_holds_the_third_until_one_completes(string engine)
    {
        var queue = Queue(Open(engine));
        foreach (var subject in new[] { "a", "b", "c" })
            queue.Enqueue("o", "Primary", subject, resource: "pkg:orders", resourceLimit: 2);
        queue.Enqueue("o", "Primary", "free", resource: "pkg:billing", resourceLimit: 2);

        var first = queue.TryClaimNext("o", "w1")!;
        var second = queue.TryClaimNext("o", "w2")!;
        var other = queue.TryClaimNext("o", "w3")!;

        Assert.Equal(["a", "b", "free"], new[] { first.Subject, second.Subject, other.Subject }); // the pool of pkg:orders is full, billing is another pool
        Assert.Null(queue.TryClaimNext("o", "w4"));
        queue.MarkRunning(second.Id);
        Assert.Null(queue.TryClaimNext("o", "w4")); // Running holds a place as Claimed does
        queue.MarkDone(first.Id);
        Assert.Equal("c", queue.TryClaimNext("o", "w4")!.Subject);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_claimer_may_leave_subjects_it_may_not_serve_and_the_held_counts_say_who_holds_what(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "Primary", "gpu-job");
        queue.Enqueue("o", "Primary", "plain-a");
        queue.Enqueue("o", "Primary", "plain-b");

        var first = queue.TryClaimNext("o", "w1", excludeSubjects: ["gpu-job"])!;
        var second = queue.TryClaimNext("o", "w1", excludeSubjects: ["gpu-job"])!;
        Assert.Equal(["plain-a", "plain-b"], new[] { first.Subject, second.Subject });
        Assert.Null(queue.TryClaimNext("o", "w1", excludeSubjects: ["gpu-job"]));        // the excluded item stays Pending
        Assert.Equal("gpu-job", queue.TryClaimNext("o", "w2", excludeSubjects: [])!.Subject);

        Assert.Equal(2, queue.HeldCounts()["w1"]);
        Assert.Equal(1, queue.HeldCounts()["w2"]);
        queue.MarkDone(first.Id);
        Assert.Equal(1, queue.HeldCounts()["w1"]);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_pool_is_shared_across_owners_and_a_released_claim_gives_its_place_back(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("crm", "Primary", "x", resource: "conn:dw", resourceLimit: 2);
        queue.Enqueue("erp", "Primary", "y", resource: "conn:dw", resourceLimit: 2);
        queue.Enqueue("hr", "Primary", "z", resource: "conn:dw", resourceLimit: 2);

        var x = queue.TryClaimNext("crm", "w1")!;
        Assert.NotNull(queue.TryClaimNext("erp", "w2"));
        Assert.Null(queue.TryClaimNext("hr", "w3"));
        queue.ReleaseClaim(x.Id);
        Assert.Equal("z", queue.TryClaimNext("hr", "w3")!.Subject);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_limit_of_one_behaves_exactly_like_the_old_exclusion(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "Primary", "a", resource: "target", resourceLimit: 1);
        queue.Enqueue("o", "Primary", "b", resource: "target"); // the default is 1
        queue.Enqueue("o", "Primary", "c", resource: "target", resourceLimit: 1);

        var first = queue.TryClaimNext("o", "w1")!;

        Assert.Equal("a", first.Subject);
        Assert.Null(queue.TryClaimNext("o", "w2"));
        queue.MarkDone(first.Id);
        var second = queue.TryClaimNext("o", "w2")!;
        Assert.Equal("b", second.Subject);
        Assert.Null(queue.TryClaimNext("o", "w3"));
        queue.MarkFailed(second.Id);
        Assert.Equal("c", queue.TryClaimNext("o", "w3")!.Subject);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_resource_limit_below_one_is_refused(string engine)
    {
        var queue = Queue(Open(engine));

        Assert.Throws<ArgumentOutOfRangeException>(() => queue.Enqueue("o", "Primary", "a", resource: "r", resourceLimit: 0));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Two_subjects_that_write_one_resource_take_turns_across_owners(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("crm-sync", "Primary", "crm.Customers", resource: "dw.dim_customer");
        queue.Enqueue("erp-sync", "Primary", "erp.Clients", resource: "dw.dim_customer");
        queue.Enqueue("erp-sync", "Primary", "erp.Orders", resource: "dw.fact_orders");

        var first = queue.TryClaimNext("crm-sync", "w1")!;
        var other = queue.TryClaimNext("erp-sync", "w2");

        Assert.Equal("erp.Orders", other!.Subject); // a different resource is free
        Assert.Null(queue.TryClaimNext("erp-sync", "w3"));
        queue.MarkDone(first.Id);
        Assert.Equal("erp.Clients", queue.TryClaimNext("erp-sync", "w3")!.Subject);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_lane_runs_at_most_its_cap_per_owner(string engine)
    {
        var queue = Queue(Open(engine));
        for (var i = 1; i <= 4; i++) queue.Enqueue("sales", "Refresh", $"model{i}", lane: "Refresh");
        queue.Enqueue("sales", "Check", "model1", lane: "Check");
        queue.Enqueue("other", "Refresh", "m", lane: "Refresh");

        var a = queue.TryClaimNext("sales", "w1", lane: "Refresh", maxRunningInLane: 2)!;
        var b = queue.TryClaimNext("sales", "w2", lane: "Refresh", maxRunningInLane: 2)!;

        Assert.Null(queue.TryClaimNext("sales", "w3", lane: "Refresh", maxRunningInLane: 2));
        Assert.NotNull(queue.TryClaimNext("sales", "w3", lane: "Check", maxRunningInLane: 2)); // another lane
        Assert.NotNull(queue.TryClaimNext("other", "w4", lane: "Refresh", maxRunningInLane: 2)); // another owner
        queue.MarkDone(a.Id);
        Assert.NotNull(queue.TryClaimNext("sales", "w3", lane: "Refresh", maxRunningInLane: 2));
        queue.MarkRunning(b.Id);
        Assert.Null(queue.TryClaimNext("sales", "w5", lane: "Refresh", maxRunningInLane: 2));
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_worker_that_stops_renewing_loses_the_item(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "Primary", "s");
        var item = queue.TryClaimNext("o", "w1")!;

        _clock.Advance(queue.LeaseDuration - TimeSpan.FromSeconds(1));
        Assert.Equal(0, queue.ReleaseExpired());
        Assert.True(queue.Heartbeat(item.Id, "w1"));
        Assert.False(queue.Heartbeat(item.Id, "someone-else"));

        _clock.Advance(queue.LeaseDuration - TimeSpan.FromSeconds(1));
        Assert.Equal(0, queue.ReleaseExpired()); // renewed
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, queue.ReleaseExpired());
        Assert.False(queue.Heartbeat(item.Id, "w1")); // no longer theirs
        var again = queue.TryClaimNext("o", "w2")!;
        Assert.Equal(item.Id, again.Id);
    }

    [Theory, MemberData(nameof(Engines))]
    public void Claims_of_a_dead_worker_go_back_to_the_queue_by_owner_or_by_run(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "Primary", "a");
        var run = queue.Enqueue("o", "Primary", "b");
        queue.Enqueue("p", "Primary", "c");
        queue.TryClaimNext("o", "w1");
        queue.TryClaimNext("o", "w1");
        queue.TryClaimNext("p", "w1");

        Assert.Equal(["o", "p"], queue.OwnersWithHeldWork().Order());
        Assert.Equal(1, queue.ReleaseClaimsForRun(run));
        Assert.Equal(1, queue.ReleaseClaimsForOwner("o"));
        Assert.Equal(["p"], queue.OwnersWithHeldWork());
        Assert.NotNull(queue.TryClaimNext("o", "w2"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Pending_work_is_cancelled_directly_and_held_work_by_request(string engine)
    {
        var queue = Queue(Open(engine));
        var waiting = queue.Enqueue("o", "Primary", "a");
        var held = queue.Enqueue("o", "Primary", "b");
        queue.TryClaimNext("o", "w1", runId: held);

        Assert.True(queue.TryCancelPending(waiting));
        Assert.False(queue.TryCancelPending(held));
        Assert.False(queue.IsCancelRequested(held));
        Assert.True(queue.RequestCancel(held));
        Assert.True(queue.IsCancelRequested(held));
        Assert.False(queue.RequestCancel(waiting));
        Assert.Null(queue.TryClaimNext("o", "w2")); // the cancelled one is not claimable
    }

    [Theory, MemberData(nameof(Engines))]
    public void Questions_about_what_is_outstanding_answer_per_owner_kind_subject_and_lane(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "Reconcile", "dbo.Orders", part: "seg-1", lane: "Bulk");

        Assert.True(queue.HasOutstandingWork("o"));
        Assert.True(queue.HasOutstandingWork("o", "Bulk"));
        Assert.False(queue.HasOutstandingWork("o", "Incremental"));
        Assert.False(queue.HasOutstandingWork("p"));
        Assert.True(queue.HasInFlight("o", "Reconcile", "dbo.Orders"));
        Assert.False(queue.HasInFlight("o", "Reconcile", "dbo.Customers"));
        Assert.False(queue.HasInFlight("o", "Primary", "dbo.Orders"));

        queue.MarkDone(queue.TryClaimNext("o", "w1")!.Id);
        Assert.False(queue.HasOutstandingWork("o"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Two_services_share_a_database_without_seeing_each_others_work(string engine)
    {
        var database = Open(engine);
        var sync = Queue(database, "dbdatasync");
        var build = Queue(database, "dbdatabuild");

        var a = sync.Enqueue("o", "Primary", "s", resource: "target");
        var b = build.Enqueue("o", "Primary", "s", resource: "target");

        Assert.NotEqual(a, b); // the same names, two items
        Assert.Null(build.TryClaimNext("o", "w1", runId: a));
        Assert.NotNull(sync.TryClaimNext("o", "w1"));
        Assert.NotNull(build.TryClaimNext("o", "w1")); // sync's running item does not hold the resource for build
        Assert.Equal(["o"], sync.OwnersWithHeldWork());
        Assert.False(sync.TryCancelPending(b));
    }

    [Theory, MemberData(nameof(Engines))]
    public void The_run_lock_is_held_by_one_run_at_a_time_per_subject(string engine)
    {
        var database = Open(engine);
        var locks = new ModuleRunLockStore(database, Sync);
        var other = new ModuleRunLockStore(database, "dbdatabuild");

        Assert.True(locks.TryAcquire("o", "Primary", "dbo.Orders", Guid.NewGuid()));
        Assert.False(locks.TryAcquire("o", "Primary", "dbo.Orders", Guid.NewGuid()));
        Assert.True(locks.IsLocked("o", "Primary", "dbo.Orders"));
        Assert.True(locks.TryAcquire("o", "BulkLoad", "dbo.Orders", Guid.NewGuid()));
        Assert.True(locks.TryAcquire("o", "Primary", "dbo.Customers", Guid.NewGuid()));
        Assert.True(other.TryAcquire("o", "Primary", "dbo.Orders", Guid.NewGuid()));

        locks.Release("o", "Primary", "dbo.Orders");

        Assert.False(locks.IsLocked("o", "Primary", "dbo.Orders"));
        Assert.True(locks.TryAcquire("o", "Primary", "dbo.Orders", Guid.NewGuid()));
    }

    [Theory, MemberData(nameof(Engines))]
    public void The_callers_write_is_in_the_enqueue_and_in_the_claim_and_a_failure_undoes_both(string engine)
    {
        var database = Open(engine);
        var queue = Queue(database);
        var written = new List<Guid>();

        var first = queue.Enqueue("o", "Primary", "s", alsoWrite: (_, _, runId) => written.Add(runId));
        queue.Enqueue("o", "Primary", "s", alsoWrite: (_, _, runId) => written.Add(runId));
        Assert.Equal([first], written);

        Assert.Throws<InvalidOperationException>(() => queue.Enqueue("o", "Primary", "t", alsoWrite: (_, _, _) => throw new InvalidOperationException("no")));
        Assert.False(queue.HasInFlight("o", "Primary", "t"));

        var claimedAt = default(DateTimeOffset);
        Assert.Throws<InvalidOperationException>(() => queue.TryClaimNext("o", "w1", alsoWrite: (_, _, _, _) => throw new InvalidOperationException("no")));
        Assert.Empty(queue.OwnersWithHeldWork());

        var claimed = queue.TryClaimNext("o", "w1", alsoWrite: (_, _, item, at) => { Assert.Equal(first, item.RunId); claimedAt = at; });
        Assert.Equal(first, claimed!.RunId);
        Assert.Equal(_clock.GetUtcNow(), claimedAt);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_pause_is_kept_per_service_owner_and_job_and_cleared_by_resuming(string engine)
    {
        var database = Open(engine);
        var pauses = new ModuleJobPauseStore(database, Sync);
        var other = new ModuleJobPauseStore(database, "dbdatabuild");
        var at = new DateTimeOffset(2026, 10, 27, 9, 0, 0, TimeSpan.Zero);

        Assert.False(pauses.IsPaused("sales", "sqlserver/hourly"));
        pauses.Set("sales", "sqlserver/hourly", "Ada", at);
        pauses.Set("sales", "sqlserver/hourly", "Bob", at.AddHours(1));       // already paused: the first stays

        Assert.Equal(("Ada", at), pauses.Get("sales", "sqlserver/hourly"));
        Assert.False(pauses.IsPaused("sales", "sqlserver/daily"));
        Assert.False(other.IsPaused("sales", "sqlserver/hourly"));

        pauses.Clear("sales", "sqlserver/hourly");
        Assert.Null(pauses.Get("sales", "sqlserver/hourly"));
        pauses.Clear("sales", "sqlserver/hourly");                             // resuming what is not paused is nothing
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_pause_with_a_note_is_replaced_by_pausing_again_and_the_note_goes_with_the_pause(string engine)
    {
        var database = Open(engine);
        var pauses = new ModuleJobPauseStore(database, Sync);
        var at = new DateTimeOffset(2026, 11, 7, 9, 0, 0, TimeSpan.Zero);
        using var connection = database.OpenConnection();

        Assert.False(pauses.IsPaused("crm", "drain", connection, null));
        pauses.Pause("crm", "drain", "Ada", at, "waiting on the DBA", connection, null);
        Assert.True(pauses.IsPaused("crm", "drain", connection, null));
        Assert.Equal("waiting on the DBA", pauses.Note("crm", "drain"));

        pauses.Pause("crm", "drain", "Bob", at.AddHours(1), "", connection, null);   // pausing again is an act of its own: who, when and the note are replaced, an empty note is kept as written
        Assert.Equal(("Bob", at.AddHours(1)), pauses.Get("crm", "drain"));
        Assert.Equal("", pauses.Note("crm", "drain"));

        pauses.Pause("crm", "drain", "Bob", at.AddHours(2), null, connection, null);
        Assert.Null(pauses.Note("crm", "drain"));
        Assert.True(pauses.IsPaused("crm", "drain"));

        pauses.Clear("crm", "drain", connection, null);
        Assert.False(pauses.IsPaused("crm", "drain"));
        Assert.Null(pauses.Note("crm", "drain"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_schedulers_job_record_is_kept_per_service_owner_and_job(string engine)
    {
        var database = Open(engine);
        var jobs = new ModuleJobStateStore(database, Sync);
        var other = new ModuleJobStateStore(database, "dbdatabuild");
        var at = new DateTimeOffset(2026, 10, 25, 12, 15, 0, TimeSpan.Zero);

        Assert.Null(jobs.Get("sales", "sqlserver/hourly"));

        jobs.SaveHandled("sales", "sqlserver/hourly", at);
        jobs.SaveStarted("sales", "sqlserver/hourly", at.AddSeconds(1));
        jobs.SaveExit("sales", "sqlserver/hourly", 3);
        jobs.SaveHandled("sales", "sqlserver/hourly", at.AddHours(1));       // a later save replaces only its own column

        var state = jobs.Get("sales", "sqlserver/hourly")!;
        Assert.Equal(new JobState(at.AddHours(1), at.AddSeconds(1), 3), state);
        Assert.Null(jobs.Get("sales", "sqlserver/daily"));
        Assert.Null(jobs.Get("other", "sqlserver/hourly"));
        Assert.Null(other.Get("sales", "sqlserver/hourly"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Only_the_holder_of_the_lease_can_finish_mark_running_release_or_reschedule(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "task", "s");
        var item = queue.TryClaimNext("o", "w1")!;
        _clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(1, queue.ReleaseExpired());
        var taken = queue.TryClaimNext("o", "w2")!;

        Assert.False(queue.TryMarkRunning(item.Id, "w1"));
        Assert.False(queue.TryFinish(item.Id, "w1", WorkItemStatus.Done));
        Assert.False(queue.TryRelease(item.Id, "w1"));
        Assert.Null(queue.Reschedule(item.Id, "w1", _clock.GetUtcNow(), "{}"));
        Assert.Null(queue.Restart(item.Id, "w1", "{}"));
        Assert.False(queue.TrySetPayload(item.Id, "w1", "{}"));
        Assert.True(queue.TryMarkRunning(taken.Id, "w2"));
        Assert.True(queue.TryFinish(taken.Id, "w2", WorkItemStatus.Done));
        Assert.False(queue.TryFinish(taken.Id, "w2", WorkItemStatus.Failed));       // finished once
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.TryFinish(taken.Id, "w2", WorkItemStatus.Pending));
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_rescheduled_item_is_the_same_row_with_a_new_run_id_and_is_not_claimable_before_its_time(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "task", "s", payloadJson: "first");
        var item = queue.TryClaimNext("o", "w1")!;
        var retryAt = _clock.GetUtcNow().AddSeconds(30);

        var newRun = queue.Reschedule(item.Id, "w1", retryAt, "second");

        Assert.NotNull(newRun);
        Assert.NotEqual(item.RunId, newRun);
        var waiting = Assert.Single(queue.ListInFlight("o"));
        Assert.Equal((item.Id, WorkItemStatus.Pending, newRun!.Value, "second", retryAt, null), (waiting.Item.Id, waiting.Item.Status, waiting.Item.RunId, waiting.Item.PayloadJson, waiting.AvailableAt, waiting.ClaimedBy));
        Assert.Null(queue.TryClaimNext("o", "w1"));
        _clock.Advance(TimeSpan.FromSeconds(30));
        var again = queue.TryClaimNext("o", "w2")!;
        Assert.Equal((item.Id, newRun.Value), (again.Id, again.RunId));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Restart_changes_the_run_id_and_payload_and_keeps_the_claim_and_release_by_worker_gives_everything_back(string engine)
    {
        var queue = Queue(Open(engine));
        queue.Enqueue("o", "task", "a");
        queue.Enqueue("o", "task", "b");
        var first = queue.TryClaimNext("o", "w1")!;
        var second = queue.TryClaimNext("o", "w1")!;

        var run = queue.Restart(first.Id, "w1", "moved")!.Value;

        Assert.NotEqual(first.RunId, run);
        var held = queue.ListInFlight("o").Single(w => w.Item.Id == first.Id);
        Assert.Equal((WorkItemStatus.Claimed, "w1", "moved", run), (held.Item.Status, held.ClaimedBy, held.Item.PayloadJson, held.Item.RunId));
        Assert.Equal(2, queue.ReleaseClaimsBy("w1"));
        Assert.All(queue.ListInFlight("o"), w => Assert.Equal(WorkItemStatus.Pending, w.Item.Status));
        Assert.Equal(0, queue.ReleaseClaimsBy("w1"));
        Assert.NotEqual(0, second.Id);
    }

    [Theory, MemberData(nameof(Engines))]
    public void The_run_lock_says_who_holds_it(string engine)
    {
        var locks = new ModuleRunLockStore(Open(engine), Sync);
        var run = Guid.NewGuid();

        Assert.Null(locks.Holder("o", "task", "s"));
        Assert.True(locks.TryAcquire("o", "task", "s", run));
        Assert.Equal(run, locks.Holder("o", "task", "s"));
        locks.Release("o", "task", "s");
        Assert.Null(locks.Holder("o", "task", "s"));
    }

    [Fact]
    public void The_module_follows_the_conventions() => Assert.Empty(StateConventions.Violations(SchedulingModule.Module));

    [Theory, MemberData(nameof(Engines))]
    public void The_retention_job_removes_finished_work_and_never_work_in_flight(string engine)
    {
        var database = Open(engine);
        var queue = Queue(database);
        queue.Enqueue("o", "Primary", "finished");
        queue.MarkDone(queue.TryClaimNext("o", "w1")!.Id);
        queue.Enqueue("o", "Primary", "waiting");
        _clock.Advance(TimeSpan.FromDays(40));

        var result = new RetentionJob(database).Run();

        Assert.Equal(1, result.Removed["scheduling.work_item"]);
        Assert.True(queue.HasInFlight("o", "Primary", "waiting"));   // forty days old and still waiting: current state, not history
        Assert.False(queue.HasInFlight("o", "Primary", "finished"));
    }
}
