using System.Net;
using System.Text.Json.Nodes;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The <c>agent</c> kind through the server: a new project checks clean and its scripted conversation passes with no model, an edit that breaks it says why, and a knowledge file's preview says which agents it reaches. What the readers and the
/// runner do in detail is <c>DbDataKit.Agents.Tests</c>' <c>AgentProjectTests</c>.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceAgentKindTests
{
    private const string Project = "helper";

    private static async Task<string> DraftAsync(WorkspaceHarness server)
    {
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"helper","kind":"agent"}""")).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts", """{"name":"draft"}""")).Body!["id"]!;
        return $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}";
    }

    [Fact]
    public async Task A_new_agent_project_checks_clean_and_its_scripted_conversation_passes()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var draft = await DraftAsync(server);

        var check = (await server.AsAda(HttpMethod.Get, draft + "/check")).Body!;
        Assert.True((bool)check["ok"]!, check.ToJsonString());

        var run = (await server.AsAda(HttpMethod.Post, draft + "/conversations/test", "{}")).Body!;
        Assert.True((bool)run["ok"]!, run.ToJsonString());
        var conversation = Assert.Single(run["conversations"]!.AsArray())!;
        Assert.Equal("agents/helper/tests/conversations/who.yml", (string?)conversation["file"]);
        var turn = conversation["turns"]![0]!;
        Assert.Equal("Ana can sign in.", (string?)turn["answer"]);
        Assert.Equal("user_list", (string?)turn["calls"]![0]!["tool"]);
        Assert.Contains("naming.md", turn["given"]!.AsArray().Select(g => (string)g!));

        // a tool the definition no longer names: the check of the turn says it was not called
        var definition = (string)(await server.AsAda(HttpMethod.Get, draft + "/files/agents/helper/agent.yml")).Body!["content"]!;
        await server.AsAda(HttpMethod.Put, draft + "/files/agents/helper/agent.yml", new JsonObject { ["content"] = definition.Replace("user list", "role list") }.ToJsonString());
        var broken = (await server.AsAda(HttpMethod.Post, draft + "/conversations/test", """{"path":"agents/helper/tests/conversations/who.yml"}""")).Body!;
        Assert.False((bool)broken["ok"]!);
        Assert.Contains("tools-called: user_list", broken.ToJsonString());

        var none = await server.AsAda(HttpMethod.Post, draft + "/conversations/test", """{"path":"agents/helper/tests/conversations/none.yml"}""");
        Assert.Equal(HttpStatusCode.NotFound, none.Response.StatusCode);
    }

    [Fact]
    public async Task A_knowledge_files_preview_lists_the_agents_it_reaches_as_typed()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var draft = await DraftAsync(server);

        var saved = (await server.AsAda(HttpMethod.Post, draft + "/knowledge/preview", """{"path":"knowledge/naming.md"}""")).Body!;
        Assert.Equal("instruction", (string?)saved["role"]);
        var reach = Assert.Single(saved["agents"]!.AsArray())!;
        Assert.Equal(("helper", "given"), ((string?)reach["agent"], (string?)reach["reach"]));

        var typed = "---\nknowledge: 1\ntitle: T\nrole: instruction\nowner: administrators\nfor: {audience: front-end}\nabout:\n  - semantic-model: Sales\n---\nText.\n";
        var preview = (await server.AsAda(HttpMethod.Post, draft + "/knowledge/preview", new JsonObject { ["path"] = "knowledge/naming.md", ["content"] = typed }.ToJsonString())).Body!;
        Assert.Equal(["semantic-model:Sales"], preview["subjects"]!.AsArray().Select(s => (string)s!));
        Assert.Equal("none", (string?)preview["agents"]![0]!["reach"]);

        var broken = (await server.AsAda(HttpMethod.Post, draft + "/knowledge/preview", new JsonObject { ["path"] = "knowledge/naming.md", ["content"] = "---\nknowledge: 1\nrole: nothing\n---\n" }.ToJsonString())).Body!;
        Assert.Null(broken["title"]);
        Assert.NotEmpty(broken["diagnostics"]!.AsArray());

        var notKnowledge = await server.AsAda(HttpMethod.Post, draft + "/knowledge/preview", """{"path":"README.md"}""");
        Assert.False(notKnowledge.Response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task The_operations_of_an_agent_project_are_refused_for_another_kind()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"mdm","kind":"store"}""")).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/mdm/drafts", """{"name":"draft"}""")).Body!["id"]!;

        var refused = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/mdm/drafts/{id}/projects/mdm/conversations/test", "{}");

        Assert.Equal(HttpStatusCode.Conflict, refused.Response.StatusCode);
    }
}
