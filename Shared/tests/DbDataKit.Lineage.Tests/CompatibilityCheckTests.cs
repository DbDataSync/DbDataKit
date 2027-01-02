using DbDataKit.Connections;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Lineage.Tests;

/// <summary>The compatibility check of the dependency graph: which readers a change of one definition's written columns breaks, whatever kind the reader is.</summary>
public class CompatibilityCheckTests
{
    private const string Deployment = "runner-9c4e~prod";
    private const string Staging = "postgres://dw.example/dw.staging.orders";

    private static DependencyNode Node(string project, string kind, string name, IReadOnlyList<TableRead>? reads = null, IReadOnlyList<TableWrite>? writes = null, IReadOnlyList<EntityModelRead>? models = null) =>
        new(LineageIdentity.SuiteObject(Deployment, kind, project, name), new PackageNode(new PackageNodeKey(project, kind, name), reads ?? [], writes ?? [], NodeReports.None, models));

    private static DependencyNode Copy(params (string Column, string Type)[] columns) =>
        Node("erp-copy", NodeKinds.SyncMapping, "erp/orders", writes: [new TableWrite(Staging, [.. columns.Select(c => new WrittenColumn(c.Column, c.Type))], ["order_id"])]);

    private static readonly (string, string)[] Orders = [("order_id", "bigint"), ("amount", "numeric(18,2)"), ("updated_at", "timestamptz")];

    private static readonly DependencyNode Model = Node("sales-dw", NodeKinds.BuildModel, "fct_orders", reads: [new TableRead(Staging, ["order_id", "amount"])]);

    [Fact]
    public void A_removed_column_a_reader_reads_is_a_finding_naming_the_reader_and_one_no_reader_reads_is_not()
    {
        var finding = Assert.Single(CompatibilityCheck.Check([Copy(Orders)], [Copy(("order_id", "bigint"), ("updated_at", "timestamptz"))], [Model]));
        Assert.Equal((Model.Id, "sales-dw", NodeKinds.BuildModel, "fct_orders", Staging, "amount", ColumnChanges.Removed, "numeric(18,2)", (string?)null),
            (finding.Reader, finding.Project, finding.Kind, finding.Name, finding.Table, finding.Column, finding.Change, finding.TypeBefore, finding.TypeAfter));
        Assert.Contains("'fct_orders' of 'sales-dw'", finding.Text);
        Assert.Contains("'amount' of 'dw.staging.orders'", finding.Text);

        Assert.Empty(CompatibilityCheck.Check([Copy(Orders)], [Copy(("order_id", "bigint"), ("amount", "numeric(18,2)"))], [Model]));
        Assert.Null(CompatibilityCheck.Warning("Serving erp-copy", []));
    }

    [Fact]
    public void A_retyped_column_is_a_finding_and_a_type_written_another_way_is_not()
    {
        var finding = Assert.Single(CompatibilityCheck.Check([Copy(Orders)], [Copy(("order_id", "bigint"), ("amount", "text"), ("updated_at", "timestamptz"))], [Model]));
        Assert.Equal((ColumnChanges.Retyped, "numeric(18,2)", "text"), (finding.Change, finding.TypeBefore, finding.TypeAfter));
        Assert.Empty(CompatibilityCheck.Check([Copy(Orders)], [Copy(("order_id", "BIGINT"), ("amount", "NUMERIC(18, 2)"), ("updated_at", "timestamptz"))], [Model]));
    }

    [Fact]
    public void A_table_that_is_no_longer_written_removes_each_of_its_columns_a_reader_reads()
    {
        var findings = CompatibilityCheck.Check([Copy(Orders)], [], [Model]);
        Assert.Equal(["amount", "order_id"], findings.Select(f => f.Column));
    }

    [Fact]
    public void A_reader_that_lists_no_columns_of_the_table_is_a_finding_for_each_changed_column()
    {
        var whole = Node("sales-dw", NodeKinds.BuildModel, "order_count", reads: [new TableRead(Staging, [])]);
        var finding = Assert.Single(CompatibilityCheck.Check([Copy(Orders)], [Copy(("order_id", "bigint"), ("amount", "numeric(18,2)"))], [whole]));
        Assert.True(finding.WholeTable);
        Assert.Equal("updated_at", finding.Column);
        Assert.Contains("the whole table", finding.Text);
    }

