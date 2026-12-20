using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataKit.Server.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// An outside agent administers the identity home of a Gateway through the console's MCP endpoint, as the person who connected it: the home's operations are tools named after the
/// Gateway (<c>group_create_on_edge_gateway</c>), a read runs at once and is recorded by the console as the agent's while the Gateway records nothing of it, and a change waits in the
/// person's inbox and runs on the home as the person once they approve it, the Gateway's record naming the agent's MCP client.
/// </summary>
public sealed class AgentAdministersIdentityHomeTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-agent-identity-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IAsyncDisposable> started = [];
    private string gatewayDirectory = null!;
    private WebApplication console = null!;
    private HttpClient http = null!;
    private string session = null!;
    private string token = null!;
    private string anaId = null!;
    private int ids;

    public async ValueTask InitializeAsync()
    {
        // a Gateway that serves https serves the identity home; it is paired with the console only
        gatewayDirectory = Path.Combine(root, "gateway");
        Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config"));
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        var code = Programs.CodeIn(await RealProcess.RunAsync(Programs.Gateway, "server", "pair", "--repo", gatewayDirectory, "--max-role", "admin"));
        var (gateway, gatewayUrl) = await RealProcess.StartGatewayAsync(gatewayDirectory);
        started.Add(gateway);

        var consoleDirectory = Path.Combine(root, "console");
        Directory.CreateDirectory(Path.Combine(consoleDirectory, "connections"));
        File.WriteAllText(Path.Combine(consoleDirectory, "connections", "outside-agents.yml"),
            "schema: connection/2\nkind: model-provider\nname: outside-agents\nmodel_provider:\n  provider: external\n  locality: cloud\n");
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"), configure: TestHome.In(consoleDirectory));
        await console.StartAsync();
        await console.Services.GetRequiredService<ConsoleInstances>().PairAsync(gatewayUrl, code, "Edge gateway");
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };

        var ana = TestPeople.Create(console.Services, "Ana", ConsoleRole.Admin, "ana@example.com", emailVerified: true);
        anaId = ana.Id;
        session = console.Services.GetRequiredService<ISessionStore>().Create(ana.Id).Id;
        var client = (string)(await Send(HttpMethod.Post, "/api/agents/clients", new McpClientBody("claude-code", Connection: "outside-agents"))).Body!["id"]!;
        token = (string)(await Send(HttpMethod.Post, $"/api/agents/clients/{client}/tokens", new McpClientTokenBody())).Body!["token"]!;
    }

    public async ValueTask DisposeAsync()
    {
        http?.Dispose();
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        foreach (var program in started) await program.DisposeAsync();
        TestFolders.Delete(root);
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

    /// <summary>The names of the home's groups, read by the agent.</summary>
    private async Task<List<(string Id, string Name)>> Groups()
    {
        var listed = await Call("group_list_on_edge_gateway", []);
        Assert.False((bool)listed["isError"]!, Text(listed));
        return [.. listed["structuredContent"]!["groups"]!.AsArray().Select(g => ((string)g!["id"]!, (string)g["name"]!))];
    }

    /// <summary>The Gateway's record of an operation's calls, oldest first, read from its state as the management audit wrote it.</summary>
    private List<AuditEntry> GatewayRecord(string command)
    {
        var state = TestFolderStates.For(gatewayDirectory).Open([AuditModule.Module], new StateScope(Group: "main", Service: "dbdatakit-gateway"));
        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var entries = new AuditLog(state, "dbdatakit-gateway").Read(new AuditQuery(ServiceId: "dbdatakit-gateway", VerbPrefix: "management.", Limit: 1000))
            .Select(r => System.Text.Json.JsonSerializer.Deserialize<AuditEntry>(r.Entry.Detail!, json)!).Where(e => e.Command == command).ToList();
        entries.Reverse();
        return entries;
    }

    [Fact]
    public async Task An_agent_administers_the_identity_home_as_the_person_and_each_change_waits_for_them()
    {
        // the home's operations are offered beside the console's, named after the Gateway that serves the home
        var tools = (await Mcp("tools/list"))["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
        foreach (var name in new[] { "person_list", "group_create", "role_assignment_set", "group_mapping_set", "service_account_token_create" })
            Assert.Contains($"{name}_on_edge_gateway", tools);

        // a read runs at once, as Ana: the console records the agent's read, the Gateway records nothing of a read
        Assert.Empty(await Groups());
        Assert.Empty(GatewayRecord("group.list"));
        var audited = console.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "group.list.on.edge_gateway")).Select(r => r.Entry).ToList();
        Assert.Contains(audited, e => (e.ViaKind, e.ViaId) == ("mcp_client", "claude-code"));

        // a change waits in Ana's inbox; once she approves it, the home makes the group as her and the Gateway records it with the agent's client
        var asked = await Call("group_create_on_edge_gateway", new JsonObject { ["name"] = "Auditors" });
        Assert.True((bool)asked["isError"]!);
        Assert.Contains("waits for", Text(asked));
        Assert.Empty(await Groups());
        var waiting = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals")).Body!.AsArray())!;
        Assert.Equal("group_create_on_edge_gateway", (string)waiting["tool"]!);
        var (answered, answer) = await Send(HttpMethod.Post, $"/api/agents/approvals/{(string)waiting["id"]!}", new AnswerBody(true));
        Assert.Equal(HttpStatusCode.OK, answered);
        Assert.True((bool)answer!["ran"]!, answer.ToJsonString());
        var group = Assert.Single(await Groups());
        Assert.Equal("Auditors", group.Name);
        var made = Assert.Single(GatewayRecord("group.create"));
        Assert.Equal(("Auditors", anaId, "ok"), (made.Target, made.UserId, made.Outcome));
        Assert.Contains("MCP client 'claude-code'", made.Detail);

        // giving roles asks every time, as any agent's change to who may do what
        var assign = await Call("role_assignment_set_on_edge_gateway", new JsonObject { ["group"] = group.Id, ["server"] = "build-1", ["roles"] = new JsonArray("viewer") });
        Assert.Contains("waits for", Text(assign));
    }

    [Fact]
    public async Task A_call_the_built_in_agent_relays_is_recorded_by_the_home_with_the_model_provider_that_answered_its_turn()
    {
        // the console's built-in agent calls the home's operation as Ana, through the model provider 'claude-prod'; the console's pipeline already let it through
        var operations = console.Services.GetRequiredService<ConsoleServerOperations>();
        var create = (await operations.AllAsync(CancellationToken.None)).Single(o => o.ToolName == "group_create_on_edge_gateway");
        var caller = operations.CallerOn(create, DbDataKit.Web.Auth.OperationActions.CallerOf(anaId, console.Services.GetRequiredService<DbDataKit.Web.Auth.IHostRoles>().RolesOf(anaId), DbDataKit.Operations.OperationConnection.EmbeddedAgent) with { Via = "claude-prod" });
        await ((Func<DbDataKit.Operations.OperationCaller, JsonObject, CancellationToken, Task<JsonObject>>)create.Handler)(caller, new JsonObject { ["name"] = "Stewards" }, CancellationToken.None);

        var made = Assert.Single(GatewayRecord("group.create"));
        Assert.Equal(("Stewards", anaId), (made.Target, made.UserId));
        Assert.Contains("built-in agent on 'claude-prod'", made.Detail);
        Assert.DoesNotContain("MCP client", made.Detail);
    }
}
