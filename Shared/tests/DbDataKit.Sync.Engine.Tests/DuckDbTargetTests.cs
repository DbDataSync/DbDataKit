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
/// A replication from one DuckDB file into another, run by <see cref="RunExecutor"/> with its state in a SQLite file: no database server takes
/// part. The source is a query on the first file; the target is a table of the second, written through the generic staging table and each of the
/// two writers a DuckDB target offers.
/// </summary>
public sealed class DuckDbTargetTests : IDisposable
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-duckdb-target-").FullName;
    private readonly ConfigRepository _config;
    private readonly StateDatabase _state;
    private readonly TaskRunStore _runs;
    private readonly WorkQueueStore _queue;
    private readonly LogWriter _logs;
    private readonly RunExecutor _executor;

    private string SourceFile => Path.Combine(_root, "source.duckdb");
    private string TargetFile => Path.Combine(_root, "target.duckdb");

    public DuckDbTargetTests()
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

    [Theory]
    [InlineData(GenericDriverKinds.ChangeApply)]
    [InlineData(GenericDriverKinds.DeleteInsert)]
    public async Task AReplication_CopiesTheSourceFilesRows_IntoTheTargetFile(string writer)
    {
        await ExecuteAsync(SourceFile,
            "CREATE TABLE orders (id INTEGER PRIMARY KEY, customer VARCHAR, amount DECIMAL(10,2));",
            "INSERT INTO orders VALUES (1, 'Alice', 10.50), (2, 'Bob', 20.00), (3, NULL, 0.25);");
        await ExecuteAsync(TargetFile,
            "CREATE TABLE orders (id INTEGER PRIMARY KEY, customer VARCHAR, amount DECIMAL(10,2));",
            "INSERT INTO orders VALUES (2, 'stale', 1.00), (9, 'gone', 9.00);");
        await SaveReplicationAsync(writer);

        var runId = _queue.Enqueue("copy", RunKind.Primary, "main");
        await _executor.ExecuteWorkerAsync("copy", WorkerLanes.Uniform(1), CancellationToken.None);

        var run = _runs.GetRun(runId)!;
        Assert.True(run.Status == RunStatus.Succeeded, $"the pass ended {run.Status}: {run.ErrorDetail} " + string.Join(" | ", _logs.GetLogs(runId).Select(e => e.Message)));
        var expected = new List<string> { "1|Alice|10.50", "2|Bob|20.00", "3||0.25" };
        if (writer == GenericDriverKinds.ChangeApply) expected.Add("9|gone|9.00");   // a reload stages upserts: a row the source lacks stays
        Assert.Equal(expected, await RowsAsync(TargetFile));
        Assert.Empty(await StagingTablesAsync(TargetFile));
    }

    [Theory]
    [InlineData(GenericDriverKinds.ChangeApply)]
    [InlineData(GenericDriverKinds.DeleteInsert)]
    public async Task ALaterPass_IntoTheSameFile_WritesEveryRowToo(string writer)
    {
        await ExecuteAsync(SourceFile,
            "CREATE TABLE orders (id INTEGER PRIMARY KEY, customer VARCHAR, amount DECIMAL(10,2));",
            "INSERT INTO orders VALUES (1, 'Alice', 10.50), (2, 'Bob', 20.00);");
        await ExecuteAsync(TargetFile, "CREATE TABLE orders (id INTEGER PRIMARY KEY, customer VARCHAR, amount DECIMAL(10,2));");
        await SaveReplicationAsync(writer);
        _queue.Enqueue("copy", RunKind.Primary, "main");
        await _executor.ExecuteWorkerAsync("copy", WorkerLanes.Uniform(1), CancellationToken.None);
        await ExecuteAsync(SourceFile, "UPDATE orders SET customer = 'Bea' WHERE id = 2;", "INSERT INTO orders VALUES (3, 'Cy', 1.00);");

        var runId = _queue.Enqueue("copy", RunKind.Primary, "main");
        await _executor.ExecuteWorkerAsync("copy", WorkerLanes.Uniform(1), CancellationToken.None);

        var run = _runs.GetRun(runId)!;
        Assert.True(run.Status == RunStatus.Succeeded, $"the pass ended {run.Status}: {run.ErrorDetail}");
        Assert.Equal(["1|Alice|10.50", "2|Bea|20.00", "3|Cy|1.00"], await RowsAsync(TargetFile));
        Assert.Empty(await StagingTablesAsync(TargetFile));
    }

    private async Task SaveReplicationAsync(string writer)
    {
        foreach (var (name, file) in new[] { ("src", SourceFile), ("tgt", TargetFile) })
            _config.SaveConnection(new ConnectionInput { Name = name, DriverType = DriverIds.DuckDb, AuthMode = AuthMode.None, ConnectionString = file }, Author);
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = "copy",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = GenericDriverKinds.BatchReload },
                Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
                Writer = new WriterConfig { Kind = writer },
            },
        }, Author);

        var driver = new DuckDbDriver();
        await using var target = driver.CreateConnection(_config.LoadConnection("tgt"), null);
        await target.OpenAsync();
        var columns = await driver.ListColumnsAsync(target, "target", "main", "orders", CancellationToken.None);
        _config.SaveTableMapping("copy", new TableMappingConfig
        {
            Name = "main",
            Sources = [new SourceTableSpec { ConnectionName = "src", Database = "source", Query = "SELECT id, customer, amount FROM orders", AllowSubquery = true }],
            Targets = [new TableSpec { ConnectionName = "tgt", Database = "target", Schema = "main", Table = "orders" }],
            ColumnMappings =
            [
                new ColumnMapping { SourceColumn = "id", TargetColumn = "id" },
                new ColumnMapping { SourceColumn = "customer", TargetColumn = "customer" },
                new ColumnMapping { SourceColumn = "amount", TargetColumn = "amount" },
            ],
            TargetColumns = [.. columns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity))],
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

    private static async Task<List<string>> RowsAsync(string file)
    {
        await using var connection = new DuckDBConnection($"Data Source={file}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, customer, CAST(amount AS VARCHAR) FROM orders ORDER BY id";
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add($"{reader.GetInt32(0)}|{(reader.IsDBNull(1) ? "" : reader.GetString(1))}|{reader.GetString(2)}");
        return rows;
    }

    private static async Task<List<string>> StagingTablesAsync(string file)
    {
        await using var connection = new DuckDBConnection($"Data Source={file}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT table_name FROM duckdb_tables() WHERE table_name LIKE 'DS_STG_%'";
        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        return tables;
    }
}
