using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Agents;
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
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"),
            configure: TestHome.In(directory, services => services.AddSingleton<TimeProvider>(clock)));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private (UserRecord User, string Session) SignIn(string name, ConsoleRole role)
    {
        var user = TestPeople.Create(app.Services, name, role, $"{name.ToLowerInvariant()}@example.com", emailVerified: true);
        return (user, TestPeople.Session(app.Services, user));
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
        var (ana, session) = SignIn("Ana", ConsoleRole.Admin);
        var (bo, _) = SignIn("Bo", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");

        var hello = await Rpc(token, "initialize", new JsonObject { ["protocolVersion"] = "2025-06-18" });
        Assert.Equal(("dbdatakit-console", "2025-06-18"), ((string)hello["result"]!["serverInfo"]!["name"]!, (string)hello["result"]!["protocolVersion"]!));

        // the tools are the console's operations, every one the golden lists
        var tools = (await Rpc(token, "tools/list"))["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
        Assert.Equal(ConsoleOperations.All(app.Services).Select(o => o.ToolName), tools);
        Assert.Contains("approval_status", tools);

        // a read runs at once, as Ana
        var listed = await Call(token, "user_list");
        Assert.False((bool)listed["result"]!["isError"]!);
        Assert.Equal(["Ana", "Bo"], listed["result"]!["structuredContent"]!["users"]!.AsArray().Select(u => (string)u!["display_name"]!).Order());

        // a change waits in Ana's inbox and changes nothing yet
        var asked = await Call(token, "user_update", new JsonObject { ["id"] = bo.Id, ["email"] = "bo.new@example.com" });
        Assert.True((bool)asked["result"]!["isError"]!);
        Assert.Contains("waits for", Text(asked));
        Assert.Equal("bo@example.com", app.Services.GetRequiredService<IUserAccounts>().Get(bo.Id)!.Email);
        var waiting = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!;
        var request = (string)waiting["id"]!;
        Assert.Contains(request, Text(asked));
        Assert.Equal(("mcp", "claude-desktop", "user_update"), ((string)waiting["origin"]!, (string)waiting["agent"]!, (string)waiting["tool"]!));
        Assert.Equal("pending", (string)(await Call(token, "approval_status", new JsonObject { ["id"] = request }))["result"]!["structuredContent"]!["status"]!);

        // Ana approves it: it runs, once
        var (answered, answer, _) = await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true));
        Assert.Equal(HttpStatusCode.OK, answered);
        Assert.True((bool)answer!["ran"]!, answer.ToJsonString());
        Assert.Equal("bo.new@example.com", app.Services.GetRequiredService<IUserAccounts>().Get(bo.Id)!.Email);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true))).Status);
        var runs = app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "user.update")).Select(r => r.Entry).Where(e => e.ViaKind == "mcp_client").ToList();
        var run = Assert.Single(runs);   // the one run; the wait is in the agents' record, not here
        Assert.Equal((ana.Id, AuditEvent.Ok, "claude-desktop", bo.Id), (run.ActorId, run.Outcome, run.ViaId, run.TargetId));

        // the agent reads what came of it
        var status = (await Call(token, "approval_status", new JsonObject { ["id"] = request }))["result"]!["structuredContent"]!;
        Assert.Equal(("approved", true), ((string)status["status"]!, (bool)status["ran"]!));
        Assert.Contains("bo.new@example.com", (string)status["output"]!);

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
        var (_, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        await Call(token, "invite_create", new JsonObject { ["email"] = "bo@example.com" });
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
        var (_, session) = SignIn("Ana", ConsoleRole.Admin);
        var (bo, _) = SignIn("Bo", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        await Call(token, "user_update", new JsonObject { ["id"] = bo.Id, ["email"] = "bo.new@example.com" });
        var request = (string)Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!["id"]!;
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true))).Status);

        clock.Offset = ConsoleMcp.OutputKeptFor + TimeSpan.FromMinutes(1);
        var status = (await Call(token, "approval_status", new JsonObject { ["id"] = request }))["result"]!["structuredContent"]!;
        Assert.Equal(("approved", true), ((string)status["status"]!, (bool)status["ran"]!));
        Assert.Null(status["output"]);
    }

    [Fact]
    public async Task A_persons_list_of_the_servers_is_not_recorded_and_an_agents_same_call_is_and_an_agents_join_token_waits_for_the_person()
    {
        var (ana, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        async Task<List<string>> Verbs() => [.. (await Send(HttpMethod.Get, "/api/audit?verb=", session)).Body!["entries"]!.AsArray().Select(e => (string)e!["verb"]!)];

        // the screens' reads of definitions are a person's own: nothing is recorded
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/api/instances", session)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/api/join-tokens", session)).Status);
        Assert.DoesNotContain("server.list", await Verbs());
        Assert.DoesNotContain("join_token.list", await Verbs());

        // the agent's same calls are recorded, each as Ana's through the client
        var listed = await Call(token, "server_list");
        Assert.False((bool?)listed["result"]!["isError"] ?? false, Text(listed));
        await Call(token, "join_token_list");
        var entries = (await Send(HttpMethod.Get, "/api/audit?verb=", session)).Body!["entries"]!.AsArray();
        var list = Assert.Single(entries, e => (string)e!["verb"]! == "server.list")!;
        Assert.Equal(ana.Id, (string)list["actor"]!);
        Assert.Contains(entries, e => (string)e!["verb"]! == "join_token.list");

        // a join token hands out the console's key: the agent's call waits in Ana's inbox and nothing is made until she answers
        var asked = await Call(token, "join_token_create", new JsonObject { ["product"] = "runner" });
        Assert.DoesNotContain("pair --host", asked.ToJsonString());
        var waiting = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!;
        Assert.Equal("join_token_create", (string)waiting["tool"]!);
        Assert.Empty(app.Services.GetRequiredService<ConsoleJoins>().Tokens.All());
    }

    [Fact]
    public async Task A_persons_list_of_releases_and_connections_is_not_recorded_and_an_agents_same_call_is_and_an_agent_is_given_no_secret_to_keep()
    {
        var (ana, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        async Task<List<string>> Verbs() => [.. (await Send(HttpMethod.Get, "/api/audit?verb=", session)).Body!["entries"]!.AsArray().Select(e => (string)e!["verb"]!)];

        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/api/releases", session)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/api/outside-connections", session)).Status);
        Assert.DoesNotContain("release.list", await Verbs());
        Assert.DoesNotContain("connection.list", await Verbs());

        var listed = await Call(token, "release_list");
        Assert.False((bool?)listed["result"]!["isError"] ?? false, Text(listed));
        await Call(token, "connection_list");
        var entries = (await Send(HttpMethod.Get, "/api/audit?verb=", session)).Body!["entries"]!.AsArray();
        Assert.Equal(ana.Id, (string)Assert.Single(entries, e => (string)e!["verb"]! == "release.list")!["actor"]!);
        Assert.Contains(entries, e => (string)e!["verb"]! == "connection.list");

        // a secret never passes through an agent: keeping one is the screen's alone
        var tools = (await Rpc(token, "tools/list"))["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
        Assert.DoesNotContain("connection_secret_set", tools);
        Assert.DoesNotContain("connection_webhook_split", tools);
    }

    [Fact]
    public async Task An_agents_connection_file_with_a_typed_key_fails_with_the_error_on_its_line_and_the_audit_says_the_write_failed()
    {
        var (ana, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        const string Typed = "schema: connection/2\nkind: http\nname: crm\nendpoint: https://api.example.com/v1\nsign_in:\n  method: api_key\n  name: X-Api-Key\n  key_secret: sk-typed-into-the-file\n";

        // the write waits in Ana's inbox; once she approves it, it runs and fails with the problem on its line
        var asked = await Call(token, "connection_write", new JsonObject { ["name"] = "crm", ["yaml"] = Typed });
        Assert.Contains("waits for", Text(asked));
        var request = (string)Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!["id"]!;
        var (_, answer, _) = await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true));
        Assert.False((bool)answer!["ran"]!, answer.ToJsonString());
        Assert.False(File.Exists(Path.Combine(directory, "connections", "crm.yml")));

        // the agent reads the sentence, then the problem with its file and line
        var status = (await Call(token, "approval_status", new JsonObject { ["id"] = request }))["result"]!["structuredContent"]!;
        Assert.False((bool)status["ran"]!);
        var error = (string)status["error"]!;
        Assert.StartsWith("connections/crm.yml has errors, so it was not saved.", error);
        Assert.Contains("connections/crm.yml:8:", error);
        Assert.Contains("secret reference", error);

        // the install's audit holds the agent's write as failed, naming the connection
        var entry = Assert.Single(app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "connection.write")).Select(r => r.Entry));
        Assert.Equal((ana.Id, AuditEvent.Failed, "mcp_client", "crm"), (entry.ActorId, entry.Outcome, entry.ViaKind, entry.TargetId));
    }

    [Fact]
    public async Task A_persons_list_of_subscriptions_is_not_recorded_and_an_agents_same_call_is_and_an_agent_is_offered_a_persons_own_and_everyones_apart()
    {
        var (ana, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        async Task<List<string>> Verbs() => [.. (await Send(HttpMethod.Get, "/api/audit?verb=", session)).Body!["entries"]!.AsArray().Select(e => (string)e!["verb"]!)];

        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/api/delivery/subscriptions", session)).Status);
        Assert.DoesNotContain("subscription.list", await Verbs());

        var listed = await Call(token, "subscription_list");
        Assert.False((bool?)listed["result"]!["isError"] ?? false, Text(listed));
        Assert.Equal(ana.Id, (string)Assert.Single((await Send(HttpMethod.Get, "/api/audit?verb=", session)).Body!["entries"]!.AsArray(), e => (string)e!["verb"]! == "subscription.list")!["actor"]!);

        var tools = (await Rpc(token, "tools/list"))["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
        Assert.Contains("subscription_list_all", tools);
        Assert.Contains("message_show_any", tools);
        Assert.Contains("delivery_channel_test", tools);
    }

    [Fact]
    public async Task An_agent_has_its_persons_role_and_no_more()
    {
        var (_, session) = SignIn("Tess", ConsoleRole.Viewer);
        var token = await TokenFor(session, "cursor");

        var refused = await Call(token, "user_list");

        Assert.True((bool)refused["result"]!["isError"]!);
        Assert.StartsWith("'user list' needs the role 'admin'", Text(refused));
    }

    [Fact]
    public async Task Only_an_mcp_clients_token_reaches_the_endpoint()
    {
        var (_, session) = SignIn("Ana", ConsoleRole.Admin);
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
        WriteProvider("cloud-model");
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
        var (tess, session) = SignIn("Tess", ConsoleRole.Viewer);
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

    /// <summary>A local model provider of that name in the console's connections, as the Models tab writes one.</summary>
    private void WriteProvider(string name, string? text = null)
    {
        Directory.CreateDirectory(Path.Combine(directory, "connections"));
        File.WriteAllText(Path.Combine(directory, "connections", name + ".yml"),
            text ?? $"schema: connection/2\nkind: model-provider\nname: {name}\nmodel_provider:\n  provider: ollama\n  models:\n    - {{ id: llama3.1:8b, window: 8000 }}\n");
    }

    /// <summary>A policy with a tab where its list's indentation should be: it does not read.</summary>
    private const string BrokenPolicy = "agent-policy: 1\ndata-rules:\n\t- { match: { agent: built-in }, actions: { reads-data: refuse } }\n";

    /// <summary>The first error of <see cref="BrokenPolicy"/> as the policy's reader gives it: its file, place, code and message.</summary>
    private static string FirstError => AgentPolicyLoader.Load(BrokenPolicy, "agent-policy.yml").Diagnostics.First(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).ToString();

    [Fact]
    public void The_console_does_not_start_while_its_install_policy_has_an_error_naming_the_file_and_the_error()
    {
        var other = Path.Combine(Path.GetTempPath(), "ddk-console-policy-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(other);
        try
        {
            var policy = Path.Combine(other, "agent-policy.yml");
            File.WriteAllText(policy, BrokenPolicy);
            var refused = Assert.Throws<InvalidOperationException>(() =>
                TestConsole.Build(new ConsoleSettings(other, new Uri("https://localhost:0")), ConsoleHost.Certificate(other), _ => { }, webRoot: Path.Combine(other, "none")));
            Assert.Equal($"{policy} does not read, and the console does not start until it is fixed: {FirstError}", refused.Message);
            Assert.StartsWith("agent-policy.yml:", FirstError);
        }
        finally
        {
            TestFolders.Delete(other);
        }
    }

    [Fact]
    public async Task While_the_install_policy_does_not_read_an_agents_read_and_write_are_refused_naming_the_file_and_a_persons_call_runs_until_it_is_fixed()
    {
        var (ana, session) = SignIn("Ana", ConsoleRole.Admin);
        var (bo, _) = SignIn("Bo", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        var policy = Path.Combine(directory, "agent-policy.yml");
        var good = File.ReadAllText(policy);
        Assert.False((bool)(await Call(token, "user_list"))["result"]!["isError"]!);

        // an administrator saves the file by hand with a tab in it
        File.WriteAllText(policy, BrokenPolicy);
        var read = await Call(token, "user_list");
        var write = await Call(token, "user_update", new JsonObject { ["id"] = bo.Id, ["enabled"] = false });

        foreach (var (answer, tool) in new[] { (read, "user list"), (write, "user update") })
        {
            Assert.True((bool)answer["result"]!["isError"]!);
            Assert.Equal($"'{tool}' is refused for {ana.Id}'s agent: agent-policy.yml does not read, and no agent's call runs until it is fixed: {FirstError}. Nothing ran.", Text(answer));
        }
        Assert.Empty((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray());   // the change never reached Ana's inbox
        Assert.True(app.Services.GetRequiredService<IUserAccounts>().Get(bo.Id)!.Enabled);
        // Ana's own call on the Users screen runs as usual
        var (status, people, _) = await Send(HttpMethod.Get, "/api/users", session);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Bo", people!.ToJsonString());

        // once the file reads again, the agent's calls are decided by it as before
        File.WriteAllText(policy, good);
        Assert.False((bool)(await Call(token, "user_list"))["result"]!["isError"]!);
    }

    [Fact]
    public async Task A_built_in_agents_next_call_is_refused_naming_its_model_provider_once_the_providers_file_stops_reading_and_a_persons_call_runs()
    {
        File.WriteAllText(Path.Combine(directory, "agent-policy.yml"), "agent-policy: 1\ndata-rules:\n  - { match: { model-location: cloud }, actions: { reads-data: refuse } }\n");
        WriteProvider("team-model");
        var read = new Operation<ApprovalStatusInput, ApprovalStatus>("probe", "read", "Reads data", EffectClass.TargetReadOnly,
            (_, input, _) => Task.FromResult(new ApprovalStatus(input.Id, "x", "x", "x", null, null, null)));
        var pipeline = app.Services.GetRequiredService<OperationPipeline>();
        var agent = OperationCaller.Of("ana", ["viewer"], OperationConnection.EmbeddedAgent, "team-model");
        var person = OperationCaller.Of("ana", ["viewer"], OperationConnection.Web);
        var input = new JsonObject { ["id"] = "1" };

        // the provider is a local one: the rule on cloud providers does not hold for it
        Assert.True((await pipeline.InvokeAsync(read, agent, input)).Ok);

        // an administrator saves its connection file with an error while the conversation goes on
        WriteProvider("team-model", "schema: connection/2\nkind: model-provider\nname: team-model\nmodel_provider:\n\tprovider: ollama\n");
        var refused = await pipeline.InvokeAsync(read, agent, input);
        Assert.Equal(OperationErrorKinds.Rule, refused.Error!.Kind);
        Assert.Equal("'probe read' is refused for ana's agent: the location of model provider 'team-model' can't be read. Nothing ran.", refused.Error.Message);
        Assert.True((await pipeline.InvokeAsync(read, person, input)).Ok);

        // once the file reads, the agent's call runs again
        WriteProvider("team-model");
        Assert.True((await pipeline.InvokeAsync(read, agent, input)).Ok);
    }
}
