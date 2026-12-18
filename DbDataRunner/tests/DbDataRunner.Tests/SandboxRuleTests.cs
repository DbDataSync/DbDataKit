using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Runner.Api;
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
    public async Task A_version_that_is_not_hosted_waits_until_an_administrator_allows_it_in_its_channel_and_then_runs_labelled()
    {
        await using var h = new RunnerHarness(allowEveryVersion: false);
        var installed = h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();
        var version = installed.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // the version waits in the channel that serves it: the list and the version say so, and a run is refused naming the version, the channel and the screen
        var listed = (await h.GetAsync("/api/v1/definitions/integration")).Body!["definitions"]!.AsArray().Single(d => Text(d, "name") == "sample")!;
        Assert.Equal([installed.Version], listed["waiting_versions"]!.AsArray().Select(v => (int)v!).ToArray());
        var isolation = (await h.GetAsync("/api/v1/definitions/integration/sample")).Body!["versions"]!.AsArray().Single()!["isolation"]!;
        Assert.Equal("waiting", Text(isolation, "runs_as"));
        Assert.Equal(["dev"], isolation["waiting_channels"]!.AsArray().Select(c => (string)c!).ToArray());
        var refused = await RunAndWaitAsync(h);
        Assert.Equal("failed", Text(refused, "outcome"));
        Assert.Equal(AuthorCodePolicy.NotAllowedMessage("sample", "dev", version, "ok"), Text(refused["failure"], "message"));

        // the posture setting is not where it is allowed any more; an allowance in another channel does not let it run here; an operator cannot allow it
        var (old, oldBody) = await h.CallAsync(HttpMethod.Put, "/api/v1/posture-choices", ServerRole.Admin, new { setting = "unsandboxed", scope = $"sample@{version}", confirm = true });
        Assert.Equal(HttpStatusCode.BadRequest, old);
        Assert.Contains(RunnerPublishApi.RunWithoutSandboxPath, Text(oldBody, "error"));
        Assert.Equal(HttpStatusCode.Forbidden, (await h.CallAsync(HttpMethod.Put, RunnerPublishApi.RunWithoutSandboxPath, ServerRole.Operator, new { package = "sample", channel = "dev", version = installed.Version, confirm = true })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await h.CallAsync(HttpMethod.Put, RunnerPublishApi.RunWithoutSandboxPath, ServerRole.Admin, new { package = "sample", channel = "dev", version = installed.Version })).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, RunnerPublishApi.RunWithoutSandboxPath, ServerRole.Admin, new { package = "sample", channel = "prod", version = installed.Version, confirm = true }, subject: "ana")).Status);
        Assert.Equal("failed", Text(await RunAndWaitAsync(h), "outcome"));

        // allowed in dev: written into dev's binding of the package in the group's bindings.yaml, and audited
        var (allowed, _) = await h.CallAsync(HttpMethod.Put, RunnerPublishApi.RunWithoutSandboxPath, ServerRole.Admin, new { package = "sample", channel = "dev", version = installed.Version, confirm = true, note = "opens its own connection" }, subject: "ana");
        Assert.Equal(HttpStatusCode.OK, allowed);
        Assert.Contains(h.Audit.Read(new AuditQuery(Verb: RunnerPublishing.AllowUnsandboxedVerb, Limit: 20)), r => r.Entry.ActorId == "ana" && r.Entry.Outcome == AuditEvent.Ok);
        var file = File.ReadAllText(Path.Combine(h.Settings.Volume, DbDataKit.Web.Trust.DefinitionBindingsFile.DefaultFileName));
        Assert.Contains("run_without_sandbox:", file);
        Assert.Contains("opens its own connection", file);

        // allowed: the version says where and by whom, the list has nothing waiting, and the run is labelled and audited
        isolation = (await h.GetAsync("/api/v1/definitions/integration/sample")).Body!["versions"]!.AsArray().Single()!["isolation"]!;
        Assert.Equal("unsandboxed", Text(isolation, "runs_as"));
        Assert.Equal(["dev", "prod"], isolation["allowed_in"]!.AsArray().Select(a => Text(a, "channel")!).ToArray());
        Assert.Empty((await h.GetAsync("/api/v1/definitions/integration")).Body!["definitions"]!.AsArray().Single(d => Text(d, "name") == "sample")!["waiting_versions"]!.AsArray());
        var run = await RunAndWaitAsync(h);
        Assert.Equal("succeeded", Text(run, "outcome"));
        Assert.Equal(("unsandboxed", "Unsandboxed (allowed)"), (Text(run, "isolation"), Text(run, "isolation_label")));
        Assert.StartsWith("allowed by ana on ", Text(run, "isolation_note"));
        Assert.Contains(h.Audit.Read(new AuditQuery(Verb: AuthorCodePolicy.UnsandboxedRunVerb, Limit: 20)), r => r.Entry.TargetId == Text(run, "id"));

        // taken back, the next run is refused again
        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, RunnerPublishApi.RunWithoutSandboxPath, ServerRole.Admin, new { package = "sample", channel = "dev", version = installed.Version, revoke = true })).Status);
        Assert.Equal("failed", Text(await RunAndWaitAsync(h), "outcome"));
    }
}
