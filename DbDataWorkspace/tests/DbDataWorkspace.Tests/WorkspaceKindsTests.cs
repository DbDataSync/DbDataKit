using DbDataKit.Agents.Projects;
using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Authoring;
using DbDataKit.Authoring.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataWorkspace.Tests;

/// <summary>The project-kind seam (plan 33 SC20a): the kinds are a registry the server reads, a project starts as its kind's template, and a draft is checked by its kind's validators.</summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceKindsTests
{
    [Fact]
    public void A_kinds_forms_are_checked_when_it_is_registered()
    {
        var unknown = Assert.Throws<ArgumentException>(() => new ProjectKinds([new FormsKind([new("a.yaml", "a.schema.json", "a")], new Dictionary<string, string>())]));
        Assert.Contains("'a.schema.json', which it does not have", unknown.Message);
        var notJson = Assert.Throws<ArgumentException>(() => new ProjectKinds([new FormsKind([], new Dictionary<string, string> { ["a.schema.json"] = "{ not json" })]));
        Assert.Contains("The schema 'a.schema.json' of the forms kind is not JSON", notJson.Message);
        Assert.Equal(StandardProjectKinds.Create().Names, StandardProjectKinds.Names);
    }

    private sealed class FormsKind(IReadOnlyList<ProjectFileSchema> files, IReadOnlyDictionary<string, string> schemas) : IProjectKind
    {
        public string Name => "forms";
        public string Title => "Forms";
        public string Description => "A kind with forms.";
        public bool Buildable => false;
        public string? GitIgnore => null;
        public IReadOnlyList<ProjectPublishRoute> Publishes => [];
        public IReadOnlyList<ProjectFileSchema> FileSchemas => files;
        public IReadOnlyDictionary<string, string> Schemas => schemas;
        public IReadOnlyList<ProjectKindFile> Template(string id, string? title) => [];
        public Task<IReadOnlyList<ProjectDiagnostic>> CheckAsync(string root, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProjectDiagnostic>>([]);
    }

    [Fact]
    public void A_kind_name_is_unique_in_a_registry()
    {
        Assert.Throws<ArgumentException>(() => new ProjectKinds([new AppProjectKind(), new AppProjectKind()]));
    }

    [Fact]
    public async Task The_kinds_are_listed_with_what_each_publishes_and_where()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var answer = await server.AsAda(HttpMethod.Get, "/api/v1/project-kinds");
        Assert.Equal(HttpStatusCode.OK, answer.Response.StatusCode);
        var kinds = answer.Body!["kinds"]!.AsArray();
        var app = kinds.Single(k => (string)k!["name"]! == "app")!;
        Assert.True((bool)app["buildable"]!);
        Assert.Equal("gateway", (string)app["publishes"]![0]!["product"]!);
        Assert.Equal("app", (string)app["publishes"]![0]!["what"]!);
        Assert.Equal(StandardProjectKinds.Names.Count, kinds.Count);
        Assert.False((bool)app["produces"]!);
        // the files a screen offers the knowledge preview on: the agent kind's rule, and none for a kind with no knowledge
        Assert.Equal(AgentProject.KnowledgeFilePattern, (string)kinds.Single(k => (string)k!["name"]! == "agent")!["knowledge_files"]!);
        Assert.Null(app["knowledge_files"]);
        // what a kind makes to publish, and where it goes (plan 33 SC20d, SC21b, SC22c)
        foreach (var (name, product, what) in new[] { ("build", "runner", "package"), ("build", "gateway", "semantic-model"), ("sync", "runner", "package"), ("store", "gateway", "model"), ("store", "runner", "model-package"), ("integration", "runner", "package") })
        {
            var kind = kinds.Single(k => (string)k!["name"]! == name)!;
            Assert.True((bool)kind["produces"]!, name);
            Assert.False((bool)kind["buildable"]!, name);
            Assert.Contains(kind["publishes"]!.AsArray(), p => (string)p!["product"]! == product && (string)p["what"]! == what);
        }
    }

    [Fact]
    public async Task A_project_of_a_kind_the_server_does_not_know_is_refused_naming_the_kinds()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var made = await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"odd","kind":"spreadsheet"}""");
        Assert.Equal(HttpStatusCode.BadRequest, made.Response.StatusCode);
        Assert.Contains("app", (string)made.Body!["error"]!);
    }

    [Fact]
    public async Task A_draft_is_checked_by_its_kinds_validator_and_a_finding_names_the_file()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders"}""")).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/drafts", """{"name":"draft"}""")).Body!["id"]!;

        var sound = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/projects/orders/check");
        Assert.Equal(HttpStatusCode.OK, sound.Response.StatusCode);
        Assert.Equal("app", (string)sound.Body!["kind"]!);
        Assert.True((bool)sound.Body!["ok"]!, sound.Body!.ToJsonString());

        var write = await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/orders/drafts/{id}/files/app.yaml", new JsonObject { ["content"] = "name: Not A Valid Name\nversion: 1\n" }.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, write.Response.StatusCode);
        var broken = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/projects/orders/check");
        Assert.False((bool)broken.Body!["ok"]!);
        var first = broken.Body!["diagnostics"]!.AsArray()[0]!;
        Assert.Equal("error", (string)first["severity"]!);
        Assert.Equal("app.yaml", (string)first["file"]!);
        Assert.StartsWith("DBD-", (string)first["code"]!);
    }

    [Fact]
    public async Task A_draft_that_imports_a_bun_macro_fails_its_check_naming_the_file_and_line()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders"}""")).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/drafts", """{"name":"draft"}""")).Body!["id"]!;
        var root = $"/api/v1/workspaces/orders/drafts/{id}/projects/orders";
        await server.AsAda(HttpMethod.Put, root + "/files/src/stamp.ts", new JsonObject { ["content"] = "export const stamp = () => Date.now();\n" }.ToJsonString());
        var main = (string)(await server.AsAda(HttpMethod.Get, root + "/files/src/main.tsx")).Body!["content"]!;
        await server.AsAda(HttpMethod.Put, root + "/files/src/main.tsx", new JsonObject { ["content"] = "import { stamp } from './stamp.ts' with { type: 'macro' };\n" + main }.ToJsonString());

        var checkedDraft = await server.AsAda(HttpMethod.Get, root + "/check");

        Assert.False((bool)checkedDraft.Body!["ok"]!);
        var found = Assert.Single(checkedDraft.Body!["diagnostics"]!.AsArray(), d => (string)d!["code"]! == "DBD-APP-028")!;
        Assert.Equal(("error", "src/main.tsx", 1), ((string)found["severity"]!, (string)found["file"]!, (int)found["line"]!));
        Assert.StartsWith("src/main.tsx:1: imports './stamp.ts' with { type: \"macro\" }, a Bun macro.", (string)found["message"]!);
    }

    [Fact]
    public async Task One_project_says_the_package_it_becomes_on_a_runner_to_a_person_who_may_read_it()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders"}""")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"crm-to-dw","kind":"sync"}""")).Response.StatusCode);

        var sync = await server.AsAda(HttpMethod.Get, "/api/v1/workspaces/crm-to-dw/projects/crm-to-dw");
        Assert.Equal(HttpStatusCode.OK, sync.Response.StatusCode);
        Assert.Equal(("sync", "crm-to-dw"), ((string)sync.Body!["kind"]!, (string?)sync.Body["package"]));
        var app = await server.AsAda(HttpMethod.Get, "/api/v1/workspaces/orders/projects/orders");
        Assert.Null((string?)app.Body!["package"]);   // an app is published to a Gateway, not as a package of tasks
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces/ghost/projects/ghost")).Response.StatusCode);

        // a person who holds a role on another project only is refused this one
        var scoped = await server.Send("bob", ServerRole.None, HttpMethod.Get, "/api/v1/workspaces/crm-to-dw/projects/crm-to-dw", projects: new Dictionary<string, ServerRole> { ["orders"] = ServerRole.Viewer });
        Assert.Equal(HttpStatusCode.Forbidden, scoped.Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.Send("bob", ServerRole.None, HttpMethod.Get, "/api/v1/workspaces/orders/projects/orders", projects: new Dictionary<string, ServerRole> { ["orders"] = ServerRole.Viewer })).Response.StatusCode);
    }

    [Fact]
    public async Task Checking_a_draft_needs_a_role_in_its_project()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders"}""")).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/drafts", """{"name":"draft"}""")).Body!["id"]!;
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces/orders/drafts/nobody-none/projects/orders/check")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces/ghost/drafts/x/projects/ghost/check")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/projects/orders/check")).Response.StatusCode);
    }
}
