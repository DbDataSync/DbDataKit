using DbDataKit.Testing.State;
using DbDataKit.Runner.Api;
using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.Runner.Limits;
using DbDataKit.Scheduling;
using DbDataKit.State;
using DbDataRunner.Server;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataRunner.Tests;

/// <summary>Plan 28a R11 and R12 with real servers and real task processes: runners of a group on one database, a runner that goes silent and comes back, labels and routing, and a state that names SQLite.</summary>
public sealed class GroupTests
{
    public static TheoryData<string> ServerEngines => [.. TestEngines.ServerIds];

    private static string Text(JsonNode? node, string name) => (string)node![name]!;

    private static JsonNode? Task(JsonNode? status, string name) => status!["tasks"]!.AsArray().FirstOrDefault(t => (string)t!["task"]! == name);

    private static async Task<JsonNode> StatusWhenAsync(RunnerHarness h, Func<JsonNode, bool> condition, string what, int seconds = 60)
    {
        try { return await h.WaitAsync(async () => (await h.GetAsync("/api/v1/status")).Body is { } body && condition(body) ? body : null, what, seconds); }
        catch (TimeoutException ex)
        {
            throw new TimeoutException(ex.Message + "\nThe status said: " + (await h.GetAsync("/api/v1/status")).Body?.ToJsonString(), ex);
        }
    }

    [Fact]
    public async Task Two_runner_groups_that_name_no_group_have_their_own_lineage_ids_and_one_group_has_one()
    {
        await using var one = new RunnerHarness();
        await using var other = new RunnerHarness();
        await using var second = new RunnerHarness(sharedState: one.Settings.State);
        await one.StartAsync();
        await other.StartAsync();
        await second.StartAsync();

        static async Task<string> GroupNodeAsync(RunnerHarness h) => (string)Assert.Single((await h.GetAsync("/api/v1/lineage")).Body!["nodes"]!.AsArray(),
            n => (string?)n!["properties"]?["deployment"] == "group")!["id"]!;

        var first = await GroupNodeAsync(one);
        Assert.StartsWith("dbdatakit://runner-", first);
        Assert.Equal(first, await GroupNodeAsync(second));
        Assert.NotEqual(first, await GroupNodeAsync(other));
    }

