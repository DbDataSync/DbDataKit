using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataKit.Build.Models;
using DbDataWorkspace.Server;

namespace DbDataWorkspace.Tests;

/// <summary>
/// A Build model that names a replication mapping of a Sync project in the same workspace: the Workspace's check resolves it through <c>workspace.yaml</c>, the model has the mapping's columns, the package
/// records the reference in <c>rendered/replications.json</c>, and a mapping that does not exist fails the check naming the model file.
/// </summary>
public sealed class WorkspaceReplicationReferenceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ws-replication-ref-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* a temporary folder; the next clean-up of the temp area removes it */ }
    }

    private void Write(string path, string text)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    [Fact]
    public void The_check_resolves_the_mapping_in_the_workspace_and_the_package_records_it()
    {
        var engine = new InProcessBuildEngine();
        Write("workspace.yaml", "schema: workspace/1\nprojects:\n  erp-sync: {kind: sync, path: sync/erp}\n  dw: {kind: build, path: dw}\n");
        foreach (var file in new SyncProjectKind().Template("erp-sync", null)) Write("sync/erp/" + file.Path, System.Text.Encoding.UTF8.GetString(file.Content));
        var build = Path.Combine(_root, "dw");
        Assert.Equal(0, engine.Create("starter", build, CancellationToken.None).Exit);
        var connection = Path.GetFileNameWithoutExtension(Directory.EnumerateFiles(Path.Combine(build, "connections"), "*.yaml").Order(StringComparer.Ordinal).First());
        Write("dw/models/public/orders.yml", $"replication: erp-sync/orders/orders\nconnections: [{connection}]\n");

        var checkedAnswer = engine.Check(build, CancellationToken.None);
        Assert.True(checkedAnswer.Exit == 0, checkedAnswer.Document);
        var model = JsonNode.Parse(checkedAnswer.Document)!["data"]!["models"]!.AsArray().Single(m => (string?)m!["name"] == "public.orders")!;
        Assert.Equal(["id"], model["columns"]!.AsArray().Select(c => (string)c!["name"]!));
        Assert.Equal("mapped", (string?)model["kind"]);

        var compiled = engine.Compile(build, CancellationToken.None);                // the package holds the compiled plans, as a publish from the Workspace does
        Assert.True(compiled.Exit == 0, compiled.Document);
        var package = Path.Combine(_root, "package");
        var packaged = engine.PackageForRunner(build, package, "dw", CancellationToken.None);
        Assert.True(packaged.Exit == 0, packaged.Document);
        var recorded = RecordedReplications.Parse(File.ReadAllText(Path.Combine(package, "files", RecordedReplications.Path)));
        var reference = Assert.Single(recorded.Mappings);
        Assert.Equal(("erp-sync/orders/orders", "erp-sync", "orders", "orders", "public", "orders"), (reference.Reference, reference.Package, reference.Replication, reference.Mapping, reference.Schema, reference.Table));
        Assert.Equal(["target_db"], reference.TargetSlots);
        Assert.Equal(["id"], reference.Columns.Select(c => c.Name));

        Write("dw/models/public/orders.yml", $"replication: erp-sync/orders/lines\nconnections: [{connection}]\n");
        var failed = engine.Check(build, CancellationToken.None);
        Assert.NotEqual(0, failed.Exit);
        Assert.Contains("models/public/orders.yml", failed.Document, StringComparison.Ordinal);
        Assert.Contains("has no mapping `lines`", failed.Document, StringComparison.Ordinal);
    }
}
