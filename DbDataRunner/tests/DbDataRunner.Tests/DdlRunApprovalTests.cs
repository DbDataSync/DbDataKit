using System.Net;
using System.Text;
using System.Text.Json;
using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.Scheduling;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataRunner.Tests;

/// <summary>
/// A task that creates, alters or drops tables (the capability <c>ddl</c>) starts only through the operation <c>task run</c>, on the control service's signed request made after a person approved the exact
/// statements. A start without it, from the Runner's own screen or by a paired client that signed nothing, is refused and audited; a request for another input, another task, other statements or one used before is
/// refused too.
/// </summary>
public sealed class DdlRunApprovalTests
{
    private const string Path = "/api/v1/tasks/sample/dev/ddl/run";

    /// <summary>The operation <c>task run</c>, the one way a DDL task starts.</summary>
    private const string Operation = "/api/v1/operations/task/run";

    private const string Statements = "CREATE TABLE t (id int);";

    private static readonly byte[] NoBody = [];

    private static PackageTask Ddl(string name = "ddl") => SamplePackage.Task(name) with { Capabilities = [TaskCapabilities.Ddl] };

    private static byte[] Body(Dictionary<string, string>? inputs = null) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { inputs = inputs ?? [] }));

    /// <summary>The input of <c>task run</c> for <paramref name="task"/> of the package <c>sample</c> in <c>dev</c>, with the statements the person approved.</summary>
    private static byte[] Run(Dictionary<string, string>? inputs = null, string task = "ddl", string? statements = Statements, bool dryRun = false) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { package = "sample", channel = "dev", task, inputs = inputs ?? [], statements, dry_run = dryRun }));

    private static string Approval(RunnerHarness h, Dictionary<string, string>? inputs = null, string task = "sample/dev/ddl", string statements = "CREATE TABLE t (id int);")
    {
        Assert.True(TaskRef.TryParse(task, out var reference));
        return ControlRunApprovals.Sign(h.Console.Id, h.Console.Key,
            new ControlRunRequest(h.InstanceId, reference!, null, inputs ?? [], ControlRunApprovals.StatementsDigest(statements), "ada", "Ada"));
    }

    private static Dictionary<string, string> With(string approval) => new() { [ControlRunApprovals.Header] = approval, ["Content-Type"] = "application/json" };

    [Fact]
    public async Task A_run_without_the_control_services_approval_is_refused_and_audited_and_with_it_runs()
    {
        await using var h = new RunnerHarness();
        h.Install(Ddl());
        await h.StartAsync();

        // the Runner's own screen: an operator's token and nothing else
        var (refused, body) = await h.PostAsync(Path, ServerRole.Operator, new { });
        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Contains("only from the console", (string?)body!["error"], StringComparison.Ordinal);
        Assert.Equal(AuditEvent.Refused, Assert.Single(h.Audit.Read(new AuditQuery(Verb: RunnerControl.RunVerb, Limit: 20))).Entry.Outcome);
        Assert.Empty(await h.RunsAsync());

        // the console's approval on the Runner's own run route is refused too: the operation is the one way in
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostRawAsync(Path, Body(), With(Approval(h)), ServerRole.Operator)).Status);

        // the operation without the console's approval
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostRawAsync(Operation, Run(), new Dictionary<string, string> { ["Content-Type"] = "application/json" }, ServerRole.Operator)).Status);

        // the console after the person approved
        var (accepted, run) = await h.PostRawAsync(Operation, Run(), With(Approval(h)), ServerRole.Operator);
        Assert.Equal(HttpStatusCode.OK, accepted);
        Assert.NotNull(run!["run"]);
        var detail = h.Audit.Read(new AuditQuery(Verb: RunnerControl.RunVerb, Limit: 20)).Select(e => e.Entry.Detail).First(d => d!.Contains("approved_by", StringComparison.Ordinal));
        Assert.Contains("Ada (ada)", detail, StringComparison.Ordinal);
        Assert.Contains(ControlRunApprovals.StatementsDigest("CREATE TABLE t (id int);"), detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_approval_holds_for_one_run_of_exactly_the_task_and_inputs_it_names()
    {
        await using var h = new RunnerHarness();
        h.Install(Ddl(), Ddl("other"));
        await h.StartAsync();

        var inputs = new Dictionary<string, string> { ["plan"] = "p1" };
        var approval = Approval(h, inputs);

        // other inputs than the ones approved
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostRawAsync(Operation, Run(new() { ["plan"] = "p2" }), With(approval), ServerRole.Operator)).Status);
        // another task
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostRawAsync(Operation, Run(inputs, task: "other"), With(approval), ServerRole.Operator)).Status);
        // other statements than the ones approved, and none
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostRawAsync(Operation, Run(inputs, statements: "DROP TABLE t;"), With(approval), ServerRole.Operator)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostRawAsync(Operation, Run(inputs, statements: null), With(approval), ServerRole.Operator)).Status);
        // garbage and a signature of another key
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostRawAsync(Operation, Run(inputs), With("a.b.c"), ServerRole.Operator)).Status);
        var forged = ControlRunApprovals.Sign(h.Console.Id, ConsoleSigningKey.Generate(), new ControlRunRequest(h.InstanceId, new TaskRef("sample", "dev", "ddl"), null, inputs, ControlRunApprovals.StatementsDigest(Statements), "ada", null));
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostRawAsync(Operation, Run(inputs), With(forged), ServerRole.Operator)).Status);

        // the one it names runs, once
        Assert.Equal(HttpStatusCode.OK, (await h.PostRawAsync(Operation, Run(inputs), With(approval), ServerRole.Operator)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostRawAsync(Operation, Run(inputs), With(approval), ServerRole.Operator)).Status);
    }

    [Fact]
    public async Task A_dry_run_of_a_ddl_task_that_declares_one_needs_no_approval_and_an_ordinary_task_never_does()
    {
        await using var h = new RunnerHarness();
        h.Install(Ddl() with { Capabilities = [TaskCapabilities.Ddl, TaskCapabilities.DryRun] }, SamplePackage.Task("plain"));
        await h.StartAsync();

        Assert.Equal(HttpStatusCode.Accepted, (await h.PostAsync(Path, ServerRole.Operator, new { dry_run = true })).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await h.PostAsync("/api/v1/tasks/sample/dev/plain/run", ServerRole.Operator, new { })).Status);
    }

    [Fact]
    public async Task A_ddl_task_that_declares_no_dry_run_cannot_be_started_with_one_and_still_asks_for_its_approval()
    {
        await using var h = new RunnerHarness();
        h.Install(Ddl());
        await h.StartAsync();

        // the dry run would be a real run of statements nobody approved: refused, naming the task, and nothing is queued
        var (dry, said) = await h.PostAsync(Path, ServerRole.Operator, new { dry_run = true });
        Assert.Equal(HttpStatusCode.BadRequest, dry);
        Assert.Contains("sample/dev/ddl", (string?)said!["error"], StringComparison.Ordinal);
        Assert.Contains("run for real", (string?)said["error"], StringComparison.Ordinal);
        Assert.Empty(await h.RunsAsync());

        // even with the console's approval in hand, a dry run of it is refused; the approved real run is what it takes
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostRawAsync(Path, Encoding.UTF8.GetBytes("{\"dry_run\": true}"), With(Approval(h)), ServerRole.Operator)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostAsync(Path, ServerRole.Operator, new { })).Status);
        Assert.All(h.Audit.Read(new AuditQuery(Verb: RunnerControl.RunVerb, Limit: 20)), e => Assert.Equal(AuditEvent.Refused, e.Entry.Outcome));
        Assert.Equal(HttpStatusCode.OK, (await h.PostRawAsync(Operation, Run(), With(Approval(h)), ServerRole.Operator)).Status);
    }

    [Fact]
    public async Task The_status_marks_the_ddl_tasks_so_a_screen_shows_no_run_button_for_them()
    {
        await using var h = new RunnerHarness();
        h.Install(Ddl(), SamplePackage.Task("plain"));
        await h.StartAsync();

        var (_, status) = await h.GetAsync("/api/v1/status");
        var tasks = status!["tasks"]!.AsArray().ToDictionary(t => (string)t!["task"]!, t => (bool)t!["ddl"]!);
        Assert.True(tasks["ddl"]);
        Assert.False(tasks["plain"]);
    }

    [Fact]
    public void A_ddl_task_with_a_schedule_or_a_trigger_other_than_by_hand_does_not_validate()
    {
        var scheduled = SamplePackage.Manifest(Ddl() with { Schedule = Schedule.Interval(TimeSpan.FromMinutes(5)) });
        Assert.Contains(PackageManifestValidator.Validate(scheduled, "package.yaml"), d => d.Message.Contains("only a person approving", StringComparison.Ordinal));
        var triggered = SamplePackage.Manifest(Ddl() with { Triggers = [TaskTrigger.OnWebhook("shop")] });
        Assert.Contains(PackageManifestValidator.Validate(triggered, "package.yaml"), d => d.Message.Contains("only a person approving", StringComparison.Ordinal));
        Assert.DoesNotContain(PackageManifestValidator.Validate(SamplePackage.Manifest(Ddl() with { Triggers = [TaskTrigger.ByHand()] }), "package.yaml"), d => d.Message.Contains("only a person approving", StringComparison.Ordinal));
    }
}
