using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The scripts of a Sync draft: the list is read in the server's process with Sync's own reader, offline, the draft untouched. A script's test runs the draft's C# in the test host, never in the server's
/// process (Design: docs/authoring-metadata.md#a-scripts-test-runs-in-the-workspaces-sandbox); with no sandbox in these tests, <c>sandbox.missing</c> decides whether it runs.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceSyncScriptTests
{
    private static async Task<string> DraftAsync(WorkspaceHarness server)
    {
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders-set","kind":"sync"}""")).Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/orders-set/drafts", """{"name":"draft"}""")).Body!["id"]!;
    }

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> Post(WorkspaceHarness server, string id, string route, string json) =>
        server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders-set/drafts/{id}/projects/orders-set/{route}", json);

    [Fact]
    public async Task A_new_sync_project_has_a_scripts_folder_with_a_manifest_and_its_code()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var files = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files")).Body!["files"]!.AsArray().Select(f => (string)f!["path"]!).ToList();
        Assert.Contains("config/scripts/upper-name.yaml", files);
        Assert.Contains("config/scripts/upper-name.csx", files);
        var manifest = (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files/config/scripts/upper-name.yaml")).Body!["content"]!;
        Assert.Contains("kind: sqlColumnExpression", manifest);
    }

    [Fact]
    public async Task The_scripts_of_the_draft_are_listed_with_their_slot()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var listed = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/projects/orders-set/scripts");
        Assert.Equal(HttpStatusCode.OK, listed.Response.StatusCode);
        Assert.True((bool)listed.Body!["ok"]!, listed.Body.ToJsonString());
        var script = Assert.Single(listed.Body["data"]!["scripts"]!.AsArray())!;
        Assert.Equal(("upper-name", "sqlColumnExpression"), ((string)script["name"]!, (string)script["kind"]!));
    }

    [Fact]
    public async Task A_build_project_has_no_sync_scripts()
    {
        await using var server = await WorkspaceHarness.StartAsync(buildExecutable: FakeBuild.Create());
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"shop","kind":"build"}""")).Response.StatusCode);
        var other = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/shop/drafts", """{"name":"draft"}""")).Body!["id"]!;
        Assert.Equal(HttpStatusCode.Conflict, (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{other}/projects/shop/scripts")).Response.StatusCode);
    }

    /// <summary>The skeletons the Scripts tab writes (the same text as <c>Shared/web/workspace/src/syncScripts.ts</c>, kept in step by this test) compile and run in the test host.</summary>
    private static readonly (string Kind, string Code)[] Skeletons =
    [
        ("valueColumnExpression", "using System;\nusing System.Collections.Generic;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing DbDataKit.Sync.Scripting.Abstractions;\n\npublic sealed class MyScript : IValueColumnExpression\n{\n    public IReadOnlyList<string> DeclareColumns(ValueColumnDeclarationContext context) => [\"Name\"];\n\n    public object? Evaluate(object? value, ValueColumnExpressionContext context) => value is string text ? text.ToUpperInvariant() : value;\n}\n\nnew MyScript()\n"),
        ("rowTransform", "using System;\nusing System.Collections.Generic;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing DbDataKit.Sync.Scripting.Abstractions;\n\npublic sealed class MyScript : IRowTransform\n{\n    public ChangeSchema DeclareSchema(ChangeSchema input, RowTransformContext context) => input;\n\n    public ValueTask<ChangeRow?> TransformAsync(ChangeRow row, RowTransformContext context, CancellationToken cancellationToken) => ValueTask.FromResult<ChangeRow?>(row);\n}\n\nnew MyScript()\n"),
    ];

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> TestAsync(WorkspaceHarness server, string id, string name, int rows = 3) =>
        server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders-set/drafts/{id}/projects/orders-set/scripts/{name}/test", new JsonObject { ["rows"] = rows }.ToJsonString());

    [Fact]
    public async Task The_templates_script_and_the_skeletons_of_the_other_slots_compile_and_run_in_the_test_host()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        foreach (var (kind, code) in Skeletons)
        {
            var name = "my-" + kind.ToLowerInvariant();
            Assert.True((await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/orders-set/drafts/{id}/files/config/scripts/{name}.yaml", new JsonObject { ["content"] = $"schemaVersion: 1\nname: {name}\nkind: {kind}\nlanguage: CSharp\nparameters: []\nenabled: true\n" }.ToJsonString())).Response.IsSuccessStatusCode);
            Assert.True((await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/orders-set/drafts/{id}/files/config/scripts/{name}.csx", new JsonObject { ["content"] = code }.ToJsonString())).Response.IsSuccessStatusCode);
        }

        var names = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/projects/orders-set/scripts")).Body!["data"]!["scripts"]!.AsArray().Select(s => (string)s!["name"]!).ToList();
        Assert.Equal(3, names.Count);
        foreach (var name in names)
        {
            var tested = (await TestAsync(server, id, name)).Body!;
            Assert.True((bool)tested["ok"]!, tested.ToJsonString());
            Assert.Equal("unsandboxed-allowed", (string)tested["isolation"]!);
            Assert.NotEmpty(tested["cases"]!.AsArray());
        }

        Assert.Contains("UPPER(", (await TestAsync(server, id, "upper-name")).Body!.ToJsonString());
    }

    [Fact]
    public async Task A_script_that_does_not_compile_is_an_answer_and_a_run_without_the_sandbox_is_in_the_audit()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        Assert.True((await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/orders-set/drafts/{id}/files/config/scripts/upper-name.csx", """{"content":"this is not C#;\nnew X()"}""")).Response.IsSuccessStatusCode);

        var (response, body) = await TestAsync(server, id, "upper-name");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((bool)body!["ok"]!);
        Assert.Contains("did not compile", (string)body["error"]!);
        Assert.DoesNotContain(Path.GetTempPath(), (string)body["error"]!);
        var entry = Assert.Single(server.Audit(), e => e.Command == SyncScriptTests.UnsandboxedAuditCommand);
        Assert.Equal($"orders-set/{id}/upper-name", entry.Target);
    }

    [Fact]
    public async Task With_no_sandbox_at_refuse_the_script_does_not_run_and_the_answer_names_the_setting()
    {
        var root = Directory.CreateTempSubdirectory("ddw-sandbox-").FullName;
        await using var server = await WorkspaceHarness.StartAsync(sandbox: new DbDataKit.Sandbox.SandboxServiceSettings(DbDataKit.Sandbox.SandboxMissing.Refuse, Path.Combine(root, "none.sock"), root));
        var id = await DraftAsync(server);

        var body = (await TestAsync(server, id, "upper-name")).Body!;

        Assert.Equal("refused", (string)body["isolation"]!);
        Assert.False((bool)body["ok"]!);
        Assert.Contains("sandbox.missing: allow", (string)body["message"]!);
        Assert.DoesNotContain(server.Audit(), e => e.Command == SyncScriptTests.UnsandboxedAuditCommand);
    }

    [Fact]
    public async Task A_script_that_is_not_there_or_a_name_that_leaves_the_folder_is_refused_and_only_a_sync_projects_scripts_are_tested()
    {
        await using var server = await WorkspaceHarness.StartAsync(buildExecutable: FakeBuild.Create());
        var id = await DraftAsync(server);

        var missing = (await TestAsync(server, id, "nope")).Body!;
        Assert.Equal(("not-run", false), ((string)missing["isolation"]!, (bool)missing["ok"]!));
        Assert.Contains("does not exist", (string)missing["message"]!);
        Assert.Equal("not-run", (string)(await TestAsync(server, id, "..upper"))!.Body!["isolation"]!);
        Assert.Equal("not-run", (string)(await TestAsync(server, id, "upper-name", rows: 51)).Body!["isolation"]!);

        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"shop","kind":"build"}""")).Response.StatusCode);
        var other = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/shop/drafts", """{"name":"draft"}""")).Body!["id"]!;
        var refused = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/shop/drafts/{other}/projects/shop/scripts/upper-name/test", "{}");
        Assert.Equal(HttpStatusCode.Conflict, refused.Response.StatusCode);
    }
}
