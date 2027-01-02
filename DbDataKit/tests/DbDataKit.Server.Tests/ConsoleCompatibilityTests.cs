using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Lineage;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console's part of the compatibility check: a move relayed to a Runner whose group is linked with a Gateway group is checked against the nodes that Gateway group serves, read through the relay as the person. The Runner and the
/// Gateway are stand-ins: the Runner answers what the move changes (the Sync mapping <c>erp/orders</c> of <c>erp-copy</c> stops writing <c>amount</c>), the Gateway serves a hand-written semantic model that reads it. The Runner's own check is
/// <c>CompatibilityTests</c> in <c>DbDataRunner.Tests</c>.
/// </summary>
public sealed class ConsoleCompatibilityTests : IAsyncLifetime
{
    private const string Staging = "postgres://dw.example/dw.staging.orders";

    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ConcurrentQueue<(string Path, JsonObject Body)> moves = new();
    private WebApplication app = null!;
    private HttpClient http = null!;
    private PairableServer runner = null!;
    private PairableServer gateway = null!;
    private string admin = null!;
    private bool gatewayAnswers = true;

    private static DependencyNode Copy(params string[] columns) =>
        new(LineageIdentity.SuiteObject("runner-1~prod", NodeKinds.SyncMapping, "erp-copy", "erp/orders"),
            new PackageNode(new PackageNodeKey("erp-copy", NodeKinds.SyncMapping, "erp/orders"), [], [new TableWrite(Staging, [.. columns.Select(c => new WrittenColumn(c, "numeric"))], ["order_id"])], NodeReports.None));

    private static readonly DependencyNode Semantic = new("dbdatakit://gateway-1~prod/semantic-model/sales/retail_sales",
        new PackageNode(new PackageNodeKey("sales", NodeKinds.SemanticModel, "retail_sales"), [new TableRead(Staging, ["order_id", "amount"])], [], NodeReports.None));

    public async ValueTask InitializeAsync()
    {
        runner = await PairableServer.StartAsync(product: ServerProducts.Runner, instanceId: "runner-1", map: server =>
        {
            server.MapPost("/api/v1/definitions/integration/{name}/compatibility", () => Results.Json(new JsonObject
            {
                ["described"] = true, ["before"] = LineageJson.WriteDefinitions([Copy("order_id", "amount")]), ["after"] = LineageJson.WriteDefinitions([Copy("order_id")]), ["findings"] = new JsonArray(), ["problems"] = new JsonArray(),
            }));
            server.MapPost("/api/v1/definitions/integration/{name}/activate", async (HttpContext c) =>
            {
                moves.Enqueue(("activate", (await c.Request.ReadFromJsonAsync<JsonObject>())!));
                return Results.Json(new { active = 2 });
            });
            server.MapPut("/api/v1/definitions/integration/{name}", async (HttpContext c) =>
            {
                moves.Enqueue(("publish", (await c.Request.ReadFromJsonAsync<JsonObject>())!));
                return Results.Json(new { version = 2, changed = true, mode = "stage" });
            });
        });
        gateway = await PairableServer.StartAsync(product: ServerProducts.Gateway, instanceId: "gateway-1", map: server =>
            server.MapGet("/api/v1/lineage", () => gatewayAnswers
                ? Results.Json(new JsonObject { ["definitions"] = LineageJson.WriteDefinitions([Semantic]) })
                : Results.Json(new { error = "the lineage store is down" }, statusCode: 503)));
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        admin = TestPeople.Session(app.Services, "Ada", ConsoleRole.Admin);
        await runner.JoinAsync(app, ServerRole.Admin | ServerRole.Operator | ServerRole.Publisher, "Prod runner", SuiteKinds.Runner);
        var joined = await gateway.JoinAsync(app, ServerRole.Viewer, "Edge gateway", SuiteKinds.Gateway);
        app.Services.GetRequiredService<ConsoleGroupLinks>().LinkJoined(joined);
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        await runner.DisposeAsync();
        await gateway.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Relay(HttpMethod method, string path, JsonObject body)
    {
        using var request = new HttpRequestMessage(method, $"/relay/runner-1/api/v1/definitions/integration/erp-copy{path}") { Content = JsonContent.Create(body) };
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={admin}");
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task An_activation_that_stops_writing_a_column_a_linked_gateway_s_semantic_model_reads_is_held_naming_it_and_goes_ahead_once_confirmed()
    {
        var (held, warning) = await Relay(HttpMethod.Post, "/activate", new JsonObject { ["channel"] = "prod" });
        Assert.True(held == HttpStatusCode.Conflict, warning?.ToJsonString());
        Assert.Equal(ConsoleCompatibility.Code, (string?)warning!["code"]);
        var finding = Assert.Single(CompatibilityJson.Read(warning["findings"]));
        Assert.Equal((NodeKinds.SemanticModel, "retail_sales", "sales", "amount"), (finding.Kind, finding.Name, finding.Project, finding.Column));
        Assert.Contains("'retail_sales' of 'sales'", (string)warning["error"]!);
        Assert.Empty(moves);

        var (done, _) = await Relay(HttpMethod.Post, "/activate", new JsonObject { ["channel"] = "prod", ["confirm_compatibility"] = true });
        Assert.Equal(HttpStatusCode.OK, done);
        var (_, sent) = Assert.Single(moves);
        Assert.True((bool)sent["confirm_compatibility"]!);
        Assert.Contains("compatibility warning confirmed by", (string)sent["reason"]!);
        var audited = Assert.Single(app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: ConsoleCompatibility.ConfirmedVerb)));
        Assert.Contains("retail_sales", audited.Entry.Detail);
    }

    [Fact]
    public async Task A_staged_publish_that_breaks_a_reader_is_sent_with_a_hold_and_a_gateway_that_does_not_answer_is_a_warning_not_a_refusal()
    {
        var (staged, _) = await Relay(HttpMethod.Put, "", new JsonObject { ["manifest"] = "m", ["channel"] = "prod", ["mode"] = "stage", ["artifacts"] = new JsonArray() });
        Assert.Equal(HttpStatusCode.OK, staged);
        var (_, sent) = Assert.Single(moves);
        Assert.Contains("retail_sales", (string)sent["hold"]!);
        Assert.Contains("confirm_compatibility: true", (string)sent["hold"]!);

        gatewayAnswers = false;
        var (held, warning) = await Relay(HttpMethod.Post, "/activate", new JsonObject { ["channel"] = "prod" });
        Assert.Equal(HttpStatusCode.Conflict, held);
        Assert.Contains("Edge gateway", (string)Assert.Single(warning!["not_checked"]!.AsArray())!);
        var (done, _) = await Relay(HttpMethod.Post, "/activate", new JsonObject { ["channel"] = "prod", ["confirm_compatibility"] = true });
        Assert.Equal(HttpStatusCode.OK, done);
    }
}
