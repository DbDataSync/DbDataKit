using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// A paired server's operations on the console's MCP endpoint: the server lists them through the relay, the console offers them beside its own, and an agent's call goes through the console's
/// pipeline (the agent data rules, the approval in the person's inbox, the audit) before the console sends it to the server as the person, where the server checks their roles.
/// </summary>
public sealed class ConsoleServerOperationsTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-server-ops-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeNotes notes = new();
    private PairableServer server = null!;
    private WebApplication app = null!;
    private HttpClient http = null!;
    private int ids;

    public async ValueTask InitializeAsync()
    {
        // the fake server's own operations, served the way every server serves them, through its own pipeline
        server = await PairableServer.StartAsync(map: (web, _, _) => web.MapServerOperations(new OperationCatalog(notes.Operations), new OperationPipeline()));
        Directory.CreateDirectory(Path.Combine(directory, "connections"));
        File.WriteAllText(Path.Combine(directory, "connections", "outside-agents.yml"), McpClientsTests.OutsideAgents);
        File.WriteAllText(Path.Combine(directory, "agent-policy.yml"), "agent-policy: 1\ndata-rules:\n  - { match: { agent: outside }, actions: { reads-data: refuse } }\n");
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"), configure: TestHome.In(directory));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        await app.Services.GetRequiredService<ConsoleInstances>().PairAsync(server.Url, server.NewCodeWith(ServerRole.Admin | ServerRole.Operator | ServerRole.Author | ServerRole.Approver), "Fake", default);
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        await server.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private (UserRecord User, string Session) SignIn(string name, ConsoleRole role)
    {
        var user = TestPeople.Create(app.Services, name, role, $"{name.ToLowerInvariant()}@example.com", emailVerified: true);
        return (user, TestPeople.Session(app.Services, user));
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Send(HttpMethod method, string path, string? session = null, object? body = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (session is not null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null);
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
        var (status, body) = await Send(HttpMethod.Post, "/mcp", body: message, bearer: token);
        Assert.Equal(HttpStatusCode.OK, status);
        return (JsonObject)body!;
    }

    private async Task<JsonNode> Call(string token, string tool, JsonObject? arguments = null) =>
        (await Rpc(token, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments ?? [] }))["result"]!;

    private static string Text(JsonNode result) => (string)result["content"]![0]!["text"]!;

    private IReadOnlyList<AuditEvent> AuditOf(string verb) => [.. app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: verb)).Select(r => r.Entry)];

    [Fact]
    public async Task A_servers_operations_are_tools_beside_the_consoles_own_named_after_the_server()
    {
        var (_, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");

        var tools = (await Rpc(token, "tools/list"))["result"]!["tools"]!.AsArray();
        var names = tools.Select(t => (string)t!["name"]!).ToList();

        Assert.Equal([.. ConsoleOperations.All(app.Services).Select(o => o.ToolName), "note_list_on_fake", "note_add_on_fake", "note_search_on_fake"], names);
        var add = tools.Single(t => (string)t!["name"]! == "note_add_on_fake")!;
        Assert.Equal(OperationMcp.Describe(notes.Add)["inputSchema"]!.ToJsonString(), add["inputSchema"]!.ToJsonString());
        Assert.Equal(["reads-definitions", "writes-definitions"], add["annotations"]!["traits"]!.AsArray().Select(t => (string)t!));
        Assert.Contains("on the server fake", (string)add["description"]!);
    }

    [Fact]
    public async Task A_read_runs_at_once_on_the_server_as_the_person_with_their_roles_there()
    {
        var (ana, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        notes.All.Add("Q3 plan");

        var listed = await Call(token, "note_list_on_fake");

        Assert.False((bool)listed["isError"]!, Text(listed));
        Assert.Equal(["Q3 plan"], listed["structuredContent"]!["titles"]!.AsArray().Select(t => (string)t!));
        var (person, roles) = Assert.Single(notes.Calls);
        Assert.Equal(ana.Id, person);
        Assert.Contains("admin", roles);
        var entry = Assert.Single(AuditOf("note.list.on.fake"));
        Assert.Equal((ana.Id, AuditEvent.Ok, "mcp_client", "claude-desktop"), (entry.ActorId, entry.Outcome, entry.ViaKind, entry.ViaId));
    }

    [Fact]
    public async Task A_change_waits_in_the_consoles_inbox_and_on_approval_runs_once_on_the_server_as_the_person()
    {
        var (ana, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");

        var asked = await Call(token, "note_add_on_fake", new JsonObject { ["title"] = "Q3 plan" });

        // nothing reached the server: the step waits in Ana's inbox on the console
        Assert.True((bool)asked["isError"]!);
        Assert.Contains("waits for", Text(asked));
        Assert.Empty(notes.Calls);
        var waiting = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!;
        var request = (string)waiting["id"]!;
        Assert.Equal(("mcp", "claude-desktop", "note_add_on_fake"), ((string)waiting["origin"]!, (string)waiting["agent"]!, (string)waiting["tool"]!));
        Assert.StartsWith("note add on fake {\"title\":\"Q3 plan\"}", (string)waiting["preview"]!);

        var (answered, answer) = await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true));

        Assert.Equal(HttpStatusCode.OK, answered);
        Assert.True((bool)answer!["ran"]!, answer.ToJsonString());
        Assert.Equal(["Q3 plan"], notes.All);
        var (person, roles) = Assert.Single(notes.Calls);
        Assert.Equal(ana.Id, person);
        Assert.Contains("author", roles);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true))).Status);
        Assert.Single(notes.Calls);

        // the console's audit has the one call, as the agent's through its client; the wait is in the agents' record
        var entry = Assert.Single(AuditOf("note.add.on.fake"));
        Assert.Equal((ana.Id, AuditEvent.Ok, "mcp_client", "claude-desktop", "Q3 plan"), (entry.ActorId, entry.Outcome, entry.ViaKind, entry.ViaId, entry.TargetId));

        var status = (await Call(token, "approval_status", new JsonObject { ["id"] = request }))["structuredContent"]!;
        Assert.Equal(("approved", true), ((string)status["status"]!, (bool)status["ran"]!));
        Assert.Contains("Q3 plan", (string)status["output"]!);
    }

    [Fact]
    public async Task A_failure_on_the_server_reaches_the_agent_with_its_diagnostics_and_the_consoles_audit_says_failed()
    {
        var (ana, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        await Call(token, "note_add_on_fake", new JsonObject { ["title"] = "!Q3" });
        var request = (string)Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray())!["id"]!;

        var (_, answer) = await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", session, new AnswerBody(true));

        Assert.False((bool)answer!["ran"]!, answer.ToJsonString());
        Assert.Empty(notes.All);
        var status = (await Call(token, "approval_status", new JsonObject { ["id"] = request }))["structuredContent"]!;
        Assert.Equal("Fake: The title does not read, so no note was added.\nnotes/q3.md:1:1: error NOTE-002: A title starts with a letter. Drop the '!'.", (string)status["error"]!);
        var entry = Assert.Single(AuditOf("note.add.on.fake"));
        Assert.Equal((ana.Id, AuditEvent.Failed, "!Q3"), (entry.ActorId, entry.Outcome, entry.TargetId));
    }

    [Fact]
    public async Task A_read_an_agent_data_rule_refuses_never_reaches_the_server()
    {
        var (_, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "other");

        var refused = await Call(token, "note_search_on_fake", new JsonObject { ["channel"] = "prod" });

        Assert.True((bool)refused["isError"]!);
        Assert.StartsWith("'note search on fake' is refused for", Text(refused));
        Assert.Empty(notes.Calls);
        Assert.Equal(AuditEvent.Refused, Assert.Single(AuditOf("note.search.on.fake")).Outcome);
    }

    [Fact]
    public async Task The_role_is_checked_against_what_the_person_holds_on_the_server()
    {
        var (_, session) = SignIn("Ana", ConsoleRole.Admin);
        var token = await TokenFor(session, "claude-desktop");
        // paired again as a server that lets this console grant reading only: an administrator of the console holds viewer there
        await app.Services.GetRequiredService<ConsoleInstances>().PairAsync(server.Url, server.NewCodeWith(ServerRole.Viewer), "Fake", default);

        var refused = await Call(token, "note_add_on_fake", new JsonObject { ["title"] = "Q3 plan" });

        Assert.True((bool)refused["isError"]!);
        Assert.StartsWith("'note add on fake' needs the role 'author'", Text(refused));
        Assert.Empty((await Send(HttpMethod.Get, "/api/agents/approvals", session)).Body!.AsArray());
        Assert.Empty(notes.Calls);
    }

    [Fact]
    public async Task The_server_refuses_a_call_from_the_console_itself_and_checks_the_persons_roles_again()
    {
        var instance = app.Services.GetRequiredService<ConsoleInstances>().Registry.Find(PairableServer.InstanceId)!;
        var relay = app.Services.GetRequiredService<ConsoleRelay>();
        var (bo, _) = SignIn("Bo", ConsoleRole.Viewer);

        // the console's own token lists the operations and runs none
        var (listed, list) = await relay.OperationsOfAsync(instance, default);
        Assert.Equal(200, listed);
        Assert.Equal(["list", "add", "search"], list!["operations"]!.AsArray().Select(o => (string)o!["verb"]!));
        Assert.Equal(401, (await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Post, ServerOperations.RouteOf("note", "add"), new JsonObject { ["title"] = "x" }, default)).Status);

        // a viewer's call that reaches the server is refused there by the server's own pipeline
        var (status, body) = await relay.CallOperationAsync(instance, bo.Id, bo.DisplayName, "note", "add", new JsonObject { ["title"] = "x" }, default);
        Assert.Equal(403, status);
        Assert.StartsWith("'note add' needs the role 'author'", (string)body!["error"]!);
        Assert.Empty(notes.Calls);
    }

    /// <summary>What <c>agent check</c> says of a definition that names the fake server's <c>note add</c>: the diagnostics' messages, waiting a little for the console's own listing of the server.</summary>
    private async Task<IReadOnlyList<string>> CheckNamingNoteAddAsync(string session)
    {
        const string yaml = "agent: 1\nname: notes\naudience: back-end\nmodel: { slot: default }\ntools:\n  - command: note add on fake\n";
        var until = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var (status, body) = await Send(HttpMethod.Post, "/api/agents/definitions/notes/check", session, new YamlBody(yaml));
            Assert.Equal(HttpStatusCode.OK, status);
            var messages = body!["diagnostics"]!.AsArray().Select(d => (string)d!["message"]!).ToList();
            if (!messages.Any(m => m.Contains("note", StringComparison.Ordinal)) || DateTime.UtcNow > until) return messages;
            await Task.Delay(200);
        }
    }

    [Fact]
    public async Task A_server_just_paired_has_its_operations_known_to_a_definitions_check_before_any_call()
    {
        var (_, session) = SignIn("Ana", ConsoleRole.Admin);

        // the fixture paired the fake server after the console started, and nobody called /mcp or talked to an agent
        var messages = await CheckNamingNoteAddAsync(session);

        Assert.DoesNotContain(messages, m => m.Contains("note", StringComparison.Ordinal));
        Assert.Contains(app.Services.GetRequiredService<ConsoleServerOperations>().Known(), o => o.ToolName == "note_add_on_fake");
    }

    [Fact]
    public async Task After_a_restart_the_console_lists_each_paired_servers_operations_before_any_call()
    {
        // the console starts again on the same folder, with the fake server paired before
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"), configure: TestHome.In(directory));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        var (_, session) = SignIn("Ana", ConsoleRole.Admin);

        var messages = await CheckNamingNoteAddAsync(session);

        Assert.DoesNotContain(messages, m => m.Contains("note", StringComparison.Ordinal));
    }

    public sealed record NoteListInput;

    public sealed record NoteTitles(IReadOnlyList<string> Titles);

    public sealed record NoteAddInput([property: Description("The note's title.")] string Title);

    public sealed record NoteSearchInput(string Channel);

    /// <summary>The fake server's operations: a list of note titles, and every call that ran, with the caller's person and roles as the server saw them.</summary>
    private sealed class FakeNotes
    {
        public List<string> All { get; } = [];

        public List<(string Person, IReadOnlySet<string> Roles)> Calls { get; } = [];

        private NoteTitles Ran(OperationCaller caller)
        {
            // the roles are recorded to see what the token gave; the handler decides nothing by them
            lock (Calls) Calls.Add((caller.Person, caller.Roles));
            return new NoteTitles([.. All]);
        }

        public Operation<NoteListInput, NoteTitles> List => new("note", "list", "Lists the notes", EffectClass.OfflineOnly, (caller, _, _) => Task.FromResult(Ran(caller)));

        public Operation<NoteAddInput, NoteTitles> Add => new("note", "add", "Adds a note", EffectClass.RepoFilesOnly, (caller, input, _) =>
        {
            // a title that is not one fails with the failure's data: a code and the problem on its line
            if (input.Title.StartsWith('!'))
                throw new OperationFailedException("The title does not read, so no note was added.")
                {
                    Code = "bad_title",
                    Diagnostics = [new OperationDiagnostic("A title starts with a letter.", "NOTE-002", "error", "notes/q3.md", 1, 1, "Drop the '!'.")],
                };
            All.Add(input.Title);
            return Task.FromResult(Ran(caller));
        }) { TargetInput = ["title"] };

        public Operation<NoteSearchInput, NoteTitles> Search => new("note", "search", "Searches the notes of a channel", EffectClass.TargetReadOnly, (caller, _, _) => Task.FromResult(Ran(caller)))
        { ChannelInput = "channel" };

        public IReadOnlyList<Operation> Operations => [List, Add, Search];
    }
}
