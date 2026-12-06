using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Runner;
using DbDataKit.Runner.Execution;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataRunner.Tests;

/// <summary>
/// A real server applies the sandbox rule to author code: a version that is neither written for hosted connections nor allowed waits, its run is refused naming the version and the Packages screen, and the package list and
/// its versions say it waits; an administrator allows exactly that version (never a whole package or every package), the allowance is audited, and the next run is labelled Unsandboxed (allowed) with who allowed it.
/// </summary>
public sealed class SandboxRuleTests
{
    private static string Text(JsonNode? node, string name) => (string)node![name]!;

    private static async Task<JsonNode> RunAndWaitAsync(RunnerHarness h)
    {
        var status = HttpStatusCode.Conflict;
        JsonNode? body = null;
        for (var attempt = 0; attempt < 100 && status == HttpStatusCode.Conflict; attempt++)
        {
            (status, body) = await h.PostAsync("/api/v1/tasks/sample/dev/ok/run", ServerRole.Operator);
            if (status == HttpStatusCode.Conflict) await Task.Delay(100);
        }

        Assert.Equal(HttpStatusCode.Accepted, status);
        var id = Text(body, "run_id");
        var run = await h.WaitAsync(async () => (await h.RunsAsync("?package=sample&channel=dev")).FirstOrDefault(r => Text(r, "id") == id && r!["finished"] is not null), $"the run {id} to end", seconds: 60);
        await h.TicksAsync();   // the scheduler lets go of the task's run lock a moment after the run record is written
        return run!;
    }

    [Fact]
    public async Task A_version_that_is_not_hosted_waits_until_an_administrator_allows_exactly_that_version_and_then_runs_labelled()
    {
        await using var h = new RunnerHarness(StateEngineIds.Postgres, allowEveryVersion: false);
        var installed = h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();
        var version = installed.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // the version waits: the list and the version say so, and a run is refused naming the version and the screen
        var listed = (await h.GetAsync("/api/v1/definitions/integration")).Body!["definitions"]!.AsArray().Single(d => Text(d, "name") == "sample")!;
        Assert.Equal([installed.Version], listed["waiting_versions"]!.AsArray().Select(v => (int)v!).ToArray());
        var isolation = (await h.GetAsync("/api/v1/definitions/integration/sample")).Body!["versions"]!.AsArray().Single()!["isolation"]!;
        Assert.Equal("waiting", Text(isolation, "runs_as"));
        Assert.Equal($"sample@{version}", Text(isolation, "scope"));
        var refused = await RunAndWaitAsync(h);
        Assert.Equal("failed", Text(refused, "outcome"));
        Assert.Equal(AuthorCodePolicy.NotAllowedMessage("sample", version, "ok"), Text(refused["failure"], "message"));

        // an allowance is for one version: a whole package and every package are refused for this setting
        Assert.Equal(HttpStatusCode.BadRequest, (await h.CallAsync(HttpMethod.Put, "/api/v1/posture-choices", ServerRole.Admin, new { setting = "unsandboxed", scope = "sample", confirm = true })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.CallAsync(HttpMethod.Put, "/api/v1/posture-choices", ServerRole.Admin, new { setting = "unsandboxed", scope = "*", confirm = true })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.CallAsync(HttpMethod.Put, "/api/v1/posture-choices", ServerRole.Operator, new { setting = "unsandboxed", scope = $"sample@{version}", confirm = true })).Status);
        var (chosen, _) = await h.CallAsync(HttpMethod.Put, "/api/v1/posture-choices", ServerRole.Admin, new { setting = "unsandboxed", scope = $"sample@{version}", confirm = true }, subject: "ana");
        Assert.Equal(HttpStatusCode.OK, chosen);
        Assert.Contains(h.Audit.Read(new AuditQuery(Verb: PostureGuard.ChooseVerb, Limit: 20)), r => r.Entry.ActorId == "ana" && r.Entry.TargetId == "unsandboxed");

        // allowed: the version says who allowed it, the list has nothing waiting, and the run is labelled and audited
        isolation = (await h.GetAsync("/api/v1/definitions/integration/sample")).Body!["versions"]!.AsArray().Single()!["isolation"]!;
        Assert.Equal(("unsandboxed", "ana"), (Text(isolation, "runs_as"), Text(isolation, "allowed_by")));
        Assert.Empty((await h.GetAsync("/api/v1/definitions/integration")).Body!["definitions"]!.AsArray().Single(d => Text(d, "name") == "sample")!["waiting_versions"]!.AsArray());
        var run = await RunAndWaitAsync(h);
        Assert.Equal("succeeded", Text(run, "outcome"));
        Assert.Equal(("unsandboxed", "Unsandboxed (allowed)"), (Text(run, "isolation"), Text(run, "isolation_label")));
        Assert.StartsWith("allowed by ana on ", Text(run, "isolation_note"));
        Assert.Contains(h.Audit.Read(new AuditQuery(Verb: AuthorCodePolicy.UnsandboxedRunVerb, Limit: 20)), r => r.Entry.TargetId == Text(run, "id"));
    }
}