    [Theory, MemberData(nameof(ServerEngines))]
    public async Task Two_runners_on_one_database_are_a_group_a_silent_one_loses_its_item_and_does_not_finish_it_when_it_returns(string engine)
    {
        await using var one = new RunnerHarness(engine);
        await using var two = new RunnerHarness(engine, sharedState: one.Settings.State);
        one.Install(SamplePackage.Task("waits"));
        await one.StartAsync();

        // the first runner takes the item and runs it
        var (accepted, started) = await one.PostAsync("/api/v1/tasks/sample/dev/waits/run");
        Assert.Equal(HttpStatusCode.Accepted, accepted);
        var firstRun = Guid.Parse(Text(started, "run_id"));
        await StatusWhenAsync(one, s => Task(s, "waits")!["running"]!.GetValue<int>() == 1, "the first runner to run the task");
        var firstWorker = one.Engine.WorkerId;

        await two.StartAsync();
        var group = (await two.GetAsync("/api/v1/instances")).Body!;
        Assert.Equal("main", Text(group, "group"));
        var live = group["instances"]!.AsArray();
        Assert.Equal(2, live.Count);
        var mine = live.Single(i => Text(i, "id") == one.Engine.InstanceId!.Value.ToString())!;
        Assert.Equal(1, mine["running"]!.GetValue<int>());
        Assert.Equal(0, live.Single(i => Text(i, "id") == two.Engine.InstanceId!.Value.ToString())!["running"]!.GetValue<int>());
        Assert.NotEmpty(Text(mine, "host"));
        Assert.NotEmpty(Text(mine, "version"));
        // U02: the row carries the software version and the module versions of the binary (a round trip through the instance table)
        Assert.Equal(Text(mine, "version"), Text(mine, "software_version"));
        Assert.Equal(RunnerModule.Module.Version, mine["module_versions"]!["runner"]!.GetValue<int>());
        Assert.All(RunnerState.Modules, m => Assert.Equal(m.Version, mine["module_versions"]![m.Name]!.GetValue<int>()));
        Assert.Contains(mine["labels"]!.AsArray(), l => Text(l, "label") == "os:" + Text(mine["capabilities"], "os") && Text(l, "source") == "reported");

        // the first runner goes silent (a stopped process, a cut network): its task goes on, the lease is not renewed
        one.Engine.SuspendHeartbeats = true;
        var runs = new RunStore(two.State, RunnerState.EngineService);
        await two.WaitAsync(() => System.Threading.Tasks.Task.FromResult(runs.Read(new RunQuery(RunnerState.EngineService, "sample/dev/waits", Package: "sample", Channel: "dev")).Any(r => r.Attempt == 2 && r.Run.Outcome == RunOutcome.Running) ? "taken" : null),
            "the second runner to take the item once the lease ran out", 60);
        var taken = runs.Read(new RunQuery(RunnerState.EngineService, "sample/dev/waits", Package: "sample", Channel: "dev")).Single(r => r.Attempt == 2);
        Assert.Equal(RunOutcome.Interrupted, runs.Get(firstRun)!.Run.Outcome);       // the dead run is marked, the same chain goes on
        await two.WaitAsync(async () => (await two.GetAsync("/api/v1/instances")).Body!["instances"]!.AsArray().Count == 1 ? "alone" : null, "the silent runner to lapse from the group view", 20);   // it is no longer live

        // all=true still lists it, marked as not live: what the console shows as a runner that is gone
        var everyone = (await two.GetAsync("/api/v1/instances?all=true")).Body!["instances"]!.AsArray();
        Assert.Equal(2, everyone.Count);
        Assert.False(everyone.Single(i => Text(i, "id") == one.Engine.InstanceId!.Value.ToString())!["live"]!.GetValue<bool>());
        Assert.True(everyone.Single(i => Text(i, "id") == two.Engine.InstanceId!.Value.ToString())!["live"]!.GetValue<bool>());

        // the first runner comes back: it is told, cancels its local task, and records nothing
        one.Engine.SuspendHeartbeats = false;
        await StatusWhenAsync(one, s => s["problems"]!.AsArray().Any(p => Text(p, "message").Contains("lost the lease", StringComparison.Ordinal)), "the revived runner to find out");
        await StatusWhenAsync(one, s => s["running_here"]!.GetValue<int>() == 0, "the revived runner's task to be cancelled");
        var problem = (await one.GetAsync("/api/v1/status")).Body!["problems"]!.AsArray().Single(p => Text(p, "message").Contains("lost the lease", StringComparison.Ordinal));
        Assert.Contains("another runner took the item", Text(problem, "message"));
        Assert.Equal(RunOutcome.Interrupted, runs.Get(firstRun)!.Run.Outcome);       // its late finish did not overwrite the record
        Assert.Equal(RunOutcome.Running, runs.Get(taken.Id)!.Run.Outcome);           // the second runner still has the item
        Assert.Equal(1, new ModuleWorkQueueStore(two.State, RunnerState.EngineService).HeldCounts().Values.Sum());
        Assert.DoesNotContain(firstWorker, new ModuleWorkQueueStore(two.State, RunnerState.EngineService).HeldCounts().Keys);

        // and it is live again, one row per process
        await two.WaitAsync(async () => (await two.GetAsync("/api/v1/instances")).Body!["instances"]!.AsArray().Count == 2 ? "both" : null, "both runners to be live");
        Assert.Equal(2, new RunnerInstances(two.State).ListLive(two.Settings.InstanceLease).Count);
    }

