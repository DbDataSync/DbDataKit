using DbDataKit.Testing.State;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.Scheduling;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataRunner.Tests;

/// <summary>
/// The Runner's operations on a real server, as the console calls them for a person (<c>POST /api/v1/operations/{noun}/{verb}</c> with a token that names the person): the listing names them, an
/// administrator publishes a small package to <c>dev</c> with its file in the call, an operator runs a task and reads how the run ended and its log, and the decision point refuses a viewer the
/// publish and the run, naming the role. Each call is recorded in the management audit as the person's; a run started through an operation is on the Runner's own audit as one started on its route.
/// </summary>
public sealed class RunnerOperationsTests
{
    public static TheoryData<string> Engines => [.. TestEngines.ServerIds];

    // a package whose task runs a program of the runner (dotnet, which every test machine has): it needs no file of its own, so the version is small enough to carry in the call
    private static string Manifest => PackageManifestWriter.Write(new PackageManifest("hello", null, new PackageLaunch(LaunchKind.Executable, Command: "dotnet", Args: ["--list-runtimes"]),
        new BuiltAgainst("10.0", null, "dbdatakit.runner.v1"), [new PackageTask("greet", new TaskEntry(), new Schedule(), [], [], [], ProgressDeclaration.Empty, TaskLimits.None, [], [])]));

