using System.Globalization;
using System.Text.RegularExpressions;
using DbDataKit.Config.Git;
using DbDataKit.Runner;
using DbDataKit.Runner.Execution;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.MsSql;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.Planning;
using DbDataKit.Sync.State;
using DbDataKit.Sync.Engine.Runner;
using LibGit2Sharp;
using Microsoft.Data.SqlClient;
using Xunit;
using DbDataKit.Sync.TestSupport;
using DbDataKit.Sync.Packaging;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>
/// Plan 28c slice E03, the smallest real thing: one replication drained by the runner, beside the old path. A real SQL Server source (Change Tracking) and target, the engine started by a runner's executor as the
/// process of an executable package (<c>dotnet dbdatasync-runtime.dll</c>) from a read-only view, the position kept as the run's checkpoint in the runner's state, and the same replication run by
/// <see cref="RunExecutor"/> with Sync's own state as the comparison. Needs the engines of <c>testenv.sh env dbdatasync</c> (SQL Server) and, for the runner's state on other engines, those of
/// <c>testenv.sh env dbdatakit</c>.
/// </summary>
[Trait("Category", "Integration")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "xUnit calls DisposeAsync (IAsyncLifetime), which disposes these fields in the order the teardown needs.")]
public sealed class DrainOnTheRunnerTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");
    private static string ServerConnectionString =>
        Environment.GetEnvironmentVariable("DBDATAKIT_TEST_MSSQL")
        ?? "Data Source=localhost,14330;User ID=sa;Password=DbDataSync_Test_Pw1;TrustServerCertificate=True";

    private readonly string _databaseName = $"DbDataSyncDrain_{Guid.NewGuid():N}";
    private readonly string _repoRoot = Directory.CreateTempSubdirectory("dbdatasync-drain-e2e-").FullName;
    private readonly string _sourceTable = $"Src_{Guid.NewGuid():N}";
    private readonly string _oldTarget = $"OldTgt_{Guid.NewGuid():N}";
    private readonly string _runnerTarget = $"RunnerTgt_{Guid.NewGuid():N}";
    private readonly List<string> _directories = [];
    private readonly MsSqlDriver _driver = new();

    private SqlConnection _admin = null!;
    private ConfigRepository _config = null!;
    private SecretStore _secrets = null!;
    // the key of the position of the replication's mapping "main": its source and its target
    private string Key(string replication) =>
        DbDataKit.Sync.Core.Config.MappingTargets.PositionKeys(_config.LoadReplicationTask(replication), _config.LoadTableMapping(replication, "main"), _config.LoadConnection, _ => MsSqlDialect.Instance)[0];

    private string _watermarkKey => Key("runner-sync");

    public async ValueTask InitializeAsync()
    {
        Repository.Init(_repoRoot);
        await using (var bootstrap = new SqlConnection(ServerConnectionString))
        {
            await bootstrap.OpenAsync();
            await ExecuteAsync(bootstrap, $"CREATE DATABASE [{_databaseName}];");
            await ExecuteAsync(bootstrap, $"ALTER DATABASE [{_databaseName}] SET CHANGE_TRACKING = ON (CHANGE_RETENTION = 2 DAYS, AUTO_CLEANUP = OFF);");
        }

        _admin = new SqlConnection(new SqlConnectionStringBuilder(ServerConnectionString) { InitialCatalog = _databaseName }.ConnectionString);
        await _admin.OpenAsync();
        await ExecuteAsync(_admin, $"CREATE TABLE dbo.[{_sourceTable}] (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(50) NOT NULL);");
        await ExecuteAsync(_admin, $"ALTER TABLE dbo.[{_sourceTable}] ENABLE CHANGE_TRACKING;");
        await CreateTargetAsync(_oldTarget);
        await CreateTargetAsync(_runnerTarget);

        _secrets = SecretStore.ForProviders(new InMemorySecretProvider());
        _config = new ConfigRepository(Path.Combine(_repoRoot, "config"), new GitCommitService(_repoRoot), _secrets);
        foreach (var name in new[] { "src-conn", "tgt-conn" })
            _config.SaveConnection(new ConnectionInput
            {
                DriverType = DriverIds.MsSql,
                Host = "localhost",
                Port = TestSupport.TestEngines.MsSql.Port,
                Properties = new Dictionary<string, string> { ["TrustServerCertificate"] = "true" },
                Database = _databaseName,
                AuthMode = AuthMode.SqlAuth,
                UserId = "sa",
                Password = TestSupport.TestEngines.MsSql.Password,
                Name = name,
            }, Author);
        await SaveReplicationAsync("old-sync", _oldTarget);
        await SaveReplicationAsync("runner-sync", _runnerTarget);
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        await using var bootstrap = new SqlConnection(ServerConnectionString);
        await bootstrap.OpenAsync();
        await MsSqlScratch.DropDatabaseAsync(bootstrap, _databaseName);
        GitTempDirectory.DeleteRecursively(_repoRoot);
        foreach (var directory in _directories)
        {
            try { GitTempDirectory.DeleteRecursively(directory); }
            catch (Exception) { /* a temporary directory left behind is untidy, not wrong */ }
        }
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 900;
        await command.ExecuteNonQueryAsync();
    }

    private Task CreateTargetAsync(string table) =>
        ExecuteAsync(_admin, $"CREATE TABLE dbo.[{table}] (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(50) NOT NULL);");

    private async Task SaveReplicationAsync(string name, string targetTable, bool provision = false, SchedulingConfig? scheduling = null, string writer = MsSqlDriverKinds.Merge, bool cacheTarget = true)
    {
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = name,
            Scheduling = scheduling ?? new SchedulingConfig { Mode = ScheduleMode.Periodic, CronExpression = "*/5 * * * *" },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = MsSqlDriverKinds.ChangeTracking },
                Cache = new CacheConfig { Kind = MsSqlDriverKinds.StagingTable },
                Writer = new WriterConfig { Kind = writer },
            },
        }, Author);
        var mapping = new TableMappingConfig
        {
            Name = "main",
            Sources = [new SourceTableSpec { ConnectionName = "src-conn", Schema = "dbo", Table = _sourceTable }],
            Targets = [new TableSpec { ConnectionName = "tgt-conn", Schema = "dbo", Table = targetTable }],
            ColumnMappings =
            [
                new ColumnMapping { SourceColumn = "Id", TargetColumn = "Id" },
                new ColumnMapping { SourceColumn = "Name", TargetColumn = "Name" },
            ],
        };
        mapping.SourceColumns = await CachedColumnsAsync(_sourceTable);
        if (provision) mapping.Provisioning = new ProvisioningConfig { CreateTargetTableIfMissing = true };
        else if (cacheTarget) mapping.TargetColumns = await CachedColumnsAsync(targetTable);
        _config.SaveTableMapping(name, mapping, Author);
    }

    private async Task<List<CachedColumn>> CachedColumnsAsync(string table)
    {
        var columns = await _driver.ListColumnsAsync(_admin, _databaseName, "dbo", table, CancellationToken.None);
        return [.. columns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity))];
    }

    /// <summary>The position a replication starts its incremental reads from: the source's version now, before the rows the test inserts.</summary>
    private async Task<string> CurrentVersionAsync()
    {
        await using var command = _admin.CreateCommand();
        command.CommandText = "SELECT CHANGE_TRACKING_CURRENT_VERSION();";
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
    }

    private Task InsertRowsAsync(int count, int from = 1) => ExecuteAsync(_admin, $"""
        INSERT INTO dbo.[{_sourceTable}] (Id, Name)
        SELECT TOP ({count}) {from - 1} + ROW_NUMBER() OVER (ORDER BY (SELECT NULL)), CONCAT(N'row-', {from - 1} + ROW_NUMBER() OVER (ORDER BY (SELECT NULL)))
        FROM sys.all_objects a CROSS JOIN sys.all_objects b CROSS JOIN sys.all_objects c;
        """);

    private async Task<(long Count, long Sum)> TargetFingerprintAsync(string table)
    {
        await using var command = _admin.CreateCommand();
        command.CommandTimeout = 300;
        command.CommandText = $"SELECT COUNT_BIG(*), COALESCE(SUM(CAST(CHECKSUM(Id, Name) AS BIGINT)), 0) FROM {(table.Contains("].dbo.[", StringComparison.Ordinal) ? "[" : "dbo.[")}{table}];";
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    /// <summary>The replication drained by <see cref="RunExecutor"/> over Sync's own state, as the supervisor's worker does: the comparison for what the runner does.</summary>
    private async Task<(TaskRunRecord Run, string? Watermark, IReadOnlyList<DbDataKit.Scheduling.WorkItem> Rows)> DrainOnTheOldPathAsync(string? startPosition, string replication = "old-sync", string? stateDirectoryGiven = null)
    {
        var stateDirectory = stateDirectoryGiven ?? Directory.CreateTempSubdirectory("dbdatasync-drain-old-state-").FullName;
        if (stateDirectoryGiven is null) _directories.Add(stateDirectory);
        var stateDatabase = new StateDatabase(Path.Combine(stateDirectory, "state.db"));
        var runs = new TaskRunStore(stateDatabase);
        var queue = new WorkQueueStore(stateDatabase);
        var watermarks = new ChangeWatermarkStore(stateDatabase);
        var batches = new BulkLoadBatchStore(stateDatabase);
        var drivers = new DriverRegistry();
        drivers.Register(new MsSqlDriver());
        var executor = new RunExecutor(
            _config, drivers, _secrets, new LibraryRegistry(_repoRoot).LoadAll(), _repoRoot,
            new StoreRunnerState(runs, queue, new RunLockStore(stateDatabase), watermarks, new VerificationResultStore(stateDatabase), new LogWriter(stateDatabase), batches,
                new RealInitialLoadEnqueuer(_config, queue, batches)),
            new LocalRunnerConfig(_config, Author), Scripting.ForTests(_config, _repoRoot), Path.Combine(stateDirectory, "state.db"));

        if (startPosition is not null)
        {
            watermarks.SetWatermark(replication, "main", Key(replication), startPosition);
            watermarks.SetReadIntent(replication, "main", Key(replication), ReadIntent.Changes);
        }

        // what the API's scheduler does at its tick: the planner decides what is due and queues it in Sync's own queue (the same library the drain on the runner calls)
        var planner = new ReplicationPlanner(
            _config, new LocalPlannerState(runs, queue, watermarks),
            new ChangePollingGate(new ChangeSourceResolver(_config, drivers), new NoCounter(), watermarks, new ChangeCheckStore(stateDatabase), Microsoft.Extensions.Logging.Abstractions.NullLogger<ChangePollingGate>.Instance),
            drivers, new NoReconcile(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        Assert.True(await planner.PlanAsync(replication, _config.LoadReplicationTask(replication), ["main"], CancellationToken.None));
        await executor.ExecuteWorkerAsync(replication, WorkerLanes.Uniform(1), CancellationToken.None);
        var rows = new DbDataKit.Scheduling.ModuleWorkQueueStore(stateDatabase, WorkQueueStore.Service).ListAll(replication);
        var primary = Assert.Single(rows, r => r.Kind == nameof(RunKind.Primary));
        return (runs.GetRun(primary.RunId)!, watermarks.GetWatermark(replication, "main", Key(replication)), rows);
    }

    /// <summary>A source that has no counter to state (the gate admits what it cannot compare), so a tick queues what the schedule says.</summary>
    private sealed class NoCounter : IChangeCounterSource
    {
        public Task<ChangeCounterReading> FetchAsync(string connectionName, string sourceDatabase, string readerKind, CancellationToken cancellationToken) => Task.FromResult(new ChangeCounterReading(null));

        public Task<DateTimeOffset?> MapSourceTimeAsync(string connectionName, string sourceDatabase, string readerKind, string value, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);
    }

    private sealed class NoReconcile : IScheduledReconcileEnqueuer
    {
        public Task<ScheduledReconcileResult> EnqueueScheduledAsync(string replication, string mapping, CancellationToken cancellationToken) => throw new InvalidOperationException("no reconcile is configured");
    }

    /// <summary>What a queue holds of one unit of work, without the ids and the owner: the rows two queues are compared by.</summary>
    private static IEnumerable<(string Kind, string Subject, string Part, string Resource, string Lane, string Status, string? Payload)> Shapes(IEnumerable<DbDataKit.Scheduling.WorkItem> rows) =>
        rows.Select(r => (r.Kind, r.Subject, r.Part, r.Resource, r.Lane, r.Status.ToString(), r.PayloadJson));

    /// <summary>A directory like the one a replication set is published from: the engine as the executable package's files, and <c>repo/</c> with the definition (<c>config/</c>) and the libraries the drivers load from.</summary>
    private async Task<string> PackageSourceAsync(bool withEngine = true)
    {
        var source = Directory.CreateTempSubdirectory("dbdatasync-drain-package-").FullName;
        _directories.Add(source);
        if (withEngine)
        {
            var engine = EngineBuildOutput();
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(source, "engine"), engine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CopyDirectory(engine, Path.Combine(source, "engine"));
            }
        }

        var repo = Directory.CreateDirectory(Path.Combine(source, "repo")).FullName;
        CopyDirectory(Path.Combine(_repoRoot, "config"), Path.Combine(repo, "config"));

        // the SQL Server client library, installed beside the definition the way an install does it, for the engine to load into its default context
        await BuiltInDriverLibraries.EnsureInstalledAsync(new LibraryRegistry(repo).LoadAll(), repo, DriverIds.MsSql, CancellationToken.None);

        await File.WriteAllTextAsync(Path.Combine(source, "package.yaml"), PackageManifestWriter.Write(RunnerRig.EngineManifest()));
        return source;
    }

    /// <summary>The engine as built: the executable's own output directory, with its runtime configuration beside it.</summary>
    private static string EngineBuildOutput()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var framework = new DirectoryInfo(AppContext.BaseDirectory).Name;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "DbDataSync", "src", "DbDataSync.TaskRunner", "bin", configuration, framework);
            if (File.Exists(Path.Combine(candidate, SyncRuntime.Program + ".runtimeconfig.json"))) return candidate;
        }

        throw new InvalidOperationException("The engine's build output was not found above " + AppContext.BaseDirectory);
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>What the runner puts in the engine's environment so it can log in (ED11): one <c>DBDATAKIT_SECRET_...</c> per connection of the replication.</summary>
    private IReadOnlyDictionary<string, string> Logins() =>
        new[] { "src-conn", "tgt-conn" }.Select(name => _config.LoadConnection(name).CredentialSecretRef!)
            .ToDictionary(reference => _secrets.EnvName(reference), reference => _secrets.Resolve(reference));

    private static string Describe(RunnerRig rig, TaskRunResult result) =>
        $"{result.End.State} (exit {result.ExitCode}); log:\n{rig.LogText(result.RunId)}";

    [Theory]
    [MemberData(nameof(RunnerEngines))]
    public async Task AMillionRowIncrementalDrain_OnTheRunner_EndsWhereTheOldPathEnds_AndTheSocketCarriesNoRows(string stateEngine)
    {
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(1_000_000);

        var (oldRun, oldWatermark, oldRows) = await DrainOnTheOldPathAsync(start);
        Assert.Equal(RunStatus.Succeeded, oldRun.Status);
        var expected = await TargetFingerprintAsync(_oldTarget);
        Assert.Equal(1_000_000, expected.Count);

        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(stateEngine, Logins());
        rig.SeedWatermark("main", _watermarkKey, start);
        var request = await rig.DrainRequestAsync(source, "runner-sync");

        var result = await rig.Executor.RunAsync(request);

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.Equal(expected, await TargetFingerprintAsync(_runnerTarget));
        Assert.Equal(oldWatermark, rig.Watermark("main", _watermarkKey)!.Value.Position);
        Assert.NotEqual(start, oldWatermark);

        // the runner's run row says what the old path's does: one run, the rows it moved, and the package it ran from
        var run = rig.Run(result.RunId);
        Assert.Equal(RunOutcome.Succeeded, run.Run.Outcome);
        Assert.Equal(oldRun.RowsWritten, run.Run.Rows);
        Assert.Equal(1_000_000, run.Run.Rows);
        Assert.Equal((RunnerRig.Package, "1.0.0", RunnerRig.Channel), (run.Package, run.PackageVersion, run.Channel));

        // the queue holds what the supervisor path's holds: one primary pass of the mapping, finished, in the same lane with the same payload; and the pass is a unit of the run with the counts of the old run
        Assert.Equal(Shapes(oldRows), Shapes(rig.Work.ListAll(rig.WorkOwner)));
        var unit = Assert.Single(new DbDataKit.State.UnitStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain"))).List(RunnerRig.Chain));
        Assert.Equal(("mapping", "completed"), (unit.Name, unit.State));
        Assert.StartsWith("main#", unit.Key, StringComparison.Ordinal);
        Assert.Equal((oldRun.RowsRead, oldRun.RowsWritten), (unit.Counts["rows_read"], unit.Counts["rows"]));

        // ED5: the rows went from the source to the target and never through the runner; what crossed the socket is claims, positions, counts and log lines
        var traffic = Regex.Match(rig.LogText(result.RunId), @"runner socket traffic: sent (\d+) bytes, received (\d+) bytes");
        Assert.True(traffic.Success, "the engine did not report what crossed the socket. Log:\n" + rig.LogText(result.RunId));
        var bytes = long.Parse(traffic.Groups[1].Value, CultureInfo.InvariantCulture) + long.Parse(traffic.Groups[2].Value, CultureInfo.InvariantCulture);
        output.WriteLine($"{stateEngine}: {bytes} bytes crossed the runner's socket for {run.Run.Rows} rows ({traffic.Value}).");
        Assert.True(bytes < 1024 * 1024, $"{bytes} bytes crossed the runner's socket for 1,000,000 rows; the bound is 1 MiB.");
    }

    public static TheoryData<string> RunnerEngines => RunnerRig.Engines;

    [Fact]
    public async Task TwoSlotsBoundToTwoDatabasesOfOneServer_ReplicateFromOneIntoTheOther()
    {
        var other = $"{_databaseName}_other";
        await ExecuteAsync(_admin, $"CREATE DATABASE [{other}];");
        try
        {
            await ExecuteAsync(_admin, $"CREATE TABLE [{other}].dbo.[{_runnerTarget}] (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(50) NOT NULL);");
            var target = _config.LoadConnection("tgt-conn");
            _config.SaveConnection(new ConnectionInput
            {
                DriverType = target.DriverType, Host = target.Host, Port = target.Port, Properties = target.Properties, Database = other,
                AuthMode = target.AuthMode, UserId = target.UserId, Password = TestSupport.TestEngines.MsSql.Password, Name = "tgt-conn",
            }, Author);
            await InsertRowsAsync(3);
            var source = await PackageSourceAsync();
            using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());

            var result = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync"));

            Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
            Assert.Equal(3, (await TargetFingerprintAsync($"{other}].dbo.[{_runnerTarget}")).Count);
            // the table of the same name beside the source was not written
            Assert.Equal(0, (await TargetFingerprintAsync(_runnerTarget)).Count);
        }
        finally
        {
            await using var bootstrap = new SqlConnection(ServerConnectionString);
            await bootstrap.OpenAsync();
            await MsSqlScratch.DropDatabaseAsync(bootstrap, other);
        }
    }

    [Fact]
    public async Task AFailingTarget_LeavesTheCheckpointWhereItWas_AndTheNextDrainDeliversTheChanges()
    {
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(5);
        await ExecuteAsync(_admin, $"DROP TABLE dbo.[{_runnerTarget}];");

        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", _watermarkKey, start);

        var failed = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync", chain: "0197f0e0-0000-7000-8000-00000000d0e4"));

        Assert.NotEqual(TaskEndState.Succeeded, failed.End.State);
        Assert.StartsWith("main#", failed.End.FirstFailedItem, StringComparison.Ordinal);      // the unit of the pass: the mapping and the claim
        Assert.Equal("Failed", Assert.Single(rig.Work.ListAll(rig.WorkOwner)).Status.ToString());
        Assert.NotEqual(RunOutcome.Succeeded, rig.Run(failed.RunId).Run.Outcome);
        // the failed pass is a record of the run, with what the engine classified (the run's own failure says only Permanent), before it failed the run (plan 28c E13)
        var record = PassRecordText.TryParse(Assert.Single(new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain"))).Recent(PassRecordText.StepName)).ResultJson)!;
        Assert.Equal(("Failed", "main", failed.RunId), (record.Status, record.Mapping, record.DrainRunId));
        Assert.False(string.IsNullOrEmpty(record.Summary));
        Assert.StartsWith("main#", failed.End.FirstFailedItem, StringComparison.Ordinal);
        Assert.Equal("main", PassRecordText.MappingOf(failed.End.FirstFailedItem));
        // the row the console shows for the run (its activity list reads the shared runs): the failed item names the mapping and the failure says how it failed, in the message with the kind Sync classified when it did
        var row = rig.Run(failed.RunId).Run;
        Assert.StartsWith("main#", row.FailedItem, StringComparison.Ordinal);
        Assert.Equal(RunOutcome.CompletedWithFailures, row.Outcome);      // a unit that throws is recorded failed and the drain goes on (the DbDataKit.Jobs library's default): a drain whose only pass failed ends completed with failures, never succeeded
        Assert.Equal(TaskEndState.CompletedWithFailures, failed.End.State);
        Assert.Equal(1, failed.End.FailedItems);
        var said = rig.LogText(failed.RunId);
        Assert.Contains("The pass over 'main' ended Failed", said, StringComparison.Ordinal);
        if (record.FailureKind is { Length: > 0 } classified) Assert.Contains($"({classified})", said, StringComparison.Ordinal);
        // the pass's failure is kept whole with the run, by the id its log line names: the database's own words, which name the dropped table, are in the detail
        var id = System.Text.RegularExpressions.Regex.Match(said, @"Run failed: .*\(failure ([0-9a-f]{32})\)").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(id), said);
        var kept = rig.Runs.Failure(id);
        Assert.Equal(failed.RunId, kept!.Value.RunId);
        Assert.Contains(_runnerTarget, kept.Value.Detail, StringComparison.Ordinal);
        var held = rig.Watermark("main", _watermarkKey)!.Value;
        Assert.Equal((start, 1L), (held.Position, held.Version));

        // and the proof that it matters: with the target back, the next drain still delivers the changes the failed one read
        await CreateTargetAsync(_runnerTarget);
        // ("Run now": a cron's next occurrence is not for minutes, and the planner would say nothing is due)
        var again = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync", chain: "0197f0e0-0000-7000-8000-00000000d0e5", runAll: true));

        Assert.True(again.End.State == TaskEndState.Succeeded, Describe(rig, again));
        Assert.Equal(5, (await TargetFingerprintAsync(_runnerTarget)).Count);
        Assert.NotEqual(start, rig.Watermark("main", _watermarkKey)!.Value.Position);
    }

    [Fact]
    public async Task AMappingWithNoPosition_RunsItsInitialLoadOnTheRunner_HoldsItWhileTheBatchRuns_AndPromotesTheCapturedPosition()
    {
        // no position, so the first pass captures the source's position and queues the mapping's initial load as a batch of the replication's own queue; the same drain runs it, and the position is
        // the captured one when the last segment is done
        var before = await CurrentVersionAsync();
        await InsertRowsAsync(3);
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        Assert.Null(rig.Watermark("main", _watermarkKey));

        var result = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync"));

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.Equal(3, (await TargetFingerprintAsync(_runnerTarget)).Count);
        var position = rig.Watermark("main", _watermarkKey);
        Assert.NotNull(position);
        Assert.True(long.Parse(position!.Value.Position, CultureInfo.InvariantCulture) >= long.Parse(before, CultureInfo.InvariantCulture), $"position {position.Value.Position}, before {before}");
        var bulk = Assert.Single(rig.Work.ListAll(rig.WorkOwner), r => r.Kind == nameof(RunKind.BulkLoad));
        Assert.Equal(DbDataKit.Scheduling.WorkItemStatus.Done, bulk.Status);
        var progress = new DbDataKit.State.ProgressStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain")));
        var batchId = Assert.Single(progress.ItemKeys("batch"));
        var batch = progress.GetCheckpoint("batch", batchId)!;
        Assert.Equal((1L, 0L, 3L), (batch.Parts["succeeded"].AsInt, batch.Parts.TryGetValue("failed", out var failed) ? failed.AsInt : 0, batch.Parts["rows_written"].AsInt));
        var held = progress.GetCheckpoint("watermark", WatermarkCheckpoint.ItemKey("main", _watermarkKey))!;
        Assert.False(held.Parts.ContainsKey("pending_position"));
        Assert.Equal("None", held.Parts["hold"].AsText);

        // plan 24a UC13: the load wrote rows, so the run reports the mapping's target as lineage (a dataset identity, what RunnerDataChanges sends as data.changed) and the source it read; the mapping once per run
        var lineage = Assert.Single(result.Lineage ?? []);
        var written = Assert.Single(lineage.Writes);
        Assert.Contains("://", written, StringComparison.Ordinal);
        Assert.EndsWith("." + _runnerTarget, written, StringComparison.OrdinalIgnoreCase);
        Assert.Single(lineage.Reads);

        // changes after the load are the next drain's, from the promoted position
        await InsertRowsAsync(2, from: 4);
        var again = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync", runId: Guid.CreateVersion7(), runAll: true));
        Assert.True(again.End.State == TaskEndState.Succeeded, Describe(rig, again));
        Assert.Equal(5, (await TargetFingerprintAsync(_runnerTarget)).Count);
    }

    [Fact]
    public async Task AConnectionWithTwoLogins_DrainsOnTheRunnerWithTheRunLogin_AndTheReadLoginIsNeitherGivenToTheRunnerNorNeeded()
    {
        // plan 28c E20: the connections' read login is one that cannot log in at all, and the runner is given the run secrets only (what the runner's slot resolver injects: the run login's password under the run secret's name).
        // A pass that succeeds therefore connected with the run login, and nothing of the read login was in its environment.
        const string readPassword = "the-read-password-stays-in-sync";
        foreach (var name in new[] { "src-conn", "tgt-conn" })
            _config.SaveConnection(new ConnectionInput
            {
                DriverType = DriverIds.MsSql, Host = "localhost", Port = TestSupport.TestEngines.MsSql.Port,
                Properties = new Dictionary<string, string> { ["TrustServerCertificate"] = "true" }, Database = _databaseName,
                AuthMode = AuthMode.SqlAuth, UserId = "nobody_can_read", Password = readPassword,
                RunLogin = new RunLoginInput { UserId = "sa", Password = TestSupport.TestEngines.MsSql.Password },
                Name = name,
            }, Author);
        var logins = new[] { "src-conn", "tgt-conn" }.Select(name => DbDataKit.Sync.Core.Secrets.SecretRefs.ForConnectionRun(name))
            .ToDictionary(reference => _secrets.EnvName(reference), reference => _secrets.Resolve(reference));
        Assert.DoesNotContain(logins.Values, v => v == readPassword);
        Assert.DoesNotContain(logins.Keys, k => k == _secrets.EnvName(DbDataKit.Sync.Core.Secrets.SecretRefs.ForConnection("src-conn")));

        var start = await CurrentVersionAsync();
        await InsertRowsAsync(5);
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, logins);
        rig.SeedWatermark("main", _watermarkKey, start);

        var result = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync"));

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.Equal(5, (await TargetFingerprintAsync(_runnerTarget)).Count);
        Assert.DoesNotContain(readPassword, rig.LogText(result.RunId));
        Assert.DoesNotContain(TestSupport.TestEngines.MsSql.Password, rig.LogText(result.RunId));
    }

    /// <summary>The runner's answer to a slot: the connection the channel binds it to, on the test SQL Server, in the database <paramref name="databaseOf"/> names for that connection.</summary>
    private sealed class BoundSlots(Func<string, string> databaseOf) : DbDataKit.Runner.Protocol.Server.ISlotResolver
    {
        public List<(string Slot, string Connection, string Role)> Asked { get; } = [];

        public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

        public Task<DbDataKit.Jobs.ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct)
        {
            lock (Asked) Asked.Add((slot, connection, role));
            return Task.FromResult(new DbDataKit.Jobs.ConnectionGrant
            {
                Slot = slot, Connection = connection, Engine = DbDataKit.Dialect.EngineNames.SqlServer, Role = role,
                Host = "localhost", Port = TestSupport.TestEngines.MsSql.Port, Database = databaseOf(connection),
                AuthMode = "sql", User = "sa", Password = TestSupport.TestEngines.MsSql.Password,
            });
        }
    }

    [Fact]
    public async Task ATrialInTheTestChannel_WritesAtMostItsRowsIntoTheTargetTheChannelBinds_AndLeavesProductionsTargetAndPositionAsTheyWere()
    {
        // Design: DbDataRunner/README.md#a-sync-trial-run. The channel `test` binds the target's slot to `dw-test`, a second database with the same table; the source's slot to `crm`, production's database.
        // No login is in the engine's environment: each comes from the slot the trial opens.
        var testDatabase = _databaseName + "_test";
        await using (var bootstrap = new SqlConnection(ServerConnectionString))
        {
            await bootstrap.OpenAsync();
            await ExecuteAsync(bootstrap, $"CREATE DATABASE [{testDatabase}];");
            await ExecuteAsync(bootstrap, $"CREATE TABLE [{testDatabase}].dbo.[{_runnerTarget}] (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(50) NOT NULL);");
        }

        try
        {
            var start = await CurrentVersionAsync();
            await InsertRowsAsync(500);
            var source = await PackageSourceAsync();
            var slots = new BoundSlots(connection => connection == "dw-test" ? testDatabase : _databaseName);
            using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, new Dictionary<string, string>(), slots);
            rig.SeedWatermark("main", _watermarkKey, start);
            var production = rig.DrainCheckpoints();
            var drain = await rig.DrainRequestAsync(source, "runner-sync", connectionHandles: new Dictionary<string, string>
            {
                [ConnectionSlots.NameOf("src-conn")] = "crm",
                [ConnectionSlots.NameOf("tgt-conn")] = "dw-test",
            });
            var request = drain with
            {
                Task = new TaskRef(RunnerRig.Package, "test", TrialTasks.Name), RunId = Guid.NewGuid(), Chain = Guid.CreateVersion7().ToString(),
                Inputs = new Dictionary<string, string> { ["replication"] = "runner-sync", ["rows"] = "120", ["mapping"] = "", ["repo_dir"] = "repo" },
            };

            var result = await rig.Executor.RunAsync(request);

            Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
            Assert.Equal(
                [(ConnectionSlots.NameOf("src-conn"), "crm"), (ConnectionSlots.NameOf("tgt-conn"), "dw-test")],
                slots.Asked.Select(a => (a.Slot, a.Connection)).Order());
            await using (var test = new SqlConnection(new SqlConnectionStringBuilder(ServerConnectionString) { InitialCatalog = testDatabase }.ConnectionString))
            {
                await test.OpenAsync();
                await using var count = test.CreateCommand();
                count.CommandText = $"SELECT COUNT_BIG(*) FROM dbo.[{_runnerTarget}];";
                Assert.Equal(120L, (long)(await count.ExecuteScalarAsync())!);
            }

            Assert.Equal(0, (await TargetFingerprintAsync(_runnerTarget)).Count);
            Assert.Equal(production, rig.DrainCheckpoints());
            var steps = new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, "test", TrialTasks.Name))).List(request.Chain);
            var record = System.Text.Json.JsonSerializer.Deserialize<TrialRecord>(steps.Single(s => s.Name == TrialSteps.Trial.Name).ResultJson!, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            Assert.Equal(("runner-sync", 120), (record.Replication, record.Rows));
            Assert.Equal([("main", nameof(RunStatus.Succeeded), 120L)], record.Mappings.Select(m => (m.Mapping, m.Status, m.RowsWritten)));
            Assert.Single(steps, s => s.Name == PassRecordText.StepName);
            Assert.DoesNotContain(TestSupport.TestEngines.MsSql.Password, rig.LogText(result.RunId));
        }
        finally
        {
            await using var bootstrap = new SqlConnection(ServerConnectionString);
            await bootstrap.OpenAsync();
            await MsSqlScratch.DropDatabaseAsync(bootstrap, testDatabase);
        }
    }

    [Fact]
    public async Task ADrainWhoseSlotsAreBoundToConnectionsOfOtherNames_OpensThemThroughTheSlots_WithNoLoginInItsEnvironment()
    {
        // Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections. The channel binds the slots of `src-conn` and `tgt-conn` to `crm-reader` and `warehouse`: a login in the environment would be
        // named after those, and the definition's own names would find none. Nothing is in the environment at all; the drain asks each slot.
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(5);
        var source = await PackageSourceAsync();
        var slots = new BoundSlots(_ => _databaseName);
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, new Dictionary<string, string>(), slots);
        rig.SeedWatermark("main", _watermarkKey, start);

        var result = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync", connectionHandles: new Dictionary<string, string>
        {
            [ConnectionSlots.NameOf("src-conn")] = "crm-reader",
            [ConnectionSlots.NameOf("tgt-conn")] = "warehouse",
        }));

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.Equal(5, (await TargetFingerprintAsync(_runnerTarget)).Count);
        Assert.Equal(
            [(ConnectionSlots.NameOf("src-conn"), "crm-reader"), (ConnectionSlots.NameOf("tgt-conn"), "warehouse")],
            slots.Asked.Select(a => (a.Slot, a.Connection)).Distinct().Order());
        Assert.DoesNotContain(TestSupport.TestEngines.MsSql.Password, rig.LogText(result.RunId));
    }

    [Fact]
    public async Task ATrialWhoseSlotIsBoundToAnotherEngine_FailsNamingTheConnectionAndTheSlot_AndWritesNothing()
    {
        await InsertRowsAsync(5);
        var source = await PackageSourceAsync();
        var slots = new PostgresSlots();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, new Dictionary<string, string>(), slots);
        var drain = await rig.DrainRequestAsync(source, "runner-sync", connectionHandles: new Dictionary<string, string>
        {
            [ConnectionSlots.NameOf("src-conn")] = "crm",
            [ConnectionSlots.NameOf("tgt-conn")] = "dw-test",
        });
        var request = drain with
        {
            Task = new TaskRef(RunnerRig.Package, "test", TrialTasks.Name), RunId = Guid.NewGuid(), Chain = Guid.CreateVersion7().ToString(),
            Inputs = new Dictionary<string, string> { ["replication"] = "runner-sync", ["rows"] = "10", ["mapping"] = "main", ["repo_dir"] = "repo" },
        };

        var result = await rig.Executor.RunAsync(request);

        Assert.Equal(TaskEndState.Failed, result.End.State);
        Assert.True(result.End.Failure?.Message.Contains($"The connection 'src-conn' (slot '{ConnectionSlots.NameOf("src-conn")}') is bound to 'crm' in this channel, and it is a postgres connection, and the replication's connection is sqlserver.", StringComparison.Ordinal), Describe(rig, result) + "\nfailure: " + result.End.Failure?.Message);
        Assert.Equal(0, (await TargetFingerprintAsync(_runnerTarget)).Count);
    }

    /// <summary>Binds every slot to a PostgreSQL connection: a SQL Server replication cannot write through it.</summary>
    private sealed class PostgresSlots : DbDataKit.Runner.Protocol.Server.ISlotResolver
    {
        public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

        public Task<DbDataKit.Jobs.ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct) =>
            Task.FromResult(new DbDataKit.Jobs.ConnectionGrant
            {
                Slot = slot, Connection = connection, Engine = DbDataKit.Dialect.EngineNames.Postgres, Role = role,
                Host = "localhost", Port = 5432, Database = "postgres", AuthMode = "sql", User = "postgres", Password = "not-used",
            });
    }

    /// <summary>The names and contents of everything under a directory, to say afterwards that nothing in it was written, added or removed.</summary>
    private static SortedDictionary<string, string> Snapshot(string directory) =>
        new(Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories).ToDictionary(
            entry => Path.GetRelativePath(directory, entry),
            entry => File.Exists(entry) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(entry))) : "<directory>"));

    [Fact]
    public async Task TheProvisionTask_CreatesTheTargetTable_UnderTheRunLogin_AndReportsWhatItDid_WithoutWritingIntoTheView()
    {
        // plan 28c E21 (Sync half, step c): a person's Apply of the Setup card's "create target table" runs as the set's manual task; the definition is a read-only view, so the columns are a run output
        var provisioned = $"Provisioned_{Guid.NewGuid():N}";
        await SaveReplicationAsync("provision-sync", provisioned, provision: true);
        await ExecuteAsync(_admin, $"DROP TABLE IF EXISTS dbo.[{provisioned}];");

        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        var drain = await rig.DrainRequestAsync(source, "provision-sync");
        var request = drain with
        {
            Task = new TaskRef(RunnerRig.Package, RunnerRig.Channel, ReplicationSetPackage.ProvisionTask),
            Inputs = new Dictionary<string, string> { ["replication"] = "provision-sync", ["mapping"] = "main", ["action"] = ProvisioningActions.CreateTargetTable, ["steps"] = "", ["repo_dir"] = "repo" },
        };
        var before = Snapshot(request.PackageDirectory!);

        var result = await rig.Executor.RunAsync(request);

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.Equal(0, (await TargetFingerprintAsync(provisioned)).Count);   // the table is there, and empty: provisioning moves no data
        Assert.Equal(before, Snapshot(request.PackageDirectory!));

        var steps = new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, ReplicationSetPackage.ProvisionTask))).List(RunnerRig.Chain);
        var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var applied = System.Text.Json.JsonSerializer.Deserialize<ProvisionReport>(Assert.Single(steps, s => s.Name == "provision-applied").ResultJson!, web)!;
        Assert.NotEmpty(applied.Steps);
        Assert.All(applied.Steps, s => Assert.True(s.Succeeded, s.Error));
        var columns = System.Text.Json.JsonSerializer.Deserialize<ProvisionedColumnsReport>(Assert.Single(steps, s => s.Name == "provisioned-columns").ResultJson!, web)!;
        Assert.Equal(("provision-sync", "main"), (columns.Replication, columns.Mapping));
        Assert.Equal(["Id", "Name"], columns.Columns.Select(c => c.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ThePreflightTask_ReadsEachMappingWithTheRunLogin_RecordsItsFindingsAsSteps_AndWritesNothing()
    {
        // the set's preflight, run by the runner as the console runs it on a staged version: the engine's process, the run logins of the slots, a read-only view; each mapping's findings are a step
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        var drain = await rig.DrainRequestAsync(source, "runner-sync");
        var request = drain with
        {
            Task = new TaskRef(RunnerRig.Package, RunnerRig.Channel, ReplicationSetPackage.PreflightTask),
            Inputs = new Dictionary<string, string> { ["replication"] = "", ["repo_dir"] = "repo" },
        };
        var view = Snapshot(request.PackageDirectory!);
        var target = await TargetFingerprintAsync(_runnerTarget);

        IReadOnlyList<PreflightFinding> Findings(string part, string chain = RunnerRig.Chain)
        {
            var documents = new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, ReplicationSetPackage.PreflightTask))).List(chain)
                .Where(s => s.Name == Preflight.StepName).Select(s => System.Text.Json.Nodes.JsonNode.Parse(s.ResultJson!)).Where(d => (string?)d!["part"] == part).ToList();
            return Preflight.Findings(documents.TakeLast(1));
        }

        var result = await rig.Executor.RunAsync(request);
        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        var clean = Findings("runner-sync/main");
        Assert.NotEmpty(clean);
        Assert.True(clean.All(f => f.Severity != Preflight.Error), string.Join("\n", clean.Select(f => $"[{f.Severity}] {f.Message}")));
        Assert.NotEmpty(Findings("old-sync/main"));

        // change tracking turned off on the source table: the next preflight is an error naming the statement that turns it on, and still a run that succeeded
        await ExecuteAsync(_admin, $"ALTER TABLE dbo.[{_sourceTable}] DISABLE CHANGE_TRACKING;");
        var chain = Guid.CreateVersion7().ToString();   // a run of its own: a step of the same chain would be the first run's
        var again = await rig.Executor.RunAsync(request with { RunId = Guid.NewGuid(), Chain = chain });
        Assert.True(again.End.State == TaskEndState.Succeeded, Describe(rig, again));
        Assert.Contains(Findings("runner-sync/main", chain), f => f.Severity == Preflight.Error && f.Message.Contains("ENABLE CHANGE_TRACKING", StringComparison.OrdinalIgnoreCase));

        // nothing written: the view, and the target's rows
        Assert.Equal(view, Snapshot(request.PackageDirectory!));
        Assert.Equal(target, await TargetFingerprintAsync(_runnerTarget));
    }

    /// <summary>A run of one of the set's tasks a person waits for: <paramref name="task"/> with <paramref name="inputs"/>, a run of its own.</summary>
    private static TaskRunRequest ScreenRequest(TaskRunRequest drain, string task, Dictionary<string, string> inputs) =>
        drain with { Task = new TaskRef(RunnerRig.Package, RunnerRig.Channel, task), Inputs = inputs, RunId = Guid.NewGuid(), Chain = Guid.CreateVersion7().ToString() };

    [Fact]
    public async Task ThePreviewTask_AnswersTheFirstRowsOfAMappingThroughTheRunner_AndKeepsNoneOfThem()
    {
        // the Designer's preview of a mapping (Design: docs/authoring-metadata.md#rows-and-trials-are-answered-never-kept): the engine's process reads the mapped source columns with the run login of the slot and
        // hands the rows to the runner as the run's answer; no step, no log line and no failure holds a value
        await InsertRowsAsync(3);
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        var drain = await rig.DrainRequestAsync(source, "runner-sync");
        var request = ScreenRequest(drain, PreviewTasks.Preview, new() { ["replication"] = "runner-sync", ["mapping"] = "main", ["rows"] = "2", ["repo_dir"] = "repo" });
        var target = await TargetFingerprintAsync(_runnerTarget);

        var result = await rig.Executor.RunAsync(request);

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.True(rig.Host.Answers.TryTake(result.RunId, out var json), "the run handed the runner no answer");
        var answer = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        Assert.Equal(["Id", "Name"], answer["columns"]!.AsArray().Select(c => (string)c!));
        var rows = answer["rows"]!.AsArray();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.StartsWith("row-", (string)r![1]!, StringComparison.Ordinal));
        Assert.True((bool)answer["more"]!);
        Assert.Equal(("runner-sync", "main", "src-conn"), ((string)answer["replication"]!, (string)answer["mapping"]!, (string)answer["connection"]!));

        // kept nowhere: no step of the run, no line of its log, and the target is as it was
        Assert.Empty(new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, PreviewTasks.Preview))).List(request.Chain));
        Assert.DoesNotContain("row-", rig.LogText(result.RunId), StringComparison.Ordinal);
        Assert.Equal(target, await TargetFingerprintAsync(_runnerTarget));
        Assert.False(rig.Host.Answers.TryTake(result.RunId, out _));
    }

    [Fact]
    public async Task TheTryStrategyTask_RunsTheStrategysSqlAgainstTheBoundLogin_AndAFailedOnesReasonGoesOnlyToTheAnswer()
    {
        // a segmenting strategy the person is editing, tried before it is saved: its SQL runs on the source with the login the channel binds to the slot (here the connection's own, sa), and every candidate
        // is the run's answer
        await InsertRowsAsync(3);
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        var drain = await rig.DrainRequestAsync(source, "runner-sync");
        var strategy = System.Text.Json.JsonSerializer.Serialize(new
        {
            name = "by-login", kind = "SourceSql",
            sql = $"SELECT SUSER_SNAME() AS label, CAST(MIN(Id) AS NVARCHAR(20)) AS range_start, CAST(MAX(Id) + 1 AS NVARCHAR(20)) AS range_end, CAST(1 AS BIT) AS selected FROM dbo.[{_sourceTable}]",
        });
        var request = ScreenRequest(drain, PreviewTasks.TryStrategy, new() { ["replication"] = "runner-sync", ["mapping"] = "main", ["strategy"] = strategy, ["name"] = "", ["column"] = "Id", ["repo_dir"] = "repo" });

        var result = await rig.Executor.RunAsync(request);

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.True(rig.Host.Answers.TryTake(result.RunId, out var json), "the run handed the runner no answer");
        var answer = System.Text.Json.JsonSerializer.Deserialize<StrategyTrialAnswer>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal(("by-login", "SourceSql", "Id", true), (answer.Strategy, answer.Kind, answer.Column, answer.ReadsADatabase));
        var candidate = Assert.Single(answer.Candidates);
        Assert.Equal(("sa", "Id", "1", "4", true), (candidate.Label, candidate.Column, candidate.Start, candidate.End, candidate.Selected));

        // a strategy whose SQL the database refuses: the reason, which can quote a value, is the answer for the person; the run's record says only where it went
        var failing = System.Text.Json.JsonSerializer.Serialize(new { name = "bad", kind = "SourceSql", sql = "SELECT CAST('not-a-number-7731' AS INT) AS label, 1 AS range_start, 2 AS range_end" });
        var refused = await rig.Executor.RunAsync(ScreenRequest(drain, PreviewTasks.TryStrategy,
            new() { ["replication"] = "runner-sync", ["mapping"] = "main", ["strategy"] = failing, ["name"] = "", ["column"] = "Id", ["repo_dir"] = "repo" }));
        Assert.Equal(TaskEndState.Failed, refused.End.State);
        Assert.True(rig.Host.Answers.TryTake(refused.RunId, out var why));
        Assert.Contains("not-a-number-7731", why, StringComparison.Ordinal);
        Assert.DoesNotContain("not-a-number-7731", rig.Run(refused.RunId).Run.Failure?.Message ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("not-a-number-7731", rig.LogText(refused.RunId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMappingWhoseTargetTableDoesNotExistYet_IsPublished_ItsDrainRefusesNamingTheTable_AndAfterTheSetupIsAppliedTheDrainDelivers()
    {
        // plan 28c E21, owner decision 2026-11-15 (option 1): the set carries a mapping whose target is not there (no target cache, create-if-missing off); its drain refuses, naming the table and
        // saying to apply the setup; a person's Apply (the set's `provision`) creates it, and the next drain reads the new table's shape and delivers
        var missing = $"NotYet_{Guid.NewGuid():N}";
        await SaveReplicationAsync("setup-sync", missing, cacheTarget: false);
        Assert.Empty(_config.LoadTableMapping("setup-sync", "main").TargetColumns);
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(4);

        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", Key("setup-sync"), start);

        var refused = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "setup-sync", chain: "0197f0e0-0000-7000-8000-00000000d0f1"));

        Assert.NotEqual(TaskEndState.Succeeded, refused.End.State);
        var record = PassRecordText.TryParse(Assert.Single(new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain"))).Recent(PassRecordText.StepName)).ResultJson)!;
        Assert.Equal(RunFailureKinds.TargetTableMissing, record.FailureKind);
        Assert.Contains(missing, record.Summary, StringComparison.Ordinal);
        Assert.Contains("Apply the replication's database setup", record.Summary, StringComparison.Ordinal);
        Assert.Equal((start, 1L), (rig.Watermark("main", Key("setup-sync"))!.Value.Position, rig.Watermark("main", Key("setup-sync"))!.Value.Version));

        var drain = await rig.DrainRequestAsync(source, "setup-sync", chain: "0197f0e0-0000-7000-8000-00000000d0f2");
        var apply = drain with
        {
            Task = new TaskRef(RunnerRig.Package, RunnerRig.Channel, ReplicationSetPackage.ProvisionTask),
            Inputs = new Dictionary<string, string> { ["replication"] = "setup-sync", ["mapping"] = "main", ["action"] = ProvisioningActions.CreateTargetTable, ["steps"] = "", ["repo_dir"] = "repo" },
        };
        var applied = await rig.Executor.RunAsync(apply);
        Assert.True(applied.End.State == TaskEndState.Succeeded, Describe(rig, applied));

        var again = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "setup-sync", chain: "0197f0e0-0000-7000-8000-00000000d0f3", runAll: true));
        Assert.True(again.End.State == TaskEndState.Succeeded, Describe(rig, again));
        Assert.Equal(4, (await TargetFingerprintAsync(missing)).Count);
    }

    [Fact]
    public async Task OnASetsFirstActivation_AMissingTargetRefusesTheFirstPassBeforeAnyLoadIsQueued_AndTheDrainAfterTheSetupLoadsEverything()
    {
        // plan 33 SC22l: the set is activated (its drain runs) before anyone applied its setup; the mapping has no position, so the first pass would capture one and queue the
        // initial load, whose segments then failed on the missing table and left the mapping held as loading for good. Now the first pass refuses before it queues anything: no
        // position, no hold, no batch; after `provision`, the next drain captures a position, loads every row and promotes it
        var missing = $"FirstRun_{Guid.NewGuid():N}";
        await SaveReplicationAsync("first-sync", missing, cacheTarget: false);
        await InsertRowsAsync(5);

        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        Assert.Null(rig.Watermark("main", Key("first-sync")));

        var refused = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "first-sync", chain: "0197f0e0-0000-7000-8000-00000000d1f1"));

        Assert.NotEqual(TaskEndState.Succeeded, refused.End.State);
        var record = PassRecordText.TryParse(Assert.Single(new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain"))).Recent(PassRecordText.StepName)).ResultJson)!;
        Assert.Equal((nameof(RunKind.Primary), RunFailureKinds.TargetTableMissing), (record.Kind, record.FailureKind));
        Assert.Contains(missing, record.Summary, StringComparison.Ordinal);
        Assert.Null(rig.Watermark("main", Key("first-sync")));
        Assert.DoesNotContain(rig.Work.ListAll(rig.WorkOwner), r => r.Kind == nameof(RunKind.BulkLoad));
        var progress = new DbDataKit.State.ProgressStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain")));
        Assert.Empty(progress.ItemKeys("batch"));
        var held = progress.GetCheckpoint("watermark", WatermarkCheckpoint.ItemKey("main", Key("first-sync")));
        Assert.True(held is null || !held.Parts.TryGetValue("hold", out var hold) || hold.AsText != "Loading", "the mapping is not held as loading");

        var drain = await rig.DrainRequestAsync(source, "first-sync", chain: "0197f0e0-0000-7000-8000-00000000d1f2");
        var applied = await rig.Executor.RunAsync(drain with
        {
            Task = new TaskRef(RunnerRig.Package, RunnerRig.Channel, ReplicationSetPackage.ProvisionTask),
            Inputs = new Dictionary<string, string> { ["replication"] = "first-sync", ["mapping"] = "main", ["action"] = ProvisioningActions.CreateTargetTable, ["steps"] = "", ["repo_dir"] = "repo" },
        });
        Assert.True(applied.End.State == TaskEndState.Succeeded, Describe(rig, applied));

        // the failed pass was this cron time's, so the planner's next own pass is at the next one; a person's Run now (run_all, what the Workspace's Runs tab sends) starts it at once
        var again = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "first-sync", chain: "0197f0e0-0000-7000-8000-00000000d1f3", runAll: true));
        Assert.True(again.End.State == TaskEndState.Succeeded, Describe(rig, again));
        Assert.True(5 == (await TargetFingerprintAsync(missing)).Count, Describe(rig, again));
        Assert.NotNull(rig.Watermark("main", Key("first-sync")));
    }

    [Fact]
    public async Task APersonsBulkLoadAsAsked_IsDividedByTheDrainAgainstTheSource_AndReloadsEveryRow()
    {
        // plan 33 SC22l: what the Sync API did (auto-segment a person's bulk load against the source) the drain does: the request names an automatic range of 3 buckets and no segment
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(9);
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", _watermarkKey, start);
        var requests = DrainRequestText.Serialize([new DrainRequest(nameof(RunKind.BulkLoad), "main", Id: "person-1", Segments: SegmentSerializer.SerializeMany([new AutoSegment("Id", 3)]))]);

        var result = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync", requests: requests));

        Assert.True(result.End.State == TaskEndState.Succeeded, Describe(rig, result));
        var loads = rig.Work.ListAll(rig.WorkOwner).Where(r => r.Kind == nameof(RunKind.BulkLoad)).ToList();
        Assert.True(loads.Count >= 2, $"the range was divided: {loads.Count} segment(s)");
        Assert.All(loads, r => Assert.Equal(DbDataKit.Scheduling.WorkItemStatus.Done, r.Status));
        Assert.Equal(9, (await TargetFingerprintAsync(_runnerTarget)).Count);
    }

    [Fact]
    public async Task AProvisioningReport_IsARunOutput_NotAWriteIntoTheView_AndNothingInTheViewChanges()
    {
        // plan 28c ED8 and ED9: the target table does not exist and the mapping has no cached target columns, so the pass creates the table and reports its columns; the definition is a read-only view
        var provisioned = $"Provisioned_{Guid.NewGuid():N}";
        await SaveReplicationAsync("provision-sync", provisioned, provision: true);
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(7);
        await ExecuteAsync(_admin, $"DROP TABLE IF EXISTS dbo.[{provisioned}];");

        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", Key("provision-sync"), start);
        var request = await rig.DrainRequestAsync(source, "provision-sync");
        var before = Snapshot(request.PackageDirectory!);

        var result = await rig.Executor.RunAsync(request);

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.Equal(7, (await TargetFingerprintAsync(provisioned)).Count);

        // no file of the view was written, created or removed (the view's modes forbid it for a user that is not root; this holds for root too)
        Assert.Equal(before, Snapshot(request.PackageDirectory!));
        Assert.DoesNotContain(before.Keys, k => k.Contains(".git", StringComparison.Ordinal) || k.EndsWith("secrets", StringComparison.Ordinal) || k.EndsWith(".gitignore", StringComparison.Ordinal));

        // the report is a step of the run: its result carries the columns the target was created with
        var steps = new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain"))).List(RunnerRig.Chain);
        var step = Assert.Single(steps, s => s.Name == "provisioned-columns");
        Assert.Equal(DbDataKit.State.StepState.Completed, step.State);
        var report = System.Text.Json.JsonSerializer.Deserialize<ProvisionedColumnsReport>(step.ResultJson!, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal(("provision-sync", "main"), (report.Replication, report.Mapping));
        Assert.Equal(["Id", "Name"], report.Columns.Select(c => c.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ADefinitionPackage_RunsOnTheRuntimePackage_FromTwoReadOnlyViews_AndWritesIntoNeither()
    {
        // plan 28c E06: the engine is the runtime package (files/bin of publish-runtime.sh, here the build output of the same project), the definition holds only config/ and libraries/
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(25);
        var runtimeSource = Directory.CreateTempSubdirectory("dbdatasync-runtime-package-").FullName;
        _directories.Add(runtimeSource);
        CopyDirectory(EngineBuildOutput(), Path.Combine(runtimeSource, "bin"));
        var source = await PackageSourceAsync(withEngine: false);
        Assert.False(Directory.Exists(Path.Combine(source, "engine")));
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", _watermarkKey, start);
        var request = await rig.DrainRequestAsync(source, "runner-sync", runtimeSource: runtimeSource);
        var definitionBefore = Snapshot(request.PackageDirectory!);
        var runtimeBefore = Snapshot(request.RuntimeDirectory!);

        var result = await rig.Executor.RunAsync(request);

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.Equal(25, (await TargetFingerprintAsync(_runnerTarget)).Count);
        Assert.Equal(definitionBefore, Snapshot(request.PackageDirectory!));
        Assert.Equal(runtimeBefore, Snapshot(request.RuntimeDirectory!));
    }

    // ---- plan 28c E11: the planner and the engine's loop on the runner

    private static readonly SchedulingConfig Live = new() { Mode = ScheduleMode.Continuous, FrequencySeconds = 1, IdleTimeoutSeconds = 3 };

    [Fact]
    public async Task AContinuousReplication_OnTheRunner_PlansClaimsRunsAndFinishes_LikeTheSupervisorPath_StaysUpBetweenPasses_AndEndsAtItsIdleTimeout()
    {
        await SaveReplicationAsync("old-live", _oldTarget, scheduling: Live);
        await SaveReplicationAsync("runner-live", _runnerTarget, scheduling: Live);
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(40);

        var (oldRun, oldWatermark, oldRows) = await DrainOnTheOldPathAsync(start, "old-live");
        Assert.Equal(40, oldRun.RowsWritten);

        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", Key("runner-live"), start);
        var drain = rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-live"));

        // the first cycle plans the mapping (never queued: due; the source's counter is ahead of its position, so the gate admits it), claims it, runs it and finishes it; the drain stays up
        await UntilAsync(() => rig.Work.ListAll(rig.WorkOwner).Count(r => r.Status == DbDataKit.Scheduling.WorkItemStatus.Done) == 1, "the first pass to be done", drain);
        Assert.False(drain.IsCompleted, "a continuous drain stays up between passes");

        // rows that arrive while it is up are read by the next due pass (one second later, through the gate: the counter has moved)
        await InsertRowsAsync(10, from: 41);
        var result = await drain;

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.True(result.Duration >= TimeSpan.FromSeconds(3), $"the drain ended after {result.Duration}, before the idle timeout of 3 s");
        Assert.Equal(50, (await TargetFingerprintAsync(_runnerTarget)).Count);
        var rows = rig.Work.ListAll(rig.WorkOwner);
        Assert.All(rows, r => Assert.Equal(DbDataKit.Scheduling.WorkItemStatus.Done, r.Status));
        Assert.True(rows.Count >= 2, $"{rows.Count} pass(es) were queued; the rows inserted while the drain was up need a second");
        // the first pass is the one the supervisor path queued and ran: same keys, lane and payload, same rows
        Assert.Equal(Shapes(oldRows).Single(), Shapes([rows[0]]).Single());
        var units = new DbDataKit.State.UnitStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain"))).List(RunnerRig.Chain).OrderBy(u => u.StartedAt).ToList();
        Assert.Equal(oldRun.RowsWritten, units[0].Counts["rows"]);
        Assert.Equal(rows.Count, units.Count);
        Assert.All(units, u => Assert.Equal("completed", u.State));
        Assert.Equal(oldRun.RowsWritten + 10, units.Sum(u => u.Counts["rows"]));
        Assert.NotEqual(oldWatermark, rig.Watermark("main", Key("runner-live"))!.Value.Position);

        // plan 28c E13: what the API shows of this drain is the run's own output. Each pass is a record (the row of Sync's run history: mapping, kind, rows, times, the drain it ran in), and the gate's checks of the source are steps
        // (what the lag of the mapping is measured against); both are read back as the runner's steps endpoint gives them, newest first, through the types the API reads them with.
        var steps = new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain")));
        var passes = steps.Recent(PassRecordText.StepName).Select(step => PassRecordText.TryParse(step.ResultJson) ?? throw new InvalidOperationException(step.ResultJson)).ToList();
        Assert.Equal(rows.Count, passes.Count);
        Assert.All(passes, p => Assert.Equal(("Succeeded", "Primary", "main", "runner-live", result.RunId), (p.Status, p.Kind, p.Mapping, p.Replication, p.DrainRunId)));
        Assert.All(passes, p => Assert.True(p.EndedAt >= p.StartedAt && p.StartedAt >= DateTimeOffset.UtcNow.AddMinutes(-5)));
        Assert.Equal(oldRun.RowsWritten + 10, passes.Sum(p => p.RowsWritten));
        Assert.Equal(passes.Select(p => p.RunId).Order(), rows.Select(r => r.RunId).Order());
        var checks = steps.Recent(ChangeCheckText.StepName).Select(step => ChangeCheckText.TryParse(step.ResultJson) ?? throw new InvalidOperationException(step.ResultJson)).SelectMany(b => b.Checks).ToList();
        Assert.NotEmpty(checks);
        Assert.All(checks, c => Assert.Equal(("src-conn", _databaseName), (c.Connection, c.Database)));
        Assert.Contains(checks, c => c.Value is { Length: > 0 });
    }

    /// <summary>A mapping of its own over a source table with Change Tracking and a target table, for a replication that has several; its position key and both table names.</summary>
    private async Task<(string Source, string Target, string Key, string Start)> AddMappingAsync(string replication, string mapping)
    {
        var source = $"Src_{mapping}_{Guid.NewGuid():N}";
        var target = $"Tgt_{mapping}_{Guid.NewGuid():N}";
        await ExecuteAsync(_admin, $"CREATE TABLE dbo.[{source}] (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(50) NOT NULL);");
        await ExecuteAsync(_admin, $"ALTER TABLE dbo.[{source}] ENABLE CHANGE_TRACKING;");
        var start = await CurrentVersionAsync();      // a table's history begins when its tracking was enabled: a position from before is not covered
        await CreateTargetAsync(target);
        var mappingConfig = new TableMappingConfig
        {
            Name = mapping,
            Sources = [new SourceTableSpec { ConnectionName = "src-conn", Schema = "dbo", Table = source }],
            Targets = [new TableSpec { ConnectionName = "tgt-conn", Schema = "dbo", Table = target }],
            ColumnMappings = [new ColumnMapping { SourceColumn = "Id", TargetColumn = "Id" }, new ColumnMapping { SourceColumn = "Name", TargetColumn = "Name" }],
            SourceColumns = await CachedColumnsAsync(source),
            TargetColumns = await CachedColumnsAsync(target),
        };
        _config.SaveTableMapping(replication, mappingConfig, Author);
        return (source, target, WatermarkKey.ForPair(new SourceTableRef { ConnectionName = "src-conn", Database = _databaseName, Schema = "dbo", Table = source }, new TableRef { ConnectionName = "tgt-conn", Database = _databaseName, Schema = "dbo", Table = target }, MsSqlDialect.Instance), start);
    }

    private Task InsertRowsIntoAsync(string table, int count) => ExecuteAsync(_admin, $"""
        INSERT INTO dbo.[{table}] (Id, Name)
        SELECT TOP ({count}) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)), CONCAT(N'row-', ROW_NUMBER() OVER (ORDER BY (SELECT NULL)))
        FROM sys.all_objects a CROSS JOIN sys.all_objects b CROSS JOIN sys.all_objects c;
        """);

    [Fact]
    public async Task ADrainTheRunnerCancels_FinishesTheItemsInFlight_ClaimsNothingMore_AndTheNextDrainRunsWhatWasLeft()
    {
        await SaveReplicationAsync("runner-multi", _runnerTarget);
        var start = await CurrentVersionAsync();
        var mappings = new List<(string Source, string Target, string Key, string Start)>();
        foreach (var name in new[] { "m1", "m2", "m3" })
        {
            var added = await AddMappingAsync("runner-multi", name);
            await InsertRowsIntoAsync(added.Source, 300_000);
            mappings.Add(added);
        }

        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", Key("runner-multi"), start);
        foreach (var (added, name) in mappings.Zip(new[] { "m1", "m2", "m3" })) rig.SeedWatermark(name, added.Key, added.Start);
        using var cts = new CancellationTokenSource();
        var drain = rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-multi", degreeOfParallelism: 2), cts.Token);

        // two passes are running (two slots); the runner is asked to stop now
        await UntilAsync(() => rig.Work.ListAll(rig.WorkOwner).Count(r => r.Status == DbDataKit.Scheduling.WorkItemStatus.Running) == 2, "two passes to be running", drain);
        await cts.CancelAsync();
        var stopped = await drain;

        output.WriteLine($"stopped: {stopped.End.State}, exit {stopped.ExitCode}, killed {stopped.KilledByExecutor}; {rig.LogText(stopped.RunId)}");
        Assert.NotEqual(TaskEndState.Succeeded, stopped.End.State);
        Assert.False(stopped.KilledByExecutor, "the passes in flight finish within the grace period; the process is not killed");
        var rows = rig.Work.ListAll(rig.WorkOwner);
        Assert.DoesNotContain(rows, r => r.Status is DbDataKit.Scheduling.WorkItemStatus.Claimed or DbDataKit.Scheduling.WorkItemStatus.Running);
        Assert.Equal(2, rows.Count(r => r.Status == DbDataKit.Scheduling.WorkItemStatus.Done));      // the two that were in flight ran to their end
        Assert.Equal(2, rows.Count(r => r.Status == DbDataKit.Scheduling.WorkItemStatus.Pending));   // and nothing more was claimed: the rest is waiting, not failed
        Assert.DoesNotContain(rows, r => r.Status == DbDataKit.Scheduling.WorkItemStatus.Failed);

        // nothing is due for the planner (the cron's next occurrence is minutes away), but the queue still holds the work: the next drain claims it
        var rest = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-multi", degreeOfParallelism: 2, chain: "0197f0e0-0000-7000-8000-00000000d0e6"));

        Assert.True(rest.End.State == TaskEndState.Succeeded && rest.ExitCode == 0, Describe(rig, rest));
        Assert.All(rig.Work.ListAll(rig.WorkOwner), r => Assert.Equal(DbDataKit.Scheduling.WorkItemStatus.Done, r.Status));
        foreach (var added in mappings)
            Assert.Equal(300_000, (await TargetFingerprintAsync(added.Target)).Count);
    }

    [Fact]
    public async Task ADrainStoppedAfterItsGracePeriod_GivesItsClaimBack_AndTheNextDrainFinishesThePass()
    {
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(1_000_000);
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", _watermarkKey, start);
        using var cts = new CancellationTokenSource();
        var drain = rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync", cancellationGrace: TimeSpan.FromSeconds(1)), cts.Token);

        await UntilAsync(() => rig.Work.ListAll(rig.WorkOwner).Any(r => r.Status == DbDataKit.Scheduling.WorkItemStatus.Running), "the pass to be running", drain);
        await cts.CancelAsync();
        var killed = await drain;

        // the pass did not end within the grace period of one second: the task ended the run itself and its process went (or the runner killed it), and the claim the process held went back with the run
        Assert.NotEqual(TaskEndState.Succeeded, killed.End.State);
        var held = Assert.Single(rig.Work.ListAll(rig.WorkOwner));
        Assert.Equal(DbDataKit.Scheduling.WorkItemStatus.Pending, held.Status);
        Assert.Equal(start, rig.Watermark("main", _watermarkKey)!.Value.Position);      // the position is still the one before the pass: its commit was never made

        var again = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync", chain: "0197f0e0-0000-7000-8000-00000000d0e7"));

        Assert.True(again.End.State == TaskEndState.Succeeded && again.ExitCode == 0, Describe(rig, again));
        Assert.Equal(DbDataKit.Scheduling.WorkItemStatus.Done, Assert.Single(rig.Work.ListAll(rig.WorkOwner)).Status);
        Assert.Equal(1_000_000, (await TargetFingerprintAsync(_runnerTarget)).Count);
    }

    [Fact]
    public async Task ABulkLoadItemInTheRunnersQueue_IsClaimedAndRunByTheDrain_AndTheSocketStaysUnderItsBound()
    {
        // plan 28c E03's bound with the unit of a bulk load: a full reload of a million rows is an item queued for the replication (what E12's reload request will do)
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(1_000_000);
        var now = await CurrentVersionAsync();
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", _watermarkKey, now);
        var full = new FullSegment();
        var shape = WorkQueueStore.Describe("runner-sync", RunKind.BulkLoad, "main", full.Describe(), SegmentSerializer.Serialize(full), WorkItemKinds.FromConfig);
        rig.Work.Enqueue(rig.WorkOwner, shape.Kind, shape.Subject, shape.Part, shape.Resource, shape.Lane, shape.Payload);

        var result = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, "runner-sync"));

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.Equal(1_000_000, (await TargetFingerprintAsync(_runnerTarget)).Count);
        var rows = rig.Work.ListAll(rig.WorkOwner);
        // the planner queued no scheduled pass: the cron fired, but the mapping's position is the source's counter (nothing was written since), so the gate left it out, as it does on the API's scheduler
        var bulk = Assert.Single(rows);
        Assert.Equal(("BulkLoad", DbDataKit.Scheduling.WorkItemStatus.Done), (bulk.Kind, bulk.Status));
        var traffic = Regex.Match(rig.LogText(result.RunId), @"runner socket traffic: sent (\d+) bytes, received (\d+) bytes");
        Assert.True(traffic.Success, "the engine did not report what crossed the socket. Log:\n" + rig.LogText(result.RunId));
        var bytes = long.Parse(traffic.Groups[1].Value, CultureInfo.InvariantCulture) + long.Parse(traffic.Groups[2].Value, CultureInfo.InvariantCulture);
        output.WriteLine($"{bytes} bytes crossed the runner's socket for a bulk load of 1,000,000 rows ({traffic.Value}); start {start}.");
        Assert.True(bytes < 1024 * 1024, $"{bytes} bytes crossed the runner's socket for a bulk load of 1,000,000 rows; the bound is 1 MiB.");
    }

    /// <summary>The drain's checkpoint <c>watermark</c> as the runner's endpoint gives it (<c>GET .../checkpoints/watermark</c>): one item per source table, the parts as text.</summary>
    private static IReadOnlyList<DbDataKit.Sync.Planning.CheckpointItem> RunnerWatermarks(RunnerRig rig)
    {
        var progress = new DbDataKit.State.ProgressStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain")));
        return [.. progress.ItemKeys("watermark").Select(key => new DbDataKit.Sync.Planning.CheckpointItem(key, progress.GetCheckpoint("watermark", key)!.Parts.ToDictionary(
            p => p.Key, p => p.Value.Value is DateTimeOffset at ? at.UtcDateTime.ToString("O") : Convert.ToString(p.Value.Value, CultureInfo.InvariantCulture)!)))];
    }

    /// <summary>
    /// Plan 28c E12c, 7.3: a rollback hands the position the drain advanced back to Sync's state, so the supervisor's worker reads on from there and delivers no row twice. The control is the same rollback without the copy: the worker
    /// starts from the position of the cutover and reads the 100 rows the drain delivered again. A merge writer makes that a no-op in the target and an append writer would duplicate them (Sync refuses an append writer for an
    /// incremental reader, so the duplicates cannot be shown in a target here; the re-delivery is what is asserted, by the rows the worker read).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARollback_CopiesThePositionBack_SoTheSupervisorsWorkerReadsOnAndDeliversNoRowTwice(bool copyBack)
    {
        var replication = copyBack ? "rollback-copied" : "rollback-control";
        var target = $"RbTgt_{Guid.NewGuid():N}";
        await CreateTargetAsync(target);
        await SaveReplicationAsync(replication, target);
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(100);
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", Key(replication), start);

        var onTheRunner = await rig.Executor.RunAsync(await rig.DrainRequestAsync(source, replication));
        Assert.True(onTheRunner.End.State == TaskEndState.Succeeded && onTheRunner.ExitCode == 0, Describe(rig, onTheRunner));
        Assert.Equal(100, (await TargetFingerprintAsync(target)).Count);
        var runnerPosition = rig.Watermark("main", Key(replication))!.Value.Position;
        Assert.NotEqual(start, runnerPosition);

        // Sync's own state holds the position of the cutover; the rollback copies what the runner holds (or, in the control, does not)
        var stateDirectory = Directory.CreateTempSubdirectory("dbdatasync-rollback-state-").FullName;
        _directories.Add(stateDirectory);
        var local = new StateDatabase(Path.Combine(stateDirectory, "state.db"));
        var watermarks = new ChangeWatermarkStore(local);
        watermarks.SetWatermark(replication, "main", Key(replication), start);
        watermarks.SetReadIntent(replication, "main", Key(replication), ReadIntent.Changes);
        if (copyBack)
        {
            var drivers = new DriverRegistry();
            drivers.Register(new MsSqlDriver());
            var copied = new DbDataKit.Sync.Planning.RunnerPositions(_config, watermarks, drivers).CopyBack(_config.LoadReplicationTask(replication), RunnerWatermarks(rig));
            Assert.Equal(1, copied);
            Assert.Equal(runnerPosition, watermarks.GetWatermark(replication, "main", Key(replication)));
        }

        // then the supervisor's worker, on Sync's own state, with changes that came after
        await InsertRowsAsync(50, from: 101);
        var (run, _, _) = await DrainOnTheOldPathAsync(null, replication, stateDirectory);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(150, (await TargetFingerprintAsync(target)).Count);          // the merge writer's target is right either way
        Assert.Equal(copyBack ? 50 : 150, run.RowsRead);                          // but only the copy reads on from where the drain stopped
    }

    /// <summary>The runner's pause, as the runner's own scheduler sets it: what a drain that is up reads (<c>WorkState.paused</c>).</summary>
    private static void PauseOnTheRunner(RunnerRig rig) =>
        new DbDataKit.Scheduling.ModuleJobPauseStore(rig.Database, "runner").Set(DbDataKit.Runner.TaskDeployments.SchedulerOwner(RunnerRig.Package, DbDataKit.Runner.TaskDeployments.KeyOfChannel(rig.Database, RunnerRig.Channel)), "drain", "test", DateTimeOffset.UtcNow);

    /// <summary>
    /// Plan 28c E12c: a continuous replication is really the runner's: its drain stays up between passes, takes a request of the API that comes while it is up (an item of kind <c>Request</c> in the task's queue, what the runner's
    /// work endpoint writes) and runs it, and ends on a pause, not on its own.
    /// </summary>
    [Fact]
    public async Task AContinuousDrainThatIsUp_TakesARequestOfTheApi_RunsIt_AndEndsOnlyWhenTheRunnerPausesIt()
    {
        var replication = "stays-up";
        await SaveReplicationAsync(replication, _runnerTarget, scheduling: new SchedulingConfig { Mode = ScheduleMode.Continuous, FrequencySeconds = 1, IdleTimeoutSeconds = 3600 });
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(20);
        var now = await CurrentVersionAsync();
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", Key(replication), now);
        var drain = rig.Executor.RunAsync(await rig.DrainRequestAsync(source, replication));

        // on purpose: a drain that stays up shows only as no end over several of its 1 s passes, which no event says
        await Task.Delay(TimeSpan.FromSeconds(8));
        Assert.False(drain.IsCompleted, "a continuous drain stays up between passes, however long it has nothing to do");

        // the API's request arrives while the drain is up: a reload of the mapping as one Full segment
        var full = new FullSegment();
        var request = new DbDataKit.Sync.State.DrainRequest(nameof(RunKind.BulkLoad), "main", full.Describe(), SegmentSerializer.Serialize(full), BatchId: "b-up", BatchSegments: 1, Id: "r-up");
        rig.Work.Enqueue(rig.WorkOwner, DbDataKit.Sync.State.DrainRequestText.ItemKind, "main", "r-up", "", "", DbDataKit.Sync.State.DrainRequestText.SerializeOne(request));
        await UntilAsync(() => rig.Work.ListAll(rig.WorkOwner).Any(r => r.Kind == nameof(RunKind.BulkLoad) && r.Status == DbDataKit.Scheduling.WorkItemStatus.Done), "the reload to be done", drain);
        Assert.Equal(20, (await TargetFingerprintAsync(_runnerTarget)).Count);
        Assert.Equal(DbDataKit.Scheduling.WorkItemStatus.Done, rig.Work.ListAll(rig.WorkOwner).Single(r => r.Kind == DbDataKit.Sync.State.DrainRequestText.ItemKind).Status);
        Assert.False(drain.IsCompleted, "the drain is still up after the request");

        PauseOnTheRunner(rig);
        var ended = await Task.WhenAny(drain, Task.Delay(TimeSpan.FromSeconds(60)));
        Assert.Same(drain, ended);
        var result = await drain;
        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, Describe(rig, result));
        Assert.Contains("is paused on the runner and its queue is empty", rig.LogText(result.RunId));
    }

    /// <summary>
    /// Plan 28c acceptance: a bulk load of 20 segments that is stopped after segment 12 resumes at 13 through the retry chain (attempt 2 of the same chain). The request is the API's (<c>requests</c> input): the retry reads it
    /// again, finds it applied by its id, and does not queue the 20 segments a second time.
    /// </summary>
    [Fact]
    public async Task ABulkLoadOfTwentySegments_StoppedAfterTwelve_ResumesAtThirteen_InTheNextAttemptOfTheChain_AndTheRequestIsNotAppliedTwice()
    {
        var replication = "runner-seg";
        await SaveReplicationAsync(replication, _runnerTarget);
        var start = await CurrentVersionAsync();
        await InsertRowsAsync(20_000);
        var now = await CurrentVersionAsync();
        var requests = Enumerable.Range(0, 20).Select(i =>
        {
            var segment = new RangeSegment("Id", (i * 1_000 + 1).ToString(CultureInfo.InvariantCulture), ((i + 1) * 1_000 + 1).ToString(CultureInfo.InvariantCulture));
            return new DbDataKit.Sync.State.DrainRequest(nameof(RunKind.BulkLoad), "main", segment.Describe(), SegmentSerializer.Serialize(segment), BatchId: "b20", BatchSegments: 20, Id: $"seg-{i:D2}");
        }).ToList();
        var inputs = DbDataKit.Sync.State.DrainRequestText.Serialize(requests);
        var source = await PackageSourceAsync();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, Logins());
        rig.SeedWatermark("main", Key(replication), now);
        var chain = "0197f0e0-0000-7000-8000-00000000e12c";
        var first = await rig.DrainRequestAsync(source, replication, chain: chain);
        first = first with { Inputs = new Dictionary<string, string>(first.Inputs) { ["requests"] = inputs } };
        using var cts = new CancellationTokenSource();
        var drain = rig.Executor.RunAsync(first, cts.Token);

        await UntilAsync(() => rig.Work.ListAll(rig.WorkOwner).Count(r => r.Kind == nameof(RunKind.BulkLoad) && r.Status == DbDataKit.Scheduling.WorkItemStatus.Done) >= 12, "twelve segments to be done", drain);
        await cts.CancelAsync();
        var stopped = await drain;
        Assert.NotEqual(TaskEndState.Succeeded, stopped.End.State);
        var done = rig.Work.ListAll(rig.WorkOwner).Count(r => r.Status == DbDataKit.Scheduling.WorkItemStatus.Done);
        output.WriteLine($"stopped with {done} of 20 segments done");
        Assert.InRange(done, 12, 19);
        Assert.Equal(20, rig.Work.ListAll(rig.WorkOwner).Count);

        // the retry: the next attempt of the chain, the same input
        var retry = await rig.DrainRequestAsync(source, replication, chain: chain);
        retry = retry with { Attempt = 2, Inputs = new Dictionary<string, string>(retry.Inputs) { ["requests"] = inputs } };
        var resumed = await rig.Executor.RunAsync(retry);

        Assert.True(resumed.End.State == TaskEndState.Succeeded && resumed.ExitCode == 0, Describe(rig, resumed));
        Assert.Equal(2, rig.Run(resumed.RunId).Attempt);
        var rows = rig.Work.ListAll(rig.WorkOwner);
        Assert.Equal(20, rows.Count);                                                    // not queued a second time
        Assert.All(rows, r => Assert.Equal(DbDataKit.Scheduling.WorkItemStatus.Done, r.Status));
        Assert.Equal(20_000, (await TargetFingerprintAsync(_runnerTarget)).Count);
        Assert.Contains("was applied already", rig.LogText(resumed.RunId));
        var progress = new DbDataKit.State.ProgressStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, "drain")));
        var batch = progress.GetCheckpoint("batch", "b20")!;
        Assert.Equal(20L, batch.Parts["succeeded"].AsInt);
        Assert.Equal(20_000L, batch.Parts["rows_written"].AsInt);
        Assert.Equal(20, progress.ItemKeys("requests").Count);
    }

    private static async Task UntilAsync(Func<bool> condition, string what, Task<TaskRunResult>? running = null)
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(3);
        while (!condition())
        {
            if (running is { IsCompleted: true }) throw new Xunit.Sdk.XunitException($"The run ended before {what}.");
            if (DateTimeOffset.UtcNow > deadline) throw new TimeoutException($"Timed out waiting for {what}.");
            await Task.Delay(100);
        }
    }
}
