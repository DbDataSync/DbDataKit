namespace DbDataKit.Lineage.Tests;

/// <summary>
/// A step that takes columns away (a Build plan's drop, rename or retype, a Store model's contract) asked of the compatibility check: every node that reads a column it removes, in every channel, is a finding naming the reader and its
/// channel, a page or an app that reads a broken semantic model is named with the model it reads through, and the step goes ahead once the person confirms each finding, which is recorded.
/// </summary>
public class CompatibilityHoldTests
{
    private const string Table = "sqlserver://dw/sales.orders";
    private static readonly ColumnChange DropPrice = new ContractedColumn("drop the column 'price' of 'sales.orders'", Table + "#price", Table).AsChange();
    private static readonly ColumnChange DropQty = new ContractedColumn("drop the column 'qty' of 'sales.orders'", Table + "#qty", Table).AsChange();

    private static DependencyNode Node(string channel, string kind, string name, IReadOnlyList<TableRead>? reads = null, IReadOnlyList<EntityModelRead>? models = null) =>
        new(LineageIdentity.SuiteObject($"gw~{channel}", kind, "sales-dw", name), new PackageNode(new PackageNodeKey("sales-dw", kind, name), reads ?? [], [], NodeReports.None, models));

    private static DependencyNode Model(string channel) => Node(channel, NodeKinds.SemanticModel, "sales", reads: [new TableRead(Table, ["price"])]);

    private static DependencyNode Dashboard(string channel) => Node(channel, NodeKinds.Page, "overview", models: [new EntityModelRead(Model(channel).Id, ["orders.revenue"])]);

    private static readonly DependencyNode TableOnly = Node("prod", NodeKinds.Page, "table-only", reads: [new TableRead(Table, [])]);

    private static IReadOnlyList<DependencyNode> Readers() => [Model("prod"), Model("test"), Dashboard("prod"), Dashboard("test"), TableOnly];

    [Fact]
    public void A_column_a_published_reader_reads_is_a_finding_naming_each_reader_and_its_channel()
    {
        var findings = CompatibilityCheck.Check([DropPrice], Readers());
        Assert.Equal([("overview", "prod"), ("table-only", "prod"), ("sales", "prod"), ("overview", "test"), ("sales", "test")], findings.Select(f => (f.Name, f.Channel)));
        var dashboard = findings.Single(f => f.Reader == Dashboard("test").Id);
        Assert.Equal(Model("test").Id, dashboard.Via);
        Assert.Contains("the page 'overview' of 'sales-dw'", dashboard.Text);
        Assert.Contains("reads the semantic-model 'sales', which reads 'price' of 'sales.orders'", dashboard.Text);
        Assert.True(findings.Single(f => f.Name == "table-only").WholeTable);
    }

    [Fact]
    public void A_column_nobody_binds_has_only_the_table_readers_and_no_step_no_findings()
    {
        Assert.Equal(["table-only"], CompatibilityCheck.Check([DropQty], Readers()).Select(f => f.Name));
        Assert.Empty(CompatibilityCheck.Check([], Readers()));
        Assert.Null(CompatibilityCheck.Hold("Dropping 'qty'", [], [], [], "--allow-consumer").Warning);
    }

    [Fact]
    public void After_the_readers_are_republished_without_the_column_the_step_goes_through()
    {
        var republished = new[] { Model("prod") with { Node = Model("prod").Node with { Reads = [new TableRead(Table, ["amount"])] } }, Dashboard("prod") };
        Assert.Empty(CompatibilityCheck.Check([DropPrice], republished));
    }

    [Fact]
    public void A_hold_names_each_reader_and_the_confirmation_that_lets_it_go_ahead()
    {
        var hold = CompatibilityCheck.Hold("Dropping 'price'", CompatibilityCheck.Check([DropPrice], Readers()), [], [], "--allow-consumer");
        Assert.True(hold.Held);
        Assert.Contains("the page 'overview' of 'sales-dw' (dbdatakit://gw~test/page/sales-dw/overview)", hold.Warning);
        Assert.Contains("--allow-consumer dbdatakit://gw~test/page/sales-dw/overview", hold.Warning);
        Assert.Equal(5, hold.Confirm.Count);
        Assert.Empty(hold.ConfirmationsUsed);
    }

    [Fact]
    public void A_server_that_did_not_answer_is_a_line_of_the_warning_confirmed_by_its_name()
    {
        var findings = CompatibilityCheck.Check([DropPrice], Readers());
        var hold = CompatibilityCheck.Hold("Dropping 'price'", findings, [("Gone gateway", "it could not be reached")], ["overview@prod", "overview@test", "table-only", Model("prod").Id, "sales@test"], "allow_consumers");
        Assert.Contains("'Gone gateway' did not give the nodes it serves (it could not be reached)", hold.Warning);
        Assert.Equal(["server:Gone gateway"], hold.Confirm);
        Assert.Empty(hold.Findings);
        Assert.Equal([Model("prod").Id, "overview@prod", "overview@test", "sales@test", "table-only"], hold.ConfirmationsUsed);

        var confirmed = CompatibilityCheck.Hold("Dropping 'price'", findings, [("Gone gateway", "x")], ["overview", "sales", "table-only", "server:Gone gateway"], "allow_consumers");
        Assert.False(confirmed.Held);
        Assert.Equal(["overview", "sales", "server:Gone gateway", "table-only"], confirmed.ConfirmationsUsed);
    }

    [Fact]
    public void A_confirmation_by_name_and_channel_lets_only_that_channel_through()
    {
        var hold = CompatibilityCheck.Hold("Dropping 'price'", CompatibilityCheck.Check([DropPrice], Readers()), [], ["overview@test"], "--allow-consumer");
        Assert.Contains(hold.Findings, f => f.Name == "overview" && f.Channel == "prod");
        Assert.DoesNotContain(hold.Findings, f => f.Name == "overview" && f.Channel == "test");
        Assert.Equal(["overview@test"], hold.ConfirmationsUsed);
    }

    [Fact]
    public void A_reader_of_the_entity_model_whose_table_a_contract_drops_is_found_by_the_model_it_reads()
    {
        const string territory = "postgres://store.example/store.sales.territory";
        var model = LineageIdentity.SuiteObject("gw~prod", NodeKinds.EntityModel, "model-sales", "sales");
        var app = Node("prod", NodeKinds.App, "portal", models: [new EntityModelRead(model, ["territory.manager"])]);
        var other = Node("prod", NodeKinds.App, "codes", models: [new EntityModelRead(model, ["territory.code"])]);
        var finding = Assert.Single(CompatibilityCheck.Check([new ColumnChange(territory, "manager", ColumnChanges.Removed)], [app, other], [model]));
        Assert.Equal((app.Id, "manager"), (finding.Reader, finding.Column));
    }

    [Fact]
    public void The_nodes_the_step_replaces_are_left_out()
    {
        var findings = CompatibilityCheck.Check([DropPrice], Readers(), skip: n => n.Node.Key.Kind == NodeKinds.Page);
        Assert.Equal(["sales", "sales"], findings.Select(f => f.Name));
    }
}
