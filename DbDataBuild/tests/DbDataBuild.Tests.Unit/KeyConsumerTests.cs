using DbDataBuild.Cli;
using DbDataKit.Build.Commands;
using DbDataKit.Lineage;
using Xunit;
using static DbDataBuild.Tests.Unit.TestSupport;

namespace DbDataBuild.Tests.Unit;

/// <summary>What reads the relationships a project's key calls state: lineage's key edges and the semantic layer's joins.</summary>
public class KeyConsumerTests
{
    private static void Write(string dir, string path, string text)
    {
        var full = Path.Combine(dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        TestFiles.WriteAllText(full, text);
    }

    /// <summary>A date dimension that owns <c>date_key</c>, and a fact that calls it twice under its own column names (<paramref name="factRoles"/> false: once, as <c>date_key</c>).</summary>
    private static string Project(bool factRoles = false, string? dimension = null)
    {
        var dir = NewProjectDir();
        Write(dir, "dbdatabuild.yml", "defaults: {connections: [sqlserver]}\ntracking: none\n");
        Write(dir, "models/staging/sales.yml", "name: staging.sales\nkind: mapped\ncolumns:\n  - {name: sold_on, type: DATE}\n  - {name: shipped_on, type: DATE}\n  - {name: amount, type: \"DECIMAL(10, 2)\"}\n");
        Write(dir, "models/marts/dim_date.yml", "name: marts.dim_date\nkind: view\ngrain: [date_key]\ncolumns:\n  - {name: date_key, type: BIGINT}\n  - {name: d, type: DATE}\nkeys:\n  date_key: {from: [d]}\n");
        Write(dir, "models/marts/dim_date.sql", dimension ?? "SELECT date_key(s.sold_on) AS date_key, s.sold_on AS d FROM staging.sales s\n");
        var columns = factRoles ? "  - {name: sold_date_key, type: BIGINT}\n  - {name: shipped_date_key, type: BIGINT}\n" : "  - {name: date_key, type: BIGINT}\n";
        Write(dir, "models/marts/fct_sales.yml", "name: marts.fct_sales\nkind: view\ncolumns:\n" + columns + "  - {name: amount, type: \"DECIMAL(10, 2)\"}\n");
        var select = factRoles ? "date_key(s.sold_on) AS sold_date_key, date_key(s.shipped_on) AS shipped_date_key" : "date_key(s.sold_on) AS date_key";
        Write(dir, "models/marts/fct_sales.sql", $"SELECT {select}, s.amount AS amount FROM staging.sales s\n");
        return dir;
    }

    /// <summary>A semantic file over the two models with no relationship of its own.</summary>
    private static void Semantic(string dir) => Write(dir, "semantic/sales.yml", """
        version: "0.3"
        name: sales
        dimensions:
          dates:
            attributes:
              day:
                type: date
                bindings:
                  default: {table: marts.dim_date, column: d}
        measures:
          sales.amount: {type: number, source: default, agg: sum, of: {table: marts.fct_sales, column: amount}}
        """);

    private static LineageGraph Design(ProjectContext ctx) => BuildLineage.Describe(ctx, BuildLineage.IdentityOf(ctx.Config, _ => null), "p", _ => DbDataKit.Lineage.NodeReports.None).Graph;

    private static IReadOnlyList<LineageEdge> KeyEdges(LineageGraph graph) => graph.Edges.Where(e => e.Detail?.StartsWith("key", StringComparison.Ordinal) == true).ToList();

    [Fact]
    public void A_column_that_holds_another_models_key_has_a_key_edge_from_it_with_its_role_and_no_node_reads_the_owner()
    {
        var ctx = ProjectContext.Load(Project(factRoles: true));

        var (graph, nodes) = BuildLineage.Describe(ctx, BuildLineage.IdentityOf(ctx.Config, _ => null), "p", _ => NodeReports.None);

        var edges = KeyEdges(graph).OrderBy(e => e.To, StringComparer.Ordinal).ToList();
        Assert.Equal(["key as shipped_date_key", "key as sold_date_key"], edges.Select(e => e.Detail));
        Assert.All(edges, e =>
        {
            Assert.Equal((EdgeKind.Derives, Granularity.Column, Confidence.Derived), (e.Kind, e.Granularity, e.Confidence));
            Assert.EndsWith("marts.dim_date#date_key", e.From, StringComparison.Ordinal);
            Assert.Contains("marts.fct_sales#", e.To, StringComparison.Ordinal);
            Assert.Null(e.Node);
        });
        // calling a key reads no table of its owner
        var fact = nodes.Single(n => n.Key.Name == "marts.fct_sales");
        Assert.DoesNotContain(fact.Reads, r => r.Table.Contains("dim_date", StringComparison.Ordinal));
    }

    [Fact]
    public void A_key_edge_that_would_close_a_circle_is_left_out()
    {
        // the dimension takes its keys from the fact's key column, so data already flows from the fact to the dimension's column
        var ctx = ProjectContext.Load(Project(dimension: "SELECT f.date_key AS date_key, CAST(NULL AS DATE) AS d FROM marts.fct_sales f\n"));
        Assert.Empty(KeyEdges(Design(ctx)));
    }

    [Fact]
    public void A_semantic_model_joins_on_the_key_its_fact_calls_without_a_relationship_of_its_own()
    {
        var dir = Project();
        Semantic(dir);
        var o = new StringWriter();
        var e = new StringWriter();
        Assert.True(CliApp.Run(["project", "compile", "--project", dir], o, e, environment: _ => null) == 0, o + e.ToString());

        var model = Assert.Single(ProjectContext.Load(dir).Semantic.Models);
        var join = Assert.Single(model.Compilation!.Relationships);
        Assert.Equal(("marts.fct_sales", "marts.dim_date", "date_key"), (join.FromModel, join.ToModel, join.Key));
        Assert.Equal(["date_key"], join.FromColumns);
        Assert.Contains(model.Compilation.Catalog.Doc.Sources.Values.SelectMany(s => s.Joins.Values), j => j.Condition?.Contains("date_key", StringComparison.Ordinal) == true);

        var shown = new StringWriter();
        Assert.Equal(0, CliApp.Run(["project", "show", "semantic", "--project", dir], shown, new StringWriter(), environment: _ => null));
        Assert.Contains("[key call, models/marts/fct_sales.sql]", shown.ToString());

        // a join a key call states is tested as one the file writes: orphan keys and a repeated key on the one side
        var checks = DbDataKit.Build.Semantic.SemanticChecks.Generate(model, ProjectContext.Load(dir).Config).Checks;
        Assert.Equal(["relationship_grain", "relationship_orphans"], checks.Select(c => c.Kind).Order());
        Assert.All(checks, c => Assert.Equal("models/marts/fct_sales.sql", c.File));
    }

    [Fact]
    public void Two_roles_of_one_key_are_left_to_the_semantic_file()
    {
        var dir = Project(factRoles: true);
        Semantic(dir);
        var ctx = ProjectContext.Load(dir);
        Assert.Equal(2, ctx.KeyRelationships.Count);
        Assert.All(ctx.Semantic.Models, m => Assert.True(m.Compilation is null || m.Compilation.Relationships.Count == 0));
    }
}
