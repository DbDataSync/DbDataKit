using System.Text.Json.Nodes;

namespace DbDataKit.Lineage.Tests;

/// <summary>The nodes of the kinds published to a Gateway, and how the <c>nodes</c> section names what they read.</summary>
public sealed class GatewayNodesTests
{
    private static JsonObject Catalog() => JsonNode.Parse("""
        {"tables": [
          {"name": "orders", "x_source": "dw", "source": "[mart].[fct_orders]", "columns": [
            {"name": "amount", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "[Amount]"}]}}]},
          {"name": "orders_again", "x_source": "dw.fct_orders", "source": "mart.fct_orders", "columns": [
            {"name": "qty", "expression": {"dialects": [{"dialect": "ANSI_SQL", "expression": "qty"}]}}]},
          {"name": "budget", "x_source": "ssas_finance", "source": "budget", "columns": []}
        ],
         "dimensions": {"d": {"attributes": {"unused": {}}}},
         "measures": {"total": {"agg": "sum", "of": {"table": "orders", "column": "amount"}}, "derived": {"expression": "total * 2"}}}
        """)!.AsObject();

    [Fact]
    public void A_semantic_model_reads_each_table_by_its_data_source_slot_and_leaves_out_a_source_it_is_not_published_over()
    {
        var notes = new List<string>();
        var node = GatewayNodes.SemanticModel("sales-dw", "sales", Catalog(), new Dictionary<string, string>(), s => s == "dw" ? "sqlserver" : null, notes);

        Assert.Equal(new PackageNodeKey("sales-dw", NodeKinds.SemanticModel, "sales"), node.Key);
        // two catalog tables of one physical table are one read; a column named through brackets is the column; the Analysis Services source is said and left out
        var read = Assert.Single(node.Reads);
        Assert.Equal("sqlserver://@dw/mart.fct_orders", read.Table);
        Assert.Equal(["Amount", "qty"], read.Columns);
        Assert.Contains("`budget`", Assert.Single(notes), StringComparison.Ordinal);
        Assert.Equal(NodeReports.None, node.Reports);
    }

    [Fact]
    public void The_nodes_section_reads_a_definition_by_its_name_and_a_node_by_its_suite_id_and_refuses_anything_else()
    {
        var page = GatewayNodes.Page("sales-dw", "overview", [new DefinitionRead("semantic-model", "Sales", ["orders.total"]), new DefinitionRead("semantic-model", "sales", ["customers.region"])]);
        var (_, nodes) = PackageLineage.ReadDocument(GatewayNodes.Write(page), "page");
        Assert.Equal(["semantic-model:sales"], Assert.Single(nodes).EntityModelReads.Select(r => r.Model));

        // the wire form of a served node names what it reads by the suite id its server gave it: still a node, not a table
        var served = new DependencyNode("dbdatakit://gw~prod/page/sales-dw/overview", page with { ReadsEntityModels = [new EntityModelRead("dbdatakit://gw~prod/semantic-model/sales-dw/sales", [])] });
        var back = Assert.Single(LineageJson.ReadDefinitions(new JsonObject { ["definitions"] = LineageJson.WriteDefinitions([served]) }));
        Assert.Empty(back.Node.Reads);
        Assert.Equal("dbdatakit://gw~prod/semantic-model/sales-dw/sales", Assert.Single(back.Node.EntityModelReads).Model);

        var refused = Assert.Throws<LineageGraphException>(() => PackageLineage.ReadDocument(
            """{"schema": "package-lineage/1", "graph": {"nodes": [], "edges": []}, "project": "p", "nodes": {"page:x": {"reads": {"sales": {}}}}}""", "lineage/design.json"));
        Assert.Contains("nodes.page:x.reads has `sales`", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_read_of_a_model_is_the_union_of_the_members_its_uses_name_with_their_types_and_none_listed_when_one_use_cannot_tell()
    {
        var types = new Dictionary<string, string> { ["orders.total"] = "number", ["customers.region"] = "string", ["orders.count"] = "integer" };
        var page = GatewayNodes.Page("sales-dw", "overview",
        [
            new DefinitionRead("semantic-model", "sales", ["orders.total"], types),
            new DefinitionRead("semantic-model", "sales", ["customers.region", "orders.total"], types),
            new DefinitionRead("semantic-model", "finance", ["budget.amount"]),
            new DefinitionRead("semantic-model", "finance", null),
            new DefinitionRead("entity-model", "territories", ["territory.name"]),
        ]);

        // the file keeps the members and their types, as the nodes section writes them
        var text = GatewayNodes.Write(page);
        var written = JsonNode.Parse(text)!["nodes"]!["page:overview"]!["reads"]!["semantic-model:sales"]!;
        Assert.Equal("""["customers.region","orders.total"]""", written["attributes"]!.ToJsonString());
        Assert.Equal("""{"customers.region":"string","orders.total":"number"}""", written["types"]!.ToJsonString());
        var reads = Assert.Single(PackageLineage.ReadDocument(text, "page").Nodes).EntityModelReads.ToDictionary(r => r.Model);
        Assert.Equal(["customers.region", "orders.total"], reads["semantic-model:sales"].Attributes);
        // a type is kept only for a member the read lists
        Assert.Equal(["customers.region", "orders.total"], reads["semantic-model:sales"].Types!.Keys.Order(StringComparer.Ordinal));
        // one use that cannot tell which members (semantic SQL) makes the read list none: any member may be read
        Assert.Empty(reads["semantic-model:finance"].Attributes);
        Assert.Null(reads["semantic-model:finance"].Types);
        Assert.Equal(["territory.name"], reads["entity-model:territories"].Attributes);

        var refused = Assert.Throws<LineageGraphException>(() => PackageLineage.ReadDocument(
            """{"schema": "package-lineage/1", "graph": {"nodes": [], "edges": []}, "project": "p", "nodes": {"page:x": {"reads": {"semantic-model:s": {"attributes": ["a.b"], "types": {"a.b": 1}}}}}}""", "lineage/design.json"));
        Assert.Contains("nodes.page:x.reads.semantic-model:s.types.a.b is not a type name", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_catalog_gives_the_type_of_each_measure_and_attribute()
    {
        var catalog = JsonNode.Parse("""
            {"dimensions": {"customers": {"attributes": {"region": {"type": "string"}, "since": {"type": "date"}}}},
             "measures": {"orders.total": {"type": "number", "agg": "sum"}, "orders.count": {"type": "integer", "agg": "count"}}}
            """)!.AsObject();
        Assert.Equal(new Dictionary<string, string> { ["customers.region"] = "string", ["customers.since"] = "date", ["orders.total"] = "number", ["orders.count"] = "integer" }, GatewayNodes.MemberTypes(catalog));
    }

    [Theory]
    [InlineData("semantic-model:sales", true)]
    [InlineData("model-a/entity-model:a", false)]
    [InlineData("postgres://@dw/mart.t", false)]
    [InlineData(":sales", false)]
    [InlineData("semantic-model:", false)]
    public void A_definition_reference_is_a_kind_and_a_name_and_nothing_else(string id, bool expected) => Assert.Equal(expected, GatewayNodes.TryDefinitionReference(id, out _, out _));
}
