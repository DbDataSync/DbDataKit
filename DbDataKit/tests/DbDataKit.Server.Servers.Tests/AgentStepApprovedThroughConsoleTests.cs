using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.State;
using DbDataKit.Server.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// An end user's agent asks for a change through the Gateway's own <c>mcp</c> module, and the step waits in the Gateway's inbox. An administrator signed in to the console lists it and approves it through the console's
/// relay, as the console's Approvals page does, and the Gateway runs it as the end user. An agent's token sent to the same relay route is refused, and so is a call the console makes for an agent working as the
/// administrator: only the person's own call at the console's screen answers a step.
/// </summary>
public sealed class AgentStepApprovedThroughConsoleTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-mcp-step-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IAsyncDisposable> started = [];
    private string gatewayDirectory = null!;
    private WebApplication console = null!;
    private HttpClient http = null!;
    private HttpClient module = null!;
    private string session = null!;
    private string agentClientToken = null!;
    private string endUserToken = null!;
    private string gatewayId = null!;

    public async ValueTask InitializeAsync()
    {
        // the Gateway with its mcp module, paired with the console only
        gatewayDirectory = Path.Combine(root, "gateway");
        Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config"));
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        var code = Programs.CodeIn(await RealProcess.RunAsync(Programs.Gateway, "server", "pair", "--repo", gatewayDirectory, "--max-role", "admin,author,approver"));
        var (gateway, gatewayUrl, publicUrl) = await RealProcess.StartGatewayWithPublicAsync(gatewayDirectory, ["--Gateway:Modules:0=flightsql", "--Gateway:Modules:1=mcp"]);
        started.Add(gateway);

        var consoleDirectory = Path.Combine(root, "console");
        Directory.CreateDirectory(Path.Combine(consoleDirectory, "connections"));
        File.WriteAllText(Path.Combine(consoleDirectory, "connections", "outside-agents.yml"),
            "schema: connection/2\nkind: model-provider\nname: outside-agents\nmodel_provider:\n  provider: external\n  locality: cloud\n");
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"), configure: TestHome.In(consoleDirectory));
        await console.StartAsync();
        await console.Services.GetRequiredService<ConsoleInstances>().PairAsync(gatewayUrl, code, "Edge gateway");
        gatewayId = Assert.Single(console.Services.GetRequiredService<ConsoleInstances>().Registry.All()).InstanceId;
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };
        module = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = publicUrl };

        // Ana administers the console; her MCP client's token is what an outside agent of hers holds
        var ana = TestPeople.Create(console.Services, "Ana", ConsoleRole.Admin, "ana@example.com", emailVerified: true);
        session = console.Services.GetRequiredService<ISessionStore>().Create(ana.Id).Id;
        var client = (string)(await Send(HttpMethod.Post, "/api/agents/clients", new McpClientBody("claude-code", Connection: "outside-agents"))).Body!["id"]!;
        agentClientToken = (string)(await Send(HttpMethod.Post, $"/api/agents/clients/{client}/tokens", new McpClientTokenBody())).Body!["token"]!;

        // the end user: a service account of the Gateway's identity home, an author there, made with the Gateway's own commands
        var account = await Identity("service-account-add", "--name", "end-user");
        await Identity("assign", "--user", (string)account["id"]!, "--server", gatewayId, "--roles", "viewer,author");
        endUserToken = (string)(await Identity("token-create", "--account", "end-user", "--name", "agent", "--days", "1"))["token"]!;
    }

    public async ValueTask DisposeAsync()
    {
        http?.Dispose();
        module?.Dispose();
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        foreach (var program in started) await program.DisposeAsync();
        TestFolders.Delete(root);
    }

    private async Task<JsonNode> Identity(params string[] arguments)
    {
        var printed = await RealProcess.RunAsync(Programs.Gateway, ["identity", .. arguments, "--repo", gatewayDirectory, "--format", "json"]);
        var document = JsonNode.Parse(printed)!;
        Assert.True((bool)document["ok"]!, printed);
        return document["data"]!;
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

    /// <summary>A tool of the Gateway's mcp module, called as the end user's agent; the text of its answer.</summary>
    private async Task<(bool Error, string Text, JsonNode? Structured)> Tool(string name, JsonObject arguments)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = name, ["arguments"] = arguments } }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endUserToken);
        using var response = await module.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        var result = JsonNode.Parse(text)!["result"]!;
        return ((bool)result["isError"]!, (string)result["content"]![0]!["text"]!, result["structuredContent"]);
    }

    [Fact]
    public async Task An_administrator_approves_an_end_users_agent_step_through_the_console_and_an_agent_cannot()
    {
        // the end user's agent asks for a write: it waits in the Gateway's own inbox
        var (_, asked, _) = await Tool("entity_row_write", new JsonObject
        {
            ["model"] = "nowhere", ["changes"] = new JsonArray(new JsonObject { ["action"] = "insert", ["entity"] = "territory", ["values"] = new JsonObject { ["code"] = "NO" } }),
        });
        Assert.StartsWith("pending approval ", asked);
        var id = asked["pending approval ".Length..];
        var approvals = $"/relay/{gatewayId}/api/v1/mcp/approvals";

        // Ana lists it through the console's relay, as the Approvals page does
        var (listed, list) = await Send(HttpMethod.Get, approvals);
        Assert.Equal(HttpStatusCode.OK, listed);
        Assert.Equal(id, (string)Assert.Single(list!["approvals"]!.AsArray())!["id"]!);

        // an agent's token sent to the same route is refused by the console before anything reaches the Gateway
        var (byAgent, refusal) = await Send(HttpMethod.Post, $"{approvals}/{id}/approve", new { }, agentClientToken);
        Assert.Equal(HttpStatusCode.Forbidden, byAgent);
        Assert.Contains("outside agent", (string)refusal!["error"]!);
        // a call the console makes for an agent working as Ana names Ana and is still refused by the Gateway: it is not her own call at a screen
        var ana = console.Services.GetRequiredService<IUserAccounts>().FindByEmail("ana@example.com")!;
        var instance = Assert.Single(console.Services.GetRequiredService<ConsoleInstances>().Registry.All());
        var (forAgent, said) = await console.Services.GetRequiredService<ConsoleRelay>().CallAsAsync(instance, ana.Id, ana.DisplayName, HttpMethod.Post, $"/api/v1/mcp/approvals/{id}/approve", new { }, default);
        Assert.Equal(403, forAgent);
        Assert.Contains("signed in", (string)said!["error"]!);
        Assert.Equal("pending", (string)(await Tool("approval_status", new JsonObject { ["id"] = id })).Structured!["status"]!);

        // Ana approves it at the console: the Gateway runs it once, as the end user, and answers in its own words
        var (approved, answer) = await Send(HttpMethod.Post, $"{approvals}/{id}/approve", new { note = "fine" });
        Assert.True(approved == HttpStatusCode.OK, answer?.ToJsonString());
        Assert.Contains("No entity model 'nowhere' is published to this group.", System.Text.RegularExpressions.Regex.Unescape(answer!.ToJsonString()));
        var status = (await Tool("approval_status", new JsonObject { ["id"] = id })).Structured!;
        Assert.Equal("approved", (string)status["status"]!);
        var (again, _) = await Send(HttpMethod.Post, $"{approvals}/{id}/deny", new { });
        Assert.Equal(HttpStatusCode.Conflict, again);
        Assert.Empty((await Send(HttpMethod.Get, approvals)).Body!["approvals"]!.AsArray());
    }
}
