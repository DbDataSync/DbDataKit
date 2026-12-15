using Apache.Arrow;
using Apache.Arrow.Types;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Secrets;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Connectors.Tests;

/// <summary>
/// Each shipped database connector called through the database connection API: DuckDB in this process, and SQL Server, PostgreSQL, MySQL and Oracle against the test engines (<c>testenv/testenv.sh up mssql postgres mysql oracle</c>, then
/// <c>eval "$(testenv/testenv.sh env dbdatakit)"</c>; skipped, naming what to start, without them).
/// </summary>
public sealed class DatabaseConnectorTests
{
    private static ConnectionContext DuckDb(string file, AccessMode access = AccessMode.Readwrite) => new()
    {
        Definition = new ConnectionDefinition { Name = "warehouse", Engine = EngineNames.DuckDb, Access = access, Address = new AddressSpec { Database = file } },
    };

    private static async IAsyncEnumerable<RecordBatch> Batches(params RecordBatch[] batches)
    {
        foreach (var batch in batches)
        {
            await Task.Yield();
            yield return batch;
        }
    }

    private static RecordBatch Orders(int[] ids, string?[] names, decimal[] amounts)
    {
        var id = new Int32Array.Builder().AppendRange(ids).Build();
        var name = new StringArray.Builder();
        foreach (var n in names) { if (n is null) name.AppendNull(); else name.Append(n); }
        var amount = new Decimal128Array.Builder(new Decimal128Type(10, 2));
        foreach (var a in amounts) amount.Append(a);
        var schema = new Schema([new Field("id", Int32Type.Default, false), new Field("name", StringType.Default, true), new Field("amount", new Decimal128Type(10, 2), true)], null);
        return new RecordBatch(schema, [id, name.Build(), amount.Build()], ids.Length);
    }

    private static async Task<List<RecordBatch>> ReadAll(IDatabaseResult result)
    {
        var batches = new List<RecordBatch>();
        await foreach (var batch in result.ReadBatchesAsync()) batches.Add(batch);
        return batches;
    }

