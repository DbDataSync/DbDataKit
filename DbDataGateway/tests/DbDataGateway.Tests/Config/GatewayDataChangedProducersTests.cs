using DbDataGateway.Tests.Support;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DbDataKit.Connections;
using DbDataKit.Lineage;
using DbDataKit.Serving.Notify;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// Plan 24a UC13, the producers against a real Gateway started in this process: a fake product server (its own identity, paired with the Gateway as a server client with the Publisher role) tells it that datasets changed with the shared notifier.
/// The dataset is named as the product names it (<c>LineageIdentity.Dataset</c>) and found in the Gateway's own lineage graph; a dataset the graph does not know is heard and ignored, not a clear of everything; the call is signed as the server (the audit names it) and a
/// forged, replayed or row-carrying message is refused; the console's cache screen (<c>GET /api/v1/cache</c>) shows what the cache heard.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class GatewayDataChangedProducersTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "dbgateway-changed-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication? app;
    private int managementPort;
    private AdmittedGateway gateway = null!;
    private DbDataKit.Trust.SuiteTrustFolder producer = null!;

    private string DataDirectory => Path.Combine(root, "data");

    private Uri ManagementUrl => new($"https://127.0.0.1:{managementPort}");

    private StateDatabase State => app!.Services.GetRequiredService<StateDatabase>();

    private static int FreePort() => TestPorts.Free();

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(GatewayConfigFile.DirectoryIn(DataDirectory));
        File.WriteAllText(GatewayConfigFile.PathIn(DataDirectory), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        for (var attempt = 1; ; attempt++)
        {
            managementPort = FreePort();
            app = TestGateway.Build([
                $"--Gateway:DataDirectory={DataDirectory}", "--Gateway:FlightSql:Listen=https://127.0.0.1:0",
                "--Gateway:Management:Enabled=true", $"--Gateway:Management:Listen=https://127.0.0.1:{managementPort}", "--Gateway:Management:LocalChannel=false",
                "--Gateway:DataSources:erp:Provider=sqlserver", "--Gateway:DataSources:erp:ConnectionString=Server=Warehouse01,1433;Database=Sales;Integrated Security=true", "--Gateway:DataSources:erp:Everyone=true",
            ]);
            try { await app.StartAsync(); break; }
            catch (IOException ex) when (attempt < 5 && ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)) { await app.DisposeAsync(); }
        }

        // the Gateway has seen a statement read sales.orders: that is how a table is a node of its graph before any model names it
        var recorder = new TableReadRecorder(new TableReadStore(State));
        recorder.Record("erp", "SELECT * FROM sales.orders", "ada");
        Assert.True(recorder.Flush());

        // the Gateway joined the console, and the product is a Runner of the group the policy lets tell the Gateway of changed data
        gateway = await GatewayConsole.AdmitAsync(app);
        producer = await PeerAsync("product", GatewayConsole.ProducerGroup);
    }

    public async ValueTask DisposeAsync()
    {
        if (app is not null) { await app.StopAsync(); await app.DisposeAsync(); }
        TestFolder.Delete(root);
    }

    /// <summary>The table as the product names it: its own definition of the same server and database the Gateway's data source points at.</summary>
    private static string Orders() => LineageIdentity.Dataset(new ConnectionDefinition { Name = "warehouse", Engine = EngineNames.SqlServer, Address = new AddressSpec { Host = "Warehouse01", Port = 1433, Database = "Sales" } }, "sales", "orders").ToString();

    /// <summary>A Runner's trust folder, admitted as the Runner group <paramref name="group"/>.</summary>
    private async Task<DbDataKit.Trust.SuiteTrustFolder> PeerAsync(string name, string group)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        var folder = new DbDataKit.Trust.SuiteTrustFolder(DbDataKit.Trust.SuiteTrustFolder.In(directory), new DbDataKit.Trust.FileSuiteKeys(Path.Combine(directory, "key.pem")));
        await GatewayConsole.AdmitPeerAsync(folder, DbDataKit.Trust.SuiteKinds.Runner, group, name);
        await GatewayConsole.AdmitAsync(app!);   // the Gateway takes a policy that lists the new peer
        return folder;
    }

    private IGatewayLinks Links => new GatewayLinkList(() => [$"gateway/{GatewayConsole.Group} {ManagementUrl}"]);

    private DataChangeNotifier Notifier(DbDataKit.Trust.SuiteTrustFolder? from = null) =>
        new("sync", Links, GatewayCalls.Handler(new DbDataKit.Trust.SuiteClient(from ?? producer)), null, new DataChangeNotifierOptions { RetryAfter = TimeSpan.FromMilliseconds(50) });

    /// <summary>A call as the producer, with its suite certificate and no token (a trusted suite peer's call), or as the console with <paramref name="role"/>.</summary>
    private async Task<(HttpStatusCode Status, JsonNode? Body)> Call(HttpMethod method, string path, object? body = null, ServerRole? role = null)
    {
        using var http = new HttpClient(role is null ? await new DbDataKit.Trust.SuiteClient(producer).HandlerAsync(DbDataKit.Trust.SuiteExpectation.Exactly(DbDataKit.Trust.SuiteKinds.Gateway, GatewayConsole.Group)) : await GatewayConsole.HandlerAsync(gateway)) { BaseAddress = ManagementUrl };
        using var request = new HttpRequestMessage(method, path);
        if (role is { } r) request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, GatewayConsole.Identity("console-test").Issuer().Issue(new ConsoleTokenRequest(gateway.InstanceId, "test", "test", r)));
        if (body is string text) request.Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json");
        else if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var answer = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, answer.Length > 0 ? JsonNode.Parse(answer) : null);
    }

    [Fact]
    public async Task The_name_a_product_gives_a_table_is_the_name_the_gateways_lineage_graph_holds()
    {
        var graph = await Call(HttpMethod.Get, "/api/v1/lineage");

        Assert.Equal(HttpStatusCode.OK, graph.Status);
        Assert.Contains(graph.Body!["nodes"]!.AsArray(), n => (string?)n!["id"] == Orders());
    }

    [Fact]
    public async Task A_dataset_the_gateway_serves_is_heard_and_one_it_does_not_is_ignored_and_the_screen_and_the_audit_say_so()
    {
        await using var notifier = Notifier();

        notifier.Publish([new DataChange(Orders(), "run-42"), new DataChange("mysql://elsewhere/shop.orders", "run-42")]);
        await notifier.FlushAsync();

        var stats = notifier.Stats;
        Assert.Equal((1L, 1L, 0L, 0L), (stats.Sent, stats.NotServed, stats.Retried, stats.Failed));
        var screen = (await Call(HttpMethod.Get, "/api/v1/cache", role: ServerRole.Viewer)).Body!["events"]!;
        Assert.Equal((1L, 1L, "sync"), ((long)screen["received"]!, (long)screen["ignored"]!, (string)screen["last_product"]!));
        Assert.Contains((string)screen["last_dataset"]!, new[] { Orders(), "mysql://elsewhere/shop.orders" });   // the two messages are sent at once; either can be the last heard
        var audit = DbDataKit.State.Api.StateAuditLog.Management(State, DbDataGateway.Server.State.GatewayState.ServiceId).Read(50);
        Assert.Contains(audit, a => a.Command == "cache changed" && a.Target == Orders() && a.UserName == "runner product");
        Assert.Contains(audit, a => a.Command == "cache changed" && a.Target == "mysql://elsewhere/shop.orders");
    }

    [Fact]
    public async Task A_message_without_the_flag_for_an_unknown_dataset_still_clears_everything_as_before()
    {
        var plain = await Call(HttpMethod.Post, "/api/v1/cache/changed", """{"message":"data.changed/1","dataset":"mysql://elsewhere/shop.orders","product":"build"}""");

        Assert.Equal(HttpStatusCode.OK, plain.Status);
        Assert.Equal((true, true), ((bool)plain.Body!["everything"]!, (bool)plain.Body["served"]!));
    }

    [Fact]
    public async Task A_message_from_a_group_the_policy_does_not_list_a_peer_that_sends_a_token_and_a_body_with_rows_are_refused()
    {
        // a Runner of another group: the Gateway takes its certificate, and the policy does not let its group call the area data, so the channel
        // refuses it before the message is read and the failure is counted, not thrown
        var other = await PeerAsync("other", "elsewhere");
        await using var refusedGroup = Notifier(other);
        refusedGroup.Publish([new DataChange(Orders())]);
        await refusedGroup.FlushAsync();
        Assert.Equal((0L, 1L, 0L), (refusedGroup.Stats.Sent, refusedGroup.Stats.Failed, refusedGroup.Stats.Retried));
        Assert.Contains("403", refusedGroup.Stats.LastFailure);

        // a peer's call carries no token: one that does is refused, whoever signed it
        using (var http = new HttpClient(await new DbDataKit.Trust.SuiteClient(producer).HandlerAsync(DbDataKit.Trust.SuiteExpectation.Exactly(DbDataKit.Trust.SuiteKinds.Gateway, GatewayConsole.Group))) { BaseAddress = ManagementUrl })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/cache/changed") { Content = new StringContent("""{"message":"data.changed/1","dataset":"mysql://elsewhere/x.y","product":"sync","only_if_served":true}""", System.Text.Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, GatewayConsole.Identity("console-test").Issuer().Issue(new ConsoleTokenRequest(gateway.InstanceId, "x", "x", ServerRole.Publisher)));
            using var response = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // no row data can travel in it
        var rows = await Call(HttpMethod.Post, "/api/v1/cache/changed", """{"message":"data.changed/1","dataset":"a/b","product":"sync","rows":[[1]]}""");
        Assert.Equal(HttpStatusCode.BadRequest, rows.Status);
        Assert.Contains("`rows` is not a key", (string)rows.Body!["error"]!);
    }

    [Fact]
    public async Task A_gateway_that_is_stopped_is_a_counted_failure_after_one_retry_and_never_an_exception()
    {
        await using var notifier = Notifier();
        await app!.StopAsync();

        notifier.Publish([new DataChange(Orders())]);
        await notifier.FlushAsync();

        Assert.Equal((0L, 1L, 1L), (notifier.Stats.Sent, notifier.Stats.Failed, notifier.Stats.Retried));
        Assert.Contains(ManagementUrl.Authority, notifier.Stats.LastFailure);   // the link is named by its address
    }
}
