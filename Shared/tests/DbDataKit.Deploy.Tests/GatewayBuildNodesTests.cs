using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.Lineage;
using DbDataKit.Web.Trust;

namespace DbDataKit.Deploy.Tests;

/// <summary>
/// The build writes the node of each semantic model and page it sends to a Gateway, and of the app it builds; the publish sends the node with the version as <c>lineage/design.json</c>.
/// </summary>
public sealed class GatewayBuildNodesTests : IDisposable
{
    private static readonly ConsoleIdentity Publisher = new("console-1", ConsoleSigningKey.Generate());
    private readonly string _folder = Directory.CreateTempSubdirectory("gateway-nodes-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const string Catalog = """
        {"name": "sales", "tables": [{"name": "fct_orders", "x_source": "warehouse", "source": "mart.fct_orders", "columns": [
          {"name": "order_id", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "order_id"}]}},
          {"name": "amount", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "amount"}]}},
          {"name": "margin", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "amount - cost"}]}}]}],
         "measures": {"orders.total": {"type": "number", "agg": "sum", "of": {"table": "fct_orders", "column": "amount"}}}}
        """;

    private const string Dashboard = "schema: page/1\nkind: report\ntitle: Orders\nwidgets:\n  total:\n    type: metric\n    label: Total\n    encodings: {value: orders.total}\n    query: {model: sales}\nlayouts:\n  - name: print\n    type: flow\n    default: true\n    sections:\n      - title: Orders\n        blocks:\n          - {widget: total}\n";

    // what Build's `project publish --to gateway --out` writes, and a page the Workspace copies beside it
    private void Models(string catalog = Catalog)
    {
        Directory.CreateDirectory(Path.Combine(_folder, "models"));
        File.WriteAllText(Path.Combine(_folder, "models", "Sales.catalog.json"), catalog);
        File.WriteAllText(Path.Combine(_folder, "gateway.json"), """
            {"schema": "gateway-publish/1",
             "models": [{"name": "Sales", "file": "models/Sales.catalog.json", "sources": {"warehouse": "warehouse"}, "data_sources": ["warehouse"]}],
             "data_sources": [{"name": "warehouse", "engine": "postgres", "file": "data-sources/warehouse.yaml", "access": "readonly"}]}
            """);
        Directory.CreateDirectory(Path.Combine(_folder, "data-sources"));
        File.WriteAllText(Path.Combine(_folder, "data-sources", "warehouse.yaml"), "schema: connection/2\nname: warehouse\nengine: postgres\naccess: readonly\n");
        Directory.CreateDirectory(Path.Combine(_folder, "views", "reports"));
        File.WriteAllText(Path.Combine(_folder, "views", "reports", "Orders_Overview.yaml"), Dashboard);
    }

    [Fact]
    public async Task The_nodes_of_a_model_and_a_page_are_sent_with_their_versions_as_their_lineage_file()
    {
        Models();
        var notes = new List<string>();
        Assert.Equal(["sales"], GatewayBuildNodes.WriteModels(_folder, "sales-dw", notes));
        Assert.True(GatewayBuildNodes.WritePage(_folder, "sales-dw", "Orders_Overview", Dashboard));
        Assert.False(GatewayBuildNodes.WritePage(_folder, "sales-dw", "Broken", "schemaVersion: 1\n"));
        Assert.Empty(notes);

        var uploaded = new Dictionary<string, string>(StringComparer.Ordinal);
        using var link = new FakeLink
        {
            Answer = (method, path, body) => (method, FakeLink.PathOf(path)) switch
            {
                ("GET", "definitions/data-source") => (200, new JsonObject { ["definitions"] = new JsonArray(new JsonObject { ["name"] = "warehouse" }) }),
                ("GET", "definitions/data-source/warehouse") => (200, new JsonObject { ["latest_version"] = 1, ["channels"] = new JsonArray() }),
                ("PUT", var p) when p.StartsWith("definitions/", StringComparison.Ordinal) => (201, new JsonObject { ["version"] = 1, ["created"] = true }),
                ("PUT", var p) when p.StartsWith("artifacts/", StringComparison.Ordinal) => (200, null),
                _ => null,
            },
        };
        var publish = new GatewayDefinitionsPublish(link, Publisher.Id, DbDataKit.State.Api.DefinitionSigning.With(Publisher.Key), _ => { });
        await publish.PublishSemanticModelsAsync(_folder, null);
        await publish.PublishViewsAsync(_folder);

        JsonObject Node(string kind, string name)
        {
            var sent = JsonNode.Parse(link.Calls.Single(c => c.Method == "PUT" && c.Path == $"definitions/{kind}/{name}").Body!)!;
            var file = Assert.Single(sent["artifacts"]!.AsArray(), a => (string?)a!["path"] == PackageLineage.Path)!;
            var sha = (string)file["sha256"]!;
            // the file went up by its hash before the version named it
            Assert.Contains(link.Calls, c => c.Method == "PUT" && c.Path == $"artifacts/{sha}");
            var text = File.ReadAllText(Path.Combine(_folder, GatewayBuildNodes.FileOf(kind, name)));
            Assert.Equal(sha, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
            Assert.Equal("sales-dw", Assert.Single(PackageLineage.ReadDocument(text, name).Nodes).Key.Project);
            return JsonNode.Parse(text)!["nodes"]!.AsObject()[$"{kind}:{name}"]!.AsObject();
        }

        // the model reads `amount` of its table by the data source's slot: the column its measure uses, and not `margin`, which no member uses
        var model = Node(NodeKinds.SemanticModel, "sales");
        Assert.Equal("""{"postgres://@warehouse/mart.fct_orders":{"columns":["amount"]}}""", model["reads"]!.ToJsonString());
        Assert.Equal("{}", model["writes"]!.ToJsonString());
        // the page reads the model by its definition name, with the member its widget uses, typed as the project's catalog declares it
        var page = Node(NodeKinds.Page, "orders_overview");
        Assert.Equal("""{"semantic-model:sales":{"attributes":["orders.total"],"types":{"orders.total":"number"}}}""", page["reads"]!.ToJsonString());
    }

    [Fact]
    public void A_member_bound_through_an_expression_reads_its_table_with_no_columns_listed()
    {
        Models(Catalog.Replace("\"column\": \"amount\"", "\"column\": \"margin\"", StringComparison.Ordinal));
        GatewayBuildNodes.WriteModels(_folder, "sales-dw", []);
        var read = Assert.Single(Assert.Single(PackageLineage.ReadDocument(File.ReadAllText(Path.Combine(_folder, GatewayBuildNodes.FileOf(NodeKinds.SemanticModel, "sales"))), "sales").Nodes).Reads);
        Assert.Equal(("postgres://@warehouse/mart.fct_orders", 0), (read.Table, read.Columns.Count));
    }

    [Fact]
    public void An_app_build_writes_its_node_among_the_files_of_its_package()
    {
        var manifest = DbDataKit.Apps.AppManifestLoader.Load("schemaVersion: 1\nname: orders\nversion: 1.0.0\nentry: index.html\nsemantic: [sales]\nmodels:\n  - model: territories\n    entities: {territory: [read]}\n  - model: notes\n    entities: {note: [read, change request]}\n").Manifest!;
        File.WriteAllText(Path.Combine(_folder, "app.yaml"), "schemaVersion: 1\nname: orders\nversion: 1.0.0\nentry: index.html\n");
        File.WriteAllText(Path.Combine(_folder, "index.html"), "<html></html>");

        GatewayBuildNodes.WriteApp(_folder, "orders-app", manifest);

        var package = AppPackage.FromFolder(_folder);
        var node = Assert.Single(PackageLineage.ReadDocument(Encoding.UTF8.GetString(package.Files[PackageLineage.Path]), "app").Nodes);
        Assert.Equal(("orders-app", NodeKinds.App, "orders"), (node.Key.Project, node.Key.Kind, node.Key.Name));
        Assert.Equal(["entity-model:notes", "entity-model:territories", "semantic-model:sales"], node.EntityModelReads.Select(r => r.Model).Order(StringComparer.Ordinal));
        // an entity it may only read is not written; one it proposes changes to is written through the model's web calls
        Assert.Equal(["entity-model:notes"], node.EntityModelWrites.Select(w => w.Model));
        // its code may ask for any member of a model it lists, and its entities are granted whole, so no read lists members
        Assert.All(node.EntityModelReads, r => Assert.Empty(r.Attributes));
    }

    private const string Mixed = """
        schema: page/1
        kind: report
        title: Orders
        widgets:
          total:
            type: metric
            label: Total
            encodings: {value: orders.total}
            query: {model: sales, filters: [{attribute: customers.region, operator: equals, values: [West]}]}
          budget:
            type: table
            encodings: {columns: [{field: customers.region}, {field: budget.amount}]}
            query: {mode: explicit, semantic: {model: finance, request: {measures: [budget.amount], attributes: [customers.region]}}}
          free:
            type: table
            encodings: {columns: [{field: region}]}
            query: {mode: explicit, semantic: {model: ledger, sql: "select accounts.region as region from ledger"}}
          accounts:
            type: table
            encodings: {columns: [{field: id}, {field: name}]}
            query: {mode: explicit, store: {model: crm, entity: accounts, columns: [id, name], filter: {owner: ada}}}
        layouts:
          - name: print
            type: flow
            default: true
            sections:
              - title: Orders
                blocks:
                  - {widget: total}
                  - {widget: budget}
                  - {widget: free}
                  - {widget: accounts}
        """;

    [Fact]
    public void A_page_reads_the_members_its_widgets_ask_for_and_no_members_listed_where_a_widget_writes_semantic_sql()
    {
        Models();
        var loaded = DbDataKit.Views.ViewsLoader.Load(Mixed, "mixed.yaml");
        Assert.True(GatewayBuildNodes.WritePage(_folder, "sales-dw", "mixed", Mixed), string.Join("\n", loaded.Diagnostics.Select(d => d.ToString())));
        var node = Assert.Single(PackageLineage.ReadDocument(File.ReadAllText(Path.Combine(_folder, GatewayBuildNodes.FileOf("page", "mixed"))), "mixed").Nodes);
        var reads = node.EntityModelReads.ToDictionary(r => r.Model);

        // a derived widget's encoded field and its filter's attribute; only the project's own model has types
        Assert.Equal(["customers.region", "orders.total"], reads["semantic-model:sales"].Attributes);
        Assert.Equal("number", reads["semantic-model:sales"].Types!["orders.total"]);
        // a written request's measures and attributes
        Assert.Equal(["budget.amount", "customers.region"], reads["semantic-model:finance"].Attributes);
        Assert.Null(reads["semantic-model:finance"].Types);
        // semantic SQL may read any member, so none is listed
        Assert.Empty(reads["semantic-model:ledger"].Attributes);
        // a Store read names the Store model with the entity's columns it outputs and filters on
        Assert.Equal(["accounts.id", "accounts.name", "accounts.owner"], reads["entity-model:crm"].Attributes);
    }

    [Fact]
    public void An_app_of_views_alone_reads_the_members_its_dashboards_use()
    {
        var manifest = DbDataKit.Apps.AppManifestLoader.Load("schemaVersion: 1\nname: orders\nversion: 1.0.0\nviews: [views/orders.yaml]\nsemantic: [sales, finance]\n").Manifest!;
        Directory.CreateDirectory(Path.Combine(_folder, "views"));
        File.WriteAllText(Path.Combine(_folder, "views", "orders.yaml"), Dashboard);

        GatewayBuildNodes.WriteApp(_folder, "orders-app", manifest);

        var node = Assert.Single(PackageLineage.ReadDocument(File.ReadAllText(Path.Combine(_folder, PackageLineage.Path)), "app").Nodes);
        var reads = node.EntityModelReads.ToDictionary(r => r.Model);
        Assert.Equal(["orders.total"], reads["semantic-model:sales"].Attributes);
        // a model the manifest lists and no dashboard uses lists no members
        Assert.Empty(reads["semantic-model:finance"].Attributes);
    }
}
