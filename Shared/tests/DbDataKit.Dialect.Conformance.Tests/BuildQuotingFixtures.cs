using Xunit;

namespace DbDataKit.Dialect.Conformance.Tests;

/// <summary>
/// The quoting cases DbDataBuild's DDL generators, tracking DDL and loaders rely on (plan 13, B01), pinned here against the shared dialects they quote through.
/// Build's own `DdlGeneratorTests` check the statement text; these check the rule underneath, so a change to a dialect fails in the shared suite first.
/// </summary>
public sealed class BuildQuotingFixtures
{
    [Theory]
    [InlineData(EngineNames.SqlServer, "orders", "[orders]")]
    [InlineData(EngineNames.SqlServer, "we]ird", "[we]]ird]")]
    [InlineData(EngineNames.SqlServer, "with space", "[with space]")]
    [InlineData(EngineNames.SqlServer, "select", "[select]")]
    [InlineData(EngineNames.SqlServer, "é.ü", "[é.ü]")]
    [InlineData(EngineNames.Fabric, "orders", "[orders]")]
    [InlineData(EngineNames.Fabric, "we]ird", "[we]]ird]")]
    [InlineData(EngineNames.Postgres, "orders", "\"orders\"")]
    [InlineData(EngineNames.Postgres, "we\"ird", "\"we\"\"ird\"")]
    [InlineData(EngineNames.Postgres, "Mixed Case", "\"Mixed Case\"")]
    [InlineData(EngineNames.Postgres, "select", "\"select\"")]
    public void Identifiers_are_quoted_as_Build_writes_them(string dialect, string name, string expected)
    {
        var d = DialectCatalog.Builtin.Get(dialect);
        Assert.Equal(expected, d.Quote(name));
        Assert.Equal([name], d.SplitQualifiedName(expected));
    }

    [Theory]
    [InlineData(EngineNames.SqlServer, "[marts].[fct]")]
    [InlineData(EngineNames.Fabric, "[marts].[fct]")]
    [InlineData(EngineNames.Postgres, "\"marts\".\"fct\"")]
    public void A_schema_and_table_are_quoted_part_by_part(string dialect, string expected) =>
        Assert.Equal(expected, DialectCatalog.Builtin.Get(dialect).QuoteQualified(["marts", "fct"]));

    [Theory, InlineData(EngineNames.SqlServer), InlineData(EngineNames.Fabric), InlineData(EngineNames.Postgres)]
    public void An_empty_name_and_a_name_with_a_control_character_are_refused(string dialect)
    {
        var d = DialectCatalog.Builtin.Get(dialect);
        Assert.ThrowsAny<ArgumentException>(() => d.Quote(""));
        Assert.ThrowsAny<ArgumentException>(() => d.Quote("a\u0001b"));
    }
}