    private static JsonObject Publish(string channel = "dev") => new()
    {
        ["package"] = "hello", ["channel"] = channel, ["manifest"] = Manifest, ["mode"] = "serve",
        ["files"] = new JsonArray(new JsonObject { ["path"] = "README.txt", ["content_base64"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("Says which runtimes the runner has.")) }),
    };

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task A_person_publishes_a_package_to_dev_runs_its_task_and_reads_the_run_through_the_operations(string engine)
    {
        await using var h = new RunnerHarness(engine);
        h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();

        // the listing the console reads, as the console itself
        var (listed, listing) = await h.GetAsync("/api/v1/operations");
        Assert.Equal(HttpStatusCode.OK, listed);
        var names = listing!["operations"]!.AsArray().Select(o => $"{o!["noun"]} {o["verb"]}").ToList();
        Assert.Contains("package publish", names);
        Assert.Contains("task run", names);
        Assert.Contains("run show", names);

        // a viewer is refused the publish by the decision point, naming the role, and nothing is published
        var (refused, why) = await h.PostAsync("/api/v1/operations/package/publish", ServerRole.Viewer, Publish());
        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Contains("'package publish' needs the role 'admin'", System.Text.RegularExpressions.Regex.Unescape(why!.ToJsonString()));

        // an administrator publishes the version, served at once in dev
        var (published, version) = await h.PostAsync("/api/v1/operations/package/publish", ServerRole.Admin, Publish());
        Assert.True(published == HttpStatusCode.OK, $"{published} {version}");
        Assert.Equal(("hello", "dev", 1, true, "serve", 1), ((string)version!["package"]!, (string)version["channel"]!, (int)version["version"]!, (bool)version["changed"]!, (string)version["mode"]!, (int)version["uploaded"]!));
        var (_, shown) = await h.PostAsync("/api/v1/operations/package/show", ServerRole.Viewer, new { package = "hello" });
        Assert.Contains(shown!["channels"]!.AsArray(), c => (string)c!["channel"]! == "dev" && (int?)c["active"] == 1);
        var (_, channels) = await h.PostAsync("/api/v1/operations/channel/list", ServerRole.Viewer, new { });
        Assert.Contains("hello@1", channels!["channels"]!.AsArray().Single(c => (string)c!["channel"]! == "dev")!["packages"]!.AsArray().Select(p => (string)p!));

        // the same version again changes nothing
        var (_, again) = await h.PostAsync("/api/v1/operations/package/publish", ServerRole.Admin, Publish());
        Assert.Equal((1, false, 0), ((int)again!["version"]!, (bool)again["changed"]!, (int)again["uploaded"]!));

        // a viewer may not start a task; an operator does, and reads how the run ended and its log (the sample package's task, which speaks the Runner's protocol)
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostAsync("/api/v1/operations/task/run", ServerRole.Viewer, new { package = "sample", channel = "dev", task = "ok" })).Status);
        await h.WaitAsync(async () => (await h.PostAsync("/api/v1/operations/task/list", ServerRole.Viewer, new { package = "sample" })).Body!["tasks"]!.AsArray().FirstOrDefault(), "the task to be scheduled");
        var (started, run) = await h.PostAsync("/api/v1/operations/task/run", ServerRole.Operator, new { package = "sample", channel = "dev", task = "ok" });
        Assert.True(started == HttpStatusCode.OK, $"{started} {run}\n{string.Join('\n', h.Log)}");
        var id = (string)run!["run"]!;
        var ended = await h.WaitAsync(async () =>
        {
            var (status, body) = await h.PostAsync("/api/v1/operations/run/show", ServerRole.Viewer, new { run = id });
            return status == HttpStatusCode.OK && (string)body!["run"]!["outcome"]! is not "running" ? body : null;
        }, "the run to end");
        Assert.True((string)ended["run"]!["outcome"]! == "succeeded", ended.ToJsonString());
        Assert.NotEmpty(ended["log"]!.AsArray());
        var (_, runs) = await h.PostAsync("/api/v1/operations/run/list", ServerRole.Viewer, new { package = "sample", channel = "dev", task = "ok" });
        Assert.Equal(id, (string)runs!["runs"]![0]!["id"]!);

        // the Runner's own audit has the run as one started on its route; the management audit has each operation's call as the person's
        Assert.Contains(h.Audit.Read(new AuditQuery(Verb: RunnerControl.RunVerb, Limit: 20)), r => r.Entry.Outcome == AuditEvent.Ok && r.Entry.TargetId == "sample/dev/ok");
        var record = h.ManagementAudit();
        Assert.Contains(record, e => (e.Command, e.UserId, e.Outcome) == ("package.publish", "ada", "ok"));
        Assert.Contains(record, e => e.Command == "task.run" && e.Outcome.StartsWith("role: 'task run' needs the role 'operator'", StringComparison.Ordinal));
        Assert.Contains(record, e => (e.Command, e.Target, e.Outcome) == ("task.run", "sample", "ok"));
    }

    [Fact]
    public async Task A_task_that_changes_tables_is_not_started_through_the_operation()
    {
        await using var h = new RunnerHarness();
        h.Install(SamplePackage.Task("ok") with { Capabilities = ["ddl"] });
        await h.StartAsync();
        await h.WaitAsync(async () => (await h.PostAsync("/api/v1/operations/task/list", ServerRole.Viewer, new { })).Body!["tasks"]!.AsArray().FirstOrDefault(), "the task to be scheduled");

        var (status, body) = await h.PostAsync("/api/v1/operations/task/run", ServerRole.Admin, new { package = "sample", channel = "dev", task = "ok" });

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("starts only from the console after a person approves its statements", System.Text.RegularExpressions.Regex.Unescape(body!.ToJsonString()));
        Assert.Empty(await h.RunsAsync("?package=sample"));
        Assert.Contains(h.Audit.Read(new AuditQuery(Verb: RunnerControl.RunVerb, Limit: 20)), r => r.Entry.Outcome != AuditEvent.Ok && r.Entry.TargetId == "sample/dev/ok");
    }

    [Fact]
    public async Task An_administrator_sets_the_publishing_settings_and_the_tasks_limits_through_the_operations_and_a_viewer_reads_them()
    {
        await using var h = new RunnerHarness();
        await h.StartAsync();

        // a viewer reads the settings; only an administrator changes them, and the change is the route's own
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostAsync("/api/v1/operations/setting/set", ServerRole.Viewer, new { setting = "require_signatures", value = true })).Status);
        var (set, settings) = await h.PostAsync("/api/v1/operations/setting/set", ServerRole.Admin, new { setting = "require_signatures", value = true });
        Assert.True(set == HttpStatusCode.OK, settings?.ToJsonString());
        Assert.True((bool)settings!["require_signatures"]!);
        var (_, shown) = await h.PostAsync("/api/v1/operations/setting/show", ServerRole.Viewer, new { });
        Assert.True((bool)shown!["require_signatures"]!);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await h.PostAsync("/api/v1/operations/setting/set", ServerRole.Admin, new { setting = "max_artifact_bytes", value = true })).Status);

        // the tasks' limits: the whole section is replaced, written into runner.yaml, and shown back as the file reads them
        var limits = new { setting = "limits", limits = new { @default = new { timeout = "1h" }, ceiling = new { memory_mb = 4096 }, packages = new[] { new { package = "nightly-load", memory_mb = 8192 } } } };
        var (limited, after) = await h.PostAsync("/api/v1/operations/setting/set", ServerRole.Admin, limits);
        Assert.True(limited == HttpStatusCode.OK, after?.ToJsonString());
        Assert.Equal("1h", (string)after!["limits"]!["default"]!["timeout"]!);
        Assert.Equal(4096, (int)after["limits"]!["ceiling"]!["memory_mb"]!);
        Assert.Equal(("nightly-load", 8192), ((string)after["limits"]!["packages"]![0]!["package"]!, (int)after["limits"]!["packages"]![0]!["memory_mb"]!));
        Assert.Contains("nightly-load", File.ReadAllText(Path.Combine(h.Settings.Volume, RunnerGroupConfig.FileName)), StringComparison.Ordinal);
        var (_, limitsShown) = await h.PostAsync("/api/v1/operations/setting/show", ServerRole.Viewer, new { });
        Assert.Equal(4096, (int)limitsShown!["limits"]!["ceiling"]!["memory_mb"]!);

        // a default over its ceiling is refused as the file refuses it, and nothing changes
        var (over, why) = await h.PostAsync("/api/v1/operations/setting/set", ServerRole.Admin, new { setting = "limits", limits = new { @default = new { memory_mb = 8192 }, ceiling = new { memory_mb = 4096 } } });
        Assert.NotEqual(HttpStatusCode.OK, over);
        Assert.Contains("ceiling", System.Text.RegularExpressions.Regex.Unescape(why!.ToJsonString()), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await h.PostAsync("/api/v1/operations/setting/set", ServerRole.Admin, new { setting = "require_signatures" })).Status);

        var record = h.ManagementAudit();
        Assert.Contains(record, e => (e.Command, e.Target, e.Outcome) == ("setting.set", "require_signatures", "ok"));
        Assert.Contains(record, e => (e.Command, e.Target, e.Outcome) == ("setting.set", "limits", "ok"));
    }

    [Fact]
    public async Task An_administrator_binds_a_packages_slot_through_the_operation_and_unbinds_it_and_a_viewer_may_not()
    {
        await using var h = new RunnerHarness();
        await h.StartAsync();
        using var publisher = await PublisherClient.PairAsync(h, "builder-a");
        var package = FakePackage.Make("orders", "1", SamplePackage.Task("load") with { Connections = [new ConnectionSlot("source", EngineNames.SqlServer)] });
        await package.UploadAllAsync(publisher);

        var bind = new { package = "orders", channel = "dev", slots = new { source = "erp" } };
        var (refused, why) = await h.PostAsync("/api/v1/operations/binding/set", ServerRole.Viewer, bind);
        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Contains("'binding set' needs the role 'admin'", System.Text.RegularExpressions.Regex.Unescape(why!.ToJsonString()));

        var (bound, bindings) = await h.PostAsync("/api/v1/operations/binding/set", ServerRole.Admin, bind);
        Assert.True(bound == HttpStatusCode.OK, bindings?.ToJsonString());
        var slot = Assert.Single(bindings!["bindings"]!.AsArray())!;
        Assert.Equal(("source", "erp"), ((string)slot["slot"]!, (string)slot["bound_to"]!));
        // the slot bound, the version that needs it is served in the channel
        var (served, answer) = await publisher.JsonAsync(HttpMethod.Put, "/api/v1/definitions/integration/orders", package.Body("dev", "serve"));
        Assert.True(served == HttpStatusCode.OK, answer?.ToJsonString());
        var (_, shown) = await h.PostAsync("/api/v1/operations/package/show", ServerRole.Viewer, new { package = "orders" });
        Assert.Contains("erp", shown!.ToJsonString());

        // a slot the served version declares is not emptied: the Runner's rule answers through the operation, naming the version
        var (kept, why2) = await h.PostAsync("/api/v1/operations/binding/remove", ServerRole.Admin, new { package = "orders", channel = "dev", slot = "source" });
        Assert.NotEqual(HttpStatusCode.OK, kept);
        Assert.Contains("declared by version 1", System.Text.RegularExpressions.Regex.Unescape(why2!.ToJsonString()));
        var (_, rebound) = await h.PostAsync("/api/v1/operations/binding/set", ServerRole.Admin, new { package = "orders", channel = "dev", slots = new { source = "erp2" } });
        Assert.Equal("erp2", (string)Assert.Single(rebound!["bindings"]!.AsArray())!["bound_to"]!);
        var (noneStatus, none) = await h.PostAsync("/api/v1/operations/binding/remove", ServerRole.Admin, new { package = "orders", channel = "dev", slot = "target" });
        Assert.Equal(HttpStatusCode.NotFound, noneStatus);
        Assert.Contains("is not bound in channel 'dev'", System.Text.RegularExpressions.Regex.Unescape(none!.ToJsonString()));

        var record = h.ManagementAudit();
        Assert.Contains(record, e => (e.Command, e.Target, e.Outcome) == ("binding.set", "orders", "ok"));
        Assert.Contains(record, e => e.Command == "binding.set" && e.Outcome.StartsWith("role:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_administrator_sets_an_instances_labels_through_the_operation_as_the_route_does_and_a_viewer_reads_them_and_the_lineage()
    {
        await using var h = new RunnerHarness();
        await h.StartAsync();

        // this instance when none is named; an operator is refused by the decision point and nothing changes
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostAsync("/api/v1/operations/label/set", ServerRole.Operator, new { labels = new[] { "gpu" } })).Status);
        var (set, labels) = await h.PostAsync("/api/v1/operations/label/set", ServerRole.Admin, new { labels = new[] { "gpu", "site : oslo" } });
        Assert.True(set == HttpStatusCode.OK, labels?.ToJsonString());
        Assert.Equal(["gpu", "site:oslo"], labels!["added"]!.AsArray().Select(l => (string)l!));
        Assert.Equal(h.Engine.InstanceId.ToString(), (string)labels["instance"]!);

        // the route's rules hold: a label the instance reports itself is refused with the reason
        var (_, read) = await h.PostAsync("/api/v1/operations/label/list", ServerRole.Viewer, new { });
        var reported = read!["labels"]!.AsArray().First(l => (string)l!["source"]! == "reported")!;
        var (bad, why) = await h.PostAsync("/api/v1/operations/label/set", ServerRole.Admin, new { labels = new[] { (string)reported["label"]! } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad);
        Assert.Contains("reported by the runner itself", System.Text.RegularExpressions.Regex.Unescape(why!.ToJsonString()));
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync("/api/v1/operations/label/list", ServerRole.Viewer, new { instance = Guid.NewGuid().ToString() })).Status);

        // each label added is on the Runner's audit as the person's, as on the route
        Assert.Equal(2, h.Audit.Read(new AuditQuery(Verb: RunnerGroupApi.LabelAddVerb, Limit: 20)).Count(r => r.Entry.Outcome == AuditEvent.Ok && r.Entry.ActorId == "ada"));

        var (shown, lineage) = await h.PostAsync("/api/v1/operations/lineage/show", ServerRole.Viewer, new { });
        Assert.True(shown == HttpStatusCode.OK, lineage?.ToJsonString());
        Assert.NotNull(lineage!["nodes"]!.AsArray());
        Assert.NotNull(lineage["edges"]!.AsArray());
    }
}
