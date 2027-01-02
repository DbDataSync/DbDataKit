using DbDataKit.Connections;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Lineage.Tests;

/// <summary>Plan 18 G18: the design lineage a Runner package carries, its tables named by their slot until the Runner names them by the connection the channel binds.</summary>
public class PackageLineageTests
{
    private static readonly ConnectionDefinition Slot = PackageLineage.SlotConnection("wh", EngineNames.SqlServer);
    private static readonly ConnectionDefinition Warehouse = new() { Name = "warehouse", Engine = EngineNames.SqlServer, Address = new AddressSpec { Host = "WH.example", Database = "dw" } };

    private static LineageGraph Design()
    {
        var raw = LineageIdentity.Dataset(Slot, "dbo", "raw");
        var orders = LineageIdentity.Dataset(Slot, "dbo", "orders");
        var rawId = LineageIdentity.Column(Slot, raw, "amount");
        var amount = LineageIdentity.Column(Slot, orders, "amount");
        return new LineageGraph(
            [
                new LineageNode(raw.ToString(), NodeKind.Dataset, "dbo.raw", UnknownUpstream: true),
                new LineageNode(orders.ToString(), NodeKind.Dataset, "dbo.orders"),
                new LineageNode(rawId, NodeKind.Column, "amount", UnknownUpstream: true),
                new LineageNode(amount, NodeKind.Column, "amount"),
            ],
            [
                new LineageEdge(raw.ToString(), orders.ToString(), EdgeKind.Derives, Granularity.Table, Confidence.Derived),
                new LineageEdge(rawId, amount, EdgeKind.Derives, Granularity.Column, Confidence.Derived, "sum"),
            ]);
    }

    [Fact]
    public void A_document_is_written_the_same_every_time_and_read_back_and_another_schema_is_refused_naming_the_file()
    {
        var text = PackageLineage.Write(Design());
        Assert.Equal(text, PackageLineage.Write(Design()));
        Assert.DoesNotContain("\r", text);
        Assert.Contains("\"schema\": \"package-lineage/1\"", text);
        Assert.Equal(Design().Fingerprint(), PackageLineage.Read(text, "x").Fingerprint());

        var newer = Assert.Throws<LineageGraphException>(() => PackageLineage.Read(text.Replace("package-lineage/1", "package-lineage/2"), "lineage/design.json of p v3"));
        Assert.Contains("lineage/design.json of p v3", newer.Message);
        Assert.Contains("package-lineage/2", newer.Message);
        Assert.Contains("lineage/design.json", Assert.Throws<LineageGraphException>(() => PackageLineage.Read("{}", "lineage/design.json")).Message);
    }

    [Fact]
    public void A_table_named_by_its_slot_is_named_by_the_bound_connection_and_an_unbound_slot_is_said_and_left_apart()
    {
        Assert.Equal("wh", PackageLineage.SlotOf(LineageIdentity.Dataset(Slot, "dbo", "orders").ToString()));
        Assert.Null(PackageLineage.SlotOf(LineageIdentity.Dataset(Warehouse, "dbo", "orders").ToString()));

        var problems = new List<string>();
        var resolved = PackageLineage.Resolve(Design(), slot => slot == "wh" ? Warehouse : null, problems);
        Assert.Empty(problems);
        var orders = LineageIdentity.Dataset(Warehouse, "dbo", "orders");
        Assert.NotNull(resolved.Node(orders.ToString()));
        Assert.NotNull(resolved.Node(LineageIdentity.Column(Warehouse, orders, "amount")));
        Assert.Contains(resolved.Edges, e => e.To == orders.ToString() && e.From == LineageIdentity.Dataset(Warehouse, "dbo", "raw").ToString());
        Assert.DoesNotContain(resolved.Nodes, n => n.Id.Contains("@", StringComparison.Ordinal));

        var unbound = PackageLineage.Resolve(Design(), _ => null, problems);
        Assert.Contains("`wh`", Assert.Single(problems));
        Assert.Equal(Design().Fingerprint(), unbound.Fingerprint());
    }

