using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataWorkspace.Server;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The offline project verbs of a Build project, run by Build's engine in the Workspace's own process on a project made from the starter template: no <c>dbdatabuild</c> program is looked for, so these pass on a
/// machine that has none.
/// </summary>
public sealed class WorkspaceBuildVerbsTests : IDisposable
{
    private readonly IBuildEngine engine = new InProcessBuildEngine();
    private readonly string folder = Directory.CreateTempSubdirectory("build-verbs-").FullName;
    private readonly string root;

    public WorkspaceBuildVerbsTests()
    {
        root = Path.Combine(folder, "orders");
        var created = engine.Create("starter", root, CancellationToken.None);
        Assert.True(created.Exit == 0, created.Document);
    }

    public void Dispose()
    {
        // git keeps its object files read-only, which Windows will not delete
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    private static JsonObject Read(BuildAnswer answer, int exit = 0)
    {
        Assert.True(answer.Exit == exit, $"exit {answer.Exit}, wanted {exit}: {answer.Document}");
        return JsonNode.Parse(answer.Document)!.AsObject();
    }

    [Fact]
    public void A_new_model_is_written_and_its_definition_updated_offline()
    {
        Read(engine.CreateModel(root, "marts.revenue", "view", [], CancellationToken.None));
        Assert.True(File.Exists(Path.Combine(root, "models", "marts", "revenue.sql")));

        Read(engine.UpdateModels(root, ["models/marts/revenue.sql"], answers: null, acceptInferred: true, check: false, cache: null, CancellationToken.None));
        Read(engine.UpdateModels(root, [], answers: null, acceptInferred: false, check: true, cache: null, CancellationToken.None));
    }

    [Fact]
    public void The_project_updates_offline_and_a_check_after_it_finds_nothing()
    {
        Read(engine.UpdateProject(root, [], answers: null, acceptInferred: true, check: false, cache: null, CancellationToken.None));
        var check = Read(engine.UpdateProject(root, [], answers: null, acceptInferred: false, check: true, cache: null, CancellationToken.None));
        Assert.Equal("check", (string)check["data"]!["mode"]!);
    }

    [Fact]
    public void The_tests_are_listed_and_run_offline()
    {
        var listed = Read(engine.ListTests(root, kind: null, tags: [], CancellationToken.None));
        Assert.Contains("marts_do_not_read_mapped_models", listed.ToJsonString(), StringComparison.Ordinal);
        Read(engine.RunTests(root, [], [], kind: "metadata", limit: 5, strict: false, CancellationToken.None));
    }

    [Fact]
    public void After_a_compile_the_loads_the_semantic_models_the_refresh_plans_and_the_plans_are_shown()
    {
        Read(engine.Compile(root, CancellationToken.None));
        Assert.Contains("marts.customers", Read(engine.ShowLoads(root, CancellationToken.None)).ToJsonString(), StringComparison.Ordinal);
        Read(engine.ShowSemantic(root, [], CancellationToken.None));
        Read(engine.ShowRefresh(root, plan: null, connection: null, resolve: false, CancellationToken.None));
        Read(engine.ShowPlan(root, plan: null, connection: null, CancellationToken.None));
    }

    [Theory]
    [InlineData("dashboard", "dashboards")]
    [InlineData("report", "reports")]
    public void A_view_is_started_and_validated(string view, string directory)
    {
        Read(engine.NewView(view, root, "sales-today", "Sales today", CancellationToken.None));
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(root, directory), "sales-today.*"));
        Read(engine.ValidateViews(view, root, [], CancellationToken.None));
    }

    [Fact]
    public void The_sample_data_is_written_into_the_drafts_scratch_folder_and_goes_with_the_draft()
    {
        LibGit2Sharp.Repository.Init(root);
        DbDataKit.Config.Git.GitWorkspaceOperations.Commit(root, "first", new DbDataKit.Config.Git.GitAuthor("t", "t@x"));
        var workspaces = new DbDataKit.Authoring.Workspaces(Path.Combine(folder, "server"), TimeProvider.System);
        var draft = workspaces.Create("orders", root, "ada", "Ada", "samples");
        var draftRoot = workspaces.RootOf(draft);
        var scratch = workspaces.ScratchOf(draft);

        Read(engine.Seed(draftRoot, scratch, seed: 7, scale: 20, CancellationToken.None));
        Assert.True(File.Exists(Path.Combine(scratch, IBuildEngine.SampleDataFile)));
        Assert.False(Path.GetFullPath(scratch).StartsWith(Path.GetFullPath(draftRoot) + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        Assert.Empty(Directory.EnumerateFiles(draftRoot, "*.duckdb", SearchOption.AllDirectories));

        workspaces.Abandon(draft, root);
        Assert.False(Directory.Exists(scratch));
        Assert.False(Directory.Exists(draftRoot));
    }
}
