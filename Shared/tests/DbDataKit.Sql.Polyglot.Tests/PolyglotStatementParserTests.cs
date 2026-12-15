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
    [InlineData(EngineNames.Postgres, "select id, total from orders where id > 10")]
    [InlineData(EngineNames.Postgres, "with recent as (select * from orders) select count(*) from recent")]
    [InlineData(EngineNames.Postgres, "select 1 union all select 2")]
    [InlineData(EngineNames.DuckDb, "from orders")]
    [InlineData(EngineNames.DuckDb, "describe orders")]
    [InlineData(EngineNames.SqlServer, "select top 5 * from dbo.orders with (nolock)")]
    [InlineData(EngineNames.MySql, "select `id` from orders limit 3")]
    [InlineData(EngineNames.Oracle, "select 1 from dual")]
    [InlineData(EngineNames.Postgres, "select * from (select 1) x where exists (select 1 from orders)")]
    public void A_query_that_only_reads_is_one_select(string engine, string sql) =>
        Assert.Equal([SqlStatementKind.Select], Kinds(engine, sql));

    [Theory]
    [InlineData(EngineNames.Postgres, "delete from orders", SqlStatementKind.Delete)]
    [InlineData(EngineNames.Postgres, "with gone as (delete from orders returning *) select * from gone", SqlStatementKind.Delete)]
    [InlineData(EngineNames.SqlServer, "select * into orders_copy from orders", SqlStatementKind.Insert)]
    [InlineData(EngineNames.Postgres, "select * from orders for share", SqlStatementKind.Utility)]
    [InlineData(EngineNames.SqlServer, "select next value for dbo.order_ids", SqlStatementKind.Utility)]
    [InlineData(EngineNames.Postgres, "select nextval('order_ids')", SqlStatementKind.Utility)]
    [InlineData(EngineNames.DuckDb, "select setval('order_ids', 1)", SqlStatementKind.Utility)]
    [InlineData(EngineNames.Oracle, "select order_ids.nextval from dual", SqlStatementKind.Utility)]
    [InlineData(EngineNames.Postgres, "create table t (a int)", SqlStatementKind.Ddl)]
    [InlineData(EngineNames.Postgres, "grant select on orders to ana", SqlStatementKind.Dcl)]
    public void A_statement_is_the_kind_of_the_first_part_that_writes(string engine, string sql, SqlStatementKind kind) =>
        Assert.Equal([kind], Kinds(engine, sql));

    [Fact]
    public void Each_statement_of_a_text_has_its_kind()
    {
        Assert.Equal([SqlStatementKind.Select, SqlStatementKind.Ddl], Kinds(EngineNames.Postgres, "select 1; drop table orders"));
        // a backslash ends no string in PostgreSQL, so the delete after it is a statement of its own
        Assert.Equal([SqlStatementKind.Select, SqlStatementKind.Delete], Kinds(EngineNames.Postgres, "select 'a\\' ; delete from orders; --'"));
    }

    [Fact]
    public void A_text_the_engine_cannot_parse_and_an_engine_polyglot_does_not_know_give_no_kinds()
    {
        Assert.Null(Kinds(EngineNames.Postgres, "select from where"));
        Assert.Null(Kinds(EngineNames.SqlServer, "select 1 begin tran"));
        Assert.Null(Kinds(EngineNames.FlightSql, "select 1"));
        Assert.Equal([SqlStatementKind.Unknown], Kinds(EngineNames.Postgres, "table orders"));
    }

    [Fact]
    public void The_read_only_check_refuses_with_the_parser_what_the_lexical_check_lets_through()
    {
        Native.Need();
        var sqlServer = DialectCatalog.For(new EngineId(EngineNames.SqlServer));
        const string advance = "select next value for dbo.order_ids";
        Assert.True(ReadOnlyPolicy.Check(advance, sqlServer).Allowed);
        var refused = ReadOnlyPolicy.Check(advance, sqlServer, Parser);
        Assert.False(refused.Allowed);
        Assert.Equal("the parser did not classify it as a single SELECT", refused.Reason);

        var oracle = DialectCatalog.For(new EngineId(EngineNames.Oracle));
        Assert.True(ReadOnlyPolicy.Check("select order_ids.nextval from dual", oracle).Allowed);
        Assert.False(ReadOnlyPolicy.Check("select order_ids.nextval from dual", oracle, Parser).Allowed);
        Assert.True(ReadOnlyPolicy.Check("select count(*) from orders", oracle, Parser).Allowed);
    }
}
