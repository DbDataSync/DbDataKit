using DbDataKit.Authoring.Server;

namespace DbDataKit.Authoring.Server.Tests;

/// <summary>
/// Sample data of a store project per entity (<see cref="StoreSamples"/>) and of a sync project per source table (<see cref="SyncSamples"/>): a table
/// file fills its table, the generator fills the rest, and the same seed gives the same rows.
/// </summary>
public sealed class ProjectSamplesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dbdk-samples-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text.ReplaceLineEndings("\n") + "\n");
    }

    private const string Model = """
        schemaVersion: 2
        name: mdm
        storage: {connection: mdm}
        approval: {changes: none}
        entities:
          territory:
            key: [code]
            attributes:
              code: {type: VARCHAR(10), required: true}
              name: {type: VARCHAR(100), required: true}
          customer:
            key: [id]
            attributes:
              id: {type: INT, required: true}
              name: {type: VARCHAR(100)}
              active: {type: BOOLEAN}
        """;

    [Fact]
    public void A_store_projects_entities_are_sampled_from_their_table_files_or_generated_the_same_for_one_seed()
    {
        Write("models/mdm.yaml", Model);
        Write("samples/mdm/territory.yaml", "columns: [code, name]\nrows:\n  - [EU, Europe]\n  - [NA, North America]");

        var first = StoreSamples.Run(_root, seed: 7, scale: 20, limit: 50);
        var again = StoreSamples.Run(_root, seed: 7, scale: 20, limit: 50);

        Assert.True(first.Ok, first.Error);
        Assert.Equal(["mdm.territory", "mdm.customer"], first.Entities.Select(e => e.Table));
        var territory = first.Entities[0];
        Assert.Equal("samples/mdm/territory.yaml", territory.File);
        Assert.Equal(2, territory.Rows);
        Assert.Equal(["EU", "NA"], territory.FirstRows.Select(r => (string)r[0]!));
        var customer = first.Entities[1];
        Assert.Null(customer.File);
        Assert.Equal(20, customer.Rows);
        Assert.Equal(customer.FirstRows.Select(r => string.Join("|", r)), again.Entities[1].FirstRows.Select(r => string.Join("|", r)));
    }

    [Fact]
    public void A_sync_replications_source_tables_are_typed_by_the_catalog_cache_and_written_to_a_duckdb_file()
    {
        Write("config/connections/crm.yaml", "schema: connection/1\nname: crm\nengine: sqlserver\naddress:\n  host: crm.example.com\n  database: crm");
        Write("config/replications/customers/task.yaml", "schemaVersion: 2\nname: customers\nendpoints:\n  source:\n    connectionName: crm\n    database: crm\n  target:\n    connectionName: dw\n    database: dw");
        Write("config/replications/customers/table-mappings/customers.yaml", "schemaVersion: 1\nname: customers\nsources:\n- schema: dbo\n  table: customers\ntargets:\n- schema: public\n  table: customers");
        Write("catalog-cache.yaml", """
            schema: catalog-cache/2
            generated_at: 2026-11-18T10:00:00Z
            connections:
              crm:
                engine: sqlserver
                read: {server: runners-eu, product: runner, channel: dev, at: 2026-11-18T10:00:00Z}
                databases:
                  - {name: crm, schemas: [dbo]}
                tables:
                  - database: crm
                    schema: dbo
                    name: customers
                    kind: table
                    columns:
                      - {name: customer_id, type: int, nullable: false, key: true}
                      - {name: name, type: "nvarchar(200)", nullable: true}
            """);

        var (sources, problems) = SyncSamples.Sources(_root, "customers");
        Assert.Empty(problems);
        var shape = Assert.Single(sources).Shape;
        Assert.Equal("dbo.customers", shape.Name);
        Assert.Equal(["customer_id"], shape.Key);
        Assert.Equal(["INTEGER", "VARCHAR"], shape.Columns.Select(c => c.Type));

        var file = Path.Combine(_root, "sample.duckdb");
        var written = SyncSamples.WriteSource(_root, "customers", file, seed: 1, scale: 10);
        Assert.True(written.Ok, written.Error);
        Assert.Equal(10, Assert.Single(written.Loaded).Rows);
    }
}
