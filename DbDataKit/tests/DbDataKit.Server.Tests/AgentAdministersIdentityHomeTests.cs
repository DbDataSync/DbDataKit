using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// An outside agent administers an identity home through the console's MCP endpoint, as the person who connected it: the home's operations are tools named after the home
/// (<c>group_create_on_identity_home</c>), a read runs at once and is recorded by the console as the agent's while the home records nothing of it, and a change waits in the person's inbox and runs
/// on the home as the person once they approve it, the home's record naming the agent's MCP client.
/// </summary>
public sealed class AgentAdministersIdentityHomeTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-agent-identity-" + Guid.NewGuid().ToString("N")[..8]);
    private string homeDirectory = null!;
    private WebApplication home = null!;
    private WebApplication console = null!;
    private HttpClient http = null!;
    private string session = null!;
    private string token = null!;
    private int ids;

    public async ValueTask InitializeAsync()
    {
        homeDirectory = Path.Combine(root, "identity");
        Directory.CreateDirectory(homeDirectory);
        var port = 0;
        home = await TestPorts.StartAsync(() =>
        {
            port = TestPorts.Free();
            return TestConsole.Build(new IdentityHostSettings(homeDirectory, new Uri($"https://localhost:{port}")), ConsoleHost.Certificate(homeDirectory), _ => { });
        });
        var code = new PairingFiles(Path.Combine(homeDirectory, "server.yaml")).Codes().Create(ServerRoles.Close(ServerRole.Admin));

        var consoleDirectory = Path.Combine(root, "console");
        Directory.CreateDirectory(Path.Combine(consoleDirectory, "connections"));
        File.WriteAllText(Path.Combine(consoleDirectory, "connections", "outside-agents.yml"),
            "schema: connection/2\nkind: model-provider\nname: outside-agents\nmodel_provider:\n  provider: external\n  locality: cloud\n");
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
        await console.StartAsync();
        // the home listens on the IPv4 loopback for localhost
        await console.Services.GetRequiredService<ConsoleInstances>().PairAsync(new Uri($"https://127.0.0.1:{port}"), code.Code, "Identity home");
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };

        var ana = console.Services.GetRequiredService<IUserAccounts>().CreateUser("Ana", "ana@example.com", UserRole.Admin, emailVerified: true);
        session = console.Services.GetRequiredService<ISessionStore>().Create(ana.Id).Id;
        var client = (string)(await Send(HttpMethod.Post, "/api/agents/clients", new McpClientBody("claude-code", Connection: "outside-agents"))).Body!["id"]!;
        token = (string)(await Send(HttpMethod.Post, $"/api/agents/clients/{client}/tokens", new McpClientTokenBody())).Body!["token"]!;
    }

    public async ValueTask DisposeAsync()
    {
        http?.Dispose();
        foreach (var app in new[] { console, home })
        {
            if (app is null) continue;
            await app.StopAsync();
            await app.DisposeAsync();
        }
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

    /// <summary>The home's record of its operations' calls in its state, oldest first; the file earlier versions wrote is not made.</summary>
    private List<JsonNode> HomeRecord()
    {
        Assert.False(File.Exists(Path.Combine(homeDirectory, DbDataKit.State.Api.StateAuditLog.LegacyFileName)));
        return [.. DbDataKit.State.Api.StateAuditLog.Management(TestConsole.IdentityStateOf(homeDirectory), IdentityHostState.ServiceId).Read(1000)
            .Select(e => System.Text.Json.JsonSerializer.SerializeToNode(e, System.Text.Json.JsonSerializerOptions.Web)!)];
    }

    [Fact]
    public async Task An_agent_administers_the_identity_home_as_the_person_and_each_change_waits_for_them()
    {
        // the home's operations are offered beside the console's, named after the home
        var tools = (await Mcp("tools/list"))["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
        foreach (var name in new[] { "person_list", "group_create", "role_assignment_set", "group_mapping_set", "service_account_token_create" })
            Assert.Contains($"{name}_on_identity_home", tools);

        // a read runs at once, as Ana: the console records the agent's read, the home records nothing of a read
        var listed = await Call("group_list_on_identity_home", []);
        Assert.False((bool)listed["isError"]!, Text(listed));
        Assert.Empty(listed["structuredContent"]!["groups"]!.AsArray());
        Assert.Empty(HomeRecord());
        var audited = console.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "group.list.on.identity_home")).Select(r => r.Entry).ToList();
        Assert.Contains(audited, e => (e.ViaKind, e.ViaId) == ("mcp_client", "claude-code"));

        // a change waits in Ana's inbox; once she approves it, the home makes the group as her and records it with the agent's client
        var asked = await Call("group_create_on_identity_home", new JsonObject { ["name"] = "Auditors" });
        Assert.True((bool)asked["isError"]!);
        Assert.Contains("waits for", Text(asked));
        Assert.Empty(new HomeDirectory(TestConsole.IdentityStateOf(homeDirectory)).Groups());
        var waiting = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals")).Body!.AsArray())!;
        Assert.Equal("group_create_on_identity_home", (string)waiting["tool"]!);
        var (answered, answer) = await Send(HttpMethod.Post, $"/api/agents/approvals/{(string)waiting["id"]!}", new AnswerBody(true));
        Assert.Equal(HttpStatusCode.OK, answered);
        Assert.True((bool)answer!["ran"]!, answer.ToJsonString());
        Assert.Contains(new HomeDirectory(TestConsole.IdentityStateOf(homeDirectory)).Groups(), g => g.Name == "Auditors");
        var ana = console.Services.GetRequiredService<IUserAccounts>().FindByEmail("ana@example.com")!;
        var made = Assert.Single(HomeRecord());
        Assert.Equal(("group.create", "Auditors", ana.Id, "ok"), ((string)made["command"]!, (string?)made["target"], (string)made["userId"]!, (string)made["outcome"]!));
        Assert.Contains("MCP client 'claude-code'", (string)made["detail"]!);

        // giving roles asks every time, as any agent's change to who may do what
        var group = new HomeDirectory(TestConsole.IdentityStateOf(homeDirectory)).Groups().Single().Id;
        var assign = await Call("role_assignment_set_on_identity_home", new JsonObject { ["group"] = group, ["server"] = "build-1", ["roles"] = new JsonArray("viewer") });
        Assert.Contains("waits for", Text(assign));
    }

    [Fact]
    public async Task A_call_the_built_in_agent_relays_is_recorded_by_the_home_with_the_model_provider_that_answered_its_turn()
    {
        // the console's built-in agent calls the home's operation as Ana, through the model provider 'claude-prod'; the console's pipeline already let it through
        var operations = console.Services.GetRequiredService<ConsoleServerOperations>();
        var create = (await operations.AllAsync(CancellationToken.None)).Single(o => o.ToolName == "group_create_on_identity_home");
        var ana = console.Services.GetRequiredService<IUserAccounts>().FindByEmail("ana@example.com")!;
        var caller = operations.CallerOn(create, DbDataKit.Web.Auth.OperationActions.CallerOf(ana.Id, ana.Role, DbDataKit.Operations.OperationConnection.EmbeddedAgent) with { Via = "claude-prod" });
        await ((Func<DbDataKit.Operations.OperationCaller, JsonObject, CancellationToken, Task<JsonObject>>)create.Handler)(caller, new JsonObject { ["name"] = "Stewards" }, CancellationToken.None);

        var made = Assert.Single(HomeRecord());
        Assert.Equal(("group.create", "Stewards", ana.Id), ((string)made["command"]!, (string?)made["target"], (string)made["userId"]!));
        Assert.Contains("built-in agent on 'claude-prod'", (string)made["detail"]!);
        Assert.DoesNotContain("MCP client", (string)made["detail"]!);
    }
}