    [Fact]
    public void The_newest_run_that_wrote_a_table_is_laid_on_the_edges_into_it_and_its_columns()
    {
        var graph = Design();
        var orders = LineageIdentity.Dataset(Slot, "dbo", "orders").ToString();
        var at = new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.Zero);
        var runs = PackageLineage.Runs(graph, [(orders, at, RunOutcome.Failed), (orders, at.AddHours(1), RunOutcome.Succeeded), ("sqlserver://elsewhere/x", at, RunOutcome.Failed)]);
        Assert.Equal(2, runs.Count);
        Assert.All(runs, r => Assert.Equal((at.AddHours(1), RunOutcome.Succeeded), (r.At, r.Outcome)));
        Assert.Contains(runs, r => r.To == orders);
        Assert.Contains(runs, r => r.To.EndsWith("#amount", StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_with_an_id_of_the_retired_suite_scheme_is_refused_naming_the_file()
    {
        var old = new LineageGraph([new LineageNode("suite://runner-package-sales/semantic/sales/revenue", NodeKind.SemanticMember, "sales: revenue")], []);

        var refused = Assert.Throws<LineageGraphException>(() => PackageLineage.Read(PackageLineage.Write(old), "lineage/design.json of sales v3"));

        Assert.StartsWith("lineage/design.json of sales v3 holds the lineage id `suite://runner-package-sales/semantic/sales/revenue`", refused.Message);
    }

    [Fact]
    public void A_node_the_package_names_by_reference_is_named_in_the_deployment_that_serves_it()
    {
        var orders = LineageIdentity.Dataset(Slot, "dbo", "orders");
        var column = LineageIdentity.Column(Slot, orders, "amount");
        var member = LineageIdentity.PackageReference("sales-dw", LineageIdentity.SemanticMemberKind, "sales/revenue");
        Assert.Equal("sales-dw/semantic:sales/revenue", member);
        var graph = new LineageGraph(
            [new LineageNode(orders.ToString(), NodeKind.Dataset, "dbo.orders"), new LineageNode(column, NodeKind.Column, "amount"), new LineageNode(member, NodeKind.SemanticMember, "sales: revenue")],
            [new LineageEdge(column, member, EdgeKind.Binds, Granularity.Column, Confidence.Declared, "sum")]);

        var resolved = PackageLineage.Resolve(graph, _ => Warehouse, [], LineageIdentity.ImplicitDeployment("main", "prod"));

        var bound = Assert.Single(resolved.Edges);
        Assert.Equal("dbdatakit://main~prod/semantic/sales-dw/sales/revenue", bound.To);
        Assert.StartsWith("sqlserver://wh.example/dw.dbo.orders#", bound.From);
        // with no deployment the package's own names stay
        Assert.Equal(member, Assert.Single(PackageLineage.Resolve(graph, _ => Warehouse, []).Edges).To);
    }

    [Fact]
    public void The_nodes_section_and_the_node_of_each_edge_are_written_read_back_and_named_in_the_deployment_and_a_wrong_shape_is_refused_naming_the_file()
    {
        var orders = LineageIdentity.Dataset(Slot, "dbo", "orders").ToString();
        var raw = LineageIdentity.Dataset(Slot, "dbo", "raw").ToString();
        var key = new PackageNodeKey("sales-dw", NodeKinds.BuildModel, "dbo.orders");
        var node = new PackageNode(key, [new TableRead(raw, ["amount"])], [new TableWrite(orders, [new WrittenColumn("amount", "decimal(18, 2)")], ["amount"])],
            new NodeReports("sqlserver-daily", "1d", Freshness: "orders_fresh"));
        var graph = new LineageGraph(Design().Nodes, Design().Edges.Select(e => e with { Node = key.Reference }));

        var text = PackageLineage.Write(graph, [node]);
        var (read, nodes) = PackageLineage.ReadDocument(text, "x");

        Assert.Equal(graph.Fingerprint(), read.Fingerprint());
        var back = Assert.Single(nodes);
        Assert.Equal(key, back.Key);
        Assert.Equal(("amount", "decimal(18, 2)"), (back.Writes[0].Columns[0].Name, back.Writes[0].Columns[0].Type));
        Assert.Equal(["amount"], back.Reads[0].Columns);
        Assert.Equal(node.Reports, back.Reports);
        Assert.Contains("\"build-model:dbo.orders\"", text);
        Assert.Empty(PackageLineage.ReadDocument(PackageLineage.Write(Design()), "x").Nodes);      // a package with no nodes writes no section

        var served = PackageLineage.Resolve(read, _ => Warehouse, [], LineageIdentity.ImplicitDeployment("main", "prod"));
        Assert.All(served.Edges, e => Assert.Equal("dbdatakit://main~prod/build-model/sales-dw/dbo.orders", e.Node));

        var wrong = Assert.Throws<LineageGraphException>(() => PackageLineage.ReadDocument(text.Replace("\"reports\"", "\"reported\""), "lineage/design.json of sales v3"));
        Assert.StartsWith("lineage/design.json of sales v3: nodes.build-model:dbo.orders has `reported`", wrong.Message);
    }
}
