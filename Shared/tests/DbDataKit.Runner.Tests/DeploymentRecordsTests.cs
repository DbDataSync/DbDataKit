using DbDataKit.Jobs.Api;
using DbDataKit.Monitoring;
using DbDataKit.Runner.Execution;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Scheduling;
using DbDataKit.State;
using DbDataKit.Testing.State;
using static DbDataKit.Runner.Tests.SchedulerHarness;

namespace DbDataKit.Runner.Tests;

/// <summary>
/// The Runner keeps a task's records by the deployment it runs in: one package served in two deployments of one channel on one group runs its task in each, and each
/// deployment has its own checkpoint, run history, queued runs and pause.
/// </summary>
public sealed class DeploymentRecordsTests
{
    public static TheoryData<string> Engines => [.. TestEngines.ServerIds];

    private static readonly Dictionary<string, ProgressValue> NoParts = [];

    [Theory, MemberData(nameof(Engines))]
    public async Task The_task_refresh_of_one_package_runs_in_two_deployments_each_with_its_own_checkpoint_and_run_history(string engine)
    {
        using var h = new SchedulerHarness(engine);
        var deployments = new DefinitionDeployments(h.Database);
        deployments.Register("sales-eu", Channel, "test");
        deployments.Register("sales-us", Channel, "test");
        var manifest = Manifest(Package, Def("refresh", Schedule.Interval(TimeSpan.FromMinutes(10))));
        h.Versions.Add(Package, "1", manifest);
        foreach (var deployment in new[] { "sales-eu", "sales-us" })
            h.Projections.Replace(Package, deployment, ProjectionDocuments.RowsOf(manifest, "1"));

        // each run writes its deployment's name into the checkpoint of the store it is given
        var runner = new FakeRunner(h.Database)
        {
            Behaviour = (request, _) =>
            {
                var store = new ProgressStore(h.Database, TaskDeployments.ProgressKeyOf(h.Database, request.Task));
                var now = store.GetCheckpoint("watermark");
                Assert.True(store.Advance("watermark", new Dictionary<string, ProgressValue> { ["ran_in"] = ProgressValue.OfText(request.Task.Deployment ?? "none") }, now?.Version ?? 0));
                return Task.FromResult(new TaskEnd(TaskEndState.Succeeded));
            },
        };
        var scheduler = h.NewScheduler(runner);

        var first = await Tick(scheduler);

        Assert.Equal(["sales-eu", "sales-us"], first.Enqueued.Select(t => t.Deployment).Order(StringComparer.Ordinal).ToArray());
        Assert.All(first.Enqueued, t => Assert.Equal("pkg/prod/refresh", t.ToString()));
        Assert.Equal(2, runner.Requests.Count);
        foreach (var deployment in new[] { "sales-eu", "sales-us" })
        {
            var task = new TaskRef(Package, Channel, "refresh") { Deployment = deployment };
            var checkpoint = new ProgressStore(h.Database, TaskDeployments.FindProgressKeyOf(h.Database, task)).GetCheckpoint("watermark");
            Assert.Equal(deployment, checkpoint!.Parts["ran_in"].AsText);
            Assert.Equal(1, checkpoint.Version);
            var run = Assert.Single(h.Runs.Read(TaskDeployments.RunsOf(h.Database, task, Service)));
            Assert.Equal((deployment, "refresh", RunOutcome.Succeeded, Channel), (run.Deployment, run.Task, run.Run.Outcome, run.Channel));
            Assert.Empty(h.Queue.ListInFlight(TaskDeployments.SchedulerOwner(Package, deployment)));
        }

        // the channel's implicit deployment holds nothing of either
        var implicitTask = new TaskRef(Package, Channel, "refresh");
        Assert.Null(new ProgressStore(h.Database, TaskDeployments.FindProgressKeyOf(h.Database, implicitTask)).GetCheckpoint("watermark"));
        Assert.Empty(h.Runs.Read(TaskDeployments.RunsOf(h.Database, implicitTask, Service)));

        // a pause is the deployment's own: the paused one is not queued when both are due again
        var eu = new TaskRef(Package, Channel, "refresh") { Deployment = "sales-eu" };
        var us = new TaskRef(Package, Channel, "refresh") { Deployment = "sales-us" };
        scheduler.Pause(eu, "alice");
        h.Clock.Advance(TimeSpan.FromMinutes(10));
        var second = await Tick(scheduler);

        Assert.Equal(["sales-us"], second.Enqueued.Select(t => t.Deployment).ToArray());
        Assert.Single(h.Runs.Read(TaskDeployments.RunsOf(h.Database, eu, Service)));
        Assert.Equal(2, h.Runs.Read(TaskDeployments.RunsOf(h.Database, us, Service)).Count);
        Assert.Equal(1, new ProgressStore(h.Database, TaskDeployments.FindProgressKeyOf(h.Database, eu)).GetCheckpoint("watermark")!.Version);
        Assert.Equal(2, new ProgressStore(h.Database, TaskDeployments.FindProgressKeyOf(h.Database, us)).GetCheckpoint("watermark")!.Version);
        Assert.Equal(["sales-eu", "sales-us"], scheduler.Status().Tasks.Select(t => t.Task.Deployment!).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("alice", scheduler.ScheduleStateOf(eu).PausedBy);
        Assert.Null(scheduler.ScheduleStateOf(us).PausedBy);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_renamed_channel_keeps_its_tasks_checkpoint_run_history_and_schedule(string engine)
    {
        using var h = new SchedulerHarness(engine);
        h.Activate(Manifest(Package, Def("refresh", Schedule.Interval(TimeSpan.FromMinutes(10)))), "1");
        var runner = new FakeRunner(h.Database)
        {
            Behaviour = (request, _) =>
            {
                var store = new ProgressStore(h.Database, TaskDeployments.ProgressKeyOf(h.Database, request.Task));
                Assert.True(store.Advance("watermark", NoParts, store.GetCheckpoint("watermark")?.Version ?? 0));
                return Task.FromResult(new TaskEnd(TaskEndState.Succeeded));
            },
        };
        Assert.Single((await Tick(h.NewScheduler(runner))).Enqueued);

        Assert.True(new DefinitionDeployments(h.Database).RenameChannel(Channel, "live", "test"));
        var renamed = new TaskRef(Package, "live", "refresh");
        var scheduler = h.NewScheduler(runner, channels: ["live"]);

        Assert.Empty((await Tick(scheduler)).Enqueued);       // its schedule's place moved with it: not due again yet
        Assert.Equal(1, new ProgressStore(h.Database, TaskDeployments.FindProgressKeyOf(h.Database, renamed)).GetCheckpoint("watermark")!.Version);
        var run = Assert.Single(h.Runs.Read(TaskDeployments.RunsOf(h.Database, renamed, Service)));
        Assert.Equal(Channel, run.Channel);                   // the channel's name when it ran
        Assert.Equal("live", Assert.Single(scheduler.Status().Tasks).Task.Channel);
    }
}
