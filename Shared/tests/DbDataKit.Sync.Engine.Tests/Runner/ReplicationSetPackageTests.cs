using DbDataKit.Lineage;
using System.Security.Cryptography;
using DbDataKit.Config.Git;
using DbDataKit.Runner;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Engine.Runner;
using Xunit;
using EngineNames = DbDataKit.Dialect.EngineNames;
using DbDataKit.Sync.Packaging;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>Plan 28c E08: a Sync repository made into a definition package: one task per enabled replication, the schedule, the slots, the checkpoint, the files, and the problems found before anything is sent.</summary>
public sealed class ReplicationSetPackageTests : IDisposable
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-e08-").FullName;
    private readonly ConfigRepository _config;

    public ReplicationSetPackageTests()
    {
        _config = new ConfigRepository(Path.Combine(_root, "config"), new GitCommitService(_root), SecretStore.ForProviders([new InMemorySecretProvider()]));
        _config.SaveConnection(new ConnectionInput { Name = "crm-src", DriverType = DriverIds.MsSql, Host = "src", Database = "App", AuthMode = AuthMode.SqlAuth, UserId = "u", Password = "super-secret-pw" }, Author);
        _config.SaveConnection(new ConnectionInput { Name = "dwh", DriverType = DriverIds.Postgres, Host = "dw", Database = "dw", AuthMode = AuthMode.SqlAuth, UserId = "u", Password = "other-secret-pw" }, Author);
        Replication("orders", ScheduleMode.Periodic, cron: "*/15 * * * *");
        Replication("customers", ScheduleMode.Periodic, cron: "0 2 * * *");
        Replication("events", ScheduleMode.Continuous, frequency: 30);
    }

    public void Dispose() => GitTempDirectory.DeleteRecursively(_root);

    private void Replication(string name, ScheduleMode mode, string? cron = null, int? frequency = null, bool cached = true, bool enabled = true, bool targetCached = true,
        string reader = "MsSqlChangeTracking", List<HookConfig>? sourceHooks = null, Dictionary<string, string>? readerOptions = null)
    {
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = name,
            Enabled = enabled,
            Scheduling = new SchedulingConfig { Mode = mode, CronExpression = cron, FrequencySeconds = frequency, IdleTimeoutSeconds = frequency is null ? null : frequency * 4 },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = reader, Options = readerOptions ?? [] },
                Cache = new CacheConfig { Kind = "MsSqlStagingTable" },
                Writer = new WriterConfig { Kind = "PostgresMerge" },
            },
        }, Author);
        for (var i = 1; i <= 2; i++)
            _config.SaveTableMapping(name, new TableMappingConfig
            {
                Name = $"t{i}",
                Sources = [new SourceTableSpec { ConnectionName = "crm-src", Schema = "dbo", Table = $"T{i}" }],
                Targets = [new TableSpec { ConnectionName = "dwh", Schema = "public", Table = $"t{i}" }],
                SourceColumns = cached ? [new CachedColumn("id", "bigint", false, true, false, 1)] : [],
                TargetColumns = cached && targetCached ? [new CachedColumn("id", "bigint", false, true, false, 1)] : [],
                Hooks = sourceHooks is null ? [] : new() { [HookPoints.BeforeStage] = sourceHooks },
            }, Author);
    }

    private string Library()
    {
        var dir = Path.Combine(_root, "libraries", "npgsql");
        Directory.CreateDirectory(Path.Combine(dir, "lib"));
        File.WriteAllText(Path.Combine(dir, "library.csx"), "#r \"nuget: Npgsql, 9.0.3\"\n");
        File.WriteAllText(Path.Combine(dir, "library.lock"), "{}\n");
        File.WriteAllText(Path.Combine(dir, "lib", "Npgsql.dll"), "not part of the package");
        return dir;
    }

    private BuiltReplicationSet Build(out List<string> problems, string package = "sales")
    {
        problems = [];
        return ReplicationSetPackage.Build(_root, package, "2026.11.x", problems)!;
    }

    private void Mapping(string replication, string name, TableMappingConfig mapping) => _config.SaveTableMapping(replication, mapping, Author);

    private static TableMappingConfig Orders(string name, string target) => new()
    {
        Name = name,
        Sources = [new SourceTableSpec { ConnectionName = "crm-src", Schema = "dbo", Table = "Orders" }],
        Targets = [new TableSpec { ConnectionName = "dwh", Schema = "public", Table = target }],
        SourceColumns =
        [
            new CachedColumn("Id", "bigint", false, true, false, 1), new CachedColumn("Name", "nvarchar(50)", true, false, false),
            new CachedColumn("PlacedAt", "datetime2(3)", false, false, false), new CachedColumn("CustomerId", "int", false, false, false),
        ],
    };

    private void OnlyOrders()
    {
        OnlyReplications("BatchReload");
        foreach (var name in new[] { "customers", "events" }) Replication(name, ScheduleMode.Periodic, cron: "0 4 * * *", enabled: false);
    }

    private (DbDataKit.Lineage.LineageGraph Graph, IReadOnlyList<DbDataKit.Lineage.PackageNode> Nodes) Lineage()
    {
        var built = Build(out var problems);
        Assert.Empty(problems);
        return DbDataKit.Lineage.PackageLineage.ReadDocument(built.Lineage!, "lineage/design.json");
    }

    [Fact]
    public void Each_mapping_is_a_node_that_holds_its_table_edges_with_slot_ids_and_the_target_engines_types()
    {
        OnlyOrders();
        var listed = Orders("t1", "orders");
        listed.ColumnMappings = [new ColumnMapping { SourceColumn = "Id", TargetColumn = "order_id" }, new ColumnMapping { SourceColumn = "Name", TargetColumn = "order_name" }, new ColumnMapping { SourceColumn = "PlacedAt", TargetColumn = "placed_at", TargetType = "timestamptz" }];
        Mapping("orders", "t1", listed);
        Mapping("orders", "t2", Orders("t2", "orders_copy"));

        var (graph, nodes) = Lineage();

        Assert.Equal(["orders/t1", "orders/t2"], nodes.Select(n => n.Key.Name).Order(StringComparer.Ordinal));
        Assert.All(nodes, n => Assert.Equal(("sales", NodeKinds.SyncMapping, "orders"), (n.Key.Project, n.Key.Kind, n.Reports.Job)));
        var first = nodes.Single(n => n.Key.Name == "orders/t1");
        var read = Assert.Single(first.Reads);
        Assert.Equal("sqlserver://@crm_src/dbo.Orders", read.Table);
        Assert.Equal(["Id", "Name", "PlacedAt"], read.Columns);
        var write = Assert.Single(first.Writes);
        Assert.Equal("postgres://@dwh/public.orders", write.Table);
        Assert.Equal([("order_id", "bigint"), ("order_name", "varchar(50)"), ("placed_at", "timestamptz")], write.Columns.Select(c => (c.Name, c.Type)));
        Assert.Equal(["order_id"], write.Key);
        // with no column list, every cached source column is copied under its own name
        var second = nodes.Single(n => n.Key.Name == "orders/t2");
        Assert.Equal(["Id", "Name", "PlacedAt", "CustomerId"], Assert.Single(second.Reads).Columns);
        Assert.Equal(["bigint", "varchar(50)", "timestamp(3)", "integer"], Assert.Single(second.Writes).Columns.Select(c => c.Type));

        var tableEdges = graph.Edges.Where(e => e.Granularity == DbDataKit.Lineage.Granularity.Table).ToList();
        Assert.Equal(2, tableEdges.Count);
        Assert.All(tableEdges, e =>
        {
            var node = nodes.Single(n => n.Key.Reference == e.Node);
            Assert.Contains(node.Reads, r => r.Table == e.From);
            Assert.Contains(node.Writes, w => w.Table == e.To);
        });
        Assert.All(graph.Nodes, n => Assert.NotNull(DbDataKit.Lineage.PackageLineage.SlotOf(n.Id)));
        Assert.All(graph.Edges, e => Assert.Equal(e.Detail?.StartsWith("orders/", StringComparison.Ordinal) == true ? "sales/sync-mapping:" + e.Detail : e.Node, e.Node));
    }

    [Fact]
    public void A_mapping_of_two_sources_is_one_node_that_reads_each_source_and_writes_the_source_column_first_in_the_key()
    {
        OnlyOrders();
        _config.SaveConnection(new ConnectionInput { Name = "shop-west", DriverType = DriverIds.MsSql, Host = "west", Database = "Pos", AuthMode = AuthMode.SqlAuth, UserId = "u", Password = "west-secret-pw" }, Author);
        var fanIn = Orders("t1", "orders");
        // each source database names its table its own way
        fanIn.Sources = [new SourceTableSpec { Name = "east", ConnectionName = "crm-src", Schema = "dbo", Table = "Orders" }, new SourceTableSpec { Name = "west", ConnectionName = "shop-west", Schema = "pos", Table = "OrdersW" }];
        fanIn.SourceColumn = new SourceColumnConfig { Name = "store_id", Type = "varchar(10)" };
        fanIn.ColumnMappings = [new ColumnMapping { SourceColumn = "Id", TargetColumn = "order_id" }, new ColumnMapping { SourceColumn = "Name", TargetColumn = "order_name" }];
        Mapping("orders", "t1", fanIn);
        Mapping("orders", "t2", Orders("t2", "orders_copy"));

        var (graph, nodes) = Lineage();

        var node = nodes.Single(n => n.Key.Name == "orders/t1");
        Assert.Equal("sales/sync-mapping:orders/t1", node.Key.Reference);
        Assert.Equal(["sqlserver://@crm_src/dbo.Orders", "sqlserver://@shop_west/pos.OrdersW"], node.Reads.Select(r => r.Table).Order(StringComparer.Ordinal));
        Assert.All(node.Reads, r => Assert.Equal(["Id", "Name"], r.Columns));
        var write = Assert.Single(node.Writes);
        Assert.Equal([("store_id", "varchar(10)"), ("order_id", "bigint"), ("order_name", "varchar(50)")], write.Columns.Select(c => (c.Name, c.Type)));
        Assert.Equal(["store_id", "order_id"], write.Key);
        foreach (var read in node.Reads)
            Assert.Contains(graph.Edges, e => e.From == read.Table && e.To == write.Table && e.Node == node.Key.Reference);
    }

    [Fact]
    public void A_joined_table_is_read_by_the_node_and_a_table_id_names_no_database_until_its_slot_is_bound()
    {
        OnlyOrders();
        var joined = Orders("t1", "orders");
        joined.Relationships = [new RelationshipConfig { Name = "customer", Schema = "dbo", Table = "Customers", JoinKeys = [new RelationshipJoinKey { LocalColumn = "CustomerId", ForeignColumn = "CustomerId" }] }];
        joined.RelationshipColumns = new() { ["customer"] = [new CachedColumn("CustomerId", "int", false, true, false, 1), new CachedColumn("Region", "nvarchar(10)", true, false, false)] };
        joined.ColumnMappings = [new ColumnMapping { SourceColumn = "Id", TargetColumn = "id" }, new ColumnMapping { SourceColumn = "Region", TargetColumn = "region", Relationship = "customer" }];
        joined.Targets = [new TableSpec { ConnectionName = "dwh", Schema = "public", Table = "orders" }];
        Mapping("orders", "t1", joined);
        Mapping("orders", "t2", Orders("t2", "orders_copy"));

        var (graph, nodes) = Lineage();

        var node = nodes.Single(n => n.Key.Name == "orders/t1");
        Assert.Equal(["sqlserver://@crm_src/dbo.Customers", "sqlserver://@crm_src/dbo.Orders"], node.Reads.Select(r => r.Table).Order(StringComparer.Ordinal));
        Assert.Equal(["Region", "CustomerId"], node.Reads.Single(r => r.Table.EndsWith("Customers", StringComparison.Ordinal)).Columns);
        Assert.Equal(["Id", "CustomerId"], node.Reads.Single(r => r.Table.EndsWith("dbo.Orders", StringComparison.Ordinal)).Columns);
        var write = Assert.Single(node.Writes);
        Assert.Equal("postgres://@dwh/public.orders", write.Table);
        Assert.Equal([("id", "bigint"), ("region", "varchar(10)")], write.Columns.Select(c => (c.Name, c.Type)));
        Assert.All(graph.Edges.Where(e => e.Node == node.Key.Reference && e.Granularity == DbDataKit.Lineage.Granularity.Table), e => Assert.Contains(node.Reads, r => r.Table == e.From));
        Assert.Contains(graph.Edges, e => e.From == "sqlserver://@crm_src/dbo.Customers#Region" && e.To == "postgres://@dwh/public.orders#region");

        var bound = new DbDataKit.Connections.ConnectionDefinition { Name = "wh", Engine = EngineNames.Postgres, Address = new DbDataKit.Connections.AddressSpec { Host = "pg", Database = "dw_test" } };
        var resolved = DbDataKit.Lineage.PackageLineage.Resolve(graph, slot => slot == "dwh" ? bound : null, []);
        Assert.NotNull(resolved.Node("postgres://pg/dw_test.public.orders"));
        Assert.NotNull(resolved.Node("postgres://pg/dw_test.public.orders_copy"));
    }

    [Fact]
    public void A_script_or_driver_with_a_using_of_an_old_namespace_is_refused_naming_the_new_one()
    {
        var scripts = Path.Combine(_root, "config", "scripts");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "upper.csx"), "using System;\nusing DbDataSync.Scripting.Abstractions;\n\nnew Upper()\n");
        var driver = Path.Combine(_root, "drivers", "acme");
        Directory.CreateDirectory(driver);
        File.WriteAllText(Path.Combine(driver, "driver.csx"), "using DbDataSync.Drivers.Abstractions;\nnew AcmeDriver()\n");

        var problems = new List<string>();
        Assert.Null(ReplicationSetPackage.Build(_root, "sales", "2026.11.x", problems));

        Assert.Contains(problems, p => p.EndsWith("upper.csx: line 2: `using DbDataSync.Scripting.Abstractions;` names a namespace that is now `DbDataKit.Sync.Scripting.Abstractions`; change the using.", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("driver.csx: line 1:", StringComparison.Ordinal) && p.Contains("`DbDataKit.Sync.Drivers.Abstractions`", StringComparison.Ordinal));
    }

    [Fact]
    public void ThreeReplicationsMakeThreeTasksWithTheirScheduleSlotsAndInputs_AndTheManifestRoundTrips()
    {
        var built = Build(out var problems);

        Assert.Empty(problems);
        Assert.Equal(["customers", "events", "orders", ReplicationSetPackage.ProvisionTask, ReplicationSetPackage.PreflightTask, PreviewTasks.Preview, PreviewTasks.TryStrategy, SetCatalogSteps.Discover, SetCatalogSteps.Describe, ReplicationSetPackage.LibraryValidateTask, ReplicationSetPackage.TrialTask], built.Manifest.Tasks.Select(t => t.Name));
        var drains = built.Manifest.Tasks.Where(t => t.Name is not (ReplicationSetPackage.ProvisionTask or ReplicationSetPackage.PreflightTask or PreviewTasks.Preview or PreviewTasks.TryStrategy or SetCatalogSteps.Discover or SetCatalogSteps.Describe or ReplicationSetPackage.LibraryValidateTask or ReplicationSetPackage.TrialTask)).ToList();
        var orders = built.Manifest.Tasks.Single(t => t.Name == "orders");
        Assert.Equal("*/15 * * * *", orders.Schedule.Cron);
        Assert.Equal(TimeSpan.FromSeconds(30), built.Manifest.Tasks.Single(t => t.Name == "events").Schedule.Every);
        Assert.Equal(["crm_src", "dwh"], orders.Connections.Select(c => c.Name));
        Assert.Equal([EngineNames.SqlServer, EngineNames.Postgres], orders.Connections.Select(c => c.Kind));     // the engine ids the runner's connections have
        Assert.All(orders.Connections, c => Assert.Null(c.Env));     // the tasks ask the Runner for each slot; no login is put in their environment
        Assert.Equal("orders", orders.Inputs.Single(i => i.Name == "replication").Default);
        Assert.Equal(ReplicationSetPackage.RepoDir, orders.Inputs.Single(i => i.Name == "repo_dir").Default);
        // a run limited to named mappings waits for a periodic drain, and is not queued behind a continuous one, which does not end on its own
        Assert.True(orders.Inputs.Single(i => i.Name == "mappings").WaitForRunning);
        Assert.False(built.Manifest.Tasks.Single(t => t.Name == "events").Inputs.Single(i => i.Name == "mappings").WaitForRunning);
        Assert.Contains("wait_for_running: true", built.ManifestText, StringComparison.Ordinal);
        // plan 28c E12g: a killed drain is run again by the retry chain, so a periodic bulk load does not wait for its next cron time; it survives the manifest's text
        Assert.All(drains, t => Assert.Equal((ReplicationSetPackage.DrainAttempts, ReplicationSetPackage.DrainBackoff, ReplicationSetPackage.DrainMaxBackoff), (t.Limits.Attempts, t.Limits.Backoff, t.Limits.MaxBackoff)));
        Assert.Contains("attempts: 3", built.ManifestText);
        Assert.Null(orders.Limits.Concurrency);   // plan 28c E12e: a package-wide limit would serialize the replications of the set, and a continuous drain would starve the others
        Assert.Equal((ReplicationSetPackage.RuntimeName, "2026.11.x"), (built.Manifest.Launch.Runtime!.Name, built.Manifest.Launch.Runtime.Range));

        // the checkpoint of the drain is declared, once per task, as the engine keeps it
        Assert.Contains("watermark", built.ManifestText);
        Assert.All(drains, t => Assert.NotEqual(DbDataKit.State.ProgressDeclaration.Empty, t.Progress));

        // plan 28c E21: the set's database setup is one manual-only task over every connection of the set, never scheduled, never retried
        var provision = built.Manifest.Tasks.Single(t => t.Name == ReplicationSetPackage.ProvisionTask);
        Assert.Null(provision.Schedule.Cron);
        Assert.Null(provision.Schedule.Every);
        Assert.Equal(1, provision.Limits.Attempts);
        Assert.Equal(drains.SelectMany(t => t.Connections).Select(c => c.Name).Distinct().Order(StringComparer.Ordinal), provision.Connections.Select(c => c.Name));
        Assert.Equal(["replication", "mapping", "action", "steps", "repo_dir"], provision.Inputs.Select(i => i.Name));
        Assert.Equal(ReplicationSetPackage.RepoDir, provision.Inputs.Single(i => i.Name == "repo_dir").Default);

        // the set's preflight: read only, by hand, over the same connections, one run at a time, one attempt, every input with a default (a control service starts it with none),
        // and the step whose documents the control service reads before it serves a version in prod
        var preflight = built.Manifest.Tasks.Single(t => t.Name == ReplicationSetPackage.PreflightTask);
        Assert.Equal(DbDataKit.Runner.Preflight.TaskName, preflight.Name);
        Assert.Null(preflight.Schedule.Cron);
        Assert.Null(preflight.Schedule.Every);
        Assert.Equal((1, 1), (preflight.Limits.Attempts, preflight.Limits.Concurrency));
        Assert.Equal(provision.Connections.Select(c => c.Name), preflight.Connections.Select(c => c.Name));
        Assert.Equal([("replication", ""), ("repo_dir", ReplicationSetPackage.RepoDir)], preflight.Inputs.Select(i => (i.Name, i.Default)));
        Assert.Equal([DbDataKit.Runner.Preflight.StepName], preflight.StepList.Select(s => s.Name));
        // only the provision and the preflight take the Runner's dry run: a drain would ignore it and run for real. The provision creates and alters tables, so a runner starts it only with the statements a person
        // approved, which its dry run reads
        Assert.Equal([ReplicationSetPackage.ProvisionTask, ReplicationSetPackage.PreflightTask], built.Manifest.Tasks.Where(t => t.SupportsDryRun).Select(t => t.Name));
        Assert.Equal([ReplicationSetPackage.ProvisionTask], built.Manifest.Tasks.Where(t => t.IsDdl).Select(t => t.Name));

        // what a person waits for on a screen: by hand only, one attempt, overlapping itself (two people preview at once), over the same connections, recording no step (the answer is kept nowhere)
        foreach (var name in new[] { PreviewTasks.Preview, PreviewTasks.TryStrategy })
        {
            var screen = built.Manifest.Tasks.Single(t => t.Name == name);
            Assert.Null(screen.Schedule.Cron);
            Assert.Null(screen.Schedule.Every);
            Assert.Equal((1, true), (screen.Limits.Attempts, screen.AllowOverlap));
            Assert.Equal(provision.Connections.Select(c => c.Name), screen.Connections.Select(c => c.Name));
            Assert.Empty(screen.StepList);
            Assert.All(screen.Inputs, i => Assert.NotNull(i.Default));
        }

        // the shape of a connection whose driver is Sync's own, for the same screens: by hand only, one attempt, overlapping itself, over the same connections, each keeping its answer in a step named after it
        foreach (var name in ReplicationSetPackage.CatalogTaskNames)
        {
            var read = built.Manifest.Tasks.Single(t => t.Name == name);
            Assert.Null(read.Schedule.Cron);
            Assert.Null(read.Schedule.Every);
            Assert.Equal((1, true), (read.Limits.Attempts, read.AllowOverlap));
            Assert.Equal(provision.Connections.Select(c => c.Name), read.Connections.Select(c => c.Name));
            Assert.Equal([name], read.StepList.Select(s => s.Name));
            Assert.All(read.Inputs, i => Assert.NotNull(i.Default));
        }

        Assert.Equal(["connection", "schemas", "pattern", "table", "repo_dir"], built.Manifest.Tasks.Single(t => t.Name == SetCatalogSteps.Discover).Inputs.Select(i => i.Name));
        Assert.Equal(["connection", "sql", "repo_dir"], built.Manifest.Tasks.Single(t => t.Name == SetCatalogSteps.Describe).Inputs.Select(i => i.Name));

        // the validation of a library against a connection: by hand, one attempt, overlapping itself, recording no step, over the same connections as the reads (the run login of the slot it is given)
        var validate = built.Manifest.Tasks.Single(t => t.Name == ReplicationSetPackage.LibraryValidateTask);
        Assert.Equal((1, true), (validate.Limits.Attempts, validate.AllowOverlap));
        Assert.Equal(provision.Connections.Select(c => c.Name), validate.Connections.Select(c => c.Name));
        Assert.Empty(validate.StepList);
        Assert.Equal(["library", "connection", "repo_dir"], validate.Inputs.Select(i => i.Name));
        Assert.Equal(["replication", "mapping", "rows", "repo_dir", "mapping_text", "source"], built.Manifest.Tasks.Single(t => t.Name == PreviewTasks.Preview).Inputs.Select(i => i.Name));

        // the trial: by hand and never scheduled, one attempt, not overlapping itself (it writes), over every connection of the set, with the limit as a required input
        var trial = built.Manifest.Tasks.Single(t => t.Name == ReplicationSetPackage.TrialTask);
        Assert.Equal((1, false), (trial.Limits.Attempts, trial.AllowOverlap));
        Assert.Null(trial.Schedule.Cron);
        Assert.Null(trial.Schedule.Every);
        Assert.Equal([TriggerKind.Manual], trial.Triggers.Select(t => t.Kind));
        Assert.Equal(provision.Connections.Select(c => c.Name), trial.Connections.Select(c => c.Name));
        Assert.Equal(["replication", "rows", "mapping", "repo_dir"], trial.Inputs.Select(i => i.Name));
        Assert.True(trial.Inputs.Single(i => i.Name == "rows").Required);
        Assert.Equal(["replication", "mapping", "strategy", "name", "column", "repo_dir", "mapping_text", "source"], built.Manifest.Tasks.Single(t => t.Name == PreviewTasks.TryStrategy).Inputs.Select(i => i.Name));

        var load = PackageManifestReader.Load(built.ManifestText, "package.yaml");
        Assert.True(load.Ok, string.Join("\n", load.Diagnostics));
        Assert.Equal(PackageManifestWriter.Write(load.Manifest!), built.ManifestText);
        Assert.Empty(PackageManifestValidator.Validate(load.Manifest!, "package.yaml"));
        Assert.Equal(["orders", "customers", "events"], built.Replications.Select(r => r.Replication).OrderBy(r => r == "orders" ? 0 : r == "customers" ? 1 : 2));
        Assert.All(built.Replications, r => Assert.Equal(2, r.Mappings));
    }

    private List<(string Slot, SlotAccess Access)> AccessesOf(BuiltReplicationSet built, string task) =>
        [.. built.Manifest.Tasks.Single(t => t.Name == task).Connections.Select(c => (c.Name, c.Access))];

    private void OnlyReplications(string reader, List<HookConfig>? sourceHooks = null)
    {
        foreach (var name in new[] { "orders", "customers", "events" }) Replication(name, ScheduleMode.Periodic, cron: "0 4 * * *", reader: reader, sourceHooks: sourceHooks);
    }

    [Theory]
    [InlineData("Watermark")]
    [InlineData("BatchReload")]
    [InlineData("OracleFlashback")]
    public void ASourceThatIsOnlyReadIsPublishedAsAReadSlot_InEveryTaskOfTheSet(string reader)
    {
        OnlyReplications(reader);

        var built = Build(out var problems);

        Assert.Empty(problems);
        Assert.All(built.Manifest.Tasks, t => Assert.Equal([("crm_src", SlotAccess.Read), ("dwh", SlotAccess.Write)], AccessesOf(built, t.Name)));
        Assert.Contains("access: read", built.ManifestText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MsSqlChangeTracking")]
    [InlineData("MsSqlCdc")]
    [InlineData("TriggerAudit")]
    [InlineData("PgLogicalSlot")]
    [InlineData("SomeReaderOfTheRepository")]
    public void ASourceTheReaderNeedsSetUpOnIsAWriteSlot(string reader)
    {
        OnlyReplications(reader);

        var built = Build(out var problems);

        Assert.Empty(problems);
        Assert.All(built.Manifest.Tasks, t => Assert.All(AccessesOf(built, t.Name), c => Assert.Equal(SlotAccess.Write, c.Access)));
    }

    [Fact]
    public void ASourceAHookRunsOnIsAWriteSlot_AndOneReplicationThatWritesItMakesItWrittenForTheWholeSet()
    {
        OnlyReplications("Watermark");
        Replication("events", ScheduleMode.Continuous, frequency: 30, reader: "Watermark", sourceHooks: [new HookConfig { Sql = "UPDATE dbo.marks SET seen = 1", Connection = HookConnectionSide.Source }]);

        var built = Build(out var problems);

        Assert.Empty(problems);
        Assert.All(built.Manifest.Tasks, t => Assert.All(AccessesOf(built, t.Name), c => Assert.Equal(SlotAccess.Write, c.Access)));

        // a hook on the target leaves the source read
        Replication("events", ScheduleMode.Continuous, frequency: 30, reader: "Watermark", sourceHooks: [new HookConfig { Sql = "UPDATE dbo.marks SET seen = 1" }]);
        Assert.Equal([("crm_src", SlotAccess.Read), ("dwh", SlotAccess.Write)], AccessesOf(Build(out _), "events"));
    }

    [Fact]
    public void NoSecretLibraryStoreGitHistoryOrStateIsInThePackage_ButTheDefinitionAndTheLibraryScriptAre()
    {
        Library();
        Directory.CreateDirectory(Path.Combine(_root, "config", "secrets"));
        File.WriteAllText(Path.Combine(_root, "config", "secrets", "store.json"), "super-secret-pw");
        File.WriteAllText(Path.Combine(_root, "state.db"), "state");

        var built = Build(out var problems);
        var directory = Path.Combine(_root, "out");
        ReplicationSetPackage.Write(built, directory);

        Assert.Empty(problems);
        var paths = built.Files.Select(f => f.Path).ToList();
        Assert.Contains("repo/config/replications/orders/task.yaml", paths);
        Assert.Contains("repo/config/connections/crm-src.yaml", paths);
        Assert.Contains("repo/libraries/npgsql/library.csx", paths);
        Assert.DoesNotContain(paths, p => p.Contains("/secrets/") || p.Contains("/.git/") || p.EndsWith("state.db") || p.Contains("/lib/"));
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("secret-pw", File.ReadAllText(file));
        Assert.True(File.Exists(Path.Combine(directory, "package.yaml")));
        Assert.True(File.Exists(Path.Combine(directory, "files", "repo", "config", "replications", "orders", "task.yaml")));

        // the replications' design lineage, each table named by its slot, for the Runner's lineage
        var graph = DbDataKit.Lineage.PackageLineage.Read(File.ReadAllText(Path.Combine(directory, "files", "lineage", "design.json")), "lineage/design.json");
        Assert.Contains(graph.Edges, e => e.Kind == DbDataKit.Lineage.EdgeKind.Replicates && e.Detail == "orders/t1");
        Assert.All(graph.Nodes, n => Assert.NotNull(DbDataKit.Lineage.PackageLineage.SlotOf(n.Id)));
    }

    [Fact]
    public void FilesOfThePreviousFormatArePublishedInTheCurrentOne_AndTheFilesInTheRepositoryStayAsWritten()
    {
        // plan 33 6d, rule 5: a task file of format 1 and a connection/1 file leave as 2, whatever the repository holds
        var task = Path.Combine(_root, "config", "replications", "orders", "task.yaml");
        var connection = Path.Combine(_root, "config", "connections", "crm-src.yaml");
        var taskAsWritten = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(task), @"^schemaVersion:.*$", "schemaVersion: 1", System.Text.RegularExpressions.RegexOptions.Multiline);
        var connectionAsWritten = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(connection), @"^schema:.*$", "schema: connection/1", System.Text.RegularExpressions.RegexOptions.Multiline);
        File.WriteAllText(task, taskAsWritten);
        File.WriteAllText(connection, connectionAsWritten);

        var built = Build(out var problems);
        Assert.Empty(problems);
        var directory = Path.Combine(_root, "out");
        ReplicationSetPackage.Write(built, directory);

        var published = File.ReadAllText(Path.Combine(directory, "files", "repo", "config", "replications", "orders", "task.yaml"));
        Assert.Contains("schemaVersion: 2", published);
        Assert.DoesNotContain("schemaVersion: 1", published);
        Assert.StartsWith("schema: connection/2", File.ReadAllText(Path.Combine(directory, "files", "repo", "config", "connections", "crm-src.yaml")));
        Assert.Equal(taskAsWritten, File.ReadAllText(task));
        Assert.Equal(connectionAsWritten, File.ReadAllText(connection));
    }

    [Fact]
    public void AMappingWhoseColumnCacheIsMissingIsRefusedNamingTheMappingAndTheFile()
    {
        Replication("returns", ScheduleMode.Periodic, cron: "0 3 * * *", cached: false);

        var built = Build(out var problems);

        Assert.Null(built);
        Assert.Contains(problems, p => p.Contains("t1.yaml") && p.Contains("Table mapping 't1' has no cached source column metadata"));
        Assert.Contains(problems, p => p.Contains("returns") && p.Contains("t2.yaml"));
        Assert.DoesNotContain(problems, p => p.Contains("orders"));
    }

    /// <summary>Plan 28c E21, owner decision 2026-11-15 (option 1): a target table that does not exist yet has no column cache, and the set is published all the same; the drain refuses until the
    /// table exists (<c>RunExecutorIntegrationTests.AMappingWithProvisioningOff_NeverCreatesTheTargetItInspectedFor</c>) and the set's <c>provision</c> task, which a person runs, creates it.</summary>
    [Fact]
    public void AMappingWhoseTargetTableIsNotCachedYetIsPublished_AndItsSetCarriesTheProvisionTask()
    {
        Replication("returns", ScheduleMode.Periodic, cron: "0 3 * * *", targetCached: false);

        var built = Build(out var problems);

        Assert.Empty(problems);
        Assert.NotNull(built);
        Assert.Contains(built.Manifest.Tasks, t => t.Name == ReplicationSetPackage.ProvisionTask);
        Assert.Single(built.Replications, r => r.Replication == "returns");
    }

    [Fact]
    public void ABadCronAndTwoReplicationsThatMakeOneTaskAreRefusedNamingTheFile()
    {
        Replication("broken", ScheduleMode.Periodic, cron: "not a cron");
        // two folder names that differ by more than case (a case-insensitive file system, Windows, makes Sales_Orders and sales_orders one folder) and make one task name
        Replication("sales.orders", ScheduleMode.Periodic, cron: "0 1 * * *");
        Replication("sales-orders", ScheduleMode.Periodic, cron: "0 1 * * *");

        var built = Build(out var problems);

        Assert.Null(built);
        Assert.Contains(problems, p => p.Contains(Path.Combine("broken", "task.yaml")) && p.Contains("cronExpression"));
        Assert.Contains(problems, p => p.Contains("both make the task `sales-orders`"));
    }

    [Fact]
    public void AReplicationNamedForTheSetsPreflightIsRefused()
    {
        Replication("preflight", ScheduleMode.Periodic, cron: "0 1 * * *");

        var built = Build(out var problems);

        Assert.Null(built);
        Assert.Contains(problems, p => p.Contains(Path.Combine("preflight", "task.yaml")) && p.Contains("the name of the set's preflight"));
    }

    [Fact]
    public void AReplicationNamedTrialIsRefused()
    {
        Replication(ReplicationSetPackage.TrialTask, ScheduleMode.Periodic, cron: "0 1 * * *");

        var built = Build(out var problems);

        Assert.Null(built);
        Assert.Contains(problems, p => p.Contains(Path.Combine(ReplicationSetPackage.TrialTask, "task.yaml")) && p.Contains("the name of the set's trial run"));
    }

    [Theory]
    [InlineData("preview")]
    [InlineData("try-strategy")]
    [InlineData("discover")]
    [InlineData("describe")]
    public void AReplicationNamedForATaskOfTheSetsScreensIsRefused(string name)
    {
        Replication(name, ScheduleMode.Periodic, cron: "0 1 * * *");

        var built = Build(out var problems);

        Assert.Null(built);
        Assert.Contains(problems, p => p.Contains(Path.Combine(name, "task.yaml")) && p.Contains("the name of a task the set has for its screens"));
    }

    [Fact]
    public void ASwitchedOffReplicationIsNotPublished_AndASetWithNoEnabledOneIsRefused()
    {
        Replication("off", ScheduleMode.Periodic, cron: "0 4 * * *", enabled: false);
        Assert.DoesNotContain("off", Build(out _).Manifest.Tasks.Select(t => t.Name));

        foreach (var name in new[] { "orders", "customers", "events", "off" }) Replication(name, ScheduleMode.Periodic, cron: "0 4 * * *", enabled: false);
        Assert.Null(Build(out var problems));
        Assert.Contains(problems, p => p.Contains("no enabled replication"));
    }

    [Fact]
    public void AChangeToOneReplicationChangesOnlyItsFiles_AndTheManifestStaysTheSame()
    {
        var first = Build(out _);
        var firstHashes = Hashes(first);
        Replication("orders", ScheduleMode.Periodic, cron: "*/15 * * * *");     // saved again unchanged: same bytes
        var same = Build(out _);
        Assert.Equal(first.ManifestText, same.ManifestText);
        Assert.Empty(Changed(firstHashes, Hashes(same)));

        _config.SaveTableMapping("customers", new TableMappingConfig
        {
            Name = "t1",
            Sources = [new SourceTableSpec { ConnectionName = "crm-src", Schema = "dbo", Table = "T1" }],
            Targets = [new TableSpec { ConnectionName = "dwh", Schema = "public", Table = "renamed" }],
            SourceColumns = [new CachedColumn("id", "bigint", false, true, false, 1)],
            TargetColumns = [new CachedColumn("id", "bigint", false, true, false, 1)],
        }, Author);
        var changed = Build(out _);

        Assert.Equal(["repo/config/replications/customers/table-mappings/t1.yaml"], Changed(firstHashes, Hashes(changed)));
        Assert.Equal(first.ManifestText, changed.ManifestText);
    }

    [Fact]
    public async Task TheDriverLibrariesPartIsAddedUnderTheRepoOfThePackage()
    {
        var built = Build(out _);
        var part = Path.Combine(_root, "part");

        var withPart = await ReplicationSetPackage.AddLibrariesAsync(built, _root, part, "linux-x64");

        Assert.Contains(withPart.Files, f => f.Path == "repo/driver-libraries.json");
        var index = DbDataKit.Sync.Libraries.DriverLibrariesPart.ReadIndex(part)!;
        Assert.Equal("linux-x64", index.Platform);
        // the repository holds no library: the built-in drivers' catalog libraries its connections need are restored into the part (the deleted Sync server seeded them
        // into the repository at a connection's first open; plan 33 SC23d2), and the repository is not written
        Assert.Equal(["microsoft-data-sqlclient", "npgsql"], index.Entries.Select(e => e.Id).Order(StringComparer.Ordinal));
        Assert.Contains(withPart.Files, f => f.Path == "repo/libraries/npgsql/library.csx");
        Assert.False(Directory.Exists(Path.Combine(_root, "libraries")));
    }

    private static Dictionary<string, string> Hashes(BuiltReplicationSet set) =>
        set.Files.ToDictionary(f => f.Path, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.Source))), StringComparer.Ordinal);

    private static List<string> Changed(Dictionary<string, string> a, Dictionary<string, string> b) =>
        [.. a.Keys.Union(b.Keys).Where(k => !a.TryGetValue(k, out var x) || !b.TryGetValue(k, out var y) || x != y).Order(StringComparer.Ordinal)];
}
