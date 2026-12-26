using System.Net;
using DbDataKit.RunRequests;
using DbDataKit.Runner;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataRunner.Tests;

/// <summary>
/// On a real Runner server with real task processes: a Gateway group's outbox of run requests (<see cref="RunRequestOutbox"/>, the Gateway's side) asks
/// the linked Runner group to run a task over the Runner's area <c>runs</c>, with the Gateway's suite certificate and the policy's rule for the pair of
/// groups. A request returns the run's result within the wait; with the Runner down it is kept, then runs once when the Runner is back; a request past
/// the wait answers with the request's id and where it is.
/// </summary>
public sealed class RunRequestTests
{
    private const string GatewayGroup = "edge";

    private sealed class Gateway : IAsyncDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("dbdr-gw-").FullName;

        public Gateway(RunnerHarness runner, string group = GatewayGroup, RunRequestOutboxOptions? options = null)
        {
            Folder = new SuiteTrustFolder(SuiteTrustFolder.In(_directory), new FileSuiteKeys(Path.Combine(_directory, "key.pem")));
            Group = group;
            // the Gateway's state is the runner's test database here: its queue is the Gateway service's, apart from the runner's
            Outbox = new RunRequestOutbox(runner.State, "dbdatakit-gateway", () => group,
                () => RunnerLink.Of([new SuiteAddress(SuiteKinds.Runner, runner.Settings.Group, runner.Url)]),
                RunnerCalls.Handler(new SuiteClient(Folder)), options ?? new RunRequestOutboxOptions { FirstRetry = TimeSpan.FromMilliseconds(200), LongestRetry = TimeSpan.FromMilliseconds(500), BusyRetry = TimeSpan.FromMilliseconds(200) });
        }

        public SuiteTrustFolder Folder { get; }

        public string Group { get; }

        public RunRequestOutbox Outbox { get; }

        public RunRequest Request(string task, string key = "k1", IReadOnlyDictionary<string, string>? inputs = null) =>
            new(RunRequestProtocol.IdOf(Group, "ada", key), $"sample/dev/{task}", inputs ?? new Dictionary<string, string>(), "Ada Lovelace", "ada");

