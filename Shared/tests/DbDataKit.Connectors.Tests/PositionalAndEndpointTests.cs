using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.FlightSql;
using DbDataKit.Connections.Odbc;
using DbDataKit.Dialect;
using DbDataKit.Transfer;

namespace DbDataKit.Connectors.Tests;

/// <summary>
/// What the database connector does for ODBC and Flight SQL without a server: where each connection string goes (the address the Runner checks against its outbound list), how named markers reach an ODBC driver, and which
/// table types of a Flight SQL server the catalog lists.
/// </summary>
public sealed class PositionalAndEndpointTests
{
    [Theory]
    [InlineData("Driver={ODBC Driver 18 for SQL Server};Server=tcp:DB.example,14330;UID=sa;PWD=x", "db.example", 14330)]
    [InlineData("Driver={ODBC Driver 18 for SQL Server};Server=db.example\\SQL2022;UID=sa;PWD=x", "db.example", 1433)]
    [InlineData("Driver={PostgreSQL Unicode};Server=pg.example;Database=d;UID=u;PWD=x", "pg.example", 5432)]
    [InlineData("Driver={PostgreSQL Unicode};Servername=pg.example;Port=6432;UID=u;PWD=x", "pg.example", 6432)]
    [InlineData("Driver={MySQL ODBC 9.1 Unicode Driver};Server=my.example;Port=3306;UID=u;PWD=x", "my.example", 3306)]
    public void An_odbc_string_names_the_server_its_driver_connects_to(string connectionString, string host, int port) =>
        Assert.Equal(new ConnectionEndpoint(host, port), new OdbcProvider().Composer.ReadEndpoint(connectionString));

    [Theory]
    [InlineData("DSN=warehouse;UID=u;PWD=x")]
    [InlineData("DSN=warehouse;Server=db.example;Port=1433")]
    [InlineData("Driver={MySQL ODBC 9.1 Unicode Driver};Server=my.example;UID=u")]
    [InlineData("Driver={ODBC Driver 18 for SQL Server};Server=np:\\\\.\\pipe\\sql\\query")]
    [InlineData("Driver={DuckDB Driver};Database=/data/w.duckdb")]
    [InlineData("Driver={PostgreSQL Unicode};Server=pg.example;Port=lots")]
    [InlineData("Driver={broken;Server=x")]
    public void An_odbc_string_whose_server_is_not_in_it_names_none(string connectionString) =>
        Assert.Null(new OdbcProvider().Composer.ReadEndpoint(connectionString));

    [Fact]
    public void A_flight_sql_string_names_the_host_and_port_of_its_address()
    {
        var composer = new FlightSqlProvider().Composer;
        Assert.Equal(new ConnectionEndpoint("flight.example", 31337), composer.ReadEndpoint("grpc+tls://Flight.Example:31337;token=abc"));
        Assert.Equal(new ConnectionEndpoint("127.0.0.1", 8815), composer.ReadEndpoint("grpc://127.0.0.1:8815;user=u;password={p;w}"));
        Assert.Null(composer.ReadEndpoint("flight.example:31337"));
        Assert.Null(composer.ReadEndpoint("grpc://flight.example"));
    }

    private sealed class Recorder : IWriteExecutor
    {
        public List<SqlStatement> Statements { get; } = [];

        public Task<long> ExecuteAsync(SqlStatement statement, CancellationToken ct)
        {
            Statements.Add(statement);
            return Task.FromResult(1L);
        }

        public Task<object?> ScalarAsync(SqlStatement statement, CancellationToken ct)
        {
            Statements.Add(statement);
            return Task.FromResult<object?>(null);
        }

        public Task BeginAsync(CancellationToken ct) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;
        public Task RollbackAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<bool> TryLockAsync(string resource, bool shared, CancellationToken ct) => Task.FromResult(true);
        public Task UnlockAsync(string resource, bool shared, CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static SqlStatement Statement(string text, params (string Marker, object? Value)[] parameters) =>
        new("s", text, parameters.Select(p => new Transfer.SqlParameter(p.Marker, p.Marker.TrimStart('@', ':'), CanonicalType.Of(CanonicalKind.Int32), p.Value)).ToList(), new WriteIntent("s", WriteKind.Any, "s"));

    [Fact]
    public async Task Named_markers_reach_an_odbc_driver_as_question_marks_bound_in_order()
    {
        var inner = new Recorder();
        var executor = new PositionalWriteExecutor(inner, DialectCatalog.Builtin.Get(EngineId.Ansi));

        await executor.ExecuteAsync(Statement("update t set a = @a, note = '@b' where b = @b or a = @a", ("@a", 1), ("@b", 2)), CancellationToken.None);
        var sent = Assert.Single(inner.Statements);
        Assert.Equal("update t set a = ?, note = '@b' where b = ? or a = ?", sent.Text);
        Assert.Equal([1, 2, 1], sent.Parameters.Select(p => (int)p.Value!));
        Assert.True(sent.Parameters.All(p => p.Marker == "?"));

        // a batch insert in a dialect with named markers, and one already positional, both arrive positional
        var named = new PositionalWriteExecutor(inner, DialectCatalog.Builtin.Get(EngineId.SqlServer));
        await named.ExecuteAsync(Statement("insert into t values (@p0, @p1), (@p2, @p3)", ("@p0", 1), ("@p1", 2), ("@p2", 3), ("@p3", 4)), CancellationToken.None);
        Assert.Equal("insert into t values (?, ?), (?, ?)", inner.Statements[1].Text);
        await executor.ExecuteAsync(Statement("insert into t values (?, ?)", ("?", 5), ("?", 6)), CancellationToken.None);
        Assert.Equal("insert into t values (?, ?)", inner.Statements[2].Text);
        Assert.Equal([5, 6], inner.Statements[2].Parameters.Select(p => (int)p.Value!));

        var missing = await Assert.ThrowsAsync<ConnectionApiException>(() => executor.ExecuteAsync(Statement("delete from t where a = @a and b = @b", ("@a", 1)), CancellationToken.None));
        Assert.Equal("parameter-missing", missing.Failure.Code);
    }

    [Theory]
    [InlineData("TABLE", DatabaseObjectKind.Table)]
    [InlineData("BASE TABLE", DatabaseObjectKind.Table)]
    [InlineData("view", DatabaseObjectKind.View)]
    [InlineData("SYSTEM TABLE", null)]
    [InlineData("LOCAL TEMPORARY", null)]
    [InlineData("SYNONYM", null)]
    public void A_flight_sql_table_type_is_a_table_a_view_or_not_listed(string type, DatabaseObjectKind? kind) => Assert.Equal(kind, FlightSqlCatalog.KindOf(type));
}
