using DbDataKit.Lineage;
using DbDataKit.Releases;

namespace DbDataKit.Releases.Tests;

/// <summary>The list of changes of a release against the last one cut, and the version it suggests.</summary>
public sealed class ReleaseChangesTests
{
    private const string Orders = "postgres://@warehouse/sales.orders";
    private const string Customers = "postgres://@warehouse/sales.customers";
    private static readonly ReleaseVersion Last = new(2, 3, 0);

    private static ReleaseDefinition Model(string name, string table, string hash, params (string Name, string Type)[] columns) =>
        new(new PackageNode(new PackageNodeKey("models", NodeKinds.BuildModel, name), [],
            [new TableWrite(table, [.. columns.Select(c => new WrittenColumn(c.Name, c.Type))], ["id"])], NodeReports.None), hash);

    private static ReleaseDefinition Task(string hash) =>
        new(new PackageNode(new PackageNodeKey("erp", NodeKinds.IntegrationTask, "import"), [new TableRead("sqlserver://@erp/dbo.orders", ["id"])], [], NodeReports.None), hash);

    private static ReleaseContents Contents(params ReleaseDefinition[] definitions) => new(definitions, []);

    private static ReleaseChangeList Compare(ReleaseContents before, ReleaseContents now) => ReleaseChanges.Compare(now, new CutRelease(Last, before));

    private static readonly ReleaseContents Sales23 = Contents(
        Model("orders", Orders, "a1", ("id", "bigint"), ("total", "numeric(18,2)"), ("discount", "numeric(18,2)")),
        Model("customers", Customers, "b1", ("id", "bigint"), ("name", "text")),
        Task("c1"));

    [Fact]
    public void A_column_removed_from_a_build_models_writes_suggests_the_next_major_version_and_names_the_column()
    {
        var list = Compare(Sales23, Contents(
            Model("orders", Orders, "a2", ("id", "bigint"), ("total", "numeric(18,2)")),
            Model("customers", Customers, "b2", ("id", "bigint"), ("name", "text"), ("channel", "text")),
            Task("c1")));

        Assert.Equal(new ReleaseVersion(3, 0, 0), list.Suggested);
        Assert.Equal(VersionEffect.Major, list.Largest);
        Assert.Collection(list.Changes,
            added =>
            {
                Assert.Equal((ReleaseChangeKinds.ColumnAdded, "customers", "channel", VersionEffect.Minor), (added.What, added.Name, added.Column, added.Effect));
                Assert.Equal("text", added.TypeAfter);
            },
            removed =>
            {
                Assert.Equal((ReleaseChangeKinds.ColumnRemoved, "models", NodeKinds.BuildModel, "orders", Orders, "discount", VersionEffect.Major),
                    (removed.What, removed.Project, removed.Kind, removed.Name, removed.Table, removed.Column, removed.Effect));
                Assert.Equal("column 'discount' removed from 'sales.orders' of the build-model 'orders' of 'models': major, because removing it can break what reads it", removed.Text);
            });
    }

    [Fact]
    public void An_added_column_suggests_the_next_minor_version()
    {
        var list = Compare(Sales23, Contents(
            Model("orders", Orders, "a2", ("id", "bigint"), ("total", "numeric(18,2)"), ("discount", "numeric(18,2)"), ("channel", "text")),
            Model("customers", Customers, "b1", ("id", "bigint"), ("name", "text")),
            Task("c1")));
        var change = Assert.Single(list.Changes);
        Assert.Equal((ReleaseChangeKinds.ColumnAdded, "channel"), (change.What, change.Column));
        Assert.Equal(new ReleaseVersion(2, 4, 0), list.Suggested);
    }

    [Fact]
    public void An_edited_integration_task_with_unchanged_nodes_is_listed_cannot_judge()
    {
        var list = Compare(Sales23, Contents(Sales23.Definitions[0], Sales23.Definitions[1], Task("c2")));
        var change = Assert.Single(list.Changes);
        Assert.True(change.CannotJudge);
        Assert.Equal(("erp", NodeKinds.IntegrationTask, "import", VersionEffect.Patch), (change.Project, change.Kind, change.Name, change.Effect));
        Assert.Contains("cannot tell", change.Text);
        Assert.Equal(new ReleaseVersion(2, 3, 1), list.Suggested);
    }

