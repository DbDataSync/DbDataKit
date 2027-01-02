using DbDataKit.Testing.State;
using DbDataKit.Jobs.Api;
using DbDataKit.Monitoring;
using DbDataKit.Runner.Execution;
using DbDataKit.Runner.Scheduler;
using DbDataKit.State.Tests;
using DbDataKit.Scheduling;
using DbDataKit.State;
using static DbDataKit.Runner.Tests.SchedulerHarness;

namespace DbDataKit.Runner.Tests;

/// <summary>Plan 28a R09: the runner's loop on each engine, with a fake clock and a fake executor: the matrix of 13a's M03 scheduler tests, the projection, the lease, pooled limits and the stop.</summary>
public sealed class SchedulerTests
{
    public static TheoryData<string> Engines => [.. TestEngines.ServerIds];


    // ---- when a task is due

    [Theory, MemberData(nameof(Engines))]
    public async Task A_task_that_never_ran_is_due_and_runs_once_with_its_run_recorded(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("report", Schedule.Interval(TimeSpan.FromMinutes(10)))), "1");
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);

        var report = await Tick(scheduler);
        var second = await Tick(scheduler);

        Assert.Equal(["pkg/prod/report"], report.Enqueued.Select(t => t.ToString()));
        Assert.Empty(second.Enqueued);
        var request = Assert.Single(runner.Requests);
        Assert.Equal(("1", 1), (request.PackageVersion, request.Attempt));
        var run = h.LastRun("report")!;
        Assert.Equal(RunOutcome.Succeeded, run.Run.Outcome);
        Assert.Equal((Package, "1", Channel, 1), (run.Package, run.PackageVersion, run.Channel, run.Attempt));
        Assert.Empty(h.Queue.ListInFlight(h.Owner()));
        var status = scheduler.Status().Tasks.Single();
        Assert.Equal(h.Clock.GetUtcNow() + TimeSpan.FromMinutes(10), status.NextDue);
        Assert.Equal(RunOutcome.Succeeded, status.LastRun!.Run.Outcome);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task An_interval_task_starts_every_interval_from_the_start_of_its_last_run(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("tick", Schedule.Interval(TimeSpan.FromMinutes(10)))), "1");
        h.SeedHandled("tick");
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty((await Tick(scheduler)).Enqueued);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Single((await Tick(scheduler)).Enqueued);
        h.Clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Empty((await Tick(scheduler)).Enqueued);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Single((await Tick(scheduler)).Enqueued);
        Assert.Equal(2, runner.Requests.Count);
    }

    /// <summary>The daily 09:00 times of a cron in a zone, found by ticking hourly across <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static async Task<List<DateTimeOffset>> DailyRuns(string engine, string zone, DateTimeOffset from, DateTimeOffset to)
    {
        using var h = new SchedulerHarness(engine);
        h.Clock.Set(from);
        h.Activate(Manifest(Package, Def("daily", Schedule.OnCron("0 9 * * *", zone))), "1");
        h.SeedHandled("daily");
        var scheduler = h.NewScheduler(new FakeRunner(h.Database));
        var times = new List<DateTimeOffset>();
        for (; h.Clock.GetUtcNow() <= to; h.Clock.Advance(TimeSpan.FromHours(1)))
            if ((await Tick(scheduler)).Enqueued.Count == 1) times.Add(h.Clock.GetUtcNow());
        return times;
    }

    private static DateTimeOffset Utc(int month, int day, int hour) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);

    [Theory, MemberData(nameof(Engines))]
    public async Task Cron_in_New_York_keeps_nine_local_across_the_end_of_daylight_saving_time(string engine) =>
        // New York leaves daylight saving at 02:00 on 1 November: 09:00 is 13:00 UTC before it and 14:00 UTC after
        Assert.Equal([Utc(10, 31, 13), Utc(11, 1, 14), Utc(11, 2, 14)], await DailyRuns(engine, "America/New_York", Utc(10, 30, 20), Utc(11, 2, 20)));

    [Theory, MemberData(nameof(Engines))]
    public async Task Cron_in_Berlin_keeps_nine_local_across_the_end_of_daylight_saving_time(string engine) =>
        // Berlin leaves daylight saving at 03:00 on 25 October: 09:00 is 07:00 UTC before it and 08:00 UTC after
        Assert.Equal([Utc(10, 24, 7), Utc(10, 25, 8), Utc(10, 26, 8)], await DailyRuns(engine, "Europe/Berlin", Utc(10, 23, 20), Utc(10, 26, 20)));

    [Theory, MemberData(nameof(Engines))]
    public async Task A_missed_time_is_run_once_or_let_pass_by_the_misfire_policy(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Clock.Set(Utc(10, 24, 12));
        h.Activate(Manifest(Package,
            Def("run-once", Schedule.OnCron("0 * * * *", misfire: MisfirePolicy.RunOnce)),
            Def("skip", Schedule.OnCron("0 * * * *", misfire: MisfirePolicy.Skip))), "1");
        h.SeedHandled("run-once");
        h.SeedHandled("skip");
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);

        // the loop was down for five and a half hours: five hourly times passed
        h.Clock.Advance(TimeSpan.FromMinutes(330));
        var report = await Tick(scheduler);

        Assert.Equal(["pkg/prod/run-once"], report.Enqueued.Select(t => t.ToString()));
        Assert.Single(runner.Requests);
        // the skipped times are dealt with: the next tick, a minute later, does not judge them again
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty((await Tick(scheduler)).Enqueued);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_paused_task_is_not_queued_at_its_times_but_can_be_run_by_hand_and_resumes_without_a_catch_up(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("job", Schedule.Interval(TimeSpan.FromMinutes(10)))), "1");
        h.SeedHandled("job");
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);
        var job = new TaskRef(Package, Channel, "job");

        scheduler.Pause(job, "alice");
        Assert.True(scheduler.Status().Tasks.Single().Paused);
        Assert.Equal("alice", scheduler.Status().Tasks.Single().PausedBy);
        h.Clock.Advance(TimeSpan.FromMinutes(10));
        var report = await Tick(scheduler);
        Assert.Equal(1, report.Paused);
        Assert.Empty(runner.Requests);

        Assert.NotNull(scheduler.RunNow(job, requestedBy: "alice"));    // a person asked: paused or not
        await Tick(scheduler);
        Assert.Single(runner.Requests);

        scheduler.Resume(job);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty((await Tick(scheduler)).Enqueued);                 // the time passed while paused is not replayed
        h.Clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Single((await Tick(scheduler)).Enqueued);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_task_never_overlaps_itself_unless_its_manifest_allows_it(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package,
            Def("strict", Schedule.Interval(TimeSpan.FromMinutes(1))),
            Def("loose", Schedule.Interval(TimeSpan.FromMinutes(1)), allowOverlap: true)), "1");
        h.SeedHandled("strict");
        h.SeedHandled("loose");
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(h.Database) { Behaviour = async (_, _) => { await release.Task; return new TaskEnd(TaskEndState.Succeeded); } };
        var scheduler = h.NewScheduler(runner);

        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var first = await scheduler.TickAsync();
        await FakeStarted(h, runner, 2);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await scheduler.TickAsync();

        Assert.Equal(2, first.Enqueued.Count);
        Assert.Equal(1, second.OverlapRefused);                         // strict: one run going, none queued
        Assert.Equal(["pkg/prod/loose"], second.Enqueued.Select(t => t.ToString()));
        await FakeStarted(h, runner, 3);
        Assert.Equal(2, runner.Of("loose").Count);
        Assert.Single(runner.Of("strict"));
        release.SetResult();
        await scheduler.WhenIdleAsync();
    }

    private static Task FakeStarted(SchedulerHarness h, FakeRunner runner, int count) => Until(() => runner.Requests.Count >= count, $"{count} runs to have started", explain: h.Explain);

    // ---- the projection

    [Theory, MemberData(nameof(Engines))]
    public async Task A_broken_projection_row_is_skipped_and_reported_and_the_others_run(string engine)
    {
        using var h = new SchedulerHarness(engine);
        var manifest = Manifest(Package, Def("good", Schedule.Interval(TimeSpan.FromMinutes(1))));
        h.Versions.Add(Package, "1", manifest);
        var rows = new List<TaskProjectionRow>(ProjectionDocuments.RowsOf(manifest, "1"))
        {
            new("bad-schedule", "1", """{"cron":"not a cron"}""", null, null, [], null),
            new("bad-json", "1", "{ this is not json", null, null, [], null),
            new("bad-limits", "1", null, null, """{"attempts":0}""", [], null),
        };
        h.Projections.Replace(Package, TaskDeployments.KeyOfChannel(h.Database, Channel), rows);
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);

        var report = await Tick(scheduler);

        Assert.Equal(["pkg/prod/good"], report.Enqueued.Select(t => t.ToString()));
        Assert.Equal(3, report.SkippedRows);
        Assert.Equal("pkg/prod/good", Assert.Single(runner.Requests).Task.ToString());
        var status = scheduler.Status();
        Assert.Equal(["bad-json", "bad-limits", "bad-schedule", "good"], status.Tasks.Select(t => t.Task.Task).Order());
        Assert.Contains("not a cron", status.Tasks.Single(t => t.Task.Task == "bad-schedule").Problem);
        Assert.Contains("JSON", status.Tasks.Single(t => t.Task.Task == "bad-json").Problem);
        Assert.Contains("above zero", status.Tasks.Single(t => t.Task.Task == "bad-limits").Problem);
        Assert.Null(status.Tasks.Single(t => t.Task.Task == "good").Problem);
        Assert.Equal(3, status.Problems.Count(p => p.Subject.StartsWith("pkg/prod/bad", StringComparison.Ordinal)));
        // once the row is repaired the problem goes away
        h.Projections.Replace(Package, TaskDeployments.KeyOfChannel(h.Database, Channel), ProjectionDocuments.RowsOf(manifest, "1"));
        await Tick(scheduler);
        Assert.Empty(scheduler.Status().Problems);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task Only_the_projection_rows_of_the_served_channels_are_read(string engine)
    {
        using var h = new SchedulerHarness(engine);
        var manifest = Manifest(Package, Def("job", Schedule.Interval(TimeSpan.FromMinutes(1))));
        h.Activate(manifest, "1");
        h.Activate(manifest, "2", "preview");
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner, channels: ["preview"]);

        await Tick(scheduler);

        var request = Assert.Single(runner.Requests);
        Assert.Equal(("preview", "2"), (request.Task.Channel, request.PackageVersion));
        Assert.Throws<InvalidOperationException>(() => scheduler.RunNow(new TaskRef(Package, Channel, "job")));
    }

    // ---- the lease

    [Theory, MemberData(nameof(Engines))]
    public async Task A_running_task_keeps_its_lease_with_heartbeats(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("long", Schedule.Interval(TimeSpan.FromHours(1)))), "1");
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(h.Database) { Behaviour = async (_, _) => { await release.Task; return new TaskEnd(TaskEndState.Succeeded); } };
        var scheduler = h.NewScheduler(runner, heartbeat: TimeSpan.FromMilliseconds(40));

        await scheduler.TickAsync();
        await FakeStarted(h, runner, 1);
        h.Clock.Advance(TimeSpan.FromSeconds(60));
        var expected = h.Clock.GetUtcNow() + RunnerSchedulerOptions.DefaultLease;     // the default lease: 90 seconds
        await Until(() => h.Queue.ListInFlight(h.Owner()).Single().LeaseExpiresAt == expected, "the lease to be renewed from the new time");

        Assert.Equal(WorkItemStatus.Running, h.Queue.ListInFlight(h.Owner()).Single().Item.Status);
        release.SetResult();
        await scheduler.WhenIdleAsync();
        Assert.Empty(h.Queue.ListInFlight(h.Owner()));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_loop_that_stalled_and_wakes_up_with_its_tick_due_before_its_heartbeat_keeps_its_own_running_item(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("job", Schedule.Interval(TimeSpan.FromHours(1)))), "1");
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(h.Database) { Behaviour = async (_, _) => { await release.Task; return new TaskEnd(TaskEndState.Succeeded); } };
        var scheduler = h.NewScheduler(runner, worker: "loop-a");

        await scheduler.TickAsync();
        await FakeStarted(h, runner, 1);
        var run = runner.Requests.Single().RunId!.Value;

        // the whole process stalls for longer than the lease (a loaded machine): no renewal happens
        scheduler.SuspendHeartbeats = true;
        h.Clock.Advance(TimeSpan.FromSeconds(100));
        scheduler.SuspendHeartbeats = false;
        // it wakes up and its tick runs before the item's heartbeat does: the loop is alive and the task is going on here, nobody else took the item, so it is not taken back
        var report = await scheduler.TickAsync();

        Assert.Equal(0, report.ExpiredLeases);
        Assert.Single(runner.Requests);                                   // no second attempt was started
        var inFlight = h.Queue.ListInFlight(h.Owner()).Single();
        Assert.Equal(WorkItemStatus.Running, inFlight.Item.Status);
        Assert.Equal(run, inFlight.Item.RunId);
        Assert.Equal(h.Clock.GetUtcNow() + RunnerSchedulerOptions.DefaultLease, inFlight.LeaseExpiresAt);
        release.SetResult();
        await scheduler.WhenIdleAsync();

        var runs = h.Runs.Read(new RunQuery(Service, Package: "pkg", Channel: "prod", Task: "job"));
        Assert.Equal(RunOutcome.Succeeded, Assert.Single(runs).Run.Outcome);
        Assert.Empty(h.Queue.ListInFlight(h.Owner()));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_tick_that_finds_the_lease_of_an_item_it_runs_itself_expired_leaves_it_alone_even_when_nothing_renewed_it(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("job", Schedule.Interval(TimeSpan.FromHours(1)))), "1");
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(h.Database) { Behaviour = async (_, _) => { await release.Task; return new TaskEnd(TaskEndState.Succeeded); } };
        var scheduler = h.NewScheduler(runner, worker: "loop-a");

        await scheduler.TickAsync();
        await FakeStarted(h, runner, 1);
        var run = runner.Requests.Single().RunId!.Value;

        // the process stalls between the renewal and the release (nothing renews here: the renewal is off), the lease is over when the tick looks
        scheduler.SuspendHeartbeats = true;
        h.Clock.Advance(TimeSpan.FromSeconds(100));
        var report = await scheduler.TickAsync();

        Assert.Equal(0, report.ExpiredLeases);
        Assert.Equal(0, report.Claimed);
        Assert.Single(runner.Requests);                                   // no second attempt, no second run record
        var inFlight = h.Queue.ListInFlight(h.Owner()).Single();
        Assert.Equal(WorkItemStatus.Running, inFlight.Item.Status);
        Assert.Equal(run, inFlight.Item.RunId);
        Assert.Single(h.Runs.Read(new RunQuery(Service, Package: "pkg", Channel: "prod", Task: "job")));

        scheduler.SuspendHeartbeats = false;
        release.SetResult();
        await scheduler.WhenIdleAsync();
        Assert.Equal(RunOutcome.Succeeded, Assert.Single(h.Runs.Read(new RunQuery(Service, Package: "pkg", Channel: "prod", Task: "job"))).Run.Outcome);
        Assert.Empty(h.Queue.ListInFlight(h.Owner()));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_loop_that_stops_renewing_loses_its_item_to_another_loop_and_its_late_finish_is_refused(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("job", Schedule.Interval(TimeSpan.FromHours(1)), new TaskLimits(Attempts: 3))), "1");
        var releaseA = new TaskCompletionSource();
        var runnerA = new FakeRunner(h.Database)
        {
            // when it finally ends it reports a retryable failure: if the finish were accepted the item would go back to the queue
            Behaviour = async (_, _) =>
            {
                await releaseA.Task;
                return new TaskEnd(TaskEndState.Failed, Failure: new TaskFailure(TaskFailureKind.Temporary, "late"));
            },
        };
        var a = h.NewScheduler(runnerA, worker: "loop-a");
        a.SuspendHeartbeats = true;                                       // a stalled runner: the task goes on, the lease is not renewed

        await a.TickAsync();
        await FakeStarted(h, runnerA, 1);
        var firstRun = runnerA.Requests.Single().RunId!.Value;

        h.Clock.Advance(TimeSpan.FromSeconds(100));                       // past the 90 second lease
        var runnerB = new FakeRunner(h.Database);
        var b = h.NewScheduler(runnerB, worker: "loop-b", database: h.OpenDatabase());
        var report = await Tick(b);

        Assert.Equal(1, report.ExpiredLeases);
        var taken = Assert.Single(runnerB.Requests);
        Assert.Equal(2, taken.Attempt);                                   // a new attempt, a run record of its own, the same chain
        Assert.Equal(runnerA.Requests.Single().Chain, taken.Chain);
        Assert.NotEqual(firstRun, taken.RunId);
        Assert.Equal(RunOutcome.Interrupted, h.Runs.Get(firstRun)!.Run.Outcome);
        Assert.Equal(RunOutcome.Succeeded, h.Runs.Get(taken.RunId!.Value)!.Run.Outcome);
        Assert.Empty(h.Queue.ListInFlight(h.Owner()));

        releaseA.SetResult();
        await a.WhenIdleAsync();

        Assert.Empty(h.Queue.ListInFlight(h.Owner()));                        // the late finish changed nothing: no retry was queued behind B's back
        Assert.Contains(a.Status().Problems, p => p.Message.Contains("lease", StringComparison.OrdinalIgnoreCase));
        Assert.Single(h.Runs.Read(new RunQuery(Service, Package: "pkg", Channel: "prod", Task: "job", Outcome: RunOutcome.Succeeded)));
    }

    // ---- by hand

    [Theory, MemberData(nameof(Engines))]
    public async Task Run_now_queues_one_item_with_its_inputs_and_runs_it_once(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("job")), "1");
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);
        var job = new TaskRef(Package, Channel, "job");

        var id = scheduler.RunNow(job, new Dictionary<string, string> { ["region"] = "eu" }, "bob");
        Assert.NotNull(id);
        Assert.Null(scheduler.RunNow(job));                               // already queued
        Assert.Equal(1, scheduler.Status().Tasks.Single().Queued);
        await Tick(scheduler);
        await Tick(scheduler);

        var request = Assert.Single(runner.Requests);
        Assert.Equal(id, request.RunId);
        Assert.Equal("eu", request.Inputs["region"]);
        Assert.Single(h.Runs.Read(new RunQuery(Service, Package: "pkg", Channel: "prod", Task: "job")));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_with_a_value_for_an_input_that_waits_is_queued_behind_the_running_run_and_starts_when_it_ends(string engine)
    {
        using var h = new SchedulerHarness(engine);
        var job = Def("job") with { Inputs = [new TaskInput("names", ProgressType.Json, WaitForRunning: true)] };
        h.Activate(Manifest(Package, job), "1");
        var releases = new System.Collections.Concurrent.ConcurrentQueue<TaskCompletionSource>();
        var runner = new FakeRunner(h.Database)
        {
            Behaviour = async (_, _) =>
            {
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                releases.Enqueue(release);
                await release.Task;
                return new TaskEnd(TaskEndState.Succeeded);
            },
        };
        var scheduler = h.NewScheduler(runner);
        var task = new TaskRef(Package, Channel, "job");
        var names = new Dictionary<string, string> { ["names"] = """["a"]""" };

        var plain = scheduler.RunNow(task);
        await scheduler.TickAsync();
        await FakeStarted(h, runner, 1);
        var first = scheduler.RunNow(task, names);
        var second = scheduler.RunNow(task, names);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(scheduler.RunNow(task));                                              // a run without a value is refused as before
        Assert.Null(scheduler.RunNow(task, new Dictionary<string, string> { ["names"] = "" }));
        await scheduler.TickAsync();
        Assert.Single(runner.Requests);                                                   // they wait

        foreach (var expected in new[] { 2, 3 })
        {
            Assert.True(releases.TryDequeue(out var release));
            release!.SetResult();
            await Until(() => h.Queue.ListInFlight(h.Owner()).Count == 4 - expected, "the ended run's item to be finished", explain: h.Explain);
            await scheduler.TickAsync();
            await FakeStarted(h, runner, expected);
            await scheduler.TickAsync();
            Assert.Equal(expected, runner.Requests.Count);                                 // one at a time
        }

        Assert.True(releases.TryDequeue(out var last));
        last!.SetResult();
        await scheduler.WhenIdleAsync();
        Assert.Equal(new Guid?[] { plain, first, second }, runner.Requests.Select(r => (Guid?)r.RunId));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_without_a_plain_run_going_holds_off_the_next_plain_run_until_it_ends(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("job") with { Inputs = [new TaskInput("names", ProgressType.Json, WaitForRunning: true)] }), "1");
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(h.Database) { Behaviour = async (_, _) => { await release.Task; return new TaskEnd(TaskEndState.Succeeded); } };
        var scheduler = h.NewScheduler(runner);
        var task = new TaskRef(Package, Channel, "job");

        var named = scheduler.RunNow(task, new Dictionary<string, string> { ["names"] = """["a"]""" });
        await scheduler.TickAsync();
        await FakeStarted(h, runner, 1);
        var plain = scheduler.RunNow(task);
        Assert.NotNull(plain);
        await scheduler.TickAsync();
        Assert.Single(runner.Requests);
        release.SetResult();
        await Until(() => h.Queue.ListInFlight(h.Owner()).Count == 1, "the ended run's item to be finished", explain: h.Explain);
        await Tick(scheduler);
        Assert.Equal(new Guid?[] { named, plain }, runner.Requests.Select(r => (Guid?)r.RunId));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_not_yet_started_follows_the_active_version(string engine)
    {
        using var h = new SchedulerHarness(engine);
        var manifest = Manifest(Package, Def("job"));
        h.Activate(manifest, "1");
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);
        scheduler.RunNow(new TaskRef(Package, Channel, "job"));

        h.Activate(manifest, "2");                                        // activated before the item was claimed
        await Tick(scheduler);

        Assert.Equal("2", Assert.Single(runner.Requests).PackageVersion);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_manual_task_of_a_version_not_served_runs_that_version_and_a_scheduled_one_is_refused(string engine)
    {
        // plan 28c E21, step e: a staged version's manual task (a draft's database setup) runs before the version is served, and keeps its version when another one is activated meanwhile
        using var h = new SchedulerHarness(engine);
        var manifest = Manifest(Package, Def("provision"), Def("drain", Schedule.Interval(TimeSpan.FromHours(1))));
        h.Versions.Add(Package, "3", manifest);                           // stored, not served: no projection row
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);
        var provision = new TaskRef(Package, Channel, "provision");

        var id = await scheduler.RunVersionAsync(provision, "3", new Dictionary<string, string> { ["replication"] = "orders" }, "Ada (sent by Workspace)");
        Assert.NotNull(id);
        Assert.Null(await scheduler.RunVersionAsync(provision, "3"));      // one at a time, as any run of the task
        await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.RunVersionAsync(new TaskRef(Package, Channel, "drain"), "3"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.RunVersionAsync(provision, "4"));
        h.Activate(manifest, "2");                                         // another version is served before the item is claimed
        await Tick(scheduler);
        await Tick(scheduler);

        var request = Assert.Single(runner.Requests, r => r.RunId == id);
        Assert.Equal("3", request.PackageVersion);
        Assert.Equal("orders", request.Inputs["replication"]);
        Assert.Equal("Ada (sent by Workspace)", request.RequestedBy);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_of_a_version_not_served_asked_for_while_the_loop_ticks_is_always_claimed(string engine)
    {
        // the loop ticks on its own thread while a person's call queues the run: a tick that looks at the package between the call's steps must not forget it, or the run waits on the queue for ever
        using var h = new SchedulerHarness(engine);
        h.Versions.Add(Package, "3", Manifest(Package, Def("preflight", allowOverlap: true)));   // stored, not served: no projection row
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);
        var task = new TaskRef(Package, Channel, "preflight");
        using var stop = new CancellationTokenSource();
        // ticks far more often than a loop does (a loop waits 200 ms or more), so a tick still falls inside the call often. After each tick the thread waits as long
        // as the tick took, so the run's own writes find the database free half of the time (SQLite on Windows refuses a writer while another holds the file).
        var ticks = 0L;
        var ticking = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var took = System.Diagnostics.Stopwatch.StartNew();
                await scheduler.TickAsync();
                Interlocked.Increment(ref ticks);
                await Task.Delay(Math.Max(1, (int)took.ElapsedMilliseconds));
            }
        });
        try
        {
            for (var i = 0; i < 60; i++)
            {
                var id = await scheduler.RunVersionAsync(task, "3", requestedBy: "Ada");
                Assert.NotNull(id);
                // the claim is counted in ticks, not seconds: a tick on SQLite on Windows can take seconds, and how long it takes says nothing about whether it
                // forgot the run. The tick that was running while the call queued the run may have read the packages before the call pinned this one; the tick
                // after it starts after the call returned, so it must claim the run. The wait in seconds only keeps a stopped loop from hanging the test.
                var queuedAt = Interlocked.Read(ref ticks);
                await Until(() => Interlocked.Read(ref ticks) >= queuedAt + 2 || ticking.IsCompleted, $"two ticks after run {i + 1} ({id}) was queued", seconds: 600, h.Explain);
                var item = h.Queue.FindByRun(id!.Value);
                Assert.True(item is { Status: not WorkItemStatus.Pending }, $"Run {i + 1} ({id}) is {item?.Status.ToString() ?? "not on the queue"} two ticks after it was queued.{Environment.NewLine}{h.Explain()}");
                await Until(() => runner.Requests.Any(r => r.RunId == id), $"run {i + 1} ({id}) to start", seconds: 600, h.Explain);
                // the run ends before the next is queued, so the loop always has room to claim it (it runs at most four at once)
                await scheduler.WhenIdleAsync();
            }
        }
        finally
        {
            await stop.CancelAsync();
            await ticking;
            await scheduler.WhenIdleAsync();
        }
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_whose_record_has_ended_is_not_cancelled_again_while_its_loop_has_not_finished_its_item(string engine)
    {
        // the executor writes the run's end, then returns to the loop, which finishes the queue item: a cancel asked in between is told the run has ended, not that a stop was asked
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("job")), "1");
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(h.Database) { Behaviour = async (_, _) => { await release.Task; return new TaskEnd(TaskEndState.Succeeded); } };
        var scheduler = h.NewScheduler(runner);
        var id = scheduler.RunNow(new TaskRef(Package, Channel, "job"))!.Value;
        await scheduler.TickAsync();
        await FakeStarted(h, runner, 1);

        Assert.Equal(RunCancelOutcome.Requested, scheduler.CancelRun(id).Outcome);
        Assert.True(h.Runs.Finish(id, RunOutcome.Stopped));                // the executor recorded the end; the item still reads as held
        Assert.Equal(RunCancelOutcome.AlreadyEnded, scheduler.CancelRun(id).Outcome);
        release.SetResult();
        await scheduler.WhenIdleAsync();
        Assert.Equal(RunCancelOutcome.AlreadyEnded, scheduler.CancelRun(id).Outcome);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_task_marked_by_hand_is_manual_only_and_runs_from_a_version_not_served_while_a_task_with_another_trigger_is_refused(string engine)
    {
        // the packages the products make say "manual: true" on a person's task (Sync's provision, a Store model's deploy and contract); that marks it as by hand, which starts nothing of its own
        using var h = new SchedulerHarness(engine);
        var byHand = Def("provision") with { Triggers = [TaskTrigger.ByHand()] };
        var afterRun = Def("notify") with { Triggers = [TaskTrigger.AfterRun("provision")] };
        h.Versions.Add(Package, "3", Manifest(Package, byHand, afterRun));
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);

        var id = await scheduler.RunVersionAsync(new TaskRef(Package, Channel, "provision"), "3", requestedBy: "Ada");
        Assert.NotNull(id);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.RunVersionAsync(new TaskRef(Package, Channel, "notify"), "3"));
        Assert.Contains("has a schedule or a trigger", refused.Message);
        await Tick(scheduler);
        Assert.Equal("3", Assert.Single(runner.Requests, r => r.RunId == id).PackageVersion);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_task_whose_version_is_missing_fails_the_run_with_a_record_and_does_not_retry(string engine)
    {
        using var h = new SchedulerHarness(engine);
        var manifest = Manifest(Package, Def("job", Schedule.Interval(TimeSpan.FromHours(1)), new TaskLimits(Attempts: 3)));
        h.Projections.Replace(Package, TaskDeployments.KeyOfChannel(h.Database, Channel), ProjectionDocuments.RowsOf(manifest, "9"));    // the projection names a version the source does not have
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);

        await Tick(scheduler);

        Assert.Empty(runner.Requests);
        var run = h.LastRun("job")!;
        Assert.Equal(RunOutcome.Failed, run.Run.Outcome);
        Assert.Contains("not available", run.Run.Failure!.Message);
        Assert.Empty(h.Queue.ListInFlight(h.Owner()));
        Assert.Contains(scheduler.Status().Problems, p => p.Message.Contains("not available", StringComparison.Ordinal));
    }

    // ---- limits

    [Theory, MemberData(nameof(Engines))]
    public async Task A_package_limit_of_two_runs_two_at_once_and_holds_the_third(string engine)
    {
        using var h = new SchedulerHarness(engine);
        var limits = new TaskLimits(Concurrency: 2);
        h.Activate(Manifest(Package, Def("a", limits: limits), Def("b", limits: limits), Def("c", limits: limits)), "1");
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(h.Database) { Behaviour = async (_, _) => { await release.Task; return new TaskEnd(TaskEndState.Succeeded); } };
        var scheduler = h.NewScheduler(runner, maxRuns: 10);
        foreach (var name in new[] { "a", "b", "c" }) scheduler.RunNow(new TaskRef(Package, Channel, name));

        var report = await scheduler.TickAsync();
        await FakeStarted(h, runner, 2);
        await scheduler.TickAsync();

        Assert.Equal(2, report.Claimed);
        Assert.Equal(2, runner.Requests.Count);
        Assert.Equal(1, h.Queue.ListInFlight(h.Owner()).Count(w => w.Item.Status == WorkItemStatus.Pending));
        release.SetResult();
        await scheduler.WhenIdleAsync();
        await Tick(scheduler);
        Assert.Equal(3, runner.Requests.Count);
        Assert.Equal(2, runner.MaxActive);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task The_loop_runs_no_more_tasks_at_once_than_its_setting(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("a"), Def("b"), Def("c")), "1");
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(h.Database) { Behaviour = async (_, _) => { await release.Task; return new TaskEnd(TaskEndState.Succeeded); } };
        var scheduler = h.NewScheduler(runner, maxRuns: 1);
        foreach (var name in new[] { "a", "b", "c" }) scheduler.RunNow(new TaskRef(Package, Channel, name));

        await scheduler.TickAsync();
        await FakeStarted(h, runner, 1);
        await scheduler.TickAsync();

        Assert.Equal(1, scheduler.RunningCount);
        release.SetResult();
        for (var i = 0; i < 3; i++) await Tick(scheduler);
        Assert.Equal(3, runner.Requests.Count);
        Assert.Equal(1, runner.MaxActive);
    }

    // ---- stopping

    [Theory, MemberData(nameof(Engines))]
    public async Task A_graceful_stop_cancels_a_running_task_and_gives_its_item_back(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("job", Schedule.Interval(TimeSpan.FromHours(1)))), "1");
        var runner = new FakeRunner(h.Database)
        {
            Behaviour = async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new TaskEnd(TaskEndState.Succeeded);
            },
        };
        var scheduler = h.NewScheduler(runner, tick: TimeSpan.FromMilliseconds(30));
        using var stop = new CancellationTokenSource();
        var loop = scheduler.RunAsync(stop.Token);
        await FakeStarted(h, runner, 1);

        await stop.CancelAsync();
        await loop.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, runner.Cancelled);
        Assert.Equal(0, scheduler.RunningCount);
        var item = Assert.Single(h.Queue.ListInFlight(h.Owner()));
        Assert.Equal(WorkItemStatus.Pending, item.Item.Status);           // unfinished work is released, not cancelled
        Assert.Null(item.ClaimedBy);
        Assert.Equal(RunOutcome.Stopped, h.LastRun("job")!.Run.Outcome);
    }

    /// <summary>Open work (28a, scheduler): a start that arrives while the previous run's lock is still held (between its item being finished and the lock being released) waits, and it must come back as the run the caller was given.</summary>
    [Theory, MemberData(nameof(Engines))]
    public async Task A_start_that_finds_the_run_lock_held_waits_and_then_runs_under_the_run_id_it_was_given(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("job", Schedule.Interval(TimeSpan.FromDays(30)))), "1");
        h.SeedHandled("job");
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);
        var job = new TaskRef(Package, Channel, "job");
        var locks = new ModuleRunLockStore(h.Database, Service);

        // the previous run's item is finished, its lock not yet released
        Assert.True(locks.TryAcquire(h.Owner(), RunnerScheduler.Kind, "job", Guid.NewGuid()));
        var given = scheduler.RunNow(job, requestedBy: "alice");
        Assert.NotNull(given);
        await Tick(scheduler);
        Assert.Empty(runner.Requests);

        locks.Release(h.Owner(), RunnerScheduler.Kind, "job");
        h.Clock.Advance(TimeSpan.FromSeconds(6));                      // past the tick the item waits for
        await Tick(scheduler);

        var request = Assert.Single(runner.Requests);
        Assert.Equal(given, request.RunId);                            // the run id RunNow returned is the run that happens: a caller that watches it finds it
        Assert.NotNull(h.Runs.Get(given!.Value));
    }
}
