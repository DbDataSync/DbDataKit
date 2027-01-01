using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;
using DbDataWorkspace.Tests;
using DbDataKit.Server.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// An outside agent authors on a Workspace server through the console's MCP endpoint, as the person who connected it: the Workspace's own operations are tools named after it
/// (<c>file_write_on_workspace</c>), each change waits in the person's inbox on the console and runs on the Workspace as the person once they approve it, a read runs at once, and a denied step
/// changes nothing. A Build, a Sync and a Store project are each made, drafted, written, committed, checked and built this way (the stand-in <c>dbdatabuild</c> of the
/// Workspace's tests plays the program; a Sync project and a Store model are checked in process).
/// </summary>
public sealed class AgentAuthorsOnWorkspaceTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-agent-workspace-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication workspace = null!;
    private WebApplication console = null!;
    private HttpClient http = null!;
    private string session = null!;
    private string token = null!;
    private int ids;

    public async ValueTask InitializeAsync()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the stand-in dbdatabuild is a shell script");
        var workspaceDirectory = Path.Combine(root, "workspace");
        Directory.CreateDirectory(workspaceDirectory);
        workspace = TestConsole.Build(new WorkspaceSettings(workspaceDirectory, new Uri("https://127.0.0.1:0")) { BuildEngine = DbDataWorkspace.Tests.ScriptBuildEngine.Of(FakeBuild.Create()) },
            WorkspaceServer.Certificate(workspaceDirectory), _ => { });
        await workspace.StartAsync();

        var consoleDirectory = Path.Combine(root, "console");
        // the external model connection the agent's MCP client is registered through
        Directory.CreateDirectory(Path.Combine(consoleDirectory, "connections"));
        File.WriteAllText(Path.Combine(consoleDirectory, "connections", "outside-agents.yml"),
            "schema: connection/2\nkind: model-provider\nname: outside-agents\nmodel_provider:\n  provider: external\n  locality: cloud\n");
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"), configure: TestHome.In(consoleDirectory));
        await console.StartAsync();
        await TestJoins.WorkspaceAsync(console, workspace, workspaceDirectory, ServerRole.Admin | ServerRole.Author | ServerRole.Approver, "Workspace");
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };

        var ana = TestPeople.Create(console.Services, "Ana", ConsoleRole.Admin, "ana@example.com", emailVerified: true);
        session = console.Services.GetRequiredService<ISessionStore>().Create(ana.Id).Id;
        var client = (string)(await Send(HttpMethod.Post, "/api/agents/clients", new McpClientBody("claude-code", Connection: "outside-agents"))).Body!["id"]!;
        token = (string)(await Send(HttpMethod.Post, $"/api/agents/clients/{client}/tokens", new McpClientTokenBody())).Body!["token"]!;
    }

    public async ValueTask DisposeAsync()
    {
        http?.Dispose();
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        if (workspace is not null) { await workspace.StopAsync(); await workspace.DisposeAsync(); }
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

    /// <summary>One tool call through <c>/mcp</c> with the agent's token.</summary>
    private async Task<JsonNode> Call(string tool, JsonObject arguments)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++ids, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments } };
        var (status, body) = await Send(HttpMethod.Post, "/mcp", message, token);
        Assert.Equal(HttpStatusCode.OK, status);
        return body!["result"]!;
    }

    private static string Text(JsonNode result) => (string)result["content"]![0]!["text"]!;

    /// <summary>A read: it runs at once, as the person, and gives its output.</summary>
    private async Task<JsonNode> Read(string tool, JsonObject arguments)
    {
        var result = await Call(tool, arguments);
        Assert.False((bool)result["isError"]!, Text(result));
        return result["structuredContent"]!;
    }

    /// <summary>A change: nothing runs until the person answers it in the console's inbox; on a yes it runs once on the Workspace, and the agent reads what it gave with <c>approval_status</c>.</summary>
    private async Task<JsonNode?> Change(string tool, JsonObject arguments, bool approve = true)
    {
        var asked = await Call(tool, arguments);
        Assert.True((bool)asked["isError"]!);
        Assert.Contains("waits for", Text(asked));
        var waiting = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals")).Body!.AsArray())!;
        Assert.Equal(("claude-code", tool), ((string)waiting["agent"]!, (string)waiting["tool"]!));
        var request = (string)waiting["id"]!;

        var (answered, answer) = await Send(HttpMethod.Post, $"/api/agents/approvals/{request}", new AnswerBody(approve));
        Assert.Equal(HttpStatusCode.OK, answered);
        var status = await Read("approval_status", new JsonObject { ["id"] = request });
        if (!approve)
        {
            Assert.Equal("denied", (string)status["status"]!);
            return null;
        }
        Assert.True((bool)answer!["ran"]!, answer.ToJsonString());
        Assert.Equal(("approved", true), ((string)status["status"]!, (bool)status["ran"]!));
        return JsonNode.Parse((string)status["output"]!);
    }

    [Theory]
    [InlineData("build", "dbdatabuild.yml")]
    [InlineData("sync", "config/notes.md")]
    [InlineData("store", "models/notes.md")]
    public async Task An_agent_makes_drafts_writes_commits_checks_and_builds_a_project_as_the_person_each_change_waiting_for_their_approval(string kind, string path)
    {
        var project = $"{kind}-orders";
        await Change("project_create_on_workspace", new JsonObject { ["workspace"] = project, ["project"] = project, ["kind"] = kind });
        var draft = (string)(await Change("draft_create_on_workspace", new JsonObject { ["workspace"] = project, ["name"] = "agent" }))!["id"]!;
        var at = new JsonObject { ["workspace"] = project, ["draft"] = draft, ["project"] = project };

        // the agent reads the draft's files at once, and its write waits for Ana
        Assert.NotEmpty((await Read("file_list_on_workspace", (JsonObject)at.DeepClone()))["files"]!.AsArray());
        var before = kind == "build" ? (string)(await Read("file_read_on_workspace", new JsonObject { ["workspace"] = project, ["draft"] = draft, ["project"] = project, ["path"] = path }))["content"]! : "";
        var written = await Change("file_write_on_workspace", new JsonObject { ["workspace"] = project, ["draft"] = draft, ["project"] = project, ["path"] = path, ["content"] = before + "# written by the agent\n" });
        Assert.Equal(path, (string)written!["path"]!);
        Assert.True((bool)(await Change("draft_commit_on_workspace", new JsonObject { ["workspace"] = project, ["draft"] = draft, ["message"] = "The agent's change" }))!["committed"]!);

        var check = await Read("draft_check_on_workspace", (JsonObject)at.DeepClone());
        Assert.True((bool)check["ok"]!, check.ToJsonString());
        var build = (string)(await Change("build_start_on_workspace", (JsonObject)at.DeepClone()))!["id"]!;
        JsonNode shown = null!;
        for (var i = 0; i < 300; i++)
        {
            shown = await Read("build_show_on_workspace", new JsonObject { ["workspace"] = project, ["draft"] = draft, ["project"] = project, ["build"] = build });
            if ((string)shown["status"]! is "succeeded" or "failed") break;
            await Task.Delay(100);
        }
        Assert.True((string)shown["status"]! == "succeeded", shown.ToJsonString());

        // the Workspace ran each change as Ana, through her own roles there: the draft and its commit are hers
        var drafts = await Read("draft_list_on_workspace", new JsonObject { ["workspace"] = project });
        var mine = Assert.Single(drafts["drafts"]!.AsArray())!;
        Assert.Equal(("Ana", true), ((string)mine["owner"]!, (bool)mine["mine"]!));
        var audited = console.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "file.write.on.workspace")).Select(r => r.Entry).ToList();
        // the project is the call's target, and the file's path is in its details
        Assert.Contains(audited, e => (e.Outcome, e.ViaKind, e.ViaId, e.TargetKind, e.TargetId) == (AuditEvent.Ok, "mcp_client", "claude-code", "project", project)
            && e.Detail is { } detail && JsonNode.Parse(detail)!["details"]!.AsArray().Any(d => (string?)d == $"path '{path}'"));
    }

    [Fact]
    public async Task The_workspaces_record_of_an_agents_call_names_its_client_and_a_persons_own_call_names_none()
    {
        await Change("project_create_on_workspace", new JsonObject { ["workspace"] = "regions", ["project"] = "regions", ["kind"] = "store" });
        var draft = (string)(await Change("draft_create_on_workspace", new JsonObject { ["workspace"] = "regions", ["name"] = "agent" }))!["id"]!;
        await Change("file_write_on_workspace", new JsonObject { ["workspace"] = "regions", ["draft"] = draft, ["project"] = "regions", ["path"] = "models/by-agent.md", ["content"] = "# the agent's\n" });

        // Ana's own call of the same operation, relayed by the console with no agent behind it
        var ana = console.Services.GetRequiredService<IUserAccounts>().FindByEmail("ana@example.com")!;
        var instance = Assert.Single(console.Services.GetRequiredService<ConsoleInstances>().Registry.All());
        var (status, body) = await console.Services.GetRequiredService<ConsoleRelay>().CallOperationAsync(instance, ana.Id, ana.DisplayName, "file", "write",
            new JsonObject { ["workspace"] = "regions", ["draft"] = draft, ["project"] = "regions", ["path"] = "models/by-ana.md", ["content"] = "# Ana's\n" }, default);
        Assert.True(status == 200, body?.ToJsonString());

        // the Workspace recorded both as Ana's; only the agent's names the client it came through
        var writes = workspace.Services.GetRequiredService<DbDataKit.State.Api.StateAuditLog>().Read(1000).Where(e => e.Command == "file.write" && e.Outcome == "ok").ToList();
        Assert.Equal(2, writes.Count);
        Assert.All(writes, e => Assert.Equal(ana.Id, e.UserId));
        Assert.Contains("MCP client 'claude-code'", writes[0].Detail);
        Assert.DoesNotContain("MCP client", writes[1].Detail ?? "");
    }

    [Fact]
    public async Task A_denied_step_changes_nothing_on_the_workspace()
    {
        await Change("project_create_on_workspace", new JsonObject { ["workspace"] = "territories", ["project"] = "territories", ["kind"] = "store" });
        var draft = (string)(await Change("draft_create_on_workspace", new JsonObject { ["workspace"] = "territories", ["name"] = "agent" }))!["id"]!;
        var at = new JsonObject { ["workspace"] = "territories", ["draft"] = draft, ["project"] = "territories" };
        var files = (await Read("file_list_on_workspace", (JsonObject)at.DeepClone()))["files"]!.ToJsonString();

        Assert.Null(await Change("file_write_on_workspace", new JsonObject { ["workspace"] = "territories", ["draft"] = draft, ["project"] = "territories", ["path"] = "models/extra.md", ["content"] = "no" }, approve: false));
        Assert.Null(await Change("draft_abandon_on_workspace", new JsonObject { ["workspace"] = "territories", ["draft"] = draft }, approve: false));

        Assert.Equal(files, (await Read("file_list_on_workspace", (JsonObject)at.DeepClone()))["files"]!.ToJsonString());
        Assert.Empty((await Read("draft_changes_on_workspace", new JsonObject { ["workspace"] = "territories", ["draft"] = draft }))["changes"]!.AsArray());
        Assert.Single((await Read("draft_list_on_workspace", new JsonObject { ["workspace"] = "territories" }))["drafts"]!.AsArray());
    }
}