    [Fact]
    public void A_first_release_suggests_1_0_0_and_an_unchanged_one_the_next_patch()
    {
        var first = ReleaseChanges.Compare(Sales23, null);
        Assert.Equal(new ReleaseVersion(1, 0, 0), first.Suggested);
        Assert.Empty(first.Changes);

        var same = Compare(Sales23, Sales23);
        Assert.Empty(same.Changes);
        Assert.Equal(new ReleaseVersion(2, 3, 1), same.Suggested);
    }

    [Fact]
    public void A_retyped_column_and_a_removed_definition_raise_the_major_number_and_an_added_definition_the_minor()
    {
        var retyped = Compare(Sales23, Contents(
            Model("orders", Orders, "a2", ("id", "int"), ("total", "numeric(18,2)"), ("discount", "numeric(18,2)")),
            Sales23.Definitions[1], Sales23.Definitions[2]));
        var change = Assert.Single(retyped.Changes);
        Assert.Equal((ReleaseChangeKinds.ColumnRetyped, "bigint", "int", VersionEffect.Major), (change.What, change.TypeBefore, change.TypeAfter, change.Effect));

        var removed = Compare(Sales23, Contents(Sales23.Definitions[0], Sales23.Definitions[2]));
        Assert.Equal(ReleaseChangeKinds.DefinitionRemoved, Assert.Single(removed.Changes).What);
        Assert.Equal(new ReleaseVersion(3, 0, 0), removed.Suggested);

        var added = Compare(Contents(Sales23.Definitions[0], Sales23.Definitions[2]), Sales23);
        Assert.Equal(ReleaseChangeKinds.DefinitionAdded, Assert.Single(added.Changes).What);
        Assert.Equal(new ReleaseVersion(2, 4, 0), added.Suggested);
    }

    [Fact]
    public void A_type_written_another_way_is_no_change_and_no_change_of_type_is_compatible_yet()
    {
        var spaced = Compare(Sales23, Contents(
            Model("orders", Orders, "a1", ("id", "BIGINT"), ("total", "NUMERIC(18, 2)"), ("discount", "numeric(18,2)")),
            Sales23.Definitions[1], Sales23.Definitions[2]));
        Assert.Empty(spaced.Changes);
        // the list of changes and the compatibility check read one set of compatible changes of type, which is empty: a wider number is a change that may break a reader
        Assert.Empty(TypeChanges.Compatible);
        Assert.False(TypeChanges.KeepsReaders("int", "bigint"));
    }

    [Fact]
    public void A_semantic_models_members_and_the_offers_are_compared()
    {
        var finance = new PackageNode(new PackageNodeKey("models", NodeKinds.SemanticModel, "finance"), [new TableRead(Orders, ["total"])], [], NodeReports.None);
        var before = new ReleaseContents([new ReleaseDefinition(finance, "f1", new Dictionary<string, string> { ["revenue"] = "number", ["region"] = "string" })],
            [new ReleaseOffer("orders", NodeKinds.BuildModel, "models", "sales.orders", ["id", "total"]), new ReleaseOffer("customers", NodeKinds.BuildModel, "models", "sales.customers", ["id"])]);
        var now = new ReleaseContents([new ReleaseDefinition(finance, "f2", new Dictionary<string, string> { ["revenue"] = "number", ["margin"] = "number" })],
            [new ReleaseOffer("orders", NodeKinds.BuildModel, "models", "sales.orders", ["id", "total", "channel"])]);

        var list = Compare(before, now);
        Assert.Equal(
            [(ReleaseChangeKinds.OfferRemoved, null), (ReleaseChangeKinds.OfferColumnAdded, "channel"), (ReleaseChangeKinds.MemberAdded, "margin"), (ReleaseChangeKinds.MemberRemoved, "region")],
            list.Changes.Select(c => (c.What, c.Column)));
        Assert.Equal(new ReleaseVersion(3, 0, 0), list.Suggested);
    }

    [Fact]
    public void A_change_of_what_a_definition_reads_raises_the_patch_number_and_is_not_cannot_judge()
    {
        var reads = new ReleaseDefinition(new PackageNode(new PackageNodeKey("erp", NodeKinds.IntegrationTask, "import"), [new TableRead("sqlserver://@erp/dbo.orders", ["id", "total"])], [], NodeReports.None), "c2");
        var list = Compare(Sales23, Contents(Sales23.Definitions[0], Sales23.Definitions[1], reads));
        var change = Assert.Single(list.Changes);
        Assert.Equal((ReleaseChangeKinds.ReadsChanged, VersionEffect.Patch, false), (change.What, change.Effect, change.CannotJudge));
        Assert.Equal(new ReleaseVersion(2, 3, 1), list.Suggested);
    }
}
