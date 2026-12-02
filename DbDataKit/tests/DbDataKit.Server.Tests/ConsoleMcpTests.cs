using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Server;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console's MCP endpoint (<c>POST /mcp</c>): an agent signs in with an MCP client's token and lists the console's operations as tools; a read runs at once as the person, with their role; a change waits
/// in the person's inbox and runs once when they approve it, never after a no; and the console's pipeline holds the agent data rules of the install policy.
/// </summary>
public sealed class ConsoleMcpTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-mcp-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;
    private int ids;
    private readonly Clock clock = new();

    /// <summary>The console's clock: a test moves it, so a day passes without waiting.</summary>
    private sealed class Clock : TimeProvider
    {
        public TimeSpan Offset { get; set; }
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
    }

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(directory, "connections"));
        File.WriteAllText(Path.Combine(directory, "connections", "outside-agents.yml"), McpClientsTests.OutsideAgents);
        File.WriteAllText(Path.Combine(directory, "agent-policy.yml"), "agent-policy: 1\ndata-rules:\n  - match: { agent: built-in }\n    actions: { reads-data: refuse }\n");
        app = ConsoleHost.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"),
            configure: services => services.AddSingleton<TimeProvider>(clock));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        try { Directory.Delete(directory, true); }
        catch (IOException ex) { Console.Error.WriteLine($"The test folder {directory} was not removed: {ex.Message}"); }
    }

    private (UserRecord User, string Session) SignIn(string name, UserRole role)
    {
        var user = app.Services.GetRequiredService<IUserAccounts>().CreateUser(name, $"{name.ToLowerInvariant()}@example.com", role, emailVerified: true);
        return (user, app.Services.GetRequiredService<ISessionStore>().Create(user.Id).Id);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body, HttpResponseMessage Response)> Send(HttpMethod method, string path, string? session = null, object? body = null, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (session is not null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null, response);
    }

    private async Task<string> TokenFor(string session, string client)
    {
        var id = (string)(await Send(HttpMethod.Post, "/api/agents/clients", session, new McpClientBody(client, Connection: "outside-agents"))).Body!["id"]!;
        return (string)(await Send(HttpMethod.Post, $"/api/agents/clients/{id}/tokens", session, new McpClientTokenBody())).Body!["token"]!;
    }

    private async Task<JsonObject> Rpc(string token, string method, JsonObject? parameters = null)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++ids, ["method"] = method };
        if (parameters is not null) message["params"] = parameters;
        var (status, body, _) = await Send(HttpMethod.Post, "/mcp", body: message, bearer: token);
        Assert.Equal(HttpStatusCode.OK, status);
        return (JsonObject)body!;
    }

    private Task<JsonObject> Call(string token, string tool, JsonObject? arguments = null) =>
        Rpc(token, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments ?? [] });

    private static string Text(JsonObject answer) => (string)answer["result"]!["content"]![0]!["text"]!;

    [Fact]
    public async Task An_agent_lists_the_tools_reads_as_its_person_and_a_change_waits_for_the_persons_approval_and_runs_once()
    {
        var (ana, session) = SignIn("Ana", UserRole.Admin);
        var (bo, _) = SignIn("Bo", UserRole.Viewer);
        var token = await TokenFor(session, "claude-desktop");

        var hello = await Rpc(token, "initialize", new JsonObject { ["protocolVersion"] = "2025-06-18" });
        Assert.Equal(("dbdatakit", "2025-06-18"), ((string)hello["result"]!["serverInfo"]!["name"]!, (string)hello["result"]!["protocolVersion"]!));

        // the tools are the console's operations, every one the golden lists
        var tools = (await Rpc(token, "tools/list"))["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
        Assert.Equal(ConsoleOperations.All(app.Services).Select(o => o.ToolName), tools);
        Assert.Contains("approval_status", tools);

        // a read runs at once, as Ana
        var listed = await Call(token, "user_list");
        Assert.False((bool)listed["result"]!["isError"]!);
        Assert.Equal(["Ana", "Bo"], listed["result"]!["structuredContent"]!["users"]!.AsArray().Select(u => (string)u!["display_name"]!).Order());

        // a change waits in Ana's inbox and changes nothing yet
        var asked = await Call(token, "user_update", new JsonObject { ["id"] = bo.Id, ["role"] = "Admin" });
        Assert.True((bool)asked["result"]!["isError"]!);
        Assert.Contains("waits for", Text(asked));
        Assert.Equal(UserRole.Viewer, app.Services.GetRequiredService<IUserAccounts>().Get(bo.Id)!.Role);
        var waiting = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!;
        var request = (string)waiting["id"]!;
        Assert.Contains(request, Text(asked));
        Assert.Equal(("mcp", "claude-desktop", "user_update"), ((string)waiting["origin"]!, (string)waiting["agent"]!, (string)waiting["tool"]!));
        Assert.Equal("pending", (string)(await Call(token, "approval_status", new JsonObject { ["id"] = request }))["result"]!["structuredContent"]!["status"]!);

        // Ana approves it: it runs, once
        var (answered, answer, _) = await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true));
        Assert.Equal(HttpStatusCode.OK, answered);
        Assert.True((bool)answer!["ran"]!, answer.ToJsonString());
        Assert.Equal(UserRole.Admin, app.Services.GetRequiredService<IUserAccounts>().Get(bo.Id)!.Role);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true))).Status);
        var runs = app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "user.update")).Select(r => r.Entry).Where(e => e.ViaKind == "mcp_client").ToList();
        var run = Assert.Single(runs);   // the one run; the wait is in the agents' record, not here
        Assert.Equal((ana.Id, AuditEvent.Ok, "claude-desktop", bo.Id), (run.ActorId, run.Outcome, run.ViaId, run.TargetId));

        // the agent reads what came of it
        var status = (await Call(token, "approval_status", new JsonObject { ["id"] = request }))["result"]!["structuredContent"]!;
        Assert.Equal(("approved", true), ((string)status["status"]!, (bool)status["ran"]!));
        Assert.Contains("\"Admin\"", (string)status["output"]!);

        // a no never runs
        var again = await Call(token, "user_update", new JsonObject { ["id"] = bo.Id, ["enabled"] = false });
        var second = (string)Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!["id"]!;
        Assert.Contains(second, Text(again));
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, $"/api/agents/approvals/{second}", session, new AnswerBody(false, "not now"))).Status);
        Assert.True(app.Services.GetRequiredService<IUserAccounts>().Get(bo.Id)!.Enabled);
        Assert.Equal("denied", (string)(await Call(token, "approval_status", new JsonObject { ["id"] = second }))["result"]!["structuredContent"]!["status"]!);
    }

    [Fact]
    public async Task What_an_approved_step_gave_is_read_once_and_never_written_to_the_agents_record()
    {
        var (_, session) = SignIn("Ana", UserRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        await Call(token, "invite_create", new JsonObject { ["role"] = "Viewer", ["email"] = "bo@example.com" });
        var request = (string)Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!["id"]!;
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true))).Status);

        // the first read gives the invitation link
        var first = (await Call(token, "approval_status", new JsonObject { ["id"] = request }))["result"]!["structuredContent"]!;
        Assert.Equal(("approved", true), ((string)first["status"]!, (bool)first["ran"]!));
        var link = (string)JsonNode.Parse((string)first["output"]!)!["url"]!;
        var secret = link[(link.LastIndexOfAny(['/', '=', '#']) + 1)..];
        Assert.True(secret.Length >= 16, link);

        // the second says the step ran and gives no output
        var second = (await Call(token, "approval_status", new JsonObject { ["id"] = request }))["result"]!["structuredContent"]!;
        Assert.Equal(("approved", true), ((string)second["status"]!, (bool)second["ran"]!));
        Assert.Null(second["output"]);

        // the agents' record holds the step and its outcome, never the link
        var record = (await Send(HttpMethod.Get, "/api/agents/audit", session)).Body!.ToJsonString()
            + (await Send(HttpMethod.Get, "/api/agents/approvals?pending=false&all=true", session)).Body!.ToJsonString();
        Assert.Contains(request, record);
        Assert.DoesNotContain(secret, record);
    }

    [Fact]
    public async Task What_an_approved_step_gave_is_gone_24_hours_after_it_ran_when_the_agent_never_read_it()
    {
        var (_, session) = SignIn("Ana", UserRole.Admin);
        var (bo, _) = SignIn("Bo", UserRole.Viewer);
        var token = await TokenFor(session, "claude-desktop");
        await Call(token, "user_update", new JsonObject { ["id"] = bo.Id, ["role"] = "Admin" });
        var request = (string)Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!["id"]!;
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true))).Status);

        clock.Offset = ConsoleMcp.OutputKeptFor + TimeSpan.FromMinutes(1);
        var status = (await Call(token, "approval_status", new JsonObject { ["id"] = request }))["result"]!["structuredContent"]!;
        Assert.Equal(("approved", true), ((string)status["status"]!, (bool)status["ran"]!));
        Assert.Null(status["output"]);
    }

    [Fact]
    public async Task An_agent_has_its_persons_role_and_no_more()
    {
        var (_, session) = SignIn("Tess", UserRole.Viewer);
        var token = await TokenFor(session, "cursor");

        var refused = await Call(token, "user_list");

        Assert.True((bool)refused["result"]!["isError"]!);
        Assert.StartsWith("'user list' needs the role 'admin'", Text(refused));
    }

    [Fact]
    public async Task Only_an_mcp_clients_token_reaches_the_endpoint()
    {
        var (_, session) = SignIn("Ana", UserRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        var ping = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "ping" };

        var (nobody, _, response) = await Send(HttpMethod.Post, "/mcp", body: ping);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody);
        Assert.StartsWith("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, "/mcp", session, ping)).Status);   // the person's own sign-in is not an agent's
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, "/mcp", body: ping, bearer: token)).Status);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Send(HttpMethod.Get, "/mcp", bearer: token)).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await Send(HttpMethod.Post, "/mcp", body: new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, bearer: token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Get, "/api/agents/definitions", bearer: token)).Status);
    }

    [Fact]
    public async Task The_consoles_pipeline_holds_the_agent_data_rules_of_the_install_policy()
    {
        var read = new Operation<ApprovalStatusInput, ApprovalStatus>("probe", "read", "Reads data", EffectClass.TargetReadOnly,
            (_, input, _) => Task.FromResult(new ApprovalStatus(input.Id, "x", "x", "x", null, null, null)));
        var pipeline = app.Services.GetRequiredService<OperationPipeline>();
        var builtIn = OperationCaller.Of("ana", ["viewer"], OperationConnection.EmbeddedAgent, "cloud-model");
        var outside = OperationCaller.Of("ana", ["viewer"], OperationConnection.McpClient, "claude-desktop");

        var refused = await pipeline.InvokeAsync(read, builtIn, new JsonObject { ["id"] = "1" });
        var allowed = await pipeline.InvokeAsync(read, outside, new JsonObject { ["id"] = "1" });

        Assert.Equal(OperationErrorKinds.Rule, refused.Error!.Kind);
        Assert.Contains("the rule 'reads-data: refuse' of the built-in agent, set in agent-policy.yml", refused.Error.Message);
        Assert.True(allowed.Ok, allowed.Error?.Message);
    }

    [Fact]
    public async Task Tess_agent_through_the_cloud_connection_outside_agents_is_refused_by_the_cloud_rule_and_not_by_the_built_in_agents_one()
    {
        var (tess, session) = SignIn("Tess", UserRole.Viewer);
        var token = await TokenFor(session, "claude-desktop");
        var who = (await Send(HttpMethod.Get, "/api/agents/whoami", bearer: token)).Body!;
        Assert.Equal(("claude-desktop", "outside-agents"), ((string)who["client"]!, (string)who["modelConnection"]!));
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, "/mcp", body: new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "ping" }, bearer: token)).Status);

        // the caller the endpoint makes for Tess's token, run through the console's pipeline with the install's connections as they are
        var search = new Operation<ApprovalStatusInput, ApprovalStatus>("note", "search", "Reads data", EffectClass.TargetReadOnly,
            (_, input, _) => Task.FromResult(new ApprovalStatus(input.Id, "x", "x", "x", null, null, null)));
        var pipeline = app.Services.GetRequiredService<OperationPipeline>();
        var caller = OperationCaller.Of(tess.Id, ["viewer"], OperationConnection.McpClient, "claude-desktop") with { ModelConnection = (string)who["modelConnection"]! };

        File.WriteAllText(Path.Combine(directory, "agent-policy.yml"), "agent-policy: 1\ndata-rules:\n  - match: { model-location: cloud }\n    actions: { reads-data: refuse }\n");
        var refused = await pipeline.InvokeAsync(search, caller, new JsonObject { ["id"] = "1" });
        Assert.Equal(OperationErrorKinds.Rule, refused.Error!.Kind);
        Assert.Contains("the rule 'reads-data: refuse' of every cloud model provider, set in agent-policy.yml", refused.Error.Message);

        File.WriteAllText(Path.Combine(directory, "agent-policy.yml"), "agent-policy: 1\ndata-rules:\n  - match: { agent: built-in, model-location: cloud }\n    actions: { reads-data: refuse }\n");
        var allowed = await pipeline.InvokeAsync(search, caller, new JsonObject { ["id"] = "1" });
        Assert.True(allowed.Ok, allowed.Error?.Message);
    }
}
