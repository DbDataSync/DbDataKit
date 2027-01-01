using DbDataKit.Connections;
using DbDataKit.Lineage;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Lineage;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Sync.State.Tests;

/// <summary>Sync's lineage: a replication's mapping is column edges from the source to the target.</summary>
public sealed class SyncLineageTests
{
    private static readonly IReadOnlyDictionary<string, ConnectionConfig> Connections = new Dictionary<string, ConnectionConfig>
    {
        ["crm"] = new() { Name = "crm", DriverType = DriverIds.MsSql, AuthMode = DbDataKit.Sync.Core.Config.AuthMode.IntegratedAuth, Host = "SQL01", Database = "Crm" },
        ["dwh"] = new() { Name = "dwh", DriverType = DriverIds.Postgres, AuthMode = DbDataKit.Sync.Core.Config.AuthMode.IntegratedAuth, Host = "pg01", Database = "dwh" },
    };

    private static ReplicationTaskConfig Task() => new()
    {
        Name = "crm-to-dwh",
        Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
        ChangeProcessing = new ChangeProcessingConfig { Reader = new ReaderConfig { Kind = "BatchReload" }, Cache = new CacheConfig { Kind = "StagingTable" }, Writer = new WriterConfig { Kind = "DeleteInsert" } },
        Endpoints = new TaskEndpoints { Source = new EndpointRef { ConnectionName = "crm" }, Target = new EndpointRef { ConnectionName = "dwh" } },
    };

    private static TableMappingConfig Customers() => new()
    {
        Name = "customers",
        Sources = [new SourceTableSpec { Schema = "dbo", Table = "Customers" }],
        Targets = [new TableSpec { Schema = "public", Table = "customers" }],
        ColumnMappings =
        [
            new ColumnMapping { SourceColumn = "CustomerId", TargetColumn = "customer_id" },
            new ColumnMapping { SourceColumn = "Name", TargetColumn = "full_name", Transform = "UPPER({{column}})" },
        ],
    };

    private static TableMappingConfig FromQuery() => new()
    {
        Name = "recent_orders",
        Sources = [new SourceTableSpec { Table = "", Query = "SELECT * FROM dbo.Orders WHERE OrderedOn > '2026-01-01'" }],
        Targets = [new TableSpec { Schema = "public", Table = "recent_orders" }],
    };

    private static string Dataset(string connection, string schema, string table)
    {
        var (engine, _) = (Connections[connection].DriverType == DriverIds.MsSql ? EngineNames.SqlServer : EngineNames.Postgres, 0);
        var definition = new ConnectionDefinition { Name = connection, Engine = engine, Address = new AddressSpec { Host = Connections[connection].Host, Database = Connections[connection].Database } };
        return LineageIdentity.Dataset(definition, schema, table).ToString();
    }

    [Fact]
    public void A_mapping_is_a_replicates_edge_and_its_column_mappings_are_column_edges_with_their_transforms()
    {
        var graph = SyncLineage.Design([new SyncReplication(Task(), [Customers()])], Connections);

        var source = Dataset("crm", "dbo", "Customers");
        var target = Dataset("dwh", "public", "customers");
        Assert.Contains(graph.Edges, e => e is { Kind: EdgeKind.Replicates, Granularity: Granularity.Table, Confidence: Confidence.Declared } && e.From == source && e.To == target && e.Detail == "crm-to-dwh/customers");
        var columns = graph.Edges.Where(e => e.Granularity == Granularity.Column).ToList();
        Assert.Equal(2, columns.Count);
        Assert.Contains(columns, e => e.From.EndsWith("#customerid", StringComparison.OrdinalIgnoreCase) && e.To.EndsWith("#customer_id") && e.Detail is null);
        Assert.Contains(columns, e => e.To.EndsWith("#full_name") && e.Detail == "UPPER({{column}})");
        Assert.False(graph.Node(target)!.UnknownUpstream);                                  // Sync fills it from the source
        Assert.True(graph.Node(source)!.UnknownUpstream);                                   // what feeds the source is not Sync's to say
    }

    [Fact]
    public void A_source_that_is_a_query_is_a_node_of_its_own_with_an_unknown_upstream_and_a_missing_connection_is_said()
    {
        var notes = new List<string>();
        var graph = SyncLineage.Design([new SyncReplication(Task(), [FromQuery()])], Connections, notes);

        var query = graph.Nodes.Single(n => n.Id.StartsWith("sync-query://"));
        Assert.True(query.UnknownUpstream);
        Assert.Single(graph.Downstream(query.Id));
        Assert.Empty(notes);

        var lost = SyncLineage.Design([new SyncReplication(Task(), [Customers()])], new Dictionary<string, ConnectionConfig> { ["dwh"] = Connections["dwh"] }, notes);
        Assert.Empty(lost.Edges);
        Assert.Contains(notes, n => n.Contains("source connection `crm` is not configured"));
    }

    /// <summary>Plan 24a UC13: the tables a pass reads and writes are the identities the graph names them by (the lines a drain reports as its run's lineage); a query source has no table and is left out.</summary>
    [Fact]
    public void The_tables_of_a_pass_are_the_graphs_identities_and_a_query_source_is_left_out()
    {
        var (reads, writes) = SyncLineage.TablesOf(Task(), Customers(), Connections);
        Assert.Equal([Dataset("crm", "dbo", "Customers")], reads);
        Assert.Equal([Dataset("dwh", "public", "customers")], writes);

        var (none, written) = SyncLineage.TablesOf(Task(), FromQuery(), Connections);
        Assert.Empty(none);
        Assert.Equal([Dataset("dwh", "public", "recent_orders")], written);
    }
}
