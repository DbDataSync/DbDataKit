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

    // the starter's mapped model raw.payments as the catalog cache describes its table on `sqlserver`, with a column the committed file lacks
    private const string CacheWithACurrency = """
        schema: catalog-cache/2
        generated_at: 2026-12-01T10:00:00Z
        connections:
          sqlserver:
            engine: sqlserver
            read: {server: runners-eu, product: runner, channel: dev, at: 2026-12-01T10:00:00Z}
            databases: []
            tables:
              - schema: raw
                name: payments
                kind: table
                columns:
                  - {name: id, type: int, nullable: false, key: true}
                  - {name: order_id, type: int, nullable: false}
                  - {name: payment_method, type: 'nvarchar(20)', nullable: false}
                  - {name: amount_cents, type: int, nullable: false}
                  - {name: currency, type: 'nchar(3)', nullable: false}
        """;

    [Fact]
    public void The_project_update_finds_a_mapped_model_that_differs_from_its_table_in_the_catalog_cache_and_writes_it()
    {
        var cache = Path.Combine(root, "catalog-cache.yaml");
        File.WriteAllText(cache, CacheWithACurrency);
        var before = File.ReadAllText(Path.Combine(root, "models", "raw", "payments.yml"));

        // the check reads the cache, not the connection: the project has no login for `sqlserver`, and its one connection is said to be the cache
        var check = Read(engine.UpdateProject(root, ["raw.payments"], answers: null, acceptInferred: false, check: true, cache, CancellationToken.None), exit: 1);
        var data = check["data"]!;
        var connection = data["connections"]!.AsArray().Single()!;
        Assert.Equal("sqlserver", (string)connection["connection"]!);
        Assert.Equal("cache", (string)connection["status"]!);
        var payments = data["mapped_models"]!.AsArray().Single(m => (string)m!["name"]! == "raw.payments")!;
        Assert.Equal("changed", (string)payments["status"]!);
        Assert.Contains(payments["changes"]!.AsArray(), c => (string?)c!["column"] == "currency");
        Assert.Equal(before, File.ReadAllText(Path.Combine(root, "models", "raw", "payments.yml")));

        // without --check the file takes the column, and `project model update` on it then finds nothing more
        Read(engine.UpdateProject(root, ["raw.payments"], answers: null, acceptInferred: true, check: false, cache, CancellationToken.None));
        Assert.Contains("currency", File.ReadAllText(Path.Combine(root, "models", "raw", "payments.yml")), StringComparison.Ordinal);
        var again = Read(engine.UpdateModels(root, ["models/raw/payments.yml"], answers: null, acceptInferred: false, check: true, cache, CancellationToken.None));
        Assert.Equal("unchanged", (string)again["data"]!["mapped_models"]!.AsArray().Single(m => (string)m!["name"]! == "raw.payments")!["status"]!);
    }

    [Fact]
    public void A_mapped_model_whose_connection_the_cache_does_not_hold_is_said_to_be_skipped()
    {
        var cache = Path.Combine(root, "catalog-cache.yaml");
        File.WriteAllText(cache, CacheWithACurrency.Replace("  sqlserver:", "  other:", StringComparison.Ordinal));
        var check = Read(engine.UpdateProject(root, ["raw.payments"], answers: null, acceptInferred: false, check: true, cache, CancellationToken.None));
        var payments = check["data"]!["mapped_models"]!.AsArray().Single(m => (string)m!["name"]! == "raw.payments")!;
        Assert.Equal("skipped", (string)payments["status"]!);
        Assert.Contains("no entry for the connection `sqlserver`", (string)payments["reason"]!, StringComparison.Ordinal);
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
