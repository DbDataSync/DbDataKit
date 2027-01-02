using DbDataKit.Authoring.Server;

namespace DbDataKit.Authoring.Tests;

/// <summary>A Build model's reference to a replication mapping is resolved in the draft that holds it: the workspace file names the Sync project and its folder, and the Sync project's files describe the table.</summary>
public sealed class WorkspaceReplicationsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ws-replications-").FullName;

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

    private void Workspace()
    {
        Write("workspace.yaml", "schema: workspace/1\nprojects:\n  erp-sync: {kind: sync, path: sync/erp}\n  dw: {kind: build, path: dw}\n");
        foreach (var file in new SyncProjectKind().Template("erp-sync", null)) Write("sync/erp/" + file.Path, System.Text.Encoding.UTF8.GetString(file.Content));
        Directory.CreateDirectory(Path.Combine(_root, "dw", "models"));
    }

    [Fact]
    public void A_mapping_of_a_sync_project_is_the_table_its_target_writes_with_the_columns_of_its_cache()
    {
        Workspace();
        Assert.Equal(_root, WorkspaceReplications.WorkspaceRootOf(Path.Combine(_root, "dw")));
        var (target, problem) = WorkspaceReplications.Find(_root, "erp-sync", "orders", "orders");
        Assert.Null(problem);
        Assert.Equal(("erp-sync", "erp-sync", "public", "orders", "postgres"), (target!.Project, target.Package, target.Schema, target.Table, target.Engine));
        Assert.Equal(["target_db"], target.Slots);                          // the slot the connection target-db becomes
        Assert.Equal(["id"], target.Columns.Select(c => c.Name));
        Assert.False(target.Columns[0].Nullable);
        Assert.Equal(["id"], target.Key);
        Assert.False(target.Continuous);                                    // the template's replication is periodic, so a refresh runs its mapping

        var task = Path.Combine(_root, "sync/erp/config/replications/orders/task.yaml");
        File.WriteAllText(task, File.ReadAllText(task).Replace("mode: Periodic", "mode: Continuous", StringComparison.Ordinal));
        Assert.True(WorkspaceReplications.Find(_root, "erp-sync", "orders", "orders").Target!.Continuous);
    }

    [Theory]
    [InlineData("dw", "orders", "orders", "`dw` is a build project")]
    [InlineData("nowhere", "orders", "orders", "no project `nowhere`")]
    [InlineData("erp-sync", "crm", "orders", "no replication `crm`")]
    [InlineData("erp-sync", "orders", "lines", "no mapping `lines`")]
    public void A_reference_the_workspace_cannot_resolve_says_why(string project, string replication, string mapping, string says)
    {
        Workspace();
        var (target, problem) = WorkspaceReplications.Find(_root, project, replication, mapping);
        Assert.Null(target);
        Assert.Contains(says, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_mapping_with_no_cached_columns_says_to_run_the_describe()
    {
        Workspace();
        var path = Path.Combine(_root, "sync/erp/config/replications/orders/table-mappings/orders.yaml");
        var text = File.ReadAllText(path);
        text = text[..text.IndexOf("sourceColumns:", StringComparison.Ordinal)] + "sourceColumns: []\ntargetColumns: []\nrelationshipColumns: {}\n";
        File.WriteAllText(path, text);
        var (target, problem) = WorkspaceReplications.Find(_root, "erp-sync", "orders", "orders");
        Assert.Null(target);
        Assert.Contains("has no cached columns", problem, StringComparison.Ordinal);
        Assert.Contains("describe", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_outside_a_workspace_has_no_workspace_root()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        Directory.CreateDirectory(Path.Combine(_root, "dw"));
        Assert.Null(WorkspaceReplications.WorkspaceRootOf(Path.Combine(_root, "dw")));
    }
}
