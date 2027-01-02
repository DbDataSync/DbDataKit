using DbDataKit.Config.Git;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using LibGit2Sharp;

namespace DbDataKit.Sync.Core.Tests;

/// <summary>
/// A mapping of several sources: the keys <c>sources[].name</c> and <c>sourceColumn</c> through the YAML they are stored as, the names its sources write, and what saving it
/// refuses. Design: DbDataSync/docs/replication-concepts.md#many-sources-into-one-table
/// </summary>
public sealed class SourceColumnTests : IDisposable
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-source-column-").FullName;
    private readonly ConfigRepository _config;
    private readonly ReplicationTaskConfig _task;

    public SourceColumnTests()
    {
        Repository.Init(_root);
        _config = new ConfigRepository(Path.Combine(_root, "config"), new GitCommitService(_root), SecretStore.ForProviders([new InMemorySecretProvider()]));
        _task = new ReplicationTaskConfig
        {
            Name = "stores",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = "BatchReload" },
                Cache = new CacheConfig { Kind = "StagingTable" },
                Writer = new WriterConfig { Kind = "DeleteInsert" },
            },
        };
        _config.SaveReplicationTask(_task, Author);
    }

    public void Dispose() => GitTempDirectory.DeleteRecursively(_root);

    private static TableMappingConfig FanIn() => new()
    {
        Name = "orders",
        Sources =
        [
            new SourceTableSpec { ConnectionName = "pos_east", Schema = "pos", Table = "orders" },
            new SourceTableSpec { Name = "store_west", ConnectionName = "pos_west", Schema = "pos", Table = "orders_w" },
        ],
        SourceColumn = new SourceColumnConfig { Name = "store_id", Type = "varchar(10)" },
        Targets = [new TableSpec { ConnectionName = "warehouse", Schema = "warehouse", Table = "orders" }],
        ColumnMappings = [new ColumnMapping { SourceColumn = "id", TargetColumn = "id" }, new ColumnMapping { SourceColumn = "amount", TargetColumn = "amount" }],
    };

    private static ConnectionConfig Connection(string name) => new() { Name = name, DriverType = DriverIds.Postgres, Database = name, AuthMode = AuthMode.SqlAuth };

    private Exception? Save(TableMappingConfig mapping) => Record.Exception(() => _config.SaveTableMapping("stores", mapping, Author));

    [Fact]
    public void The_sources_names_and_the_source_column_are_stored_and_read_back()
    {
        _config.SaveTableMapping("stores", FanIn(), Author);
        var text = File.ReadAllText(Path.Combine(_root, "config", "replications", "stores", "table-mappings", "orders.yaml"));
        Assert.Contains("sourceColumn:", text);
        Assert.Contains("name: store_west", text);

        var loaded = _config.LoadTableMapping("stores", "orders");
        Assert.Equal(("store_id", "varchar(10)"), (loaded.SourceColumn!.Name, loaded.SourceColumn.Type));
        Assert.Equal([null, "store_west"], loaded.Sources.Select(s => s.Name));
        Assert.Equal(["orders", "orders_w"], loaded.Sources.Select(s => s.Table));
    }

    [Fact]
    public void A_source_is_named_by_its_own_name_else_its_connection_and_written_after_the_mapped_columns()
    {
        var mapping = FanIn();
        Assert.Equal(["pos_east", "store_west"], MappingSources.Of(_task, mapping, Connection).Select(s => s.Name));
        Assert.Equal("orders_w", MappingSources.Pick(_task, mapping, "store_west", Connection).At.Table);
        Assert.Equal("orders", MappingSources.Pick(_task, mapping, null, Connection).At.Table);
        Assert.Contains("'pos_east', 'store_west'", Assert.Throws<ConfigValidationException>(() => MappingSources.Pick(_task, mapping, "nope", Connection)).Message);

        var written = MappingSources.Written(mapping);
        Assert.Equal(["id", "amount", "store_id"], written.Select(c => c.TargetColumn));
        Assert.Equal("varchar(10)", written[^1].TargetType);
        mapping.SourceColumn = null;
        Assert.Same(mapping.ColumnMappings, MappingSources.Written(mapping));
    }

    [Fact]
    public void Only_the_named_source_is_left_in_a_pass_of_one_source()
    {
        var mapping = FanIn();
        var single = mapping.WithOnlySource(mapping.Sources[1]);
        Assert.Equal("orders_w", Assert.Single(single.Sources).Table);
        Assert.Equal(2, mapping.Sources.Count);
        Assert.Same(mapping.SourceColumn, single.SourceColumn);
    }

    [Fact]
    public void Saving_refuses_what_would_mix_the_sources_rows()
    {
        Assert.Null(Save(FanIn()));

        var noColumn = FanIn();
        noColumn.SourceColumn = null;
        Assert.Contains("declares no sourceColumn", Save(noColumn)?.Message);

        var unnamed = FanIn();
        unnamed.SourceColumn = new SourceColumnConfig { Name = " " };
        Assert.Contains("sourceColumn with no name", Save(unnamed)?.Message);

        var noColumns = FanIn();
        noColumns.ColumnMappings = [];
        Assert.Contains("lists no columns", Save(noColumns)?.Message);

        var clash = FanIn();
        clash.ColumnMappings.Add(new ColumnMapping { SourceColumn = "shop", TargetColumn = "STORE_ID" });
        Assert.Contains("which is its source column", Save(clash)?.Message);

        var segmented = FanIn();
        segmented.DefaultSegmenting = [new FullSegment()];
        Assert.Contains("remove the default segmenting", Save(segmented)?.Message);

        var twice = FanIn();
        twice.Sources[1].Name = "pos_east";
        Assert.Contains("two sources named 'pos_east'", Save(twice)?.Message);
    }

    [Fact]
    public void A_mapping_of_one_source_may_declare_a_source_column_for_a_source_added_later()
    {
        var one = FanIn();
        one.Sources = [one.Sources[0]];
        Assert.Null(Save(one));
    }
}
