using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Lineage;
using DbDataKit.Serving.Notify;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataRunner.Server;

namespace DbDataRunner.Tests;

/// <summary>
/// On a real Runner server with real task processes: a task that reports what it read and wrote with the DbDataKit.Jobs library's <c>run.Lineage</c> has its dataset writes told to the Gateway groups its group is linked with (the identity lines
/// only, never an outside system or a table a task named in its own words), what it reported is kept, and the runner's lineage route (<c>GET /api/v1/lineage</c>) shows the outside systems beside the package. A viewer reads the links
/// (<c>GET /api/v1/gateways</c>).
/// </summary>
public sealed class RunnerDataChangedTests : IDisposable
{
    private readonly List<string> bodies = [];

    public void Dispose() { }

    private sealed class Gateway(List<string> bodies) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var text = await request.Content!.ReadAsStringAsync(cancellationToken);
            lock (bodies) bodies.Add(text);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"served":true}""", Encoding.UTF8, "application/json") };
        }
    }

    private RunnerHarness Harness(out DataChangeNotifier notifier, bool linked)
    {
        var h = new RunnerHarness();
        var links = new GatewayLinkList(() => linked ? ["gateway/edge https://127.0.0.1:1"] : []);
        notifier = new DataChangeNotifier(RunnerDataChanges.Product, links, (_, _) => Task.FromResult<HttpMessageHandler>(new Gateway(bodies)));
        h.Settings = h.Settings with { DataChanges = new RunnerDataChanges(notifier, links) };
        return h;
    }

    private static async Task RunReports(RunnerHarness h)
    {
        // the run before writes its end a moment before its queue item is finished, and until then the task is still running and a new run is refused
        // with 409: ask again until the server takes it
        var (queued, started) = await h.WaitAsync(async () =>
        {
            var answer = await h.PostAsync("/api/v1/tasks/sample/dev/reports/run");
            return answer.Status == HttpStatusCode.Conflict ? null : new Tuple<HttpStatusCode, JsonNode?>(answer.Status, answer.Body);
        }, "the runner to take a run of reports (the run before still held the task)");
        Assert.Equal(HttpStatusCode.Accepted, queued);
        var runId = (string)started!["run_id"]!;
        await h.WaitAsync(async () => (await h.RunsAsync("?package=sample&channel=dev&task=reports")).FirstOrDefault(r => (string)r!["id"]! == runId && r["finished"] is not null), "the run to end");
    }

    [Fact]
    public async Task A_task_that_wrote_a_dataset_tells_the_linked_group_that_identity_only_and_the_lineage_route_shows_the_outside_systems_it_touched()
    {
        await using var h = Harness(out var notifier, linked: true);
        h.Install(SamplePackage.Task("reports"));
        await h.StartAsync();

        await RunReports(h);
        // the message is sent when the executor returns, a moment after the run shows as finished
        await h.WaitAsync(async () => { await notifier.FlushAsync(); lock (bodies) return bodies.Count > 0 ? bodies : null; }, "the group to be told");

        // the writes that are dataset identities: one message; the share, the free-text table name and the reads are not told
        var sent = (JsonObject)JsonNode.Parse(Assert.Single(bodies))!;
        Assert.Equal(("data.changed/1", "runner", "sqlserver://wh/Sales.dbo.orders"), ((string)sent["message"]!, (string)sent["product"]!, (string)sent["dataset"]!));
        Assert.True(Guid.TryParse((string)sent["run"]!, out _));

        // what it reported is kept, once per name, and the runner's lineage route lays the outside systems beside the package (IX12)
        await RunReports(h);
        var rows = new TaskLineageStore(h.State).Read();
        Assert.Equal(5, rows.Count);
        Assert.All(rows, r => Assert.Equal(2, r.Seen));
        var (status, document) = await h.GetAsync("/api/v1/lineage", ServerRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, status);
        var graph = LineageJson.Read(document!);
        var api = LineageIdentity.ExternalSystem("http-api", "crm");
        var share = LineageIdentity.ExternalSystem("sftp", "exports");
        Assert.Equal([api, share], graph.Nodes.Where(n => n.Kind == NodeKind.ExternalSystem).Select(n => n.Id).Order());
        Assert.Contains(share, graph.Impact(api).Reached.Select(r => r.Node.Id));          // the API is upstream of what the task wrote to the share
    }

    [Fact]
    public async Task A_runner_with_no_link_tells_no_one_and_a_viewer_reads_the_links()
    {
        await using var h = Harness(out var notifier, linked: false);
        h.Install(SamplePackage.Task("reports"));
        await h.StartAsync();

        await RunReports(h);
        await h.TicksAsync();       // the runner looked again after the run: a message that should not come would be on its way
        await notifier.FlushAsync();
        Assert.Empty(bodies);

        var (listed, body) = await h.GetAsync("/api/v1/gateways", ServerRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, listed);
        Assert.Empty(body!["gateways"]!.AsArray());
    }

    [Fact]
    public void Only_a_dataset_identity_is_a_dataset_not_a_name_a_task_chose_or_an_outside_system()
    {
        Assert.True(RunnerDataChanges.IsDataset("sqlserver://wh/Sales.dbo.orders"));
        Assert.True(RunnerDataChanges.IsDataset("postgres://pg01:5433/dwh.public.customers"));
        Assert.False(RunnerDataChanges.IsDataset("external://sftp/exports"));
        Assert.False(RunnerDataChanges.IsDataset("orders_staging"));
        Assert.False(RunnerDataChanges.IsDataset("crm.orders"));
        Assert.False(RunnerDataChanges.IsDataset("sqlserver://wh"));
        Assert.False(RunnerDataChanges.IsDataset("sqlserver://wh/a b"));
        Assert.False(RunnerDataChanges.IsDataset(""));
    }
}
