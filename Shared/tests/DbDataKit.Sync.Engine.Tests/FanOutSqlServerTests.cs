using System.Data.Common;
using System.Globalization;
using DbDataKit.Config.Git;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Drivers.MsSql;
using DbDataKit.Sync.Drivers.Postgres;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.State;
using DbDataKit.Sync.TestSupport;
using LibGit2Sharp;
using Microsoft.Data.SqlClient;
using Npgsql;
using Xunit;

namespace DbDataKit.Sync.Engine.Tests;

/// <summary>
/// SQL Server change tracking feeds two targets on two engines, a SQL Server warehouse and a PostgreSQL reporting database, through one mapping: each pair of the source and a
/// target loads its rows, then reads the changes from its own position, and both end with the source's rows. Change tracking leaves the changes for every reader, so the
/// two positions do not take anything from each other.
/// Design: DbDataSync/docs/replication-concepts.md#one-source-into-several-targets
/// Needs SQL Server (<c>DBDATAKIT_TEST_MSSQL</c>) and PostgreSQL (<c>DBDATAKIT_TEST_POSTGRES</c>).
/// </summary>
[Trait("Category", "Integration")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "xUnit calls DisposeAsync (IAsyncLifetime), which disposes these fields.")]
public sealed class FanOutSqlServerTests : IAsyncLifetime
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");
    private const string Replication = "shop";
    private const string Mapping = "orders";

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-fan-out-ct-").FullName;
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..10];
    private readonly NpgsqlConnectionStringBuilder _postgres = new(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES") ?? TestEngines.Postgres.ConnectionString);
    private readonly SqlConnectionStringBuilder _sqlServer = new(TestEngines.MsSql.ConnectionString);
    private string Shop => "FanOutShop_" + _suffix;
    private string Warehouse => "FanOutDw_" + _suffix;
    private string Reporting => "fanout_rep_" + _suffix;

    private ConfigRepository _config = null!;
    private TaskRunStore _runs = null!;
    private WorkQueueStore _queue = null!;
    private ChangeWatermarkStore _watermarks = null!;
    private LogWriter _logs = null!;
    private RunExecutor _executor = null!;

    public async ValueTask InitializeAsync()
    {
        Repository.Init(_root);
        await SqlAsync(null, $"CREATE DATABASE [{Shop}]", $"ALTER DATABASE [{Shop}] SET CHANGE_TRACKING = ON (CHANGE_RETENTION = 2 DAYS, AUTO_CLEANUP = OFF)", $"CREATE DATABASE [{Warehouse}]");
        await SqlAsync(Shop, "CREATE TABLE dbo.orders (id INT NOT NULL PRIMARY KEY, amount DECIMAL(10,2) NOT NULL)", "ALTER TABLE dbo.orders ENABLE CHANGE_TRACKING",
            "INSERT INTO dbo.orders (id, amount) VALUES (1, 1.00), (2, 2.00), (3, 3.00)");
        await SqlAsync(Warehouse, "CREATE TABLE dbo.orders (id INT NOT NULL PRIMARY KEY, amount DECIMAL(10,2) NOT NULL)");
        await PgAsync(null, $"CREATE DATABASE \"{Reporting}\"");
        await PgAsync(Reporting, "CREATE TABLE public.orders (id integer PRIMARY KEY, amount numeric(10,2) NOT NULL)");

        var secrets = SecretStore.ForProviders([new InMemorySecretProvider()]);
        var state = new StateDatabase(Path.Combine(_root, "state.db"));
        _runs = new TaskRunStore(state);
        _queue = new WorkQueueStore(state);
        _watermarks = new ChangeWatermarkStore(state);
        _logs = new LogWriter(state);
        var batches = new BulkLoadBatchStore(state);
        var drivers = new DriverRegistry();
        drivers.Register(new MsSqlDriver());
        drivers.Register(new PostgresDriver());
        _config = new ConfigRepository(Path.Combine(_root, "config"), new GitCommitService(_root), secrets);
        _executor = new RunExecutor(
            _config, drivers, secrets, new LibraryRegistry(_root).LoadAll(), _root,
            new StoreRunnerState(_runs, _queue, new RunLockStore(state), _watermarks, new VerificationResultStore(state), _logs, batches,
                new RealInitialLoadEnqueuer(_config, _queue, batches)),
            new LocalRunnerConfig(_config, Author), Scripting.ForTests(_config, _root), Path.Combine(_root, "state.db"));

        foreach (var (name, database) in new[] { ("shop", Shop), ("warehouse", Warehouse) })
            _config.SaveConnection(new ConnectionInput
            {
                Name = name, DriverType = DriverIds.MsSql, Host = "localhost", Port = TestEngines.MsSql.Port, Database = database, AuthMode = AuthMode.SqlAuth,
                UserId = TestEngines.MsSql.User, Password = TestEngines.MsSql.Password, Properties = new Dictionary<string, string> { ["TrustServerCertificate"] = "true" },
            }, Author);
        _config.SaveConnection(new ConnectionInput
        {
            Name = "reports", DriverType = DriverIds.Postgres, Host = _postgres.Host, Port = _postgres.Port, Database = Reporting, AuthMode = AuthMode.SqlAuth,
            UserId = _postgres.Username, Password = _postgres.Password, Properties = new Dictionary<string, string> { ["SSL Mode"] = "Disable" },
        }, Author);
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = Replication,
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = MsSqlDriverKinds.ChangeTracking },
                // kinds every target's engine has: the mapping's pipeline runs on each target
                Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
                Writer = new WriterConfig { Kind = GenericDriverKinds.ChangeApply },
            },
        }, Author);

        var driver = new MsSqlDriver();
        await using var shop = new SqlConnection(SqlServerString(Shop));
        await shop.OpenAsync();
        var sourceColumns = await driver.ListColumnsAsync(shop, Shop, "dbo", "orders", CancellationToken.None);
        await using var warehouse = new SqlConnection(SqlServerString(Warehouse));
        await warehouse.OpenAsync();
        var targetColumns = await driver.ListColumnsAsync(warehouse, Warehouse, "dbo", "orders", CancellationToken.None);
        _config.SaveTableMapping(Replication, new TableMappingConfig
        {
            Name = Mapping,
            Sources = [new SourceTableSpec { ConnectionName = "shop", Database = Shop, Schema = "dbo", Table = "orders" }],
            Targets =
            [
                new TableSpec { ConnectionName = "warehouse", Database = Warehouse, Schema = "dbo", Table = "orders" },
                new TableSpec { Name = "reporting", ConnectionName = "reports", Database = Reporting, Schema = "public", Table = "orders" },
            ],
            ColumnMappings = [new ColumnMapping { SourceColumn = "id", TargetColumn = "id" }, new ColumnMapping { SourceColumn = "amount", TargetColumn = "amount" }],
            SourceColumns = [.. sourceColumns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity))],
            TargetColumns = [.. targetColumns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity, c.KeyOrdinal))],
        }, Author);
    }

    public async ValueTask DisposeAsync()
    {
        _logs?.Dispose();
        SqlConnection.ClearAllPools();
        NpgsqlConnection.ClearAllPools();
        await using (var server = new SqlConnection(SqlServerString(null)))
        {
            await server.OpenAsync();
            foreach (var database in new[] { Shop, Warehouse })
                await MsSqlScratch.DropDatabaseAsync(server, database);
        }
        try { await PgAsync(null, $"DROP DATABASE IF EXISTS \"{Reporting}\" WITH (FORCE)"); }
        catch (NpgsqlException) { /* a test database left behind is untidy, not wrong: its name is unique to the run */ }
        GitTempDirectory.DeleteRecursively(_root);
    }

    [Fact]
    public async Task Change_tracking_feeds_a_SQL_Server_target_and_a_PostgreSQL_target_each_from_its_own_position()
    {
        await PassAsync();
        Assert.Equal(["1|1.00", "2|2.00", "3|3.00"], await WarehouseRowsAsync());
        Assert.Equal(["1|1.00", "2|2.00", "3|3.00"], await ReportingRowsAsync());
        var loaded = await VersionAsync();
        Assert.Equal((loaded, loaded), Positions());

        await SqlAsync(Shop, "INSERT INTO dbo.orders (id, amount) VALUES (4, 4.00)", "UPDATE dbo.orders SET amount = 22.00 WHERE id = 2", "DELETE FROM dbo.orders WHERE id = 3");
        await PassAsync();
        Assert.Equal(["1|1.00", "2|22.00", "4|4.00"], await WarehouseRowsAsync());
        Assert.Equal(["1|1.00", "2|22.00", "4|4.00"], await ReportingRowsAsync());
        var changed = await VersionAsync();
        Assert.NotEqual(loaded, changed);
        Assert.Equal((changed, changed), Positions());
    }

    private async Task PassAsync()
    {
        var runId = _queue.Enqueue(Replication, RunKind.Primary, Mapping);
        await _executor.ExecuteWorkerAsync(Replication, WorkerLanes.Uniform(1), CancellationToken.None);
        var run = _runs.GetRun(runId)!;
        if (run.Status != RunStatus.Succeeded)
            throw new Xunit.Sdk.XunitException($"the pass ended {run.Status}: {run.ErrorSummary}. Its log: " + string.Join(" | ", _logs.GetLogs(runId).Select(e => e.Message)));
    }

    private (string?, string?) Positions()
    {
        var source = WatermarkKey.Build(new SourceTableRef { ConnectionName = "shop", Database = Shop, Schema = "dbo", Table = "orders" }, MsSqlDialect.Instance);
        string? Of(string connection, string schema) => _watermarks.GetWatermark(Replication, Mapping,
            WatermarkKey.ForTarget(source, new TableRef { ConnectionName = connection, Database = "", Schema = schema, Table = "orders" }, MsSqlDialect.Instance));
        return (Of("warehouse", "dbo"), Of("reports", "public"));
    }

    private async Task<string> VersionAsync()
    {
        await using var connection = new SqlConnection(SqlServerString(Shop));
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT CHANGE_TRACKING_CURRENT_VERSION()", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
    }

    private async Task<List<string>> WarehouseRowsAsync()
    {
        await using var connection = new SqlConnection(SqlServerString(Warehouse));
        await connection.OpenAsync();
        return await RowsAsync(connection, "SELECT id, amount FROM dbo.orders ORDER BY id");
    }

    private async Task<List<string>> ReportingRowsAsync()
    {
        await using var connection = new NpgsqlConnection(PostgresString(Reporting));
        await connection.OpenAsync();
        return await RowsAsync(connection, "SELECT id, amount FROM public.orders ORDER BY id");
    }

    private static async Task<List<string>> RowsAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add($"{Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture)}|{reader.GetDecimal(1).ToString("0.00", CultureInfo.InvariantCulture)}");
        return rows;
    }

    private string SqlServerString(string? database) => new SqlConnectionStringBuilder(_sqlServer.ConnectionString) { InitialCatalog = database ?? "master" }.ConnectionString;

    private string PostgresString(string? database) => new NpgsqlConnectionStringBuilder(_postgres.ConnectionString) { Database = database ?? _postgres.Database }.ConnectionString;

    private async Task SqlAsync(string? database, params string[] statements)
    {
        await using var connection = new SqlConnection(SqlServerString(database));
        await connection.OpenAsync();
        foreach (var sql in statements)
        {
            await using var command = new SqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    private async Task PgAsync(string? database, params string[] statements)
    {
        await using var connection = new NpgsqlConnection(PostgresString(database));
        await connection.OpenAsync();
        foreach (var sql in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
