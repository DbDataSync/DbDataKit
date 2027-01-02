using DbDataKit.Config.Git;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.DuckDb;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.State;
using DuckDB.NET.Data;
using LibGit2Sharp;

namespace DbDataKit.Sync.Engine.Tests;

/// <summary>
/// One source, a DuckDB file, into two targets, each a DuckDB file of its own that names its table its own way, run by <see cref="RunExecutor"/> with no database server: each
/// pair of the source and a target runs on its own, so a target that fails does not stop the other.
/// Design: DbDataSync/docs/replication-concepts.md#one-source-into-several-targets
/// </summary>
public sealed class FanOutDuckDbTests : IDisposable
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-fan-out-").FullName;
    private readonly ConfigRepository _config;
    private readonly StateDatabase _state;
    private readonly TaskRunStore _runs;
    private readonly WorkQueueStore _queue;
    private readonly LogWriter _logs;
    private readonly RunExecutor _executor;

    private string Shop => Path.Combine(_root, "shop.duckdb");
    private string Warehouse => Path.Combine(_root, "warehouse.duckdb");
    private string Reporting => Path.Combine(_root, "reporting.duckdb");

    public FanOutDuckDbTests()
    {
        Repository.Init(_root);
        var secrets = SecretStore.ForProviders([new InMemorySecretProvider()]);
        _config = new ConfigRepository(Path.Combine(_root, "config"), new GitCommitService(_root), secrets);
        _state = new StateDatabase(Path.Combine(_root, "state.db"));
        _runs = new TaskRunStore(_state);
        _queue = new WorkQueueStore(_state);
        _logs = new LogWriter(_state);
        var drivers = new DriverRegistry();
        drivers.Register(new DuckDbDriver());
        _executor = new RunExecutor(
            _config, drivers, secrets, new LibraryRegistry(_root).LoadAll(), _root,
            new StoreRunnerState(_runs, _queue, new RunLockStore(_state), new ChangeWatermarkStore(_state), new VerificationResultStore(_state), _logs,
                new BulkLoadBatchStore(_state)),
            new LocalRunnerConfig(_config, Author),
            Scripting.ForTests(_config, _root),
            Path.Combine(_root, "state.db"));
    }

    public void Dispose()
    {
        _logs.Dispose();
        GitTempDirectory.DeleteRecursively(_root);
    }

    [Fact]
    public async Task One_source_fills_two_targets_and_a_target_that_fails_does_not_stop_the_other()
    {
        await ExecuteAsync(Shop, "CREATE TABLE orders (id INTEGER PRIMARY KEY, amount DECIMAL(10,2));", "INSERT INTO orders VALUES (1, 10.00), (2, 20.00);");
        await ExecuteAsync(Warehouse, "CREATE TABLE orders (id INTEGER PRIMARY KEY, amount DECIMAL(10,2));");
        await ExecuteAsync(Reporting, "CREATE TABLE sales (id BIGINT PRIMARY KEY, amount DECIMAL(12,2));");
        await SaveAsync();

        var first = await PassAsync();
        Assert.True(first.Status == RunStatus.Succeeded, Said(first));
        Assert.Equal(["1|10.00", "2|20.00"], await RowsAsync(Warehouse, "orders"));
        Assert.Equal(["1|10.00", "2|20.00"], await RowsAsync(Reporting, "sales"));

        // the reporting table is away: its pass fails and names it, and the warehouse's pass goes on
        await ExecuteAsync(Shop, "UPDATE orders SET amount = 11.00 WHERE id = 1;", "INSERT INTO orders VALUES (3, 30.00);");
        await ExecuteAsync(Reporting, "ALTER TABLE sales RENAME TO sales_away;");
        var second = await PassAsync();
        Assert.Equal(RunStatus.Failed, second.Status);
        var said = Said(second);
        Assert.True(said.Contains("the target 'reporting' failed", StringComparison.Ordinal), said);
        Assert.Equal(["1|11.00", "2|20.00", "3|30.00"], await RowsAsync(Warehouse, "orders"));

        // back again: both targets hold the source's rows
        await ExecuteAsync(Reporting, "ALTER TABLE sales_away RENAME TO sales;");
        var third = await PassAsync();
        Assert.True(third.Status == RunStatus.Succeeded, Said(third));
        Assert.Equal(["1|11.00", "2|20.00", "3|30.00"], await RowsAsync(Reporting, "sales"));
    }

    [Fact]
    public async Task Two_targets_with_one_name_are_refused_when_the_mapping_is_saved()
    {
        await ExecuteAsync(Warehouse, "CREATE TABLE orders (id INTEGER PRIMARY KEY, amount DECIMAL(10,2));");
        await SaveAsync();
        var mapping = _config.LoadTableMapping("shop", "orders");
        mapping.Targets[1].Name = "warehouse";
        var refused = Assert.Throws<ConfigValidationException>(() => _config.SaveTableMapping("shop", mapping, Author));
        Assert.Contains("two targets named 'warehouse'", refused.Message);
    }

    private async Task<TaskRunRecord> PassAsync()
    {
        var runId = _queue.Enqueue("shop", RunKind.Primary, "orders");
        await _executor.ExecuteWorkerAsync("shop", WorkerLanes.Uniform(1), CancellationToken.None);
        return _runs.GetRun(runId)!;
    }

    private string Said(TaskRunRecord run) => $"the pass ended {run.Status}: {run.ErrorSummary} {run.ErrorDetail} " + string.Join(" | ", _logs.GetLogs(run.RunId).Select(e => e.Message));

    private async Task SaveAsync()
    {
        foreach (var (name, file) in new[] { ("shop", Shop), ("warehouse", Warehouse), ("reports", Reporting) })
            _config.SaveConnection(new ConnectionInput { Name = name, DriverType = DriverIds.DuckDb, AuthMode = AuthMode.None, ConnectionString = file }, Author);
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = "shop",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                // a reload into each target: DeleteInsert replaces the target's rows with what it staged
                Reader = new ReaderConfig { Kind = GenericDriverKinds.BatchReload },
                Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
                Writer = new WriterConfig { Kind = GenericDriverKinds.DeleteInsert },
            },
        }, Author);

        var driver = new DuckDbDriver();
        await using var target = driver.CreateConnection(_config.LoadConnection("warehouse"), null);
        await target.OpenAsync();
        var columns = await driver.ListColumnsAsync(target, "warehouse", "main", "orders", CancellationToken.None);
        _config.SaveTableMapping("shop", new TableMappingConfig
        {
            Name = "orders",
            Sources = [new SourceTableSpec { ConnectionName = "shop", Database = "shop", Schema = "main", Table = "orders" }],
            Targets =
            [
                new TableSpec { ConnectionName = "warehouse", Database = "warehouse", Schema = "main", Table = "orders" },
                new TableSpec { Name = "reporting", ConnectionName = "reports", Database = "reporting", Schema = "main", Table = "sales" },
            ],
            ColumnMappings =
            [
                new ColumnMapping { SourceColumn = "id", TargetColumn = "id" },
                new ColumnMapping { SourceColumn = "amount", TargetColumn = "amount" },
            ],
            SourceColumns = [new CachedColumn("id", "INTEGER", false, true, false, 1), new CachedColumn("amount", "DECIMAL(10,2)", true, false, false)],
            TargetColumns = [.. columns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity, c.KeyOrdinal))],
        }, Author);
    }

    private static async Task ExecuteAsync(string file, params string[] statements)
    {
        await using var connection = new DuckDBConnection($"Data Source={file}");
        await connection.OpenAsync();
        foreach (var statement in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task<List<string>> RowsAsync(string file, string table)
    {
        await using var connection = new DuckDBConnection($"Data Source={file}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT CAST(id AS INTEGER), CAST(amount AS DECIMAL(10,2)) FROM {table} ORDER BY id";
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add($"{reader.GetInt32(0)}|{reader.GetDecimal(1).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
        return rows;
    }
}