    [Fact]
    public async Task DuckDb_writes_batches_streams_a_query_as_arrow_batches_runs_a_statement_and_reads_the_catalog()
    {
        var folder = Directory.CreateTempSubdirectory("dbdatakit-db-api-").FullName;
        var file = Path.Combine(folder, "warehouse.duckdb");
        try
        {
            await using (var db = await DatabaseConnector.OpenAsync(DuckDb(file)))
            {
                Assert.Equal(EngineNames.DuckDb, db.Engine);
                await db.ExecuteAsync(new DatabaseCommand("create table orders (id integer primary key, name varchar, amount decimal(10,2), placed date, changed timestamp, paid boolean, note blob)"));
                Assert.Equal(3, await db.WriteAsync(new DatabaseTable(null, "orders"), Batches(Orders([1, 2], ["Ada", null], [10.50m, 0m]), Orders([3], ["Ben"], [7.25m]))));
                Assert.Equal(1, await db.ExecuteAsync(new DatabaseCommand("update orders set placed = $placed, paid = true, note = $note where id = $id",
                    new Dictionary<string, object?> { ["placed"] = new DateOnly(2026, 11, 30), ["note"] = new byte[] { 1, 2 }, ["id"] = 1 })));

                await using (var result = await db.QueryAsync(new DatabaseCommand("select id, name, amount, placed, changed, paid, note from orders where id >= $min order by id", new Dictionary<string, object?> { ["min"] = 1 }), batchRows: 2))
                {
                    Assert.Equal(["id", "name", "amount", "placed", "changed", "paid", "note"], result.Schema.FieldsList.Select(f => f.Name));
                    Assert.Equal([ArrowTypeId.Int32, ArrowTypeId.String, ArrowTypeId.Decimal128, ArrowTypeId.Date32, ArrowTypeId.Timestamp, ArrowTypeId.Boolean, ArrowTypeId.Binary], result.Schema.FieldsList.Select(f => f.DataType.TypeId));
                    var batches = await ReadAll(result);
                    Assert.Equal([2, 1], batches.Select(b => b.Length));
                    var first = batches[0];
                    Assert.Equal(1, ((Int32Array)first.Column(0)).GetValue(0));
                    Assert.Equal("Ada", ((StringArray)first.Column(1)).GetString(0));
                    Assert.Null(((StringArray)first.Column(1)).GetString(1));
                    Assert.Equal(10.50m, ((Decimal128Array)first.Column(2)).GetValue(0));
                    Assert.Equal(new DateOnly(2026, 11, 30), ((Date32Array)first.Column(3)).GetDateOnly(0));
                    Assert.True(((BooleanArray)first.Column(5)).GetValue(0));
                    Assert.Equal(new byte[] { 1, 2 }, ((BinaryArray)first.Column(6)).GetBytes(0).ToArray());
                    Assert.Equal("Ben", ((StringArray)batches[1].Column(1)).GetString(0));
                }

                // an empty result still has its columns, and a column without a name gets one by its position
                await using (var empty = await db.QueryAsync(new DatabaseCommand("select id, id, 1 + 1 from orders where id < 0")))
                {
                    Assert.Equal(3, empty.Schema.FieldsList.Count);
                    Assert.Equal(3, empty.Schema.FieldsList.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                    Assert.Empty(await ReadAll(empty));
                }

                var entry = Assert.Single(await db.ReadCatalogAsync(new DatabaseCatalogRequest(Table: "orders")).ToListAsync());
                Assert.Equal(("main", "orders", DatabaseObjectKind.Table), (entry.Schema, entry.Name, entry.Kind));
                Assert.Equal(["id"], entry.PrimaryKey);
                Assert.Equal(7, entry.Columns.FieldsList.Count);
                Assert.Equal("DECIMAL(10,2)", entry.Columns.GetFieldByName("amount").Metadata[DatabaseApi.NativeTypeKey], ignoreCase: true);
                Assert.False(entry.Columns.GetFieldByName("id").IsNullable);
                Assert.Empty(await db.ReadCatalogAsync(new DatabaseCatalogRequest(Table: "nothing_here")).ToListAsync());
            }

            // a read-only connection reads, and refuses a statement and a write before anything reaches the database
            await using (var reader = await DatabaseConnector.OpenAsync(DuckDb(file, AccessMode.Readonly)))
            {
                await using (var rows = await reader.QueryAsync(new DatabaseCommand("select count(*) as n from orders")))
                    Assert.Equal(3L, ((Int64Array)(await ReadAll(rows))[0].Column(0)).GetValue(0));
                var statement = await Assert.ThrowsAsync<ConnectionApiException>(() => reader.ExecuteAsync(new DatabaseCommand("delete from orders")));
                Assert.Equal(ConnectionApiFailureKind.Permission, statement.Failure.Kind);
                var write = await Assert.ThrowsAsync<ConnectionApiException>(() => reader.WriteAsync(new DatabaseTable(null, "orders"), Batches(Orders([9], ["Eve"], [1m]))));
                Assert.Equal(ConnectionApiFailureKind.Permission, write.Failure.Kind);
            }

            await using (var again = await DatabaseConnector.OpenAsync(DuckDb(file)))
            await using (var rows = await again.QueryAsync(new DatabaseCommand("select count(*) as n from orders")))
                Assert.Equal(3L, ((Int64Array)(await ReadAll(rows))[0].Column(0)).GetValue(0));
        }
        finally { Support.DeleteFolder(folder); }
    }

    [Fact]
    public async Task A_second_query_while_a_result_is_open_and_a_statement_the_database_refuses_are_classified()
    {
        await using var db = await DatabaseConnector.OpenAsync(DuckDb(":memory:"));
        await using (var open = await db.QueryAsync(new DatabaseCommand("select 1 as x")))
        {
            var busy = await Assert.ThrowsAsync<ConnectionApiException>(() => db.QueryAsync(new DatabaseCommand("select 2 as y")));
            Assert.Equal((ConnectionApiFailureKind.Unsupported, "result-open"), (busy.Failure.Kind, busy.Failure.Code));
        }

        await using (var next = await db.QueryAsync(new DatabaseCommand("select 2 as y")))
            Assert.Single(await ReadAll(next));

        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => db.QueryAsync(new DatabaseCommand("selec nothing")));
        Assert.False(refused.Failure.IsTemporary);
        Assert.NotNull(refused.InnerException);
    }