    [Fact]
    public void The_check_does_not_care_about_the_readers_kind_a_hand_written_semantic_model_node_is_named_like_a_build_model()
    {
        // a semantic model's node as a Gateway group serves it: it reads the table through the same resolved id
        var semantic = new DependencyNode("dbdatakit://gateway-1a2b~prod/semantic-model/sales/retail_sales",
            new PackageNode(new PackageNodeKey("sales", NodeKinds.SemanticModel, "retail_sales"), [new TableRead(Staging, ["amount"])], [], NodeReports.None));
        var findings = CompatibilityCheck.Check([Copy(Orders)], [Copy(("order_id", "bigint"))], [Model, semantic]);
        Assert.Equal([(NodeKinds.BuildModel, "fct_orders"), (NodeKinds.SemanticModel, "retail_sales")], findings.Where(f => f.Column == "amount").Select(f => (f.Kind, f.Name)).Order());
        Assert.Contains(findings, f => f.Reader == semantic.Id && f.Project == "sales");
    }

    [Fact]
    public void A_reader_of_an_entity_model_names_the_attribute_the_model_removes()
    {
        const string territory = "postgres://store.example/store.sales.territory";
        var before = Node("model-sales", NodeKinds.EntityModel, "sales", writes: [new TableWrite(territory, [new WrittenColumn("code", "VARCHAR(10)"), new WrittenColumn("manager", "VARCHAR(20)")], ["code"])]);
        var after = before with { Node = before.Node with { Writes = [new TableWrite(territory, [new WrittenColumn("code", "VARCHAR(10)")], ["code"])] } };
        var app = Node("portal", NodeKinds.App, "sales-app", models: [new EntityModelRead(before.Id, ["territory.manager"])]);
        var other = Node("portal", NodeKinds.App, "codes-only", models: [new EntityModelRead(before.Id, ["territory.code"])]);
        var finding = Assert.Single(CompatibilityCheck.Check([before], [after], [app, other]));
        Assert.Equal((app.Id, "manager", territory), (finding.Reader, finding.Column, finding.Table));
    }

    [Fact]
    public void The_changed_nodes_own_reads_are_not_findings()
    {
        var reading = Copy(Orders) with { Node = Copy(Orders).Node with { Reads = [new TableRead(Staging, ["amount"])] } };
        Assert.Empty(CompatibilityCheck.Check([reading], [Copy(("order_id", "bigint"))], [reading]));
    }

    [Fact]
    public void Findings_go_over_the_wire_and_back_and_another_shape_is_refused_saying_where()
    {
        var findings = CompatibilityCheck.Check([Copy(Orders)], [Copy(("order_id", "bigint"), ("amount", "text"))], [Model, Node("sales-dw", NodeKinds.BuildModel, "order_count", reads: [new TableRead(Staging, [])])]);
        var read = CompatibilityJson.Read(System.Text.Json.Nodes.JsonNode.Parse(CompatibilityJson.Write(findings).ToJsonString()));
        Assert.Equal(findings, read);
        var bad = Assert.Throws<LineageGraphException>(() => CompatibilityJson.Read(System.Text.Json.Nodes.JsonNode.Parse("""[{"reader":"r","project":"p","kind":"k","name":"n","table":"t","column":"c","change":"renamed"}]""")));
        Assert.Contains("findings[0].change", bad.Message);
    }

    [Fact]
    public void A_slot_no_binding_fills_names_its_tables_in_its_package_so_two_packages_that_leave_a_slot_of_one_name_unbound_do_not_meet()
    {
        var slot = PackageLineage.SlotConnection("warehouse", EngineNames.Postgres);
        var table = LineageIdentity.Dataset(slot, "staging", "orders").ToString();
        (LineageGraph, IReadOnlyList<DependencyNode>) Resolve(string project, string kind, TableRead? read, TableWrite? write)
        {
            var key = new PackageNodeKey(project, kind, "n");
            var problems = new List<string>();
            var resolved = PackageLineage.ResolveNodes(new LineageGraph([new LineageNode(table, NodeKind.Dataset, "staging.orders")], []),
                [new PackageNode(key, read is null ? [] : [read], write is null ? [] : [write], NodeReports.None)], _ => (ConnectionDefinition?)null, problems, Deployment, project);
            Assert.Contains(problems, p => p.Contains("`warehouse`", StringComparison.Ordinal));
            return resolved;
        }
        var (copyGraph, copy) = Resolve("erp-copy", NodeKinds.SyncMapping, null, new TableWrite(table, [new WrittenColumn("amount", "numeric(18,2)")], []));
        var (_, model) = Resolve("sales-dw", NodeKinds.BuildModel, new TableRead(table, ["amount"]), null);
        var written = Assert.Single(copy[0].Node.Writes).Table;
        Assert.Equal($"postgres://@warehouse@erp-copy@{Deployment}/staging.orders", written);
        Assert.Equal(written, Assert.Single(copyGraph.Nodes).Id);
        Assert.NotEqual(written, Assert.Single(model[0].Node.Reads).Table);
        Assert.Empty(CompatibilityCheck.Check(copy, [], model));
    }
}
