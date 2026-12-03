using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// An outside agent uses a Gateway's own operations through the console's MCP endpoint, as the person who connected it: the operations the Gateway's <c>mcp</c> module offers its end users' agents
/// are tools named after the Gateway here (<c>view_list_on_edge_gateway</c>), a read runs at once on the Gateway as the person, a change waits in the person's inbox on the console and runs on the
/// Gateway as the person once they approve it, and a read of data through a client whose agent data rule refuses data is refused on the console, naming the rule, before anything is sent.
/// </summary>
public sealed class AgentReadsOnGatewayTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-agent-gateway-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IAsyncDisposable> started = [];
    private string consoleDirectory = null!;
    private string gatewayDirectory = null!;
    private WebApplication console = null!;
    private HttpClient http = null!;
    private string session = null!;
    private string token = null!;
    private int ids;

    public async ValueTask InitializeAsync()
    {
        // the Gateway, with its management listener, paired with the console only
        gatewayDirectory = Path.Combine(root, "gateway");
        Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config"));
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        var management = Programs.FreePort();
        var code = Programs.CodeIn(await RealProcess.RunAsync(Programs.Gateway, "server", "pair", "--repo", gatewayDirectory, "--max-role", "admin,author,approver"));
        var gateway = RealProcess.Start(Programs.Gateway, ["server", "run", $"--Gateway:DataDirectory={gatewayDirectory}", $"--Gateway:Listen=https://127.0.0.1:{Programs.FreePort()}",
            "--Gateway:Management:Enabled=true", $"--Gateway:Management:Listen=https://127.0.0.1:{management}", "--Gateway:Management:LocalChannel=false"]);
        started.Add(gateway);
        var gatewayUrl = new Uri($"https://127.0.0.1:{management}");
        await gateway.WaitUntilAsync(new Uri(gatewayUrl, "/health/live"), TimeSpan.FromSeconds(90));

        consoleDirectory = Path.Combine(root, "console");
        // the external model connection the agent's MCP client is registered through
        Directory.CreateDirectory(Path.Combine(consoleDirectory, "connections"));
        File.WriteAllText(Path.Combine(consoleDirectory, "connections", "outside-agents.yml"),
            "schema: connection/2\nkind: model-provider\nname: outside-agents\nmodel_provider:\n  provider: external\n  locality: cloud\n");
        console = ConsoleHost.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
        await console.StartAsync();
        await console.Services.GetRequiredService<ConsoleInstances>().PairAsync(gatewayUrl, code, "Edge gateway");
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };

        var ana = console.Services.GetRequiredService<IUserAccounts>().CreateUser("Ana", "ana@example.com", UserRole.Admin, emailVerified: true);
        session = console.Services.GetRequiredService<ISessionStore>().Create(ana.Id).Id;
        var client = (string)(await Send(HttpMethod.Post, "/api/agents/clients", new McpClientBody("claude-code", Connection: "outside-agents"))).Body!["id"]!;
        token = (string)(await Send(HttpMethod.Post, $"/api/agents/clients/{client}/tokens", new McpClientTokenBody())).Body!["token"]!;
    }

    public async ValueTask DisposeAsync()
    {
        http?.Dispose();
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        foreach (var program in started) await program.DisposeAsync();
        try { Directory.Delete(root, true); }
        catch (IOException ex) { Console.Error.WriteLine($"The test folder {root} was not removed: {ex.Message}"); }
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Send(HttpMethod method, string path, object? body = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (bearer is null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null);
    }

    private async Task<JsonNode> Mcp(string method, JsonObject? parameters = null)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++ids, ["method"] = method, ["params"] = parameters ?? [] };
        var (status, body) = await Send(HttpMethod.Post, "/mcp", message, token);
        Assert.Equal(HttpStatusCode.OK, status);
        return body!["result"]!;
    }

    private Task<JsonNode> Call(string tool, JsonObject arguments) => Mcp("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

    private static string Text(JsonNode result) => (string)result["content"]![0]!["text"]!;

    /// <summary>The Gateway's record of an operation's calls, oldest first, read from its state as the management audit wrote it.</summary>
    private List<AuditEntry> GatewayRecord(string command)
    {
        var state = StateDatabase.OpenModules(Path.Combine(gatewayDirectory, "state.db"), [AuditModule.Module], new StateScope(Group: "main", Service: "dbdatagateway"));
        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var entries = new AuditLog(state, "dbdatagateway").Read(new AuditQuery(ServiceId: "dbdatagateway", VerbPrefix: "management.", Limit: 1000))
            .Select(r => System.Text.Json.JsonSerializer.Deserialize<AuditEntry>(r.Entry.Detail!, json)!).Where(e => e.Command == command).ToList();
        entries.Reverse();
        return entries;
    }

    [Fact]
    public async Task An_agent_reads_and_writes_on_the_gateway_as_the_person_and_a_rule_that_refuses_data_stops_its_read_on_the_console()
    {
        // the Gateway's operations are offered beside the console's, named after the Gateway, with the traits it lists
        var tools = (await Mcp("tools/list"))["tools"]!.AsArray().ToDictionary(t => (string)t!["name"]!, t => t!);
        foreach (var name in new[] { "semantic_model_list", "semantic_model_query", "semantic_model_explain", "semantic_model_members", "view_list", "entity_model_list", "entity_row_list", "entity_row_show",
                     "entity_row_history", "entity_row_write", "entity_draft_list", "entity_draft_show", "entity_draft_discard", "entity_draft_submit", "change_request_list", "change_request_show", "dashboard_draft" })
            Assert.True(tools.ContainsKey($"{name}_on_edge_gateway"), $"{name}_on_edge_gateway is not offered: {string.Join(", ", tools.Keys)}");
        Assert.Contains("reads-data", tools["semantic_model_query_on_edge_gateway"]["annotations"]!["traits"]!.AsArray().Select(t => (string)t!));

        // a read runs at once on the Gateway, as Ana: nothing is published to it, and Ana is not a person of its identity home, so no semantic model is hers
        var views = await Call("view_list_on_edge_gateway", []);
        Assert.False((bool)views["isError"]!, Text(views));
        Assert.Empty(views["structuredContent"]!["views"]!.AsArray());
        var models = await Call("semantic_model_list_on_edge_gateway", []);
        Assert.False((bool)models["isError"]!, Text(models));
        Assert.Empty(models["structuredContent"]!["models"]!.AsArray());

        // one row and one change request are read at once on the Gateway, as Ana, and the Gateway answers in its own words
        var row = await Call("entity_row_show_on_edge_gateway", new JsonObject { ["model"] = "nowhere", ["entity"] = "territory", ["key"] = new JsonObject { ["code"] = "NO" } });
        Assert.True((bool)row["isError"]!);
        Assert.Contains("Edge gateway: No entity model 'nowhere' is published to this group.", Text(row));
        var request = await Call("change_request_show_on_edge_gateway", new JsonObject { ["model"] = "nowhere", ["id"] = "0b7c" });
        Assert.True((bool)request["isError"]!);
        Assert.Contains("Edge gateway: No entity model 'nowhere' is published to this group.", Text(request));

        // a change waits in Ana's inbox on the console; once she approves it, the Gateway runs it as her and answers in its own words
        var asked = await Call("entity_row_write_on_edge_gateway", new JsonObject
        {
            ["model"] = "nowhere", ["changes"] = new JsonArray(new JsonObject { ["action"] = "insert", ["entity"] = "territory", ["values"] = new JsonObject { ["code"] = "NO" } }),
        });
        Assert.True((bool)asked["isError"]!);
        Assert.Contains("waits for", Text(asked));
        var waiting = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals")).Body!.AsArray())!;
        Assert.Equal(("claude-code", "entity_row_write_on_edge_gateway"), ((string)waiting["agent"]!, (string)waiting["tool"]!));
        var (answered, answer) = await Send(HttpMethod.Post, $"/api/agents/approvals/{(string)waiting["id"]!}", new AnswerBody(true));
        Assert.Equal(HttpStatusCode.OK, answered);
        Assert.False((bool)answer!["ran"]!, answer.ToJsonString());
        Assert.Contains("Edge gateway: No entity model 'nowhere' is published to this group.", System.Text.RegularExpressions.Regex.Unescape(answer.ToJsonString()));

        // Ana's own call of the same operation, relayed by the console with no agent behind it; the Gateway records both as Ana's, and only the agent's names the client it came through
        var ana = console.Services.GetRequiredService<IUserAccounts>().FindByEmail("ana@example.com")!;
        var instance = Assert.Single(console.Services.GetRequiredService<ConsoleInstances>().Registry.All());
        var (own, _) = await console.Services.GetRequiredService<ConsoleRelay>().CallOperationAsync(instance, ana.Id, ana.DisplayName, ana.Role, "entity-row", "write", new JsonObject
        {
            ["model"] = "nowhere", ["changes"] = new JsonArray(new JsonObject { ["action"] = "insert", ["entity"] = "territory", ["values"] = new JsonObject { ["code"] = "NO" } }),
        }, default);
        Assert.NotEqual(200, own);
        var writes = GatewayRecord("entity-row.write");
        Assert.Equal(2, writes.Count);
        Assert.All(writes, e => Assert.Equal(ana.Id, e.UserId));
        Assert.Contains("MCP client 'claude-code'", writes[0].Detail);
        Assert.DoesNotContain("MCP client", writes[1].Detail ?? "");

        // a rule that refuses reads of data through the client's connection: the query is refused on the console, naming the rule, and never sent to the Gateway
        File.WriteAllText(Path.Combine(consoleDirectory, "agent-policy.yml"), "agent-policy: 1\ndata-rules:\n  - match: { model-provider: outside-agents }\n    actions: { reads-data: refuse }\n");
        var refused = await Call("semantic_model_query_on_edge_gateway", new JsonObject { ["model"] = "sales", ["request"] = new JsonObject { ["kind"] = "query" } });
        Assert.True((bool)refused["isError"]!);
        Assert.Contains("'semantic-model query on edge-gateway' is refused for", Text(refused));
        Assert.Contains("by the rule 'reads-data: refuse'", Text(refused));
        Assert.Contains("set in agent-policy.yml", Text(refused));
        // a list that reads no data still runs through the same client
        Assert.False((bool)(await Call("view_list_on_edge_gateway", []))["isError"]!);
        var audited = console.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "semantic_model.query.on.edge_gateway")).Select(r => r.Entry).ToList();
        Assert.Contains(audited, e => (e.ViaKind, e.ViaId) == ("mcp_client", "claude-code") && e.Outcome != AuditEvent.Ok);
    }
}
