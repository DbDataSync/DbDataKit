using DbDataKit.Connections;
using DbDataKit.DataModel.Runner;
using DbDataKit.Lineage;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataStore.Tests;

/// <summary>A model's deploy package carries its design lineage: the entity tables on the slot <c>storage</c>, and the model as a node, which the runner names with the connection bound to the slot.</summary>
public sealed class StoreModelPackageLineageTests : IDisposable
{
    private const string Model = """
        schemaVersion: 2
        name: sales
        storage: {connection: mdm}
        entities:
          territory:
            key: [code]
            attributes:
              code: {type: VARCHAR(10), required: true}
              manager: {type: VARCHAR(20), references: {model: people, entity: person, attribute: id}}
              team: {type: VARCHAR(20), references: {model: people, entity: team}}
        checks:
          - {id: fresh-territory, kind: freshness, dataset: territory, max_age: 1d}
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "dbds-lineage-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void The_package_names_the_entity_tables_on_the_storage_slot_and_the_model_as_a_node()
    {
        var problems = new List<string>();
        var built = ModelDeployPackage.Build(Model, problems);
        Assert.True(built is not null, string.Join("\n", problems));
        ModelDeployPackage.Write(built!, _root);

        var file = Path.Combine(_root, "files", "lineage", "design.json");
        var (graph, nodes) = PackageLineage.ReadDocument(File.ReadAllText(file), PackageLineage.Path);

        var node = Assert.Single(nodes);
        Assert.Equal("model-sales/entity-model:sales", node.Key.Reference);
        var write = Assert.Single(node.Writes);
        Assert.Equal("storage://@storage/sales.territory", write.Table);
        Assert.Equal(["code VARCHAR(10)", "manager VARCHAR(20)", "team VARCHAR(20)"], write.Columns.Select(c => $"{c.Name} {c.Type}"));
        Assert.Equal(["code"], write.Key);
        Assert.Empty(node.Reads);
        var read = Assert.Single(node.EntityModelReads);
        Assert.Equal("model-people/entity-model:people", read.Model);
        Assert.Equal(["person.id"], read.Attributes);
        Assert.Equal("fresh-territory", node.Reports.Freshness);
        Assert.Null(node.Reports.Job);

        // every table edge is the model's node's, and into its serving node
        var edge = Assert.Single(graph.Edges);
        Assert.Equal((write.Table, node.Key.Reference, node.Key.Reference), (edge.From, edge.To, edge.Node));
        Assert.Equal(NodeKind.Serving, graph.Node(node.Key.Reference)!.Kind);

        var bound = new ConnectionDefinition { Name = "warehouse", Engine = EngineNames.SqlServer, Address = new AddressSpec { Host = "sql01", Database = "Mdm" } };
        var saidNothing = new List<string>();
        var resolved = PackageLineage.Resolve(graph, slot => slot == ModelDeploySlots.StorageSlot ? bound : null, saidNothing, "main~prod");
        Assert.Empty(saidNothing);
        var table = LineageIdentity.Dataset(bound, "sales", "territory");
        Assert.NotNull(resolved.Node(table.ToString()));
        Assert.NotNull(resolved.Node(LineageIdentity.Column(bound, table, "manager")));
        Assert.NotNull(resolved.Node("dbdatakit://main~prod/entity-model/model-sales/sales"));
    }
}
