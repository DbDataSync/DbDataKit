using DbDataKit.Testing.State;
namespace DbDataKit.State.Tests;

/// <summary>The record of each deploy of a build the control service made (<see cref="DeployStore"/>), found by Workspace server, workspace, project, draft and build.</summary>
public sealed class DeployStoreTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();

    public void Dispose() => _engines.Dispose();

    private DeployStore Open(string engine) => new(_engines.Create(engine).Open([DeploysModule.Module], StateScope.Install));

    private static DeployRecord Record(string draft, string build, DateTimeOffset at, string outcome = "ok", string? error = null, string workspace = "sales", string project = "orders") =>
        new(DeployStore.NewId(), "ws-1", workspace, project, draft, build, "package", "sync", "runner-1", "jobs", "runner", "package", "orders-set", "dev", outcome == "ok" ? 2 : null, "stage", "verified", "abcd1234abcd1234",
            """{"schema":"build-record/1"}""", "ada", at, outcome, error, outcome == "ok" ? """{"version":2}""" : null);

    [Fact]
    public void The_module_follows_the_conventions() => Assert.Empty(StateConventions.Violations(DeploysModule.Module));

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_deploy_is_kept_as_it_was_and_the_list_narrows_by_workspace_project_draft_and_build_newest_first(string engine)
    {
        var store = Open(engine);
        var at = new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);
        var first = store.Add(Record("main", "b1", at));
        store.Add(Record("main", "b2", at.AddMinutes(1), "refused", "The runner refused the package."));
        store.Add(Record("other", "b3", at.AddMinutes(2)));
        store.Add(Record("main", "b1", at.AddMinutes(3)) with { WorkspaceServer = "ws-2" });
        store.Add(Record("main", "b4", at.AddMinutes(4), workspace: "finance"));          // a project of the same name in another workspace
        store.Add(Record("main", "b5", at.AddMinutes(5), project: "portal"));             // another project of the same workspace

        Assert.Equal(first, store.Get(first.Id));
        Assert.Equal(("sales", "orders", "main"), (first.Workspace, first.Project, first.Draft));
        Assert.Equal(["b5", "b4", "b3", "b2", "b1"], store.List("ws-1").Select(d => d.Build));
        Assert.Equal(["b2", "b1"], store.List("ws-1", "sales", "orders", "main").Select(d => d.Build));
        Assert.Equal(["b5", "b2", "b1"], store.List("ws-1", "sales", draft: "main").Select(d => d.Build));    // the draft's every project
        var refused = Assert.Single(store.List("ws-1", "sales", "orders", "main", "b2"));
        Assert.Equal(("refused", "The runner refused the package.", null, null), (refused.Outcome, refused.Error, refused.Version, refused.Answer));
        Assert.Empty(store.List("ws-1", "sales", "billing"));
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_deploy_kept_before_the_draft_had_a_column_of_its_own_names_its_draft_and_its_workspace_after_the_upgrade(string engine)
    {
        // the module's first version kept the draft in workspace, and the project's name, then also its workspace's, in project
        var location = _engines.Create(engine);
        var first = new StateModule(DeploysModule.Name, StateScopeKind.Install, [DeploysModule.Module.Migrations[0]]);
        var old = location.Open([first], StateScope.Install);
        using (var connection = old.OpenConnection())
        {
            using var insert = old.Command(DeploysModule.Name, connection,
                "INSERT INTO {table:deploy} (id, workspace_server, project, workspace, build_id, item_id, project_kind, target, target_name, product, route, build_record, deployed_by, deployed_at, outcome) " +
                "VALUES ('d1', 'ws-1', 'orders', 'ada-fix', 'b1', 'package', 'sync', 'runner-1', 'jobs', 'runner', 'package', '{}', 'ada', $at, 'ok');");
            insert.Bind(old, "at", new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero));
            insert.ExecuteNonQuery();
        }

        var store = new DeployStore(location.Open([DeploysModule.Module], StateScope.Install));
        var kept = store.Get("d1")!;
        Assert.Equal(("orders", "orders", "ada-fix"), (kept.Workspace, kept.Project, kept.Draft));
        Assert.Equal(["b1"], store.List("ws-1", "orders", "orders", "ada-fix").Select(d => d.Build));
    }
}