    [Fact]
    public async Task An_engine_no_shipped_connector_opens_is_refused_naming_the_ones_that_are()
    {
        var context = new ConnectionContext { Definition = new ConnectionDefinition { Name = "lake", Engine = EngineNames.Snowflake } };
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => DatabaseConnector.OpenAsync(context));
        Assert.Equal(ConnectionApiFailureKind.Unsupported, refused.Failure.Kind);
        Assert.Contains(EngineNames.SqlServer, refused.Message, StringComparison.Ordinal);
    }

    // ---- against the test engines ----

    public static TheoryData<string> Engines => new() { EngineNames.SqlServer, EngineNames.Postgres, EngineNames.MySql, EngineNames.Oracle };

    private static (string Variable, string Profile) Server(string engine) => engine switch
    {
        EngineNames.SqlServer => ("DBDATAKIT_TEST_SQLSERVER", "mssql"),
        EngineNames.Postgres => ("DBDATAKIT_TEST_POSTGRES", EngineNames.Postgres),
        EngineNames.MySql => ("DBDATAKIT_TEST_MYSQL", EngineNames.MySql),
        _ => ("DBDATAKIT_TEST_ORACLE", EngineNames.Oracle),
    };

    private static (string Create, string Query, string Update, string Drop) Sql(string engine, string table) => engine switch
    {
        EngineNames.SqlServer => ($"create table [{table}] (id int primary key, name nvarchar(40) null, amount decimal(10,2) null)", $"select id, name, amount from [{table}] where id >= @min order by id", $"update [{table}] set name = @name where id = @id", $"drop table [{table}]"),
        EngineNames.Postgres => ($"create table \"{table}\" (id int primary key, name varchar(40) null, amount numeric(10,2) null)", $"select id, name, amount from \"{table}\" where id >= @min order by id", $"update \"{table}\" set name = @name where id = @id", $"drop table \"{table}\""),
        EngineNames.MySql => ($"create table `{table}` (id int primary key, name varchar(40) null, amount decimal(10,2) null)", $"select id, name, amount from `{table}` where id >= @min order by id", $"update `{table}` set name = @name where id = @id", $"drop table `{table}`"),
        _ => ($"create table \"{table}\" (\"id\" number(10) primary key, \"name\" varchar2(40) null, \"amount\" number(10,2) null)", $"select \"id\", \"name\", \"amount\" from \"{table}\" where \"id\" >= :min order by \"id\"", $"update \"{table}\" set \"name\" = :name where \"id\" = :id", $"drop table \"{table}\""),
    };

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task A_database_server_writes_batches_streams_a_query_runs_a_statement_and_reads_the_catalog_through_the_api(string engine)
    {
        var (variable, profile) = Server(engine);
        var connectionString = Support.Var(variable, profile);
        // the MySQL variable names the server; the database the tests use is its own variable
        if (engine == EngineNames.MySql) connectionString += ";Database=" + Support.Var("DBDATAKIT_TEST_MYSQL_DB", profile);
        var context = new ConnectionContext
        {
            Definition = new ConnectionDefinition { Name = "warehouse", Engine = engine, Tls = engine == EngineNames.SqlServer ? new TlsSpec { TrustServerCertificate = true } : new TlsSpec { Encrypt = false, Verify = false } },
            Login = new ResolvedLogin(LoginRole.Default, AuthMode.Sql, "env:" + variable) { ConnectionString = SecretValue.From(connectionString) },
        };
        var table = "api_" + Guid.NewGuid().ToString("N")[..10];
        var sql = Sql(engine, table);
        await using var db = await DatabaseConnector.OpenAsync(context);
        await db.ExecuteAsync(new DatabaseCommand(sql.Create));
        try
        {
            Assert.Equal(3, await db.WriteAsync(new DatabaseTable(null, table), Batches(Orders([1, 2], ["Ada", null], [10.50m, 0m]), Orders([3], ["Ben"], [7.25m]))));
            Assert.Equal(1, await db.ExecuteAsync(new DatabaseCommand(sql.Update, new Dictionary<string, object?> { ["name"] = "Ana", ["id"] = 2 })));
            await using (var result = await db.QueryAsync(new DatabaseCommand(sql.Query, new Dictionary<string, object?> { ["min"] = 2 }), batchRows: 1))
            {
                Assert.Equal(["id", "name", "amount"], result.Schema.FieldsList.Select(f => f.Name.ToLowerInvariant()));
                var batches = await ReadAll(result);
                Assert.Equal([1, 1], batches.Select(b => b.Length));
                Assert.Equal(["Ana", "Ben"], batches.Select(b => ((StringArray)b.Column(1)).GetString(0)));
                // Oracle's driver reports a NUMBER with a scale as a double, the others as a decimal
                Assert.Equal(7.25m, batches[1].Column(2) switch { Decimal128Array d => d.GetValue(0), DoubleArray d => (decimal?)d.GetValue(0), var other => throw new InvalidOperationException(other.GetType().Name) });
            }

            var entry = Assert.Single(await db.ReadCatalogAsync(new DatabaseCatalogRequest(Table: table)).ToListAsync());
            Assert.Equal(["id", "name", "amount"], entry.Columns.FieldsList.Select(f => f.Name.ToLowerInvariant()));
            Assert.Equal(["id"], entry.PrimaryKey.Select(c => c.ToLowerInvariant()));
            Assert.True(entry.Columns.FieldsList.All(f => f.Metadata.ContainsKey(DatabaseApi.NativeTypeKey)));

            var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => db.QueryAsync(new DatabaseCommand("selec nothing")));
            Assert.False(refused.Failure.IsTemporary);
            Assert.NotNull(refused.InnerException);
        }
        finally { await db.ExecuteAsync(new DatabaseCommand(sql.Drop)); }
    }

    // ---- ODBC and Flight SQL ----

    [Fact]
    public async Task An_odbc_data_source_writes_batches_streams_a_query_with_named_parameters_runs_a_statement_and_reads_the_catalog_through_the_api()
    {
        // SQL Server through Microsoft's ODBC Driver 18 (scripts/install-odbc.sh installs it)
        var connectionString = Support.Var("DBDATAKIT_TEST_MSSQL_ODBC", "mssql");
        var context = new ConnectionContext
        {
            Definition = new ConnectionDefinition { Name = "warehouse", Engine = EngineNames.Odbc, Tls = new TlsSpec { TrustServerCertificate = true } },
            Login = new ResolvedLogin(LoginRole.Default, AuthMode.Sql, "env:DBDATAKIT_TEST_MSSQL_ODBC") { ConnectionString = SecretValue.From(connectionString) },
        };
        var table = "api_odbc_" + Guid.NewGuid().ToString("N")[..10];
        await using var db = await DatabaseConnector.OpenAsync(context);
        Assert.Equal(EngineNames.Odbc, db.Engine);
        await db.ExecuteAsync(new DatabaseCommand($"create table [{table}] (id int primary key, name nvarchar(40) null, amount decimal(10,2) null)"));
        try
        {
            Assert.Equal(3, await db.WriteAsync(new DatabaseTable(null, table), Batches(Orders([1, 2], ["Ada", null], [10.50m, 0m]), Orders([3], ["Ben"], [7.25m]))));
            // the API's @name markers reach the driver as ? markers, bound in order; a name used twice is bound twice and a marker in a string is left alone
            Assert.Equal(1, await db.ExecuteAsync(new DatabaseCommand($"update [{table}] set name = @name + ' (@id)' where id = @id and @id > 0", new Dictionary<string, object?> { ["name"] = "Ana", ["id"] = 2 })));
            await using (var result = await db.QueryAsync(new DatabaseCommand($"select id, name, amount from [{table}] where id >= @min order by id", new Dictionary<string, object?> { ["min"] = 2 }), batchRows: 1))
            {
                Assert.Equal(["id", "name", "amount"], result.Schema.FieldsList.Select(f => f.Name));
                var batches = await ReadAll(result);
                Assert.Equal([1, 1], batches.Select(b => b.Length));
                Assert.Equal(["Ana (@id)", "Ben"], batches.Select(b => ((StringArray)b.Column(1)).GetString(0)));
                Assert.Equal(7.25m, ((Decimal128Array)batches[1].Column(2)).GetValue(0));
            }

            var entry = Assert.Single(await db.ReadCatalogAsync(new DatabaseCatalogRequest(Table: table)).ToListAsync());
            Assert.Equal(("dbo", DatabaseObjectKind.Table), (entry.Schema, entry.Kind));
            Assert.Equal(["id", "name", "amount"], entry.Columns.FieldsList.Select(f => f.Name));
            Assert.Equal(["id"], entry.PrimaryKey);
            Assert.True(entry.Columns.FieldsList.All(f => f.Metadata.ContainsKey(DatabaseApi.NativeTypeKey)));

            var missing = await Assert.ThrowsAsync<ConnectionApiException>(() => db.QueryAsync(new DatabaseCommand($"select id from [{table}] where id = @id", new Dictionary<string, object?> { ["other"] = 1 })));
            Assert.Equal((ConnectionApiFailureKind.Syntax, "parameter-missing"), (missing.Failure.Kind, missing.Failure.Code));
            var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => db.QueryAsync(new DatabaseCommand("selec nothing")));
            Assert.False(refused.Failure.IsTemporary);
            Assert.NotNull(refused.InnerException);
        }
        finally { await db.ExecuteAsync(new DatabaseCommand($"drop table [{table}]")); }
    }

    [Fact]
    public async Task A_flight_sql_server_streams_a_query_with_named_parameters_reads_the_catalog_and_refuses_a_statement_and_a_write()
    {
        // testenv's flight profile: sqlflite, a Flight SQL server with DuckDB behind it
        var connectionString = Support.Var("DBDATAKIT_TEST_FLIGHT", "flight");
        var context = new ConnectionContext
        {
            Definition = new ConnectionDefinition { Name = "lake", Engine = EngineNames.FlightSql },
            Login = new ResolvedLogin(LoginRole.Default, AuthMode.Sql, "env:DBDATAKIT_TEST_FLIGHT") { ConnectionString = SecretValue.From(connectionString) },
        };
        await using var db = await DatabaseConnector.OpenAsync(context);
        Assert.Equal(EngineNames.FlightSql, db.Engine);
        // sqlflite binds a prepared statement's parameters as text, so the query casts it
        await using (var result = await db.QueryAsync(new DatabaseCommand("select n, 'row ' || cast(n as varchar) as label from range(5) t(n) where n >= cast(@min as bigint) order by n", new Dictionary<string, object?> { ["min"] = 2 }), batchRows: 2))
        {
            Assert.Equal(["n", "label"], result.Schema.FieldsList.Select(f => f.Name));
            var batches = await ReadAll(result);
            Assert.Equal(3, batches.Sum(b => b.Length));
            Assert.All(batches, b => Assert.InRange(b.Length, 1, 2));
            Assert.Equal(["row 2", "row 3", "row 4"], batches.SelectMany(b => Enumerable.Range(0, b.Length).Select(i => ((StringArray)b.Column(1)).GetString(i))));
        }

        var tables = await db.ReadCatalogAsync().ToListAsync();
        var entry = Assert.Single(await db.ReadCatalogAsync(new DatabaseCatalogRequest(tables[0].Schema, tables[0].Name)).ToListAsync());
        Assert.Equal(tables[0].Columns.FieldsList.Select(f => f.Name), entry.Columns.FieldsList.Select(f => f.Name));
        Assert.NotEmpty(entry.Columns.FieldsList);
        Assert.True(entry.Columns.FieldsList.All(f => f.Metadata.ContainsKey(DatabaseApi.NativeTypeKey)));

        var statement = await Assert.ThrowsAsync<ConnectionApiException>(() => db.ExecuteAsync(new DatabaseCommand("create table t (id integer)")));
        Assert.Equal((ConnectionApiFailureKind.Unsupported, "engine-read-only"), (statement.Failure.Kind, statement.Failure.Code));
        var write = await Assert.ThrowsAsync<ConnectionApiException>(() => db.WriteAsync(new DatabaseTable(null, "t"), Batches(Orders([1], ["Ada"], [1m]))));
        Assert.Equal((ConnectionApiFailureKind.Unsupported, "engine-read-only"), (write.Failure.Kind, write.Failure.Code));
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => db.QueryAsync(new DatabaseCommand("selec nothing")));
        Assert.False(refused.Failure.IsTemporary);
    }
}
