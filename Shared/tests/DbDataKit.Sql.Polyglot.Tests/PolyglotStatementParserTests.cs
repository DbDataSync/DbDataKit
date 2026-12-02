using DbDataKit.Dialect;

namespace DbDataKit.Sql.Polyglot.Tests;

/// <summary>The statement kinds polyglot-sql gives the read-only check, and what the check then allows.</summary>
public sealed class PolyglotStatementParserTests
{
    private static readonly PolyglotStatementParser Parser = new();

    private static IReadOnlyList<SqlStatementKind>? Kinds(string engine, string sql)
    {
        Native.Need();
        return Parser.Parse(sql, new EngineId(engine));
    }

    [Theory]
    [InlineData("postgres", "select id, total from orders where id > 10")]
    [InlineData("postgres", "with recent as (select * from orders) select count(*) from recent")]
    [InlineData("postgres", "select 1 union all select 2")]
    [InlineData("duckdb", "from orders")]
    [InlineData("duckdb", "describe orders")]
    [InlineData("sqlserver", "select top 5 * from dbo.orders with (nolock)")]
    [InlineData("mysql", "select `id` from orders limit 3")]
    [InlineData("oracle", "select 1 from dual")]
    [InlineData("postgres", "select * from (select 1) x where exists (select 1 from orders)")]
    public void A_query_that_only_reads_is_one_select(string engine, string sql) =>
        Assert.Equal([SqlStatementKind.Select], Kinds(engine, sql));

    [Theory]
    [InlineData("postgres", "delete from orders", SqlStatementKind.Delete)]
    [InlineData("postgres", "with gone as (delete from orders returning *) select * from gone", SqlStatementKind.Delete)]
    [InlineData("sqlserver", "select * into orders_copy from orders", SqlStatementKind.Insert)]
    [InlineData("postgres", "select * from orders for share", SqlStatementKind.Utility)]
    [InlineData("sqlserver", "select next value for dbo.order_ids", SqlStatementKind.Utility)]
    [InlineData("postgres", "select nextval('order_ids')", SqlStatementKind.Utility)]
    [InlineData("duckdb", "select setval('order_ids', 1)", SqlStatementKind.Utility)]
    [InlineData("oracle", "select order_ids.nextval from dual", SqlStatementKind.Utility)]
    [InlineData("postgres", "create table t (a int)", SqlStatementKind.Ddl)]
    [InlineData("postgres", "grant select on orders to ana", SqlStatementKind.Dcl)]
    public void A_statement_is_the_kind_of_the_first_part_that_writes(string engine, string sql, SqlStatementKind kind) =>
        Assert.Equal([kind], Kinds(engine, sql));

    [Fact]
    public void Each_statement_of_a_text_has_its_kind()
    {
        Assert.Equal([SqlStatementKind.Select, SqlStatementKind.Ddl], Kinds("postgres", "select 1; drop table orders"));
        // a backslash ends no string in PostgreSQL, so the delete after it is a statement of its own
        Assert.Equal([SqlStatementKind.Select, SqlStatementKind.Delete], Kinds("postgres", "select 'a\\' ; delete from orders; --'"));
    }

    [Fact]
    public void A_text_the_engine_cannot_parse_and_an_engine_polyglot_does_not_know_give_no_kinds()
    {
        Assert.Null(Kinds("postgres", "select from where"));
        Assert.Null(Kinds("sqlserver", "select 1 begin tran"));
        Assert.Null(Kinds("flightsql", "select 1"));
        Assert.Equal([SqlStatementKind.Unknown], Kinds("postgres", "table orders"));
    }

    [Fact]
    public void The_read_only_check_refuses_with_the_parser_what_the_lexical_check_lets_through()
    {
        Native.Need();
        var sqlServer = DialectCatalog.For(new EngineId("sqlserver"));
        const string advance = "select next value for dbo.order_ids";
        Assert.True(ReadOnlyPolicy.Check(advance, sqlServer).Allowed);
        var refused = ReadOnlyPolicy.Check(advance, sqlServer, Parser);
        Assert.False(refused.Allowed);
        Assert.Equal("the parser did not classify it as a single SELECT", refused.Reason);

        var oracle = DialectCatalog.For(new EngineId("oracle"));
        Assert.True(ReadOnlyPolicy.Check("select order_ids.nextval from dual", oracle).Allowed);
        Assert.False(ReadOnlyPolicy.Check("select order_ids.nextval from dual", oracle, Parser).Allowed);
        Assert.True(ReadOnlyPolicy.Check("select count(*) from orders", oracle, Parser).Allowed);
    }
}
