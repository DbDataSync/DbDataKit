using System.Net;
using System.Text;
using DbDataKit.Jobs.Testing;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataRunner.Tests;

/// <summary>
/// A recorded run over the management API of a real server (Design: docs/integrations.md#recordings-from-a-trial-run): <c>record_http</c> on a manual run, the refusal of an input named as the runner's own, and a
/// run's recordings: the list for a viewer, the file for an operator.
/// </summary>
public sealed class RunRecordingApiTests
{
    private static string Text(System.Text.Json.Nodes.JsonNode? node, string name) => (string)node![name]!;

    [Fact]
    public async Task A_recorded_run_is_queued_and_its_recordings_are_listed_to_a_viewer_and_read_by_an_operator()
    {
        await using var h = new RunnerHarness();
        h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();

        var (queued, started) = await h.PostAsync("/api/v1/tasks/sample/dev/ok/run", body: new { record_http = true });
        Assert.Equal(HttpStatusCode.Accepted, queued);
        var runId = Guid.Parse(Text(started, "run_id"));
        await h.WaitAsync(async () => (await h.RunsAsync("?package=sample&channel=dev&task=ok")).FirstOrDefault(r => Text(r, "id") == runId.ToString() && r!["finished"] is not null), "the run to end");

        // the task opens no HTTP slot, so the run kept nothing; a recording kept for it reads back through the routes
        var (emptyStatus, empty) = await h.GetAsync($"/api/v1/runs/{runId}/http-recordings", ServerRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, emptyStatus);
        Assert.Empty(empty!["recordings"]!.AsArray());
        var file = new HttpRecording { Endpoint = "https://api.supplier.example/v1/" }.Add("GET", "https://api.supplier.example/v1/orders", json: """{"orders":[1]}""").ToJson();
        new HttpRecordingStore(h.State).Save(runId, "supplier", "supplier-api", Encoding.UTF8.GetBytes(file), 1, null);

        var (listStatus, list) = await h.GetAsync($"/api/v1/runs/{runId}/http-recordings", ServerRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, listStatus);
        var row = Assert.Single(list!["recordings"]!.AsArray());
        Assert.Equal(("supplier", "supplier-api", 1), (Text(row, "slot"), Text(row, "connection"), (int)row!["entries"]!));

        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync($"/api/v1/runs/{runId}/http-recordings/supplier", ServerRole.Viewer)).Status);
        var (readStatus, read) = await h.GetAsync($"/api/v1/runs/{runId}/http-recordings/supplier", ServerRole.Operator);
        Assert.Equal(HttpStatusCode.OK, readStatus);
        Assert.Equal("https://api.supplier.example/v1/", HttpRecording.Parse(read!.ToJsonString()).Endpoint);
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync($"/api/v1/runs/{runId}/http-recordings/other", ServerRole.Operator)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync($"/api/v1/runs/{Guid.NewGuid()}/http-recordings", ServerRole.Viewer)).Status);
    }

    [Fact]
    public async Task A_run_request_with_an_input_named_as_the_runners_own_or_a_record_http_that_is_not_true_or_false_is_refused()
    {
        await using var h = new RunnerHarness();
        h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();

        var (reservedStatus, reserved) = await h.PostAsync("/api/v1/tasks/sample/dev/ok/run", body: new { inputs = new Dictionary<string, string> { ["dbdatakit.dry_run"] = "true" } });
        Assert.Equal(HttpStatusCode.BadRequest, reservedStatus);
        Assert.Contains("dbdatakit.dry_run", Text(reserved, "error"), StringComparison.Ordinal);
        var (badStatus, bad) = await h.PostAsync("/api/v1/tasks/sample/dev/ok/run", body: new { record_http = "yes" });
        Assert.Equal(HttpStatusCode.BadRequest, badStatus);
        Assert.Equal("record_http is true or false.", Text(bad, "error"));
        Assert.Empty(await h.RunsAsync("?package=sample&channel=dev&task=ok"));
    }
}
