using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Authoring;
using DbDataKit.Deploy;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataWorkspace.Tests;

/// <summary>
/// A kind of project added by the recipe alone (Design: DbDataWorkspace/README.md#adding-a-kind-of-project): one <see cref="IProjectKind"/> registered with the server, and no other code. It is offered with its forms' schemas, a project
/// of it starts as its template, its check finds what is wrong naming the file, its build writes its Gateway definition, and the deploy code sends that definition to a Gateway, signed.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceRecipeKindTests
{
    private const string Project = "opening";

    [Fact]
    public async Task A_kind_registered_by_the_recipe_alone_gets_its_forms_its_check_its_build_and_its_publish()
    {
        await using var server = await WorkspaceHarness.StartAsync(moreKinds: [new ChecklistKind()]);

        // offered, with the forms of its files and where it publishes
        var kinds = (await server.AsAda(HttpMethod.Get, "/api/v1/project-kinds")).Body!["kinds"]!.AsArray();
        var listed = kinds.Single(k => (string?)k!["name"] == ChecklistKind.KindName)!;
        Assert.True((bool)listed["produces"]!);
        Assert.Equal(["checklist.yaml", "steps/*.yaml"], listed["files"]!.AsArray().Select(f => (string?)f!["pattern"]));
        Assert.Equal("object", (string?)listed["schemas"]!["checklist.schema.json"]!["type"]);
        Assert.Equal("step.schema.json", (string?)listed["schemas"]!["checklist.schema.json"]!["properties"]!["first_step"]!["$ref"]);
        var route = listed["publishes"]!.AsArray().Single()!;
        Assert.Equal(("gateway", ProjectPublishRoute.DefinitionWhat, ChecklistKind.KindName), ((string?)route["product"], (string?)route["what"], (string?)route["definition"]));

        // a project of it starts as its template, and its check reads the draft
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", new JsonObject { ["id"] = Project, ["kind"] = ChecklistKind.KindName }.ToJsonString())).Response.StatusCode);
        Assert.Equal(ChecklistKind.KindName, server.Store().FindProject(Project)!.Kind);
        var draft = (string)(await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts", """{"name":"draft"}""")).Body!["id"]!;
        var root = $"/api/v1/workspaces/{Project}/drafts/{draft}/projects/{Project}";
        Assert.Equal($"name: {Project}\nitems:\n  - unlock the doors\n", (string?)(await server.AsAda(HttpMethod.Get, root + "/files/checklist.yaml")).Body!["content"]);
        Assert.True((bool)(await server.AsAda(HttpMethod.Get, root + "/check")).Body!["ok"]!);

        await server.AsAda(HttpMethod.Put, root + "/files/checklist.yaml", new JsonObject { ["content"] = "items: []\n" }.ToJsonString());
        var broken = (await server.AsAda(HttpMethod.Get, root + "/check")).Body!;
        Assert.False((bool)broken["ok"]!);
        var finding = broken["diagnostics"]!.AsArray().Single()!;
        Assert.Equal(("error", "CHECKLIST-001", "checklist.yaml", 1), ((string?)finding["severity"], (string?)finding["code"], (string?)finding["file"], (int?)finding["line"]));

        // its build writes the definition, with its files
        await server.AsAda(HttpMethod.Put, root + "/files/checklist.yaml", new JsonObject { ["content"] = $"name: {Project}\nitems:\n  - unlock the doors\n" }.ToJsonString());
        await server.AsAda(HttpMethod.Put, root + "/files/steps/lights.yaml", new JsonObject { ["content"] = "title: Lights on\n" }.ToJsonString());
        var build = (string)(await server.AsAda(HttpMethod.Post, root + "/builds")).Body!["id"]!;
        var builds = $"{root}/builds/{build}";
        string? status = null;
        for (var i = 0; i < 300 && (status = (string?)(await server.AsAda(HttpMethod.Get, builds)).Body!["build"]!["status"]) is "queued" or "running"; i++) await Task.Delay(100);
        Assert.Equal("succeeded", status);
        var contents = (await server.AsAda(HttpMethod.Get, builds + "/contents")).Body!;
        var item = BuildItem.FromJson(contents["items"]!.AsArray().Single()!.AsObject());
        Assert.Equal((ProjectPublishRoute.DefinitionWhat, "gateway"), (item.What, item.Product));
        Assert.Equal([$"artifact/definitions/{Project}/files/steps/lights.yaml", $"artifact/definitions/{Project}/manifest"], item.Files.Select(f => f.Path));

        // the deploy reads the build as the console does and sends the definition to a Gateway, its file by hash, signed by the publisher
        var folder = Directory.CreateTempSubdirectory("recipe-deploy-").FullName;
        try
        {
            var fetched = await BuildContents.FetchAsync(item, folder, async (sha, token) =>
            {
                var (response, _) = await server.Send("ada", ServerRole.Viewer, HttpMethod.Get, builds + "/files/" + sha);
                return await response.Content.ReadAsByteArrayAsync(token);
            });
            var publishes = new ProjectPublishRoute((string)route["product"]!, (string)route["what"]!, (string)route["description"]!, (string?)route["definition"]);
            var gateway = new DeployTarget("edge", "https://edge:8443", "g1", DeployProducts.Gateway);
            var link = new RecordingLink();
            var key = ConsoleSigningKey.Generate();
            var steps = new List<string>();

            var answer = await ArtifactDeploy.DeployAsync(ChecklistKind.KindName, DeployRoutes.RouteFor(ChecklistKind.KindName, [publishes], gateway), link, new DeployPublisher("console-1", DbDataKit.State.Api.DefinitionSigning.With(key)), gateway, fetched, new DeployOptions(), "Ada", steps.Add);

            var sent = JsonNode.Parse(link.Calls.Single(c => c.Method == "PUT" && c.Path == $"definitions/{ChecklistKind.KindName}/{Project}").Body!)!;
            Assert.Equal($"name: {Project}\nitems:\n  - unlock the doors\n", (string?)sent["manifest"]);
            Assert.Equal("steps/lights.yaml", (string?)sent["artifacts"]![0]!["path"]);
            Assert.Contains(link.Calls, c => c.Method == "PUT" && c.Path.StartsWith("artifacts/", StringComparison.Ordinal) && c.Body == "title: Lights on\n");
            Assert.False(string.IsNullOrEmpty((string?)sent["signature"]));
            Assert.Equal(1, (int?)answer["definitions"]![0]!["version"]);
            Assert.Contains($"Published the {ChecklistKind.KindName} {Project} to the Gateway.", steps);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>A Gateway's publish API as far as a first publish needs it: no definition and no file held yet, and version 1 for what is published. Each call is recorded.</summary>
    private sealed class RecordingLink : IDefinitionsLink
    {
        public string Name => "https://edge:8443";

        public List<(string Method, string Path, string? Body)> Calls { get; } = [];

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
        {
            Calls.Add((method.Method, path.Split('?', 2)[0], content is null ? null : await content.ReadAsStringAsync(ct)));
            if (method == HttpMethod.Put && path.StartsWith("definitions/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("""{"version":1,"created":true,"signature":"verified"}""", Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(method == HttpMethod.Put ? HttpStatusCode.Created : HttpStatusCode.NotFound);
        }
    }

    /// <summary>
    /// The kind the test adds: a checklist (<c>checklist.yaml</c>: a <c>name</c> and its <c>items</c>, and a file per step under <c>steps/</c>), shown as forms from its two schemas, checked for its name, and published as
    /// a Gateway definition of the kind <c>checklist</c> whose manifest is <c>checklist.yaml</c> and whose files are the steps.
    /// </summary>
    internal sealed class ChecklistKind : IProjectKind
    {
        public const string KindName = "checklist";

        public string Name => KindName;
        public string Title => "Checklist";
        public string Description => "A list of steps, published to a Gateway.";
        public bool Buildable => false;
        public string? GitIgnore => null;
        public bool Produces => true;

        public IReadOnlyList<ProjectPublishRoute> Publishes { get; } = [ProjectPublishRoute.GatewayDefinition(KindName, "The checklist, as a definition on a Gateway.")];

        public IReadOnlyList<ProjectFileSchema> FileSchemas { get; } = [new("checklist.yaml", "checklist.schema.json", "checklist"), new("steps/*.yaml", "step.schema.json", "step")];

        public IReadOnlyDictionary<string, string> Schemas { get; } = new Dictionary<string, string>
        {
            ["checklist.schema.json"] = """{"type":"object","required":["name"],"properties":{"name":{"type":"string","description":"The checklist's name."},"items":{"type":"array","items":{"type":"string"}},"first_step":{"$ref":"step.schema.json"}}}""",
            ["step.schema.json"] = """{"type":"object","properties":{"title":{"type":"string","description":"What the step is called."}}}""",
        };

        public IReadOnlyList<ProjectKindFile> Template(string id, string? title) => [new("checklist.yaml", Encoding.UTF8.GetBytes($"name: {id}\nitems:\n  - unlock the doors\n"))];

        public Task<IReadOnlyList<ProjectDiagnostic>> CheckAsync(string root, CancellationToken cancellationToken)
        {
            var path = Path.Combine(root, "checklist.yaml");
            IReadOnlyList<ProjectDiagnostic> found = !File.Exists(path) ? [new("error", "CHECKLIST-002", "The project has no checklist.yaml.")]
                : File.ReadAllLines(path).Any(l => l.StartsWith("name:", StringComparison.Ordinal)) ? []
                : [new("error", "CHECKLIST-001", "The checklist has no name: write `name: <the checklist's name>`.", "checklist.yaml", 1)];
            return Task.FromResult(found);
        }

        public Task<ProjectArtifact> ProduceAsync(string root, string projectId, string outputFolder, CancellationToken cancellationToken)
        {
            var steps = Path.Combine(root, "steps");
            var files = Directory.Exists(steps) ? Directory.EnumerateFiles(steps, "*.yaml").Order(StringComparer.Ordinal).Select(f => new ProjectKindFile("steps/" + Path.GetFileName(f), File.ReadAllBytes(f))).ToList() : [];
            ProjectDefinitionFolder.Write(outputFolder, projectId, File.ReadAllText(Path.Combine(root, "checklist.yaml")), files);
            return Task.FromResult(new ProjectArtifact(true, $"The checklist {projectId}, with {files.Count} step(s).", []));
        }
    }
}
