using System.Net;
using DbDataKit.Cli;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataRunner.Server;

namespace DbDataRunner.Tests;

/// <summary>
/// A dry run is queued only for a task whose manifest declares the capability <c>dry-run</c>: any other task would ignore the word and run for real, so the API answers 400 and the command line exits 1, naming the task, the refusal is
/// audited and nothing is queued. A declared task still dry-runs, and a real run of an undeclared one is not touched.
/// </summary>
public sealed class DryRunDeclarationTests
{
    private static PackageTask Declared(string name) => SamplePackage.Task(name) with { Capabilities = [TaskCapabilities.DryRun] };

    [Fact]
    public async Task The_api_refuses_a_dry_run_of_a_task_that_does_not_declare_one_and_queues_one_of_a_task_that_does()
    {
        await using var h = new RunnerHarness(StateEngineIds.Postgres);
        h.Install(SamplePackage.Task("plain"), Declared("checked"));
        await h.StartAsync();

        var (refused, said) = await h.PostAsync("/api/v1/tasks/sample/dev/plain/run", ServerRole.Operator, new { dry_run = true });
        Assert.Equal(HttpStatusCode.BadRequest, refused);
        var error = (string?)said!["error"];
        Assert.Contains("sample/dev/plain", error, StringComparison.Ordinal);
        Assert.Contains("run for real", error, StringComparison.Ordinal);
        Assert.Contains("capabilities: [dry-run]", error, StringComparison.Ordinal);
        Assert.Empty(await h.RunsAsync());
        Assert.Equal(AuditEvent.Refused, Assert.Single(h.Audit.Read(new AuditQuery(Verb: RunnerControl.RunVerb, Limit: 20))).Entry.Outcome);

        Assert.Equal(HttpStatusCode.Accepted, (await h.PostAsync("/api/v1/tasks/sample/dev/checked/run", ServerRole.Operator, new { dry_run = true })).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await h.PostAsync("/api/v1/tasks/sample/dev/plain/run", ServerRole.Operator, new { })).Status);
        // a task the runner does not have is still answered as unknown, not as a refused dry run
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync("/api/v1/tasks/sample/dev/nothing/run", ServerRole.Operator, new { dry_run = true })).Status);
    }

    [Fact]
    public async Task The_command_line_refuses_a_dry_run_of_a_task_that_does_not_declare_one()
    {
        await using var h = new RunnerHarness(StateEngineIds.Postgres);
        h.Install(SamplePackage.Task("plain"), Declared("checked"));

        async Task<(int Exit, string Out, string Error)> Run(params string[] args)
        {
            var (output, error) = (new StringWriter(), new StringWriter());
            var exit = await RunnerCli.Router(h.StateVariables).RunAsync([.. args, "--repo", h.Directory], new CliContext(output, error, TextReader.Null));
            return (exit, output.ToString(), error.ToString());
        }

        var refused = await Run("tasks", "run", "sample/dev/plain", "--dry-run");
        Assert.Equal(CliExit.Failure, refused.Exit);
        Assert.Contains("sample/dev/plain", refused.Error, StringComparison.Ordinal);
        Assert.Contains("run for real", refused.Error, StringComparison.Ordinal);
        Assert.Empty(refused.Out);

        var dry = await Run("tasks", "run", "sample/dev/checked", "--dry-run");
        Assert.True(dry.Exit == CliExit.Ok, dry.Error);
        Assert.Contains("Queued a dry run of sample/dev/checked", dry.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_command_line_does_not_offer_a_dry_run_of_a_ddl_task_that_does_not_declare_one()
    {
        await using var h = new RunnerHarness(StateEngineIds.Postgres);
        h.Install(SamplePackage.Task("ddl") with { Capabilities = [TaskCapabilities.Ddl] });

        var (output, error) = (new StringWriter(), new StringWriter());
        var router = RunnerCli.Router(h.StateVariables);
        Assert.Equal(CliExit.Failure, await router.RunAsync(["tasks", "run", "sample/dev/ddl", "--dry-run", "--repo", h.Directory], new CliContext(output, error, TextReader.Null)));
        Assert.Contains("run for real", error.ToString(), StringComparison.Ordinal);

        error = new StringWriter();
        Assert.Equal(CliExit.Failure, await router.RunAsync(["tasks", "run", "sample/dev/ddl", "--repo", h.Directory], new CliContext(output, error, TextReader.Null)));
        Assert.Contains("only from the console", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("--dry-run", error.ToString(), StringComparison.Ordinal);
    }
}
