using System.Text.Json.Nodes;
using DbDataKit.Authoring;
using DbDataKit.Web.Trust;

namespace DbDataKit.Deploy.Tests;

public sealed class ArtifactDeployTests : IDisposable
{
    private const string Manifest = """
        schema: package/1
        name: sales
        launch: { kind: assembly, assembly: bin/Sales.dll }
        built_against: { dotnet: "10.0", jobs: "1", protocol: dbdatakit.runner.v1 }
        tasks:
          - name: setup
            entry: { type: Sales.Setup }
            triggers:
              - manual: true
        """;

    private static readonly DeployTarget Runner = new("jobs", "https://runner:8495", "r1", DeployProducts.Runner);
    private static readonly DeployTarget Gateway = new("edge", "https://edge:8443", "g1", DeployProducts.Gateway);
    private static readonly ConsoleSigningKey Key = ConsoleSigningKey.Generate();

    private static readonly DeployPublisher Publisher = new("console-1", DbDataKit.State.Api.DefinitionSigning.With(Key));

    private readonly string folder = Directory.CreateTempSubdirectory("deploy-artifact-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public async Task A_package_is_bound_then_staged_and_only_the_files_the_runner_lacks_are_sent()
    {
        File.WriteAllText(Path.Combine(folder, "package.yaml"), Manifest);
        Directory.CreateDirectory(Path.Combine(folder, "files", "bin"));
        File.WriteAllText(Path.Combine(folder, "files", "bin", "Sales.dll"), "not really an assembly");
        using var link = new FakeLink(Runner.Url)
        {
            Answer = (method, path, _) => (method, FakeLink.PathOf(path)) switch
            {
                ("PUT", "bindings/dev/integration/sales") => (200, new JsonObject { ["bindings"] = new JsonArray(new JsonObject { ["slot"] = "source", ["bound_to"] = "erp" }) }),
                ("HEAD", _) => null,
                ("PUT", var p) when p.StartsWith("artifacts/", StringComparison.Ordinal) => (201, new JsonObject()),
                ("PUT", "definitions/integration/sales") => (200, new JsonObject { ["version"] = 3, ["changed"] = true, ["mode"] = "stage", ["signature"] = "sig", ["tasks"] = new JsonArray("setup") }),
                _ => null,
            },
        };
        var steps = new List<string>();
        var options = new DeployOptions(Channel: "dev", Bind: new Dictionary<string, string> { ["source"] = "erp" }, Note: "build 3 [workspace:w/sales/main]");

        var answer = await ArtifactDeploy.DeployAsync("sync", new ProjectPublishRoute(DeployProducts.Runner, "package", "a package"), link, Publisher, Runner, folder, options, "Ada", steps.Add);

        // the version is signed as it is sent; the runner checks the key against its policy, so it is not asked about keys
        Assert.Equal(["PUT bindings/dev/integration/sales", "HEAD artifacts", "PUT artifacts", "PUT definitions/integration/sales"],
            link.Calls.Select(c => c.Method + " " + (c.Path.StartsWith("artifacts/", StringComparison.Ordinal) ? "artifacts" : c.Path)));
        var publish = JsonNode.Parse(link.Calls[^1].Body!)!;
        Assert.StartsWith($"ed25519:{Key.Fingerprint}:", (string?)publish["signature"]);
        Assert.Equal(("dev", "stage", "build 3 [workspace:w/sales/main]"), ((string?)publish["channel"], (string?)publish["mode"], (string?)publish["note"]));
        Assert.Equal(("sales", 3, "stage", 1, "jobs", "https://runner:8495"), ((string?)answer["package"], (int)answer["version"]!, (string?)answer["mode"], (int)answer["uploaded"]!, (string?)answer["target"], (string?)answer["runner"]));
        Assert.Contains("Bound source in dev.", steps);
        Assert.Equal("Staged sales on dev: version 3.", steps.Last());
    }

    [Fact]
    public async Task A_package_without_a_channel_or_a_manifest_is_refused_before_a_call()
    {
        using var link = new FakeLink(Runner.Url);

        var noChannel = await Assert.ThrowsAsync<DeployException>(() => ArtifactDeploy.PublishPackageAsync(link, Runner, folder, new DeployOptions(), "Ada", _ => { }));
        var noManifest = await Assert.ThrowsAsync<DeployException>(() => ArtifactDeploy.PublishPackageAsync(link, Runner, folder, new DeployOptions(Channel: "dev"), "Ada", _ => { }));

        Assert.Equal((400, "Name the channel of the Runner the package goes to (\"channel\")."), (noChannel.Status, noChannel.Message));
        Assert.Equal((409, "This build has no package to publish (package.yaml is not in it)."), (noManifest.Status, noManifest.Message));
        Assert.Empty(link.Calls);
    }

    [Fact]
    public async Task A_route_the_library_does_not_know_and_a_build_with_no_model_are_refused_in_words()
    {
        using var link = new FakeLink(Gateway.Url);

        var unknown = await Assert.ThrowsAsync<DeployException>(() => ArtifactDeploy.DeployAsync("notes", new ProjectPublishRoute(DeployProducts.Gateway, "zip", "a zip"), link, Publisher, Gateway, folder, new DeployOptions(), "Ada", _ => { }));
        var noModel = await Assert.ThrowsAsync<DeployException>(() => ArtifactDeploy.DeployAsync("store", new ProjectPublishRoute(DeployProducts.Gateway, "model", "models"), link, Publisher, Gateway, folder, new DeployOptions(), "Ada", _ => { }));

        Assert.Equal("A notes project publishes 'zip' to a gateway, which this server does not know how to send.", unknown.Message);
        Assert.Equal((409, "This build has no model to publish."), (noModel.Status, noModel.Message));
        Assert.Empty(link.Calls);
    }

    [Fact]
    public async Task A_gateway_that_cannot_be_reached_while_models_are_sent_is_a_502()
    {
        Directory.CreateDirectory(Path.Combine(folder, "models"));
        File.WriteAllText(Path.Combine(folder, "models", "territories.yaml"), GatewayDefinitionsPublishTests.Territories("by-hand"));
        using var link = new FakeLink(Gateway.Url) { Unreachable = true };

        var refused = await Assert.ThrowsAsync<DeployException>(() => ArtifactDeploy.PublishModelsAsync(link, Publisher, Gateway, folder, new DeployOptions(), _ => { }));

        Assert.Equal((502, "https://edge:8443 could not be reached (Connection refused)."), (refused.Status, refused.Message));
    }

    [Fact]
    public async Task A_kinds_definitions_are_each_published_over_the_version_the_gateway_holds_and_a_refusal_is_in_the_gateways_words()
    {
        ProjectDefinitionFolder.Write(folder, "beta", "name: beta\n", [new ProjectKindFile("notes/one.md", "# One\n"u8.ToArray())]);
        ProjectDefinitionFolder.Write(folder, "alpha", "name: alpha\n");
        using var link = new FakeLink(Gateway.Url)
        {
            Answer = (method, path, _) => (method, FakeLink.PathOf(path)) switch
            {
                ("GET", "definitions/checklist/alpha") => (200, new JsonObject { ["latest_version"] = 3, ["channels"] = new JsonArray() }),
                ("PUT", "definitions/checklist/alpha") => (200, new JsonObject { ["version"] = 4 }),
                ("PUT", "definitions/checklist/beta") => (201, new JsonObject { ["version"] = 1, ["created"] = true }),
                ("PUT", var p) when p.StartsWith("artifacts/", StringComparison.Ordinal) => (201, new JsonObject()),
                _ => null,
            },
        };
        var route = ProjectPublishRoute.GatewayDefinition("checklist", "checklists");

        var answer = await ArtifactDeploy.DeployAsync("checklist", route, link, Publisher, Gateway, folder, new DeployOptions(), "Ada", _ => { });

        var puts = link.Calls.Where(c => c.Method == "PUT" && c.Path.StartsWith("definitions/", StringComparison.Ordinal)).ToList();
        Assert.Equal(["definitions/checklist/alpha", "definitions/checklist/beta"], puts.Select(c => c.Path));
        var alpha = JsonNode.Parse(puts[0].Body!)!;
        Assert.Equal(("name: alpha\n", 3), ((string?)alpha["manifest"], (int)alpha["expected_version"]!));
        var beta = JsonNode.Parse(puts[1].Body!)!;
        Assert.Equal(("notes/one.md", 0), ((string?)beta["artifacts"]![0]!["path"], (int)beta["expected_version"]!));
        Assert.False(string.IsNullOrEmpty((string?)beta["signature"]));
        Assert.Equal([4, 1], answer["definitions"]!.AsArray().Select(d => (int)d!["version"]!));

        link.Answer = (method, path, _) => method == "PUT" && FakeLink.PathOf(path) == "definitions/checklist/alpha" ? (400, new JsonObject { ["error"] = "The manifest names no steps." }) : null;
        var refused = await Assert.ThrowsAsync<DeployException>(() => ArtifactDeploy.DeployAsync("checklist", route, link, Publisher, Gateway, folder, new DeployOptions(), "Ada", _ => { }));
        Assert.Contains("The manifest names no steps.", refused.Message);

        var unnamed = await Assert.ThrowsAsync<DeployException>(() => ArtifactDeploy.DeployAsync("checklist", new ProjectPublishRoute(DeployProducts.Gateway, ProjectPublishRoute.DefinitionWhat, "checklists"), link, Publisher, Gateway, folder, new DeployOptions(), "Ada", _ => { }));
        Assert.Equal((409, "The checklist kind sends definitions to a gateway without saying their kind."), (unnamed.Status, unnamed.Message));
    }

    [Fact]
    public void A_definition_is_written_in_a_folder_of_its_name_and_a_path_that_leaves_it_is_refused()
    {
        ProjectDefinitionFolder.Write(folder, "orders", "kind: x\n", [new ProjectKindFile("a/b.txt", "b"u8.ToArray())]);

        Assert.Equal("kind: x\n", File.ReadAllText(Path.Combine(folder, "definitions", "orders", "manifest")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(folder, "definitions", "orders", "files", "a", "b.txt")));
        Assert.Throws<ArgumentException>(() => ProjectDefinitionFolder.Write(folder, "../out", "x"));
        Assert.Throws<ArgumentException>(() => ProjectDefinitionFolder.Write(folder, "orders", "x", [new ProjectKindFile("../escape.txt", [])]));
    }
}
