using DbDataKit.Lineage;
using DbDataKit.State;

namespace DbDataKit.Lineage.Tests;

public sealed class MemberCompatibilityTests
{
    private static Dictionary<string, string> Members(params (string Name, string Type)[] members) => members.ToDictionary(m => m.Name, m => m.Type, StringComparer.Ordinal);

    private static readonly IReadOnlyList<(string Member, string Change, string TypeBefore, string? TypeAfter)> Dropped =
        MemberCompatibility.Changes(Members(("revenue", "number"), ("region", "string")), Members(("region", "String")));

    [Fact]
    public void A_removed_or_retyped_member_is_a_change_and_an_added_or_recased_one_is_not()
    {
        var changes = MemberCompatibility.Changes(Members(("revenue", "number"), ("day", "date"), ("region", "string")), Members(("day", "string"), ("region", "String"), ("more", "number")));
        Assert.Equal([("day", ColumnChanges.Retyped), ("revenue", ColumnChanges.Removed)], changes.Select(c => (c.Member, c.Change)));
    }

    [Fact]
    public void Saved_items_are_counted_per_member_an_item_once_and_one_with_unknown_members_counts_for_each()
    {
        var board = new SavedItem(SavedItemTypes.Dashboard, "board", "ana");
        var saved = Assert.Single(MemberCompatibility.Saved(DefinitionKindNames.SemanticModel, "finance", Dropped,
            [new("revenue", board), new("", board), new("", new SavedItem(SavedItemTypes.Query, "top", "bo")), new("region", new SavedItem(SavedItemTypes.Report, "other", "cy"))]));

        Assert.Equal((1, 0, 1), (saved.Count(SavedItemTypes.Dashboard), saved.Count(SavedItemTypes.Report), saved.Count(SavedItemTypes.Query)));
        Assert.Equal("'revenue' is used by 1 saved user dashboard and 1 saved query, and the change removes it from the semantic model 'finance': dashboard 'board' (ana), query 'top' (bo)", saved.Text(owners: true));
        Assert.DoesNotContain("(ana)", saved.Text(owners: false));
    }

    [Fact]
    public void The_text_names_the_first_items_and_counts_the_rest()
    {
        var uses = Enumerable.Range(0, SavedReaders.Named + 3).Select(i => new SavedUse("revenue", new SavedItem(SavedItemTypes.Dashboard, $"d{i:00}", "ana"))).ToList();
        Assert.EndsWith("and 3 more", Assert.Single(MemberCompatibility.Saved(DefinitionKindNames.SemanticModel, "finance", Dropped, uses)).Text(owners: true));
    }

    [Fact]
    public void A_published_definition_that_names_the_member_or_names_none_is_a_finding()
    {
        var reference = GatewayNodes.DefinitionReference(DefinitionKindNames.SemanticModel, "finance");
        PackageNode Node(string name, params string[] attributes) => new(new PackageNodeKey("sales", NodeKinds.Page, name), [], [], NodeReports.None, [new(reference, attributes)]);
        var findings = MemberCompatibility.Published(DefinitionKindNames.SemanticModel, "finance", Dropped,
            [("a", Node("a", "revenue")), ("b", Node("b")), ("c", Node("c", "region"))]);

        Assert.Equal([("a", false), ("b", true)], findings.Select(f => (f.Reader, f.WholeTable)));
        Assert.Contains("uses 'revenue' of the semantic model 'finance', which the change removes", findings[0].Text);
    }
}
