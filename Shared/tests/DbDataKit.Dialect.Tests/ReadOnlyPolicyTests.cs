using DbDataKit.Dialect;
using Xunit;

namespace DbDataKit.Dialect.Tests;

public class ReadOnlyPolicyTests
{
    private static ReadOnlyDecision Check(string engine, string sql) => ReadOnlyPolicy.Check(sql, DialectCatalog.Builtin.Get(engine));

    [Theory]
    [InlineData(EngineNames.SqlServer, "SELECT TOP (5) * FROM [update] ORDER BY 1;")]
    [InlineData(EngineNames.SqlServer, "WITH a AS (SELECT 1 x) SELECT * FROM a")]
    [InlineData(EngineNames.Postgres, "SELECT 'a; DROP TABLE x' -- delete\n")]
    [InlineData(EngineNames.Postgres, @"SELECT E'it\'s; DROP TABLE x'")]
    [InlineData(EngineNames.Postgres, "SELECT $$; DROP TABLE x$$")]
    [InlineData(EngineNames.Postgres, "SELECT \"insert\" FROM t /* drop */")]
    [InlineData(EngineNames.MySql, "SELECT `delete` FROM t # drop table")]
    [InlineData(EngineNames.MySql, "(SELECT 1) UNION (SELECT 2)")]
    [InlineData(EngineNames.Oracle, "SELECT q'[x'; DROP TABLE t]' FROM dual")]
    [InlineData(EngineNames.DuckDb, "FROM tbl")]
    [InlineData(EngineNames.Postgres, "TABLE tbl")]
    public void Allows_plain_reads(string engine, string sql)
        => Assert.True(Check(engine, sql).Allowed, Check(engine, sql).Reason);

    [Theory]
    [InlineData(EngineNames.Postgres, @"SELECT E'it\'s'; DROP TABLE x")]
    [InlineData(EngineNames.Postgres, @"SELECT 'a\'; DROP TABLE x --'")]
    [InlineData(EngineNames.Postgres, "SELECT pg_sleep(10)")]
    [InlineData(EngineNames.Postgres, "SELECT pg_catalog.pg_read_file('/etc/passwd')")]
    [InlineData(EngineNames.Postgres, "SELECT lo_import('/etc/passwd')")]
    [InlineData(EngineNames.Postgres, "SELECT nextval('s')")]
    [InlineData(EngineNames.Postgres, "SELECT * FROM dblink('x','select 1') t(a int)")]
    [InlineData(EngineNames.Postgres, "WITH d AS (DELETE FROM t RETURNING *) SELECT * FROM d")]
    [InlineData(EngineNames.Postgres, "SELECT * INTO newtab FROM t")]
    [InlineData(EngineNames.Postgres, "SELECT 1; SELECT 2")]
    [InlineData(EngineNames.Postgres, "SELECT 'unterminated")]
    [InlineData(EngineNames.Postgres, "COPY t TO '/tmp/x'")]
    [InlineData(EngineNames.SqlServer, "EXEC xp_cmdshell 'dir'")]
    [InlineData(EngineNames.SqlServer, "SELECT * FROM OPENROWSET('x','y','z')")]
    [InlineData(EngineNames.SqlServer, "SELECT * FROM OPENQUERY(srv, 'select 1')")]
    [InlineData(EngineNames.SqlServer, "SELECT * FROM OPENDATASOURCE('a','b').c.d.e")]
    [InlineData(EngineNames.SqlServer, "SELECT 1; DROP TABLE x")]
    [InlineData(EngineNames.SqlServer, "SELECT sys.xp_dirtree('c:')")]
    [InlineData(EngineNames.SqlServer, "DELETE FROM t")]
    [InlineData(EngineNames.MySql, "SELECT 1 /*!50000 ; DROP TABLE x */")]
    [InlineData(EngineNames.MySql, "SELECT * FROM t INTO OUTFILE '/tmp/x'")]
    [InlineData(EngineNames.MySql, "SELECT LOAD_FILE('/etc/passwd')")]
    [InlineData(EngineNames.MySql, "SELECT SLEEP(5)")]
    [InlineData(EngineNames.Oracle, "SELECT utl_http.request('x') FROM dual")]
    [InlineData(EngineNames.Oracle, "SELECT dbms_lock.sleep(5) FROM dual")]
    [InlineData(EngineNames.DuckDb, "SELECT * FROM read_csv('/etc/passwd')")]
    [InlineData(EngineNames.DuckDb, "COPY t TO 'x.csv'")]
    [InlineData(EngineNames.DuckDb, "ATTACH 'x.db'")]
    [InlineData(EngineNames.DuckDb, "INSTALL httpfs")]
    [InlineData(EngineNames.DuckDb, "LOAD httpfs")]
    [InlineData(EngineNames.DuckDb, "SELECT 1; ATTACH 'x'")]
    [InlineData(EngineNames.Ansi, "")]
    [InlineData(EngineNames.Ansi, "UPDATE t SET a = 1")]
    public void Refuses_hostile_sql(string engine, string sql)
    {
        var d = Check(engine, sql);
        Assert.False(d.Allowed);
        Assert.False(string.IsNullOrEmpty(d.Reason));
    }

    [Fact]
    public void Parser_seam_can_only_tighten()
    {
        var pg = DialectCatalog.Builtin.Get(EngineNames.Postgres);
        Assert.False(ReadOnlyPolicy.Check("SELECT 1", pg, new FixedParser([SqlStatementKind.Delete])).Allowed);
        Assert.True(ReadOnlyPolicy.Check("SELECT 1", pg, new FixedParser([SqlStatementKind.Select])).Allowed);
        Assert.False(ReadOnlyPolicy.Check("DELETE FROM t", pg, new FixedParser([SqlStatementKind.Select])).Allowed);
    }

    private sealed class FixedParser(IReadOnlyList<SqlStatementKind> kinds) : ISqlParser
    {
        public IReadOnlyList<SqlStatementKind>? Parse(string sql, EngineId engine) => kinds;
    }

    [Fact]
    public void Classifier_kinds()
    {
        var d = DialectCatalog.Builtin.Get(EngineNames.SqlServer);
        SqlStatementKind K(string s) => SqlStatementClassifier.Classify(s, d).Statements[0].Kind;
        Assert.Equal(SqlStatementKind.Insert, K("insert into t values (1)"));
        Assert.Equal(SqlStatementKind.Merge, K("merge t using s on 1=1 when matched then delete;"));
        Assert.Equal(SqlStatementKind.Ddl, K("drop table t"));
        Assert.Equal(SqlStatementKind.Dcl, K("grant select on t to u"));
        Assert.Equal(SqlStatementKind.Exec, K("exec sp_who"));
        Assert.Equal(SqlStatementKind.Update, K("with a as (select 1) update t set x = 1"));
        Assert.Equal(SqlStatementKind.Unknown, K("frobnicate"));
        Assert.Equal(2, SqlStatementClassifier.Classify("select 1; select 2;;", d).Statements.Count);
    }
}
