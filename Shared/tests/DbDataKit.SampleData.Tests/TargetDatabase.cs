using System.Data.Common;
using System.Globalization;
using DbDataKit.Dialect;
using DbDataKit.Transfer;
using DuckDB.NET.Data;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace DbDataKit.SampleData.Tests;

/// <summary>
/// A throwaway target database: DuckDB in memory, and, when the shared engines are up (<c>testenv/testenv.sh up mssql postgres</c>), a database of
/// its own on SQL Server and PostgreSQL (<c>DBDATAKIT_TEST_SQLSERVER</c>, <c>DBDATAKIT_TEST_POSTGRES</c>). An engine whose variable is not set skips
/// its rows, unless <c>DBDATAKIT_TEST_REQUIRE_SQLSERVER</c> / <c>DBDATAKIT_TEST_REQUIRE_POSTGRES</c> is true.
/// </summary>
internal sealed class TargetDatabase : IAsyncDisposable
{
    public const string DuckDb = EngineNames.DuckDb, SqlServer = EngineNames.SqlServer, Postgres = EngineNames.Postgres;

    public static TheoryData<string> Engines => [DuckDb, SqlServer, Postgres];

    public DbConnection Connection { get; }
    public ISqlDialect Dialect { get; }
    public string Engine { get; }
    public MemoryStatementLog Log { get; } = new();
    private readonly Func<Task>? _drop;

    private TargetDatabase(string engine, DbConnection connection, ISqlDialect dialect, Func<Task>? drop)
    {
        Engine = engine; Connection = connection; Dialect = dialect; _drop = drop;
    }

    public static async Task<TargetDatabase> OpenAsync(string engine)
    {
        if (engine == DuckDb)
        {
            var duck = new DuckDBConnection("DataSource=:memory:");
            await duck.OpenAsync();
            return new TargetDatabase(engine, duck, DialectCatalog.For(EngineId.DuckDb), null);
        }
        var variable = engine == SqlServer ? "SQLSERVER" : "POSTGRES";
        var server = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_" + variable);
        if (string.IsNullOrEmpty(server))
        {
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_" + variable), "true", StringComparison.OrdinalIgnoreCase),
                $"{engine} is required but DBDATAKIT_TEST_{variable} is not set");
            Assert.Skip($"set DBDATAKIT_TEST_{variable} to run on {engine}");
        }
        var name = $"dbdatakit_seeds_{Guid.NewGuid():N}";
        if (engine == SqlServer)
        {
            await ExecAsync(new SqlConnection(server), $"CREATE DATABASE [{name}]");
            var c = new SqlConnection(new SqlConnectionStringBuilder(server) { InitialCatalog = name }.ConnectionString);
            await c.OpenAsync();
            return new TargetDatabase(engine, c, DialectCatalog.For(EngineId.SqlServer), async () =>
            {
                SqlConnection.ClearAllPools();
                await ExecAsync(new SqlConnection(server), $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
            });
        }
        await ExecAsync(new NpgsqlConnection(server), $"CREATE DATABASE {name}");
        var pg = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString);
        await pg.OpenAsync();
        return new TargetDatabase(engine, pg, DialectCatalog.For(EngineId.Postgres), async () =>
        {
            NpgsqlConnection.ClearAllPools();
            await ExecAsync(new NpgsqlConnection(server), $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        });
    }

    private static async Task ExecAsync(DbConnection connection, string sql)
    {
        await using (connection)
        {
            await connection.OpenAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }
    }

    /// <summary>The engine's name for a text column of the target's tables.</summary>
    public string Text => Engine switch { SqlServer => "nvarchar(100)", Postgres => "varchar(100)", _ => "VARCHAR" };

    /// <summary>Creates the tables <c>ref.country</c> and, unless left out, <c>ref.unit</c> as a deploy would.</summary>
    public async Task CreateTablesAsync(bool unit = true)
    {
        await ExecAsync("CREATE SCHEMA ref");
        await ExecAsync($"CREATE TABLE ref.country (code {Text} NOT NULL PRIMARY KEY, name {Text}, population BIGINT, joined DATE)");
        if (unit) await ExecAsync($"CREATE TABLE ref.unit (code {Text} NOT NULL PRIMARY KEY, label {Text})");
    }

    public async Task ExecAsync(string sql)
    {
        await using var cmd = Connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>The rows of a table ordered by its first column, each as <c>a|b|c</c>, dates as <c>yyyy-MM-dd</c>.</summary>
    public async Task<List<string>> RowsAsync(string table, string columns)
    {
        await using var cmd = Connection.CreateCommand();
        cmd.CommandText = $"SELECT {columns} FROM {table} ORDER BY 1";
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await r.ReadAsync())
            rows.Add(string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "NULL" : r.GetValue(i) switch
            {
                DateTime d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                var v => Convert.ToString(v, CultureInfo.InvariantCulture),
            })));
        return rows;
    }

    /// <summary>A gate over the target's connection that leaves the connection open when disposed, so the test reads the target back.</summary>
    public WriteGate Gate() => new(new KeepOpen(new AdoWriteExecutor(Connection, Dialect)), new WriteGateOptions("seeds", Log) { Detail = StatementLogDetail.WithText });

    public async ValueTask DisposeAsync()
    {
        await Connection.DisposeAsync();
        if (_drop != null) await _drop();
    }

    private sealed class KeepOpen(IWriteExecutor inner) : IWriteExecutor
    {
        public Task BeginAsync(CancellationToken ct) => inner.BeginAsync(ct);
        public Task CommitAsync(CancellationToken ct) => inner.CommitAsync(ct);
        public Task RollbackAsync(CancellationToken ct) => inner.RollbackAsync(ct);
        public Task<long> ExecuteAsync(SqlStatement s, CancellationToken ct) => inner.ExecuteAsync(s, ct);
        public Task<object?> ScalarAsync(SqlStatement s, CancellationToken ct) => inner.ScalarAsync(s, ct);
        public Task<bool> TryLockAsync(string r, bool shared, CancellationToken ct) => inner.TryLockAsync(r, shared, ct);
        public Task UnlockAsync(string r, bool shared, CancellationToken ct) => inner.UnlockAsync(r, shared, ct);
        public ValueTask DisposeAsync() => new(inner.RollbackAsync(CancellationToken.None));
    }
}
