namespace DbDataKit.State.Tests;

public sealed class SchemaTests
{
    [Fact]
    public void Templates_render_the_engines_words_for_each_token()
    {
        const string template = "CREATE TABLE T (Id {{identity:Id}}, A {{key}} NOT NULL, B {{text}} NULL, C {{int}} NOT NULL);";

        var sqlite = StateTemplates.Render(template, SqliteStateDialect.Instance);

        Assert.DoesNotContain("{{", sqlite);
        Assert.Contains("Id INTEGER PRIMARY KEY AUTOINCREMENT", sqlite);
        Assert.Contains("A TEXT NOT NULL", sqlite);
    }

    [Fact]
    public void Splitting_ignores_semicolons_in_comments_and_strings()
    {
        const string script = """
            -- a note; with a semicolon
            CREATE TABLE A (X TEXT DEFAULT 'a;b');
            CREATE INDEX IX ON A(X); -- trailing; comment
            """;

        var statements = StateTemplates.SplitStatements(script);

        Assert.Equal(2, statements.Count);
        Assert.Contains("'a;b'", statements[0]);
    }

    [Fact]
    public void An_unknown_engine_names_the_built_in_ones()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => StateDialect.For("Oracle"));
        Assert.Contains(StateEngineIds.Sqlite, ex.Message);
        Assert.Contains(StateEngineIds.Postgres, ex.Message);
    }
}
