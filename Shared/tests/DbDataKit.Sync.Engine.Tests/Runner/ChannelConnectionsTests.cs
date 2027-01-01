using DbDataKit.Config.Git;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Engine.Runner;
using DbDataKit.Sync.TestSupport;
using LibGit2Sharp;
using Xunit;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>
/// Which connections a task of the set opens through their slots (Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections): the ones the replication's mappings read and write, which are
/// the ones the set's package declares a slot for. An endpoint no mapping uses, and a replication that is off, have no slot.
/// </summary>
public sealed class ChannelConnectionsTests : IDisposable
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-channel-connections-").FullName;
    private readonly ConfigRepository _config;

    public ChannelConnectionsTests()
    {
        Repository.Init(_root);
        _config = new ConfigRepository(Path.Combine(_root, "config"), new GitCommitService(_root), SecretStore.ForProviders(new InMemorySecretProvider()));
        foreach (var name in new[] { "crm", "dw", "archive", "ledger" })
            _config.SaveConnection(new ConnectionInput { Name = name, DriverType = DriverIds.MsSql, Host = "sql", Database = name, AuthMode = AuthMode.None }, Author);
        // `orders` names `archive` as its target endpoint, and its one mapping writes `dw` instead; `billing` is off
        Replication("orders", "crm", "archive", target: "dw", enabled: true);
        Replication("billing", "ledger", "ledger", target: null, enabled: false);
    }

    public void Dispose() => GitTempDirectory.DeleteRecursively(_root);

    private void Replication(string name, string source, string targetEndpoint, string? target, bool enabled)
    {
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = name,
            Enabled = enabled,
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic, CronExpression = "0 3 * * *" },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = GenericDriverKinds.BatchReload },
                Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
                Writer = new WriterConfig { Kind = GenericDriverKinds.DeleteInsert },
            },
            Endpoints = new TaskEndpoints { Source = new EndpointRef { ConnectionName = source, Database = source }, Target = new EndpointRef { ConnectionName = targetEndpoint, Database = targetEndpoint } },
        }, Author);
        _config.SaveTableMapping(name, new TableMappingConfig
        {
            Name = "main",
            Sources = [new SourceTableSpec { Schema = "dbo", Table = "t" }],
            Targets = [new TableSpec { ConnectionName = target, Schema = "dbo", Table = "t_copy" }],
            ColumnMappings = [new ColumnMapping { SourceColumn = "id", TargetColumn = "id" }],
            SourceColumns = [new CachedColumn("id", "int", false, true, false)],
            TargetColumns = [new CachedColumn("id", "int", false, true, false)],
        }, Author);
    }

    private ConfigRepository Definition => ConfigRepository.ReadOnly(Path.Combine(_root, "config"), SecretStore.ForProviders());

    [Fact]
    public void A_replication_binds_the_connections_its_mappings_read_and_write_and_not_an_endpoint_no_mapping_uses()
    {
        Assert.Equal(["crm", "dw"], ChannelConnections.OfReplications(Definition, ["orders"]));
    }

    [Fact]
    public void Every_replication_of_the_set_leaves_out_one_that_is_off_and_a_named_one_is_read_whatever_it_is()
    {
        Assert.Equal(["crm", "dw"], ChannelConnections.OfReplications(Definition, Definition.ListReplications(), enabledOnly: true));
        Assert.Equal(["ledger"], ChannelConnections.OfReplications(Definition, ["billing"]));
    }

    [Fact]
    public void A_replication_or_a_connection_the_definition_does_not_have_binds_nothing_so_the_task_says_why_itself()
    {
        Assert.Empty(ChannelConnections.OfReplications(Definition, ["missing"]));
        Assert.Empty(ChannelConnections.Named(Definition, "missing"));
        Assert.Equal(["archive"], ChannelConnections.Named(Definition, " archive "));
    }
}