        public ValueTask DisposeAsync()
        {
            Outbox.Dispose();
            try { Directory.Delete(_directory, recursive: true); }
            catch (IOException) { }   // a handler still open holds nothing here; the folder is in the temporary directory either way
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A runner whose policy lets the Gateway group <see cref="GatewayGroup"/> call its area <c>runs</c>, and that Gateway, admitted.</summary>
    private static async Task<(RunnerHarness Runner, Gateway Gateway)> LinkedAsync(params string[] tasks)
    {
        var h = new RunnerHarness();
        h.SuiteConsole.Issuer.Rules = TrustPolicy.Read($"""
            schema: {TrustPolicy.Schema}
            rules:
              - caller: gateway/{GatewayGroup}
                call: runner/{h.Settings.Group}
                areas: [runs]
            """, "the run request tests' policy");
        h.Install([.. tasks.Select(t => SamplePackage.Task(t))]);
        await h.StartAsync();
        var gateway = new Gateway(h);
        await h.SuiteConsole.AdmitAsync(gateway.Folder, SuiteKinds.Gateway, GatewayGroup, "gw-1", ServerRole.Viewer);
        return (h, gateway);
    }

    private async Task<int> RunsOfAsync(RunnerHarness h, Guid id) => (await h.RunsAsync("?package=sample&channel=dev")).Count(r => (string?)r!["id"] == id.ToString());

    [Fact]
    public async Task A_request_returns_the_runs_result_within_the_wait_and_the_same_request_again_runs_nothing_more()
    {
        var (h, gateway) = await LinkedAsync("ok", "fails");
        await using var _ = h;
        await using var __ = gateway;

        var request = gateway.Request("ok");
        var answer = await gateway.Outbox.RequestAsync(request);
        Assert.Equal(RunRequestState.Finished, answer.State);
        Assert.True(answer.Succeeded);
        Assert.Equal(request.Id, answer.Id);

        // the run is the request's id, recorded for the person with the Gateway beside them, and audited with the request
        var run = Assert.Single(await h.RunsAsync("?package=sample&channel=dev&task=ok"));
        Assert.Equal(request.Id.ToString(), (string?)run!["id"]);
        var audit = System.Text.Json.Nodes.JsonNode.Parse(Assert.Single(h.Audit.Read(new AuditQuery(Verb: RunnerControl.RunVerb, Limit: 20))).Entry.Detail!)!;
        Assert.Equal(("Ada Lovelace", "gateway group edge", request.Id.ToString()), ((string?)audit["on_behalf_of"], (string?)audit["requested_from"], (string?)audit["request"]));

        // sent again with the same key: the same request, answered as it was, and no second run
        Assert.False(gateway.Outbox.Submit(request));
        Assert.Equal(RunRequestState.Finished, (await gateway.Outbox.RequestAsync(request)).State);
        Assert.Equal(1, await RunsOfAsync(h, request.Id));

        // a task that fails says so, with the run's reason
        var failed = await gateway.Outbox.RequestAsync(gateway.Request("fails", "k2"));
        Assert.Equal((RunRequestState.Finished, false), (failed.State, failed.Succeeded));
        Assert.Equal("failed", failed.Outcome);

        // a task the group does not serve is refused, and never sent again
        var refused = await gateway.Outbox.RequestAsync(gateway.Request("nothing-here", "k3"));
        Assert.Equal(RunRequestState.Refused, refused.State);
        Assert.Contains("nothing-here", refused.Message);

        // an input named as the runner's own is refused: a linked Gateway asks for neither a recorded run nor a dry run
        var reserved = await gateway.Outbox.RequestAsync(gateway.Request("ok", "k4", new Dictionary<string, string> { [RunnerProtocol.RecordHttpInput] = "true" }));
        Assert.Equal(RunRequestState.Refused, reserved.State);
        Assert.Contains(RunnerProtocol.RecordHttpInput, reserved.Message);
        Assert.Equal(0, await RunsOfAsync(h, reserved.Id));
    }

    [Fact]
    public async Task With_the_runner_down_a_request_is_kept_and_runs_once_when_the_runner_is_back()
    {
        var (h, gateway) = await LinkedAsync("ok");
        await using var _ = h;
        await using var __ = gateway;
        await h.StopAsync();

        var request = gateway.Request("ok");
        var waiting = await gateway.Outbox.RequestAsync(request, TimeSpan.FromSeconds(1));
        Assert.Equal(RunRequestState.Waiting, waiting.State);
        Assert.Equal(RunRequestWait.Unreachable, waiting.Waits);
        Assert.Contains("could not be reached", waiting.Message);

        await h.StartAsync();
        var finished = await h.WaitAsync(async () =>
        {
            await gateway.Outbox.SendOnceAsync();
            return await gateway.Outbox.StatusAsync(request.Id) is { State: RunRequestState.Finished } done ? done : null;
        }, "the request to be delivered and its run to end");
        Assert.True(finished.Succeeded);
        Assert.Equal(1, await RunsOfAsync(h, request.Id));
    }

    [Fact]
    public async Task A_request_past_the_wait_answers_with_where_its_run_is_and_is_read_again_later()
    {
        var (h, gateway) = await LinkedAsync("waits");
        await using var _ = h;
        await using var __ = gateway;

        var request = gateway.Request("waits");
        var answer = await gateway.Outbox.RequestAsync(request, TimeSpan.FromSeconds(2));
        Assert.False(answer.Ended);
        Assert.Contains(answer.State, new[] { RunRequestState.Queued, RunRequestState.Running });
        Assert.Equal(request.Id, answer.Id);

        await h.WaitAsync(async () => await gateway.Outbox.StatusAsync(request.Id) is { State: RunRequestState.Running } running ? running : null, "the run to start");
        Assert.Contains((await h.PostAsync($"/api/v1/runs/{request.Id}/cancel")).Status, new[] { HttpStatusCode.OK, HttpStatusCode.Accepted });
        var ended = await h.WaitAsync(async () => await gateway.Outbox.StatusAsync(request.Id) is { State: RunRequestState.Finished } done ? done : null, "the stopped run to end");
        Assert.False(ended.Succeeded);
    }

    [Fact]
    public async Task A_gateway_group_the_policy_does_not_let_call_is_refused_and_its_request_waits_with_the_reason()
    {
        var (h, linked) = await LinkedAsync("ok");
        await using var _ = h;
        await using var __ = linked;
        await using var other = new Gateway(h, "dmz");
        await h.SuiteConsole.AdmitAsync(other.Folder, SuiteKinds.Gateway, "dmz", "gw-2", ServerRole.Viewer);

        var answer = await other.Outbox.RequestAsync(other.Request("ok"), TimeSpan.FromSeconds(1));
        Assert.Equal(RunRequestState.Waiting, answer.State);
        Assert.Equal(RunRequestWait.Policy, answer.Waits);
        Assert.Contains("the policy does not let gateway group dmz call the area runs", answer.Message);
        Assert.Empty(await h.RunsAsync("?package=sample&channel=dev&task=ok"));

        // the console's own call with a person's token is no peer's request
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostAsync("/api/v1/run-requests", ServerRole.Admin, new { id = Guid.NewGuid(), task = "sample/dev/ok" })).Status);
    }
}
