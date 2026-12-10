using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// Plan 27a KN10 and KN17 in the console: what a publish would check is shown first (the Knowledge page's Check tab, <c>GET /api/knowledge/check</c>) and is the same as <c>dbdatakit-console knowledge check</c> says on the command line: a bad item with file and line, a subject nobody knows,
/// and an instruction that would push an agent over its budget, naming the agent. The budget is read from the agent's files in the console's directory.
/// </summary>
public sealed class ConsoleKnowledgeCheckTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-kcheck-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;
    private string viewer = "";

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        Write("agents/helper/agent.yml", "agent: 1\nname: helper\naudience: back-end\nmodel: { slot: default }\ninstructions: [role.md]\nscopes: { semantic-models: [Sales] }\n");
        Write("agents/helper/role.md", "You help with the Sales model. Be brief.");
        Write("knowledge/small.md", Item("Small", "Revenue means net revenue.", "about:\n  - semantic-model: Sales"));
        // the external model connection an outside agent's MCP client is registered through
        Write("connections/outside-agents.yml", McpClientsTests.OutsideAgents);
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        viewer = app.Services.GetRequiredService<ISessionStore>().Create(app.Services.GetRequiredService<IUserAccounts>().CreateUser("Vic", null, UserRole.Viewer).Id).Id;
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Item(string title, string body, string about) => $"---\nknowledge: 1\ntitle: {title}\nrole: instruction\n{about}\nowner: administrators\n---\n{body}\n";

    private async Task<JsonNode> Check()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/knowledge/check");
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={viewer}");
        var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonNode>())!;
    }

    [Fact]
    public async Task A_clean_project_passes_and_says_what_each_agent_would_be_given()
    {
        var project = (await Check())["projects"]!.AsArray().Single()!;

        Assert.Equal("project", (string?)project["name"]);
        Assert.True((bool)project["ok"]!);
        var reach = project["reaches"]!.AsArray().Single()!;
        Assert.Equal("helper", (string?)reach["agent"]);
        Assert.False((bool)reach["pushesOver"]!);
        Assert.True((int)reach["adds"]! > 0);
        Assert.Equal(25_600, (int)reach["budget"]!);   // a fifth of the 128,000 window an agent with no model bound is counted against
    }

    [Fact]
    public async Task A_bad_subject_and_an_instruction_over_the_budget_are_refused_naming_file_line_and_agent()
    {
        Write("knowledge/ghost.md", Item("Ghost", "About nothing.", "about:\n  - semantic-model: Ghosts"));
        Write("knowledge/big.md", Item("Big", string.Join(' ', Enumerable.Repeat("Revenue is net of returns and discounts and is booked when the order ships.", 1800)), "about:\n  - semantic-model: Sales"));
        app.Services.GetRequiredService<ConsoleKnowledge>().SetSubject("semantic-model", "Sales", "exists");

        var project = (await Check())["projects"]!.AsArray().Single()!;

        Assert.False((bool)project["ok"]!);
        var diagnostics = project["diagnostics"]!.AsArray().Select(d => d!).ToList();
        var ghost = diagnostics.Single(d => (string?)d["code"] == "DBD-KNW-010");
        Assert.Equal(("ghost.md", 6), ((string?)ghost["file"], (int)ghost["line"]!));
        var over = diagnostics.Single(d => (string?)d["code"] == "DBD-KNW-040");
        Assert.Equal("big.md", (string?)over["file"]);
        Assert.Contains("'helper'", (string?)over["message"]);
        Assert.True((bool)project["reaches"]!.AsArray().Single()!["pushesOver"]!);
    }

    private async Task<(System.Net.HttpStatusCode Status, JsonNode? Body)> Send(HttpMethod method, string path, string? session, object? body = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (session is not null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (bearer is not null) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task The_knowledge_checks_are_operations_a_viewer_runs_and_nobody_signed_out_does()
    {
        var operations = app.Services.GetRequiredService<KnowledgeOperations>();
        Assert.Equal(["knowledge check", "knowledge orphans", "knowledge context"], operations.All.Select(o => o.Name));
        Assert.All(operations.All, o => Assert.Equal(["viewer"], o.Needs.Select(n => n.Role)));
        Assert.All(operations.All, o => Assert.Equal(Traits.ReadsDefinitions, o.Traits));

        Assert.Equal(System.Net.HttpStatusCode.OK, (await Send(HttpMethod.Get, "/api/knowledge/check", viewer)).Status);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await Send(HttpMethod.Get, "/api/knowledge/check", null)).Status);
        var (status, context) = await Send(HttpMethod.Post, "/api/knowledge/context", viewer, new ContextBody("helper", ["semantic-model:Sales"]));
        Assert.Equal(System.Net.HttpStatusCode.OK, status);
        Assert.Equal("helper", (string?)context!["agent"]);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await Send(HttpMethod.Post, "/api/knowledge/context", viewer, new ContextBody("nobody", []))).Status);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/api/knowledge/context", viewer, new ContextBody("helper", ["Sales"]))).Status);
    }

    [Fact]
    public async Task An_agent_definition_naming_knowledge_check_passes_and_its_call_runs_as_the_person()
    {
        var admin = app.Services.GetRequiredService<ISessionStore>().Create(app.Services.GetRequiredService<IUserAccounts>().CreateUser("Ana", "ana@example.com", UserRole.Admin, emailVerified: true).Id).Id;
        var yaml = "agent: 1\nname: librarian\naudience: back-end\nmodel: { slot: default }\ntools:\n  - command: knowledge check\n  - command: knowledge orphans\n  - command: knowledge context\n";

        var (_, checkedDefinition) = await Send(HttpMethod.Post, "/api/agents/definitions/librarian/check", admin, new YamlBody(yaml));

        Assert.DoesNotContain(checkedDefinition!["diagnostics"]!.AsArray(), d => ((string)d!["message"]!).Contains("knowledge", StringComparison.Ordinal));

        // Vic's outside agent calls it through the console's MCP endpoint, as Vic
        var client = (string)(await Send(HttpMethod.Post, "/api/agents/clients", viewer, new McpClientBody("claude-desktop", Connection: "outside-agents"))).Body!["id"]!;
        var token = (string)(await Send(HttpMethod.Post, $"/api/agents/clients/{client}/tokens", viewer, new McpClientTokenBody())).Body!["token"]!;
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "knowledge_check", ["arguments"] = new JsonObject() } };
        var (_, answer) = await Send(HttpMethod.Post, "/mcp", null, message, token);

        var result = answer!["result"]!;
        Assert.False((bool)result["isError"]!, result.ToJsonString());
        Assert.Equal("project", (string?)result["structuredContent"]!["projects"]![0]!["name"]);
        var vic = app.Services.GetRequiredService<IUserAccounts>().List().Single(u => u.DisplayName == "Vic").Id;
        var entry = Assert.Single(app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "knowledge.check")).Select(r => r.Entry));
        Assert.Equal((vic, AuditEvent.Ok, "mcp_client", "claude-desktop"), (entry.ActorId, entry.Outcome, entry.ViaKind, entry.ViaId));
    }

    [Fact]
    public async Task The_command_line_says_the_same_as_the_screen()
    {
        Write("knowledge/big.md", Item("Big", string.Join(' ', Enumerable.Repeat("Revenue is net of returns and discounts and is booked when the order ships.", 1800)), "about:\n  - semantic-model: Sales"));
        var (output, error) = (new StringWriter(), new StringWriter());

        var exit = await TestConsole.RunAsync(["knowledge", "check", "--repo", directory], new CliContext(output, error, TextReader.Null));

        Assert.NotEqual(0, exit);
        Assert.Contains("DBD-KNW-040", error.ToString());
        Assert.Contains("'helper'", error.ToString());
        Assert.Contains("big.md", error.ToString());

        var (cleanOut, cleanErr) = (new StringWriter(), new StringWriter());
        File.Delete(Path.Combine(directory, "knowledge", "big.md"));
        Assert.Equal(0, await TestConsole.RunAsync(["knowledge", "check", "--repo", directory], new CliContext(cleanOut, cleanErr, TextReader.Null)));
        Assert.Contains("1 item(s) checked", cleanOut.ToString());
    }

    [Fact]
    public async Task The_command_line_counts_the_consoles_own_operations_in_an_agents_fixed_part_as_the_screen_does()
    {
        // people is helper with one tool more: the console's own user update
        Write("agents/people/agent.yml", "agent: 1\nname: people\naudience: back-end\nmodel: { slot: default }\ninstructions: [role.md]\nscopes: { semantic-models: [Sales] }\ntools:\n  - command: user update\n");
        Write("agents/people/role.md", "You help with the Sales model. Be brief.");
        var screen = (await Check())["projects"]!.AsArray().Single()!["reaches"]!.AsArray().ToDictionary(r => (string)r!["agent"]!, r => (int)r!["used"]!);
        var (output, error) = (new StringWriter(), new StringWriter());

        Assert.Equal(0, await TestConsole.RunAsync(["knowledge", "check", "--repo", directory], new CliContext(output, error, TextReader.Null)));

        var cli = System.Text.RegularExpressions.Regex.Matches(output.ToString(), @"^(\w+): the project adds \d+ tokens to (\d+) of", System.Text.RegularExpressions.RegexOptions.Multiline)
            .ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(screen["people"], cli["people"]);
        Assert.Equal(screen["helper"], cli["helper"]);
        Assert.True(cli["people"] > cli["helper"], "the description of user update is counted in people's fixed part");
        Assert.Contains("the operations of the servers it manages are known only to the running console, so they are left out here", output.ToString());
    }
}
