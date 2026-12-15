using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Sql.Polyglot.Tests;

/// <summary>The facade over the native library: the pin it was built for, and outcomes in place of exceptions.</summary>
public sealed class PolyglotSqlTests
{
    [Fact]
    public void The_pinned_commit_is_the_one_in_the_pin_file()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "DbDataBuild", "scripts", "polyglot.pin"))) root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("The repository root is not above the test.");
        var pin = File.ReadAllText(Path.Combine(root, "DbDataBuild", "scripts", "polyglot.pin")).Replace("\r\n", "\n");
        Assert.Contains($"COMMIT={PolyglotSql.PinnedCommit}\n", pin);
    }

    [Fact]
    public void A_parse_error_is_an_outcome_and_a_statement_parses_to_tagged_nodes()
    {
        Native.Need();
        var failed = PolyglotSql.Parse("select from where", "postgresql");
        Assert.False(failed.Ok);
        Assert.False(string.IsNullOrWhiteSpace(failed.Error));
        var parsed = PolyglotSql.Parse("select 1", "postgresql");
        Assert.True(parsed.Ok, parsed.Error);
        Assert.StartsWith("[{\"select\":", parsed.Data);
        Assert.Contains("tsql", PolyglotSql.DialectNames());
    }

    [Fact]
    public void TranspileOne_returns_the_one_statement_and_refuses_two()
    {
        Native.Need();
        var (result, sql) = PolyglotSql.TranspileOne("SELECT a FROM t ORDER BY a LIMIT 10", EngineNames.DuckDb, "tsql");
        Assert.True(result.Ok, result.Error);
        Assert.Contains("TOP 10", sql);
        var (two, none) = PolyglotSql.TranspileOne("SELECT 1; SELECT 2", EngineNames.DuckDb, "tsql");
        Assert.Equal(5, two.Status);
        Assert.Equal("Expected one statement, got 2.", two.Error);
        Assert.Null(none);
    }
}