    [Theory, MemberData(nameof(ServerEngines))]
    public async Task A_task_that_requires_a_label_no_runner_has_stays_pending_with_the_reason_and_starts_when_a_runner_gets_the_label(string engine)
    {
        await using var one = new RunnerHarness(engine);
        await using var two = new RunnerHarness(engine, sharedState: one.Settings.State);
        one.Install(SamplePackage.Task("waits") with { Requires = ["gpu", $"os:{LimitCapabilities.Detect()[LimitCapabilities.Os]}"] });
        await one.StartAsync();
        await two.StartAsync();

        // the capabilities are labels, read-only
        var status = (await one.GetAsync("/api/v1/status")).Body!;
        var labels = status["instances"]!.AsArray().SelectMany(i => i!["labels"]!.AsArray()).Where(l => Text(l, "source") == "reported").Select(l => Text(l, "label")).Distinct().ToList();
        Assert.Contains(labels, l => l.StartsWith("os:", StringComparison.Ordinal));
        Assert.Contains(labels, l => l.StartsWith("memory_limit:", StringComparison.Ordinal));
        Assert.Contains(labels, l => l.StartsWith("network:", StringComparison.Ordinal));

        var (accepted, _) = await one.PostAsync("/api/v1/tasks/sample/dev/waits/run");
        Assert.Equal(HttpStatusCode.Accepted, accepted);
        var waiting = await StatusWhenAsync(one, s => Task(s, "waits")!["waiting_reason"] is not null, "the reason");
        Assert.Contains("'gpu'", Text(Task(waiting, "waits"), "waiting_reason"));
        await one.TicksAsync();
        await two.TicksAsync();   // both runners looked at the queue again
        var still = Task((await one.GetAsync("/api/v1/status")).Body, "waits")!;
        Assert.Equal((0, 1), (still["running"]!.GetValue<int>(), still["queued"]!.GetValue<int>()));       // pending: neither runner took it

        // an administrator gives the second runner the label: it starts there
        var (exit, output, error) = await Label(two, "add", "gpu", two.Engine.InstanceId!.Value);
        Assert.True(exit == 0, error);
        Assert.Contains("Added 'gpu'", output);
        var running = await StatusWhenAsync(two, s => Task(s, "waits")!["running"]!.GetValue<int>() == 1, "the task to start once a runner has the label");
        Assert.Null(Task(running, "waits")!["waiting_reason"]);
        Assert.Equal(1, new ModuleWorkQueueStore(two.State, RunnerState.EngineService).HeldCounts()[two.Engine.WorkerId]);
        Assert.Contains(new AuditLog(two.State, RunnerState.ServiceId).Read(new AuditQuery(VerbPrefix: "runner.label.")), e => e.Entry.Verb == RunnerLabelVerbs.AddVerb && e.Entry.TargetId == two.Engine.InstanceId!.Value.ToString());
    }

    private static async Task<(int Exit, string Out, string Error)> Label(RunnerHarness h, string verb, string label, Guid instance)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var settings = h.Settings.State;
        Func<string, string?> environment = name =>
            name == RunnerSettings.StateEngineVariable ? settings.Engine
            : name == RunnerSettings.StateConnectionVariable ? settings.ConnectionString
            : null;
        var exit = await RunnerCli.Router(environment).RunAsync(["label", verb, label, "--instance", instance.ToString(), "--repo", h.Directory], new CliContext(output, error, TextReader.Null));
        return (exit, output.ToString(), error.ToString());
    }

    [Fact]
    public void A_runner_whose_state_names_sqlite_is_refused_naming_the_setting_and_one_with_none_named_too()
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("dbdatarunner-sqlite-").FullName;
        try
        {
            var named = Assert.Throws<ServiceStateEngineException>(() => RunnerState.Open(directory, environment: name => name == RunnerSettings.StateEngineVariable ? EngineNames.Sqlite : null));
            Assert.Contains($"The state engine of the Runner is 'sqlite' (named by environment variable {RunnerSettings.StateEngineVariable})", named.Message);
            Assert.Contains("SQLite is no longer a service's state engine", named.Message);

            var none = Assert.Throws<ServiceStateEngineException>(() => RunnerState.Open(directory, environment: _ => null));
            Assert.Contains("No state engine is named for the Runner", none.Message);
            Assert.Contains(RunnerState.SettingsFile(directory), none.Message);
            Assert.False(File.Exists(Path.Combine(directory, "state.db")));
        }
        finally { System.IO.Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task A_restarted_runner_keeps_its_machines_labels_from_runner_yaml_and_a_crashed_instances_row_is_cleared()
    {
        await using var h = new RunnerHarness();
        await h.StartAsync();
        var instances = new RunnerInstances(h.State);
        var crashed = h.Engine.InstanceId!.Value;
        var (added, _, addError) = await Label(h, "add", "gpu", crashed);
        Assert.True(added == 0, addError);
        Assert.Contains(instances.Labels(crashed), l => l is { Label: "gpu", Source: InstanceLabel.Admin });   // the instance named has it at once
        var yaml = File.ReadAllText(Path.Combine(h.Settings.Volume, RunnerGroupConfig.FileName));
        Assert.Contains($"{Environment.MachineName}: [\"gpu\"]", yaml);                                         // kept by machine in the group's settings, not in the state
        var (exit, _, error) = await Label(h, "remove", $"os:{LimitCapabilities.Detect()[LimitCapabilities.Os]}", crashed);
        Assert.NotEqual(0, exit);                                                                            // a reported label is read-only
        Assert.Contains("reports about itself", error);
        await h.StopAsync();                                                                                 // marks it gone

        await h.StartAsync();
        var fresh = h.Engine.InstanceId!.Value;
        Assert.NotEqual(crashed, fresh);
        Assert.Null(instances.Get(crashed));
        Assert.Contains(instances.Labels(fresh), l => l is { Label: "gpu", Source: InstanceLabel.Admin });
    }
}
