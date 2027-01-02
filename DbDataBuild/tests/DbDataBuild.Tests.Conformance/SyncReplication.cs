using DbDataKit.Build.Apply;
using DbDataKit.Build.Planning;
using DbDataKit.Config.Git;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.MsSql;
using DbDataKit.Sync.Drivers.Postgres;
using DbDataKit.Sync.Engine;
using DbDataKit.Sync.Engine.Tests;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.State;
using LibGit2Sharp;
using Microsoft.Data.SqlClient;
using Npgsql;
using EngineNames = DbDataKit.Dialect.EngineNames;
using SyncState = DbDataKit.Sync.State.StateDatabase;

namespace DbDataBuild.Tests.Conformance;

/// <summary>
/// One replication of a Sync project, run in this process by Sync's own engine (<see cref="RunExecutor"/>) against the test engines: its connections, its mappings with their column caches, and a run of one mapping as a
/// refresh asks for it. <see cref="RunAsync"/> is what a Runner does for a refresh's mapping step (<see cref="MappingRuns"/>): it starts a pass of the mapping, waits for its end, and answers whether it succeeded, so a
/// test of Build's refresh runs the real mapping on real engines before the models that read its table. What it leaves out is the Runner between the two (the task start, the channel and the package), which the
/// Runner's own tests cover.
/// Design: DbDataBuild/DESIGN.md#107-mapping-runs-in-a-refresh
/// </summary>
internal sealed class SyncReplication : IDisposable
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");

    private readonly string root = Directory.CreateTempSubdirectory("ddb-sync-").FullName;
    private readonly ConfigRepository config;
    private readonly TaskRunStore runs;
    private readonly WorkQueueStore queue;
    private readonly LogWriter logs;
    private readonly RunExecutor executor;

    /// <param name="project">The Sync project's name in the workspace, which a model's reference starts with and the package is named after.</param>
    /// <param name="replication">The replication (the Sync package's task).</param>
    public SyncReplication(string project, string replication, ChangeProcessingConfig processing)
    {
        Project = project;
        Replication = replication;
        Repository.Init(root);
        var secrets = SecretStore.ForProviders([new InMemorySecretProvider()]);
        var state = new SyncState(Path.Combine(root, "state.db"));
        runs = new TaskRunStore(state);
        queue = new WorkQueueStore(state);
        logs = new LogWriter(state);
        var batches = new BulkLoadBatchStore(state);
        var drivers = new DriverRegistry();
        drivers.Register(new MsSqlDriver());
        drivers.Register(new PostgresDriver());
        config = new ConfigRepository(Path.Combine(root, "config"), new GitCommitService(root), secrets);
        executor = new RunExecutor(config, drivers, secrets, new LibraryRegistry(root).LoadAll(), root,
            new StoreRunnerState(runs, queue, new RunLockStore(state), new ChangeWatermarkStore(state), new VerificationResultStore(state), logs, batches,
                new RealInitialLoadEnqueuer(config, queue, batches)),
            new LocalRunnerConfig(config, Author), Scripting.ForTests(config, root), Path.Combine(root, "state.db"));
        config.SaveReplicationTask(new ReplicationTaskConfig { Name = replication, Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic }, ChangeProcessing = processing }, Author);
    }

    public string Project { get; }

    public string Replication { get; }

    /// <summary>The passes this replication has run, of every mapping: a refresh that runs a mapping adds to them.</summary>
    public int Passes { get; private set; }

    /// <summary>A connection of the Sync project to the database of <paramref name="engine"/>, with its login (in a Sync project the login is a secret the Runner's binding gives; here it is the test engine's).</summary>
    public void AddConnection(string name, Engine engine)
    {
        if (engine.Name == EngineNames.SqlServer)
        {
            var login = new SqlConnectionStringBuilder(engine.ConnectionString);
            var server = login.DataSource.Replace("tcp:", "", StringComparison.OrdinalIgnoreCase).Split(',');
            config.SaveConnection(new ConnectionInput
            {
                Name = name, DriverType = DriverIds.MsSql, Host = server[0], Port = server.Length > 1 ? int.Parse(server[1], System.Globalization.CultureInfo.InvariantCulture) : 1433,
                Database = login.InitialCatalog, AuthMode = AuthMode.SqlAuth, UserId = login.UserID, Password = login.Password,
                Properties = new Dictionary<string, string> { ["TrustServerCertificate"] = "true", ["Encrypt"] = "false" },
            }, Author);
            return;
        }
        var pg = new NpgsqlConnectionStringBuilder(engine.ConnectionString);
        config.SaveConnection(new ConnectionInput
        {
            Name = name, DriverType = DriverIds.Postgres, Host = pg.Host, Port = pg.Port, Database = pg.Database, AuthMode = AuthMode.SqlAuth,
            UserId = pg.Username, Password = pg.Password, Properties = new Dictionary<string, string> { ["SSL Mode"] = "Disable" },
        }, Author);
    }

    /// <summary>
    /// Saves a mapping with the column caches a describe of its first source and its first target writes, read from the two tables as they are now. The caches are what a Build model's columns come from in the
    /// Workspace; here the test writes the package's record itself (<see cref="MappingProject"/>).
    /// </summary>
    public async Task SaveMappingAsync(TableMappingConfig mapping, Engine firstSource, Engine firstTarget)
    {
        var source = mapping.Sources[0];
        var target = mapping.Targets[0];
        mapping.SourceColumns = [.. (await ColumnsAsync(firstSource, source.Schema, source.Table)).Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity))];
        mapping.TargetColumns = [.. (await ColumnsAsync(firstTarget, target.Schema, target.Table)).Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity, c.KeyOrdinal))];
        config.SaveTableMapping(Replication, mapping, Author);
    }

    private static async Task<IReadOnlyList<ColumnMetadata>> ColumnsAsync(Engine engine, string schema, string table)
    {
        if (engine.Name == EngineNames.SqlServer)
        {
            await using var connection = new SqlConnection(engine.ConnectionString);
            await connection.OpenAsync();
            return await new MsSqlDriver().ListColumnsAsync(connection, connection.Database, schema, table, CancellationToken.None);
        }
        await using var pg = new NpgsqlConnection(engine.ConnectionString);
        await pg.OpenAsync();
        return await new PostgresDriver().ListColumnsAsync(pg, pg.Database, schema, table, CancellationToken.None);
    }

    /// <summary>
    /// Runs one pass of the mapping a refresh asks for, and the initial load it queues when a pair has no position yet, then answers how it ended: succeeded when every run it started succeeded, failed with the
    /// run's summary and log otherwise. This is the answer a refresh's mapping step gets from the Runner.
    /// </summary>
    public async Task<MappingRunEnd> RunAsync(RefreshReplication mapping, CancellationToken ct)
    {
        if (mapping.Replication != Replication) return new MappingRunEnd(false, $"this project has no replication `{mapping.Replication}`");
        var before = History(mapping.Mapping).Select(r => r.RunId).ToHashSet();
        queue.Enqueue(Replication, RunKind.Primary, mapping.Mapping);
        await executor.ExecuteWorkerAsync(Replication, WorkerLanes.Uniform(1), ct);
        var started = History(mapping.Mapping).Where(r => !before.Contains(r.RunId)).ToList();
        Passes++;
        var failed = started.FirstOrDefault(r => r.Status != RunStatus.Succeeded);
        if (started.Count == 0) return new MappingRunEnd(false, $"no run of `{mapping.Mapping}` was started");
        return failed is null
            ? new MappingRunEnd(true, $"{started.Count} run(s) of `{Replication}` for `{mapping.Mapping}` succeeded")
            : new MappingRunEnd(false, $"the run of `{Replication}` for `{mapping.Mapping}` ended {failed.Status}: {failed.ErrorSummary} " + string.Join(" | ", logs.GetLogs(failed.RunId).Select(e => e.Message)));
    }

    /// <summary>The log lines of the latest run of the mapping, for a test that reads what a pass said (a source left out with a warning).</summary>
    public IReadOnlyList<string> LatestLog(string mapping) =>
        History(mapping).OrderByDescending(r => r.EnqueuedAtUtc).FirstOrDefault() is { } latest ? [.. logs.GetLogs(latest.RunId).Select(e => e.Message)] : [];

    private List<TaskRunRecord> History(string mapping) =>
        [.. runs.GetMappingRunHistory(Replication, RunKind.Primary, mapping), .. runs.GetMappingRunHistory(Replication, RunKind.BulkLoad, mapping)];

    public void Dispose()
    {
        logs.Dispose();
        SqlConnection.ClearAllPools();
        NpgsqlConnection.ClearAllPools();
        // libgit2 writes its objects read-only; a directory left behind under the temp path is untidy, not wrong
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"left {root}: {ex.Message}"); }
    }
}
