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
/// One table filled from two sources, each a DuckDB file of its own that names its table its own way, into a third file, run by <see cref="RunExecutor"/> with no database server:
/// each row carries its source's name in the source column, which leads the target's key, and a pass of one source replaces only that source's rows.
/// Design: DbDataSync/docs/replication-concepts.md#many-sources-into-one-table
/// </summary>
public sealed class FanInDuckDbTests : IDisposable
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-fan-in-").FullName;
    private readonly ConfigRepository _config;
    private readonly StateDatabase _state;
    private readonly TaskRunStore _runs;
    private readonly WorkQueueStore _queue;
    private readonly LogWriter _logs;
    private readonly RunExecutor _executor;

    private string East => Path.Combine(_root, "east.duckdb");
    private string West => Path.Combine(_root, "west.duckdb");
    private string Warehouse => Path.Combine(_root, "warehouse.duckdb");

    public FanInDuckDbTests()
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
    public async Task Two_sources_with_their_own_table_names_land_in_one_table_each_row_with_its_source_and_a_pass_of_one_source_leaves_the_others_rows()
    {
        await ExecuteAsync(East, "CREATE TABLE orders (id INTEGER PRIMARY KEY, amount DECIMAL(10,2));", "INSERT INTO orders VALUES (1, 10.00), (2, 20.00);");
        await ExecuteAsync(West, "CREATE TABLE pos_orders (id INTEGER PRIMARY KEY, amount DECIMAL(10,2));", "INSERT INTO pos_orders VALUES (1, 1.00), (3, 3.00);");
        await ExecuteAsync(Warehouse, "CREATE TABLE orders (store_id VARCHAR(10) NOT NULL, id INTEGER NOT NULL, amount DECIMAL(10,2), PRIMARY KEY (store_id, id));");
        await SaveAsync();

        var first = await PassAsync();
        Assert.True(first.Status == RunStatus.Succeeded, Said(first));
        // the same id in both shops is two rows, told apart by the source column
        Assert.Equal(["store_east|1|10.00", "store_east|2|20.00", "store_west|1|1.00", "store_west|3|3.00"], await RowsAsync());

        // the west shop cannot be read: its pass fails and names it, the east shop's pass replaces the east rows, and the west rows stay as they were
        await ExecuteAsync(East, "DELETE FROM orders WHERE id = 2;", "UPDATE orders SET amount = 11.00 WHERE id = 1;");
        await ExecuteAsync(West, "ALTER TABLE pos_orders RENAME TO pos_orders_gone;", "DELETE FROM pos_orders_gone;");
        var second = await PassAsync();
        Assert.Equal(RunStatus.Failed, second.Status);
        // the run's record shows the database's public message, as for any failure of a driver; the log names the source
        var said = Said(second);
        Assert.True(said.Contains("the source 'store_west' failed", StringComparison.Ordinal), said);
        Assert.Equal(["store_east|1|11.00", "store_west|1|1.00", "store_west|3|3.00"], await RowsAsync());

        // back again: the west pass replaces the west rows only
        await ExecuteAsync(West, "ALTER TABLE pos_orders_gone RENAME TO pos_orders;", "INSERT INTO pos_orders VALUES (4, 4.00);");
        var third = await PassAsync();
        Assert.True(third.Status == RunStatus.Succeeded, Said(third));
        Assert.Equal(["store_east|1|11.00", "store_west|4|4.00"], await RowsAsync());
    }

    [Fact]
    public async Task A_mapping_of_two_sources_with_no_source_column_is_refused_when_it_is_saved()
    {
        await SaveAsync();
        var mapping = _config.LoadTableMapping("stores", "orders");
        mapping.SourceColumn = null;
        var refused = Assert.Throws<ConfigValidationException>(() => _config.SaveTableMapping("stores", mapping, Author));
        Assert.Contains("reads 2 sources into one table and declares no sourceColumn", refused.Message);

        mapping.SourceColumn = new SourceColumnConfig { Name = "store_id" };
        mapping.Sources[1].Name = "store_east";
        refused = Assert.Throws<ConfigValidationException>(() => _config.SaveTableMapping("stores", mapping, Author));
        Assert.Contains("two sources named 'store_east'", refused.Message);
    }

    private async Task<TaskRunRecord> PassAsync()
    {
        var runId = _queue.Enqueue("stores", RunKind.Primary, "orders");
        await _executor.ExecuteWorkerAsync("stores", WorkerLanes.Uniform(1), CancellationToken.None);
        return _runs.GetRun(runId)!;
    }

    private string Said(TaskRunRecord run) => $"the pass ended {run.Status}: {run.ErrorSummary} {run.ErrorDetail} " + string.Join(" | ", _logs.GetLogs(run.RunId).Select(e => e.Message));

    private async Task SaveAsync()
    {
        foreach (var (name, file) in new[] { ("east", East), ("west", West), ("warehouse", Warehouse) })
            _config.SaveConnection(new ConnectionInput { Name = name, DriverType = DriverIds.DuckDb, AuthMode = AuthMode.None, ConnectionString = file }, Author);
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = "stores",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                // a reload of each source: DeleteInsert replaces what it staged's scope, which for a source's pass is that source's rows
                Reader = new ReaderConfig { Kind = GenericDriverKinds.BatchReload },
                Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
                Writer = new WriterConfig { Kind = GenericDriverKinds.DeleteInsert },
            },
        }, Author);

        var driver = new DuckDbDriver();
        await using var target = driver.CreateConnection(_config.LoadConnection("warehouse"), null);
        await target.OpenAsync();
        var columns = await driver.ListColumnsAsync(target, "warehouse", "main", "orders", CancellationToken.None);
        _config.SaveTableMapping("stores", new TableMappingConfig
        {
            Name = "orders",
            Sources =
            [
                new SourceTableSpec { Name = "store_east", ConnectionName = "east", Database = "east", Schema = "main", Table = "orders" },
                new SourceTableSpec { Name = "store_west", ConnectionName = "west", Database = "west", Schema = "main", Table = "pos_orders" },
            ],
            Targets = [new TableSpec { ConnectionName = "warehouse", Database = "warehouse", Schema = "main", Table = "orders" }],
            SourceColumn = new SourceColumnConfig { Name = "store_id", Type = "VARCHAR(10)" },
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

    private async Task<List<string>> RowsAsync()
    {
        await using var connection = new DuckDBConnection($"Data Source={Warehouse}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT store_id, id, CAST(amount AS VARCHAR) FROM orders ORDER BY store_id, id";
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add($"{reader.GetString(0)}|{reader.GetInt32(1)}|{reader.GetString(2)}");
        return rows;
    }
}
