using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.Lineage;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Management;
using DbDataGateway.Server.State;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests;

/// <summary>
/// The semantic models, apps and pages published to a Gateway group are nodes of the dependency graph: each version carries its node as <c>lineage/design.json</c>, and the Gateway serves the nodes of what each channel serves as the
/// <c>definitions</c> of its lineage, with a slot named by the data source of the same name and a read of another of its definitions named by that definition's node.
/// </summary>
public sealed class GatewayDefinitionNodesTests : IDisposable
{
    private readonly TestStateDatabase _scratch = TestStateDatabase.Create();

    public void Dispose() => _scratch.Dispose();

    private static readonly Dictionary<string, DataSourceOptions> Sources = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dw"] = new() { Provider = EngineNames.Postgres, ConnectionString = "Host=dw01;Database=sales" },
    };

    private static string Resolve(string name, string text) => text;

    // a compiled catalog over the data source `dw`: a measure of `amount` and the key a relationship joins on
    private static JsonObject Catalog() => JsonNode.Parse("""
        {
          "name": "sales",
          "sources": {"dw": {"kind": "postgres"}},
          "tables": [
            {"name": "fct_orders", "x_source": "dw", "source": "mart.fct_orders", "columns": [
              {"name": "order_id", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "order_id"}]}},
              {"name": "customer_id", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "customer_id"}]}},
              {"name": "amount", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "amount"}]}},
              {"name": "note", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "note"}]}}]},
            {"name": "dim_customer", "x_source": "dw", "source": "mart.dim_customer", "columns": [
              {"name": "customer_id", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "customer_id"}]}},
              {"name": "region", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "region"}]}}]}
          ],
          "relationships": [{"name": "orders_to_customer", "from": "fct_orders", "to": "dim_customer", "from_columns": ["customer_id"], "to_columns": ["customer_id"]}],
          "dimensions": {"customers": {"attributes": {"region": {"bindings": {"dw": {"table": "dim_customer", "column": "region"}}}}}},
          "measures": {"orders.total": {"agg": "sum", "of": {"table": "fct_orders", "column": "amount"}}}
        }
        """)!.AsObject();

    private const string AppManifest = """
        schemaVersion: 1
        name: orders
        version: 1.0.0
        entry: index.html
        semantic: [sales]
        models:
          - model: territories
            entities: {territory: [read, write]}
        """;

    [Fact]
    public void A_semantic_model_an_app_listing_it_and_a_dashboard_depending_on_it_are_nodes_of_the_group_graph_that_meet_at_the_model()
    {
        var state = _scratch.Open(GatewayState.Modules, GatewayState.ScopeOf());
        var payloads = new PayloadStore(state);
        var publisher = new DefinitionPublisher(state, null, payloads);
        var artifacts = new PublishArtifacts(payloads, publisher, "ada");
        void Publish(string kind, string name, string manifest, PackageNode? node, string channel = DefinitionStore.Production) =>
            publisher.Publish(new PublishRequest(kind, name, manifest, "ada", channel, PublishMode.Serve,
                Artifacts: node is null ? null : [artifacts.Add(PackageLineage.Path, Encoding.UTF8.GetBytes(GatewayNodes.Write(node)), "application/json")]));

        // what the Workspace's builds write, published as the publish API stores it: the model's and the page's node among the version's files, the app's among the files of its package
        Publish(DefinitionKindNames.SemanticModel, "sales", "{}", GatewayNodes.SemanticModel("sales-dw", "sales", Catalog(), new Dictionary<string, string>(), d => d == "dw" ? EngineNames.Postgres : null));
        // the dashboard's widgets use a measure and an attribute of the model, typed as the catalog of its project says
        Publish(DefinitionKindNames.Page, "orders_overview", "kind: dashboard", GatewayNodes.Page("sales-dw", "orders_overview",
            [new DefinitionRead(DefinitionKindNames.SemanticModel, "Sales", ["orders.total", "customers.region"], new Dictionary<string, string> { ["orders.total"] = "number", ["customers.region"] = "string" })]));
        var app = GatewayNodes.App("orders-app", "orders",
            [new DefinitionRead(DefinitionKindNames.SemanticModel, "sales", ["orders.total"]), new DefinitionRead(DefinitionKindNames.EntityModel, "territories", null)], ["territories"]);
        var package = new AppPackage(AppManifest, new Dictionary<string, byte[]> { ["index.html"] = "<html></html>"u8.ToArray(), [PackageLineage.Path] = Encoding.UTF8.GetBytes(GatewayNodes.Write(app)) });
        Publish(DefinitionKindNames.App, "orders", package.Serialize(), null);
        // the dashboard is served in test too, where no version of the model carries a node: its read names the model of that name in test, which has no project
        Publish(DefinitionKindNames.Page, "orders_overview", "kind: dashboard", GatewayNodes.Page("sales-dw", "orders_overview", [new DefinitionRead(DefinitionKindNames.SemanticModel, "sales", ["orders.total"])]), "test");
        // a version published before its build wrote a node has none
        Publish(DefinitionKindNames.Page, "old_page", "kind: report", null);

        var problems = new List<string>();
        var served = GatewayDefinitionNodes.Served("gw1", GatewayDefinitionNodes.Files(state), Sources, Resolve, problems);
        // the wire form every server's lineage has, as the console reads it
        var nodes = LineageJson.ReadDefinitions(new JsonObject { ["definitions"] = LineageJson.WriteDefinitions(served) }).ToDictionary(n => n.Id);

        Assert.Empty(problems);
        Assert.Equal(["dbdatakit://gw1~prod/app/orders-app/orders", "dbdatakit://gw1~prod/page/sales-dw/orders_overview", "dbdatakit://gw1~prod/semantic-model/sales-dw/sales", "dbdatakit://gw1~test/page/sales-dw/orders_overview"],
            nodes.Keys.Order(StringComparer.Ordinal));

        // the model reads `amount` of fct_orders through the data source its slot names, under the identity every product gives that table, with the key its relationship joins on
        var model = nodes["dbdatakit://gw1~prod/semantic-model/sales-dw/sales"].Node;
        var orders = Assert.Single(model.Reads, r => r.Table == GatewayLineageGraph.DatasetIdentity(Sources, Resolve, "dw", "mart.fct_orders"));
        Assert.Equal(["amount", "customer_id"], orders.Columns);
        Assert.Equal(["customer_id", "region"], Assert.Single(model.Reads, r => r.Table == GatewayLineageGraph.DatasetIdentity(Sources, Resolve, "dw", "mart.dim_customer")).Columns);
        Assert.Empty(model.Writes);

        // the app and the dashboard read the model's node; the app reads and writes the entity model the Gateway serves from production
        var modelId = "dbdatakit://gw1~prod/semantic-model/sales-dw/sales";
        var territories = "dbdatakit://gw1~prod/entity-model/model-territories/territories";
        Assert.Equal([territories, modelId], nodes["dbdatakit://gw1~prod/app/orders-app/orders"].Node.EntityModelReads.Select(r => r.Model).Order(StringComparer.Ordinal));
        Assert.Equal([territories], nodes["dbdatakit://gw1~prod/app/orders-app/orders"].Node.EntityModelWrites.Select(w => w.Model));
        var page = Assert.Single(nodes["dbdatakit://gw1~prod/page/sales-dw/orders_overview"].Node.EntityModelReads);
        Assert.Equal(modelId, page.Model);
        // the members the dashboard uses, with their types, so a need of the model can be the union of its readers' members
        Assert.Equal(["customers.region", "orders.total"], page.Attributes);
        Assert.Equal("number", page.Types!["orders.total"]);
        Assert.Equal(["orders.total"], Assert.Single(nodes["dbdatakit://gw1~prod/app/orders-app/orders"].Node.EntityModelReads, r => r.Model == modelId).Attributes);
        Assert.Equal(["dbdatakit://gw1~test/semantic-model/sales"], nodes["dbdatakit://gw1~test/page/sales-dw/orders_overview"].Node.EntityModelReads.Select(r => r.Model));

        // the graph names the model production serves in the project its node gives, so its serving node is this node: one model, one id
        Assert.Equal((1, "sales-dw"), GatewayDefinitionNodes.ServedProjects(GatewayDefinitionNodes.Files(state), DefinitionStore.Production)["sales"]);
    }

    [Fact]
    public void A_slot_no_data_source_of_its_name_serves_keeps_the_slot_and_a_file_that_does_not_read_is_left_out_saying_why()
    {
        var node = GatewayNodes.SemanticModel("sales-dw", "sales", Catalog(), new Dictionary<string, string> { ["dw"] = "lake" }, _ => EngineNames.Postgres);
        var problems = new List<string>();
        var served = GatewayDefinitionNodes.Served("gw1",
            [new GatewayNodeFile("prod", DefinitionKindNames.SemanticModel, "sales", 2, GatewayNodes.Write(node)), new GatewayNodeFile("prod", DefinitionKindNames.Page, "broken", 1, "{\"schema\": \"package-lineage/9\"}")],
            Sources, Resolve, problems);

        // the table is named in the definition's own scope, so it joins no table of another definition whose slot is unbound too
        Assert.All(Assert.Single(served).Node.Reads, r => Assert.StartsWith("postgres://@lake@semantic-model.sales@gw1~prod/", r.Table, StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("the semantic-model sales v2 on prod", StringComparison.Ordinal) && p.Contains("`lake`", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("The lineage of the page broken v1 on prod is left out", StringComparison.Ordinal) && p.Contains("package-lineage/9", StringComparison.Ordinal));
    }
}
