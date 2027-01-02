using DbDataKit.Lineage;
using DbDataKit.Releases;

namespace DbDataKit.Releases.Tests;

/// <summary>The release file (<c>release/1</c>): read strictly, each problem naming the file and the line.</summary>
public sealed class ReleaseFileTests
{
    private static readonly string[] Projects = ["models", "masterdata", "billing", "portal"];

    private static string Examples()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "DbDataKit.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        return Path.Combine(folder.FullName, "Shared", "tests", "DbDataKit.Releases.Tests", "examples");
    }

    [Fact]
    public void The_example_release_reads_with_what_the_cut_wrote()
    {
        var release = ReleaseFile.Read(Path.Combine(Examples(), "sales.release.yaml"), "sales.release.yaml", Projects);
        Assert.Equal("sales", release.Name);
        Assert.Equal(new ReleaseVersion(2, 3, 0), release.Version);
        Assert.Equal(["models", "masterdata", "billing", "portal"], release.Includes);
        Assert.Equal([new ReleaseTarget("public", "gateway"), new ReleaseTarget("jobs", "runner")], release.Targets);
        Assert.Equal([new ReleaseParameter("warehouse", "connection"), new ReleaseParameter("crm", "connection")], release.Parameters);
        var customers = release.Needs[0];
        Assert.Equal(("customers", NodeKinds.BuildModel, "customers"), (customers.Name, customers.Kind, customers.Offer));
        Assert.Equal(new ReleaseReference("reference-data", "reference-data", new ReleaseVersion(2, 2, 0)), customers.From);
        Assert.Equal([new ReleaseNeedRead("id", "BIGINT"), new ReleaseNeedRead("name", "VARCHAR"), new ReleaseNeedRead("region", "VARCHAR")], customers.Reads);
        var finance = release.Needs[1];
        Assert.Null(finance.From);
        Assert.Equal(new ReleaseNeedRead("revenue", "DECIMAL(18, 2)"), finance.Reads[0]);
        Assert.Equal(["portal/app:portal"], finance.AnyMemberReaders);
        Assert.Empty(customers.AnyMemberReaders);
        var orders = Assert.Single(release.Offers);
        Assert.Equal(("orders", NodeKinds.BuildModel, "models", "sales.orders"), (orders.Name, orders.Kind, orders.Project, orders.Model));
        Assert.Equal(["id", "customer_id", "total", "ordered_at"], orders.Columns);
    }

    [Fact]
    public void A_release_before_its_cut_has_no_version_and_no_needs()
    {
        var release = ReleaseFile.Parse("schema: release/1\nname: sales\nincludes: [models]\n", "sales.release.yaml", Projects);
        Assert.Null(release.Version);
        Assert.Empty(release.Needs);
        Assert.Empty(release.Targets);
    }

    [Fact]
    public void The_workspace_files_releases_are_read_together()
    {
        var releases = WorkspaceReleases.Read(Examples(), "workspace.yaml", [new ReleaseFileReference("sales.release.yaml", 8)], Projects);
        Assert.Equal(["sales"], releases.Select(r => r.Name));
    }

    [Fact]
    public void A_path_under_releases_with_no_file_names_the_workspace_file_and_the_line()
    {
        var ex = Assert.Throws<ReleaseFileException>(() => WorkspaceReleases.Read(Examples(), "workspace.yaml", [new ReleaseFileReference("releases/gone.release.yaml", 9)], Projects));
        Assert.StartsWith("workspace.yaml:9:", ex.Message);
        Assert.Contains("releases/gone.release.yaml", ex.Message);
    }

    [Fact]
    public void Two_files_that_name_one_release_are_refused_naming_both()
    {
        var folder = Directory.CreateTempSubdirectory("releases-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.yaml"), "schema: release/1\nname: sales\nincludes: [models]\n");
            File.WriteAllText(Path.Combine(folder, "b.yaml"), "schema: release/1\nname: sales\nincludes: [portal]\n");
            var ex = Assert.Throws<ReleaseFileException>(() => WorkspaceReleases.Read(folder, "workspace.yaml", [new("a.yaml", 7), new("b.yaml", 8)], Projects));
            Assert.Contains("b.yaml", ex.Message);
            Assert.Contains("a.yaml", ex.Message);
        }
        finally { Directory.Delete(folder, true); }
    }

    private const string Head = "schema: release/1\nname: sales\nincludes: [models]\n";

    [Theory]
    [InlineData("name: sales\nincludes: [models]\n", "has no 'schema: release/1'")]
    [InlineData("schema: release/2\nname: sales\nincludes: [models]\n", "sales.release.yaml:1:")]
    [InlineData("schema: release/1\nincludes: [models]\n", "has no name")]
    [InlineData("schema: release/1\nname: Sales\nincludes: [models]\n", "sales.release.yaml:2: 'Sales' is not a release name")]
    [InlineData("schema: release/1\nname: sales\n", "has no 'includes:'")]
    [InlineData("schema: release/1\nname: sales\nincludes: []\n", "sales.release.yaml:3: 'includes' lists no project")]
    [InlineData("schema: release/1\nname: sales\nincludes: [models, ledger]\n", "sales.release.yaml:3: 'ledger' is not a project of the workspace file")]
    [InlineData("schema: release/1\nname: sales\nincludes:\n  - models\n  - models\n", "sales.release.yaml:5: 'models' is listed twice")]
    [InlineData("schema: release/1\nname: sales\nname: other\nincludes: [models]\n", "sales.release.yaml:3:")]
    [InlineData(Head + "targets:\n  jobs: {kind: runner}\n  jobs: {kind: gateway}\n", "sales.release.yaml:6:")]
    [InlineData(Head + "version: 2.3\n", "sales.release.yaml:4: '2.3' is not a release version")]
    [InlineData(Head + "version: 02.3.0\n", "sales.release.yaml:4:")]
    [InlineData(Head + "channel: prod\n", "sales.release.yaml:4: 'channel' is not a key of release/1")]
    [InlineData(Head + "targets:\n  jobs: {kind: sync}\n", "sales.release.yaml:5: 'sync' is not a kind of target")]
    [InlineData(Head + "targets:\n  jobs: {}\n", "has no kind")]
    [InlineData(Head + "targets:\n  jobs: {kind: runner, group: x}\n", "sales.release.yaml:5: 'group' is not a key")]
    [InlineData(Head + "targets:\n  Jobs: {kind: runner}\n", "sales.release.yaml:5: 'Jobs' is not a name under 'targets'")]
    [InlineData(Head + "parameters:\n  orders_table: {kind: table}\n", "sales.release.yaml:5: 'table' is not a kind of parameter")]
    [InlineData(Head + "needs:\n  customers: {kind: table, reads: {id: BIGINT}}\n", "sales.release.yaml:5: 'table' is not a kind of need")]
    [InlineData(Head + "needs:\n  customers: {kind: build-model}\n", "has no 'reads:'")]
    [InlineData(Head + "needs:\n  customers: {kind: build-model, reads: [id, name]}\n", "sales.release.yaml:5: 'reads' of the need 'customers' is a mapping")]
    [InlineData(Head + "needs:\n  customers: {kind: build-model, reads: {id: }}\n", "has no type")]
    [InlineData(Head + "needs:\n  customers: {kind: build-model, from: reference-data, reads: {id: BIGINT}}\n", "sales.release.yaml:5: 'reference-data' does not name a cut release")]
    [InlineData(Head + "needs:\n  customers: {kind: build-model, offer: customers, reads: {id: BIGINT}}\n", "names an offer but no release")]
    [InlineData(Head + "offers:\n  orders: {kind: report, project: models, model: sales.orders}\n", "sales.release.yaml:5: 'report' is not a kind of offer")]
    [InlineData(Head + "offers:\n  orders: {kind: build-model, project: portal, model: sales.orders}\n", "sales.release.yaml:5: the offer 'orders' is in the project 'portal', which the release does not include")]
    [InlineData(Head + "offers:\n  orders: {kind: build-model, project: models}\n", "has no model")]
    [InlineData(Head + "offers:\n  orders: {kind: build-model, project: models, model: sales.orders, columns: [id, id]}\n", "'id' is listed twice under 'columns'")]
    public void A_file_that_does_not_read_names_the_file_the_line_and_the_problem(string text, string expected)
    {
        var ex = Assert.Throws<ReleaseFileException>(() => ReleaseFile.Parse(text, "sales.release.yaml", Projects));
        Assert.Contains("sales.release.yaml", ex.Message);
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void A_need_read_only_by_a_reader_that_may_read_any_member_lists_no_members()
    {
        var release = ReleaseFile.Parse(Head + "needs:\n  finance: {kind: semantic-model, any_member: [\"reports/page:sql\"]}\n", "sales.release.yaml", Projects);
        var finance = Assert.Single(release.Needs);
        Assert.Empty(finance.Reads);
        Assert.Equal(["reports/page:sql"], finance.AnyMemberReaders);
    }

    [Fact]
    public void A_reader_under_any_member_that_does_not_name_a_node_fails_naming_the_need()
    {
        var ex = Assert.Throws<ReleaseFileException>(() => ReleaseFile.Parse(Head + "needs:\n  finance: {kind: semantic-model, any_member: [board]}\n", "sales.release.yaml", Projects));
        Assert.Contains("sales.release.yaml:", ex.Message);
        Assert.Contains("'board' under 'any_member' of the need 'finance'", ex.Message);
    }

    [Fact]
    public void Every_kind_of_need_and_offer_is_accepted()
    {
        foreach (var kind in ReleaseKinds.Nodes)
        {
            var release = ReleaseFile.Parse(Head + $"needs:\n  a: {{kind: {kind}, reads: {{x: INTEGER}}}}\noffers:\n  b: {{kind: {kind}, project: models, model: m}}\n", "sales.release.yaml", Projects);
            Assert.Equal(kind, release.Needs[0].Kind);
            Assert.Equal(kind, release.Offers[0].Kind);
        }
    }

    [Theory]
    [InlineData("2.3.0", "2.10.0")]
    [InlineData("1.9.9", "2.0.0")]
    [InlineData("0.1.0", "0.1.1")]
    public void Versions_compare_by_their_numbers(string lower, string higher)
    {
        Assert.True(ReleaseVersion.TryParse(lower) < ReleaseVersion.TryParse(higher));
        Assert.Equal(higher, ReleaseVersion.TryParse(higher)!.Value.ToString());
    }

    [Theory]
    [InlineData("sales@1.0.0", null, "sales")]
    [InlineData("reference-data/customers@2.2.0", "reference-data", "customers")]
    public void A_reference_names_a_cut_release(string text, string? workspace, string release)
    {
        var reference = ReleaseReference.TryParse(text);
        Assert.NotNull(reference);
        Assert.Equal((workspace, release), (reference.Workspace, reference.Release));
        Assert.Equal(text, reference.ToString());
    }

    [Theory]
    [InlineData("sales")]
    [InlineData("sales@main")]
    [InlineData("@1.0.0")]
    [InlineData("a/b/c@1.0.0")]
    public void A_reference_without_a_version_is_not_one(string text) => Assert.Null(ReleaseReference.TryParse(text));
}
