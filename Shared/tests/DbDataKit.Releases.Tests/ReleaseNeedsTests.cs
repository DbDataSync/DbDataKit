using DbDataKit.Lineage;
using DbDataKit.Releases;

namespace DbDataKit.Releases.Tests;

/// <summary>The needs a release derives at the cut from the nodes of its definitions.</summary>
public sealed class ReleaseNeedsTests
{
    private static PackageNode Page(string name, params string[] members) =>
        new(new PackageNodeKey("reports", NodeKinds.Page, name), [], [], NodeReports.None,
            [new EntityModelRead(GatewayNodes.DefinitionReference(NodeKinds.SemanticModel, "finance"), members,
                members.ToDictionary(m => m, m => m == "revenue" ? "decimal" : "text"))]);

    private static PackageNode BuildModel(string name, string table, params string[] columns) =>
        new(new PackageNodeKey("models", NodeKinds.BuildModel, name), [new TableRead(table, columns)],
            [new TableWrite($"postgres://@warehouse/mart.{name}", [new WrittenColumn("id", "bigint")], ["id"])], NodeReports.None);

    [Fact]
    public void Three_dashboards_over_finance_derive_one_need_with_the_members_they_read_between_them()
    {
        var needs = ReleaseNeeds.Derive([Page("board", "revenue"), Page("regions", "region"), Page("both", "revenue", "region")]);
        var finance = Assert.Single(needs.Models);
        Assert.Equal((NodeKinds.SemanticModel, "finance", (string?)null), (finance.Kind, finance.Name, finance.Project));
        Assert.Equal([new DerivedMemberRead("region", "text"), new DerivedMemberRead("revenue", "decimal")], finance.Members);
        Assert.Empty(finance.AnyMemberReaders);
        Assert.Equal(["reports/page:board", "reports/page:both", "reports/page:regions"], finance.Readers);
    }

    [Fact]
    public void A_release_that_contains_the_model_derives_no_need_of_it()
    {
        var model = new PackageNode(new PackageNodeKey("semantic", NodeKinds.SemanticModel, "finance"), [], [], NodeReports.None);
        Assert.Empty(ReleaseNeeds.Derive([Page("board", "revenue"), model]).Models);
    }

    [Fact]
    public void A_reader_that_may_read_any_member_is_named_beside_the_members_the_others_use()
    {
        var needs = ReleaseNeeds.Derive([Page("board", "revenue"), Page("sql")]);
        var finance = Assert.Single(needs.Models);
        Assert.Equal([new DerivedMemberRead("revenue", "decimal")], finance.Members);
        Assert.Equal(["reports/page:sql"], finance.AnyMemberReaders);
    }

    [Fact]
    public void Two_models_reading_one_table_derive_one_need_with_the_columns_of_both()
    {
        const string customers = "postgres://@crm/dbo.customers";
        var needs = ReleaseNeeds.Derive([BuildModel("dim_customer", customers, "id", "name"), BuildModel("dim_region", customers, "id", "region")]);
        var need = Assert.Single(needs.Tables);
        Assert.Equal(customers, need.Table);
        Assert.Equal(["id", "name", "region"], need.Columns);
        Assert.Equal(["models/build-model:dim_customer", "models/build-model:dim_region"], need.Readers);
    }

    [Fact]
    public void A_table_the_release_builds_is_no_need()
    {
        var staging = new PackageNode(new PackageNodeKey("erp-copy", NodeKinds.SyncMapping, "erp/customers"), [new TableRead("sqlserver://@erp/dbo.customers", [])],
            [new TableWrite("postgres://@crm/dbo.customers", [new WrittenColumn("id", "bigint")], ["id"])], NodeReports.None);
        var needs = ReleaseNeeds.Derive([staging, BuildModel("dim_customer", "postgres://@crm/dbo.customers", "id")]);
        var need = Assert.Single(needs.Tables);
        Assert.Equal("sqlserver://@erp/dbo.customers", need.Table);
        Assert.Empty(need.Columns);
        Assert.Equal(["erp-copy/sync-mapping:erp/customers"], need.AnyColumnReaders);
    }
}
