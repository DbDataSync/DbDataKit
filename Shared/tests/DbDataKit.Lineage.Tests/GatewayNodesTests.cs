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

        Assert.Equal(new PackageNodeKey("sales-dw", "semantic-model", "sales"), node.Key);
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
        var page = GatewayNodes.Page("sales-dw", "overview", ["Sales", "sales"]);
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

    [Theory]
    [InlineData("semantic-model:sales", true)]
    [InlineData("model-a/entity-model:a", false)]
    [InlineData("postgres://@dw/mart.t", false)]
    [InlineData(":sales", false)]
    [InlineData("semantic-model:", false)]
    public void A_definition_reference_is_a_kind_and_a_name_and_nothing_else(string id, bool expected) => Assert.Equal(expected, GatewayNodes.TryDefinitionReference(id, out _, out _));
}
