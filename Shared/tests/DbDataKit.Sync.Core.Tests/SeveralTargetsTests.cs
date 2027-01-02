using DbDataKit.Config.Git;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Sql;
using LibGit2Sharp;

namespace DbDataKit.Sync.Core.Tests;

/// <summary>
/// A mapping of several targets: the key <c>targets[].name</c> through the YAML it is stored as, the names and position keys of its targets, and the reader saving it refuses.
/// Design: DbDataSync/docs/replication-concepts.md#one-source-into-several-targets
/// </summary>
public sealed class SeveralTargetsTests : IDisposable
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-several-targets-").FullName;
    private readonly ConfigRepository _config;
    private readonly ReplicationTaskConfig _task;

    public SeveralTargetsTests()
    {
        Repository.Init(_root);
        _config = new ConfigRepository(Path.Combine(_root, "config"), new GitCommitService(_root), SecretStore.ForProviders([new InMemorySecretProvider()]));
        _task = Task("Watermark", new() { ["watermarkColumn"] = "ver" });
        _config.SaveReplicationTask(_task, Author);
    }

    public void Dispose() => GitTempDirectory.DeleteRecursively(_root);

    private static ReplicationTaskConfig Task(string reader, Dictionary<string, string> options) => new()
    {
        Name = "shop",
        Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
        ChangeProcessing = new ChangeProcessingConfig
        {
            Reader = new ReaderConfig { Kind = reader, Options = options },
            Cache = new CacheConfig { Kind = "StagingTable" },
            Writer = new WriterConfig { Kind = "ChangeApply" },
        },
    };

    private static TableMappingConfig FanOut() => new()
    {
        Name = "orders",
        Sources = [new SourceTableSpec { ConnectionName = "shop", Schema = "pos", Table = "orders" }],
        Targets =
        [
            new TableSpec { ConnectionName = "warehouse", Schema = "dbo", Table = "orders" },
            new TableSpec { Name = "reporting", ConnectionName = "reports", Schema = "public", Table = "orders" },
        ],
        ColumnMappings = [new ColumnMapping { SourceColumn = "id", TargetColumn = "id" }, new ColumnMapping { SourceColumn = "amount", TargetColumn = "amount" }],
    };

    // the connections as a run opens them: each names a database of its own name
    private static ConnectionConfig Connection(string name) => new() { Name = name, DriverType = DriverIds.Postgres, Database = name, AuthMode = AuthMode.SqlAuth };

    private Exception? Save(TableMappingConfig mapping) => Record.Exception(() => _config.SaveTableMapping("shop", mapping, Author));

    [Fact]
    public void The_targets_names_are_stored_and_read_back_and_a_target_with_none_is_named_after_its_connection()
    {
        _config.SaveTableMapping("shop", FanOut(), Author);
        var text = File.ReadAllText(Path.Combine(_root, "config", "replications", "shop", "table-mappings", "orders.yaml"));
        Assert.Contains("name: reporting", text);

        var loaded = _config.LoadTableMapping("shop", "orders");
        Assert.Equal([null, "reporting"], loaded.Targets.Select(t => t.Name));
        Assert.Equal(["warehouse", "reporting"], MappingTargets.Of(_task, loaded, Connection).Select(t => t.Name));
        Assert.Equal([("shop", "warehouse"), ("shop", "reporting")], MappingTargets.Pairs(_task, loaded, Connection).Select(p => (p.Source.Name, p.Target.Name)));
    }

    [Fact]
    public void Each_pair_keeps_its_position_under_a_key_naming_its_target_and_adding_removing_or_reordering_targets_leaves_the_others_keys()
    {
        var mapping = FanOut();
        var keys = MappingTargets.PositionKeys(_task, mapping, Connection, _ => PostgresDialect.Instance);
        var sourceKey = WatermarkKey.Build(MappingSources.Of(_task, mapping, Connection)[0].At, PostgresDialect.Instance);
        Assert.Equal([$"{sourceKey} -> warehouse/\"dbo\".\"orders\"", $"{sourceKey} -> reports/\"public\".\"orders\""], keys);

        var reporting = mapping.Targets[1];
        mapping.Targets.RemoveAt(1);
        Assert.Equal([keys[0]], MappingTargets.PositionKeys(_task, mapping, Connection, _ => PostgresDialect.Instance));
        mapping.Targets.Insert(0, reporting);
        reporting.Name = "reports-renamed";
        Assert.Equal([keys[1], keys[0]], MappingTargets.PositionKeys(_task, mapping, Connection, _ => PostgresDialect.Instance));
    }

    [Fact]
    public void Two_targets_with_one_name_are_told_apart_by_their_table()
    {
        var mapping = FanOut();
        mapping.Targets[1].Name = null;
        mapping.Targets[1].ConnectionName = "warehouse";
        Assert.Null(Save(mapping));
        Assert.Equal(["warehouse (dbo.orders)", "warehouse (public.orders)"], MappingTargets.Of(_task, mapping, Connection).Select(t => t.Name));
    }

    [Theory]
    [InlineData("PgLogicalSlot", "advanceSlot")]
    [InlineData("TriggerAudit", "pruneAcknowledged")]
    public void A_reader_that_discards_the_changes_it_read_is_refused_with_several_targets_naming_the_mapping(string reader, string option)
    {
        _config.SaveReplicationTask(Task(reader, new() { [option] = "true" }), Author);
        var refused = Assert.IsType<ConfigValidationException>(Save(FanOut()));
        Assert.Contains($"Table mapping 'orders' writes into 2 targets and reads changes with '{reader}' with {option} on", refused.Message);

        // the same reader that leaves the changes in place feeds both, and so does the discarding one with one target
        _config.SaveReplicationTask(Task(reader, new() { [option] = "false" }), Author);
        Assert.Null(Save(FanOut()));
        _config.SaveReplicationTask(Task(reader, new() { [option] = "true" }), Author);
        var one = FanOut();
        one.Targets.RemoveAt(1);
        Assert.Null(Save(one));
    }
}
