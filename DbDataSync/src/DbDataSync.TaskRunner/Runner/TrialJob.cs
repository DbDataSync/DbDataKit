using System.Globalization;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Scripting;
using DbDataSync.State;
using Microsoft.Extensions.Logging;

namespace DbDataSync.TaskRunner.Runner;

/// <summary>What the set's <c>trial</c> is started with: the replication, the most rows written into each of its tables (text, as every input is), one mapping or every one, and where the definition is.</summary>
public sealed record TrialInput(string Replication = "", string Rows = "", string Mapping = "", string RepoDir = "repo");

/// <summary>What a trial did to one mapping.</summary>
public sealed record TrialMapping(string Mapping, string Status, long RowsRead, long RowsWritten, string? Summary);

/// <summary>The trial as the run records it: the replication, the limit it ran with and what each mapping got.</summary>
public sealed record TrialRecord(string Replication, int Rows, List<TrialMapping> Mappings);

/// <summary>The name, the limit and the inputs of the set's <c>trial</c>.</summary>
public static class TrialTasks
{
    /// <summary>The task's name; a replication may not take it.</summary>
    public const string Name = DbDataKit.Sync.Packaging.ReplicationSetPackage.TrialTask;

    /// <summary>The most rows a trial writes into one table.</summary>
    public const int MaxRows = 100_000;

    /// <summary>The <c>trial</c> task's inputs as the manifest declares them.</summary>
    public static IReadOnlyList<TaskInput> Inputs(string repoDir) =>
    [
        new("replication", DbDataKit.State.ProgressType.Text, Required: true, Description: "The replication to try"),
        new("rows", DbDataKit.State.ProgressType.Text, Required: true, Description: $"The most rows written into each table, 1 to {MaxRows}"),
        new("mapping", DbDataKit.State.ProgressType.Text, Default: "", Description: "One mapping of the replication; empty tries every mapping"),
        new("repo_dir", DbDataKit.State.ProgressType.Text, Default: repoDir, Description: "Where the definition is in the package"),
    ];
}

public static class TrialSteps
{
    /// <summary>The trial's own record: the limit it ran with and each mapping's rows.</summary>
    public static readonly ValueStep<TrialRecord, TrialRecord> Trial = Step.Value<TrialRecord, TrialRecord>("trial", r => r.Replication);

    /// <summary>Each pass, as a drain records it, so the screens read a trial's passes the way they read a drain's.</summary>
    public static readonly ValueStep<PassRecord, PassRecord> Pass = DrainSteps.Pass;

    /// <summary>The columns of a target the trial created, as a drain reports them.</summary>
    public static readonly ValueStep<ProvisionedColumnsReport, ProvisionedColumnsReport> ProvisionedColumns = DrainSteps.ProvisionedColumns;
}

/// <summary>
/// The set's manual task <c>trial</c> (Design: DbDataRunner/README.md#a-sync-trial-run): a replication run once, row-limited, into the connections its channel binds. It opens each connection the replication's
/// mappings use as the channel binds its slot (<see cref="ChannelConnections"/>), then runs one bulk-load pass of the whole table per mapping with the mapping's own reader, cache and writer, each stopping
/// once it has <c>rows</c> rows. It keeps no progress: no position, intent or hold is read or written, so a drain of the replication, in this channel or another, carries on from where it was.
/// </summary>
[RunnerTask(TrialTasks.Name)]
[RunnerDeclarations(typeof(DrainCounters), typeof(TrialSteps))]
public sealed class TrialJob : RunnerJob<TrialInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        if (!int.TryParse(Input.Rows.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var rows) || rows is < 1 or > TrialTasks.MaxRows)
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The input `rows` is a whole number from 1 to {TrialTasks.MaxRows}, not '{Input.Rows}'.");
        var replication = Input.Replication.Trim();
        if (replication.Length == 0) throw new TaskFailureException(TaskFailureKind.Permanent, "Name the replication to try: the input `replication`.");

        var (repoRoot, scratch) = PreviewTasks.Folders(Input.RepoDir);
        var configRoot = Path.Combine(repoRoot, "config");
        var (task, mappings, connections) = Plan(ConfigRepository.ReadOnly(configRoot, SecretStore.ForProviders()), replication, Input.Mapping.Trim());

        var (config, secrets) = await ChannelConnections.OpenAsync(configRoot, connections, (slot, token) => Slots.OpenAsync<ConnectionGrant>(slot, token), ct).ConfigureAwait(false);
        var engine = EngineComposition.Compose(config, repoRoot, new ScriptCacheDirectory(Path.Combine(scratch, "script-cache")));
        var state = new TrialRunnerState(Run.Log);
        var executor = new RunExecutor(config, engine.Drivers, secrets, engine.Libraries, repoRoot, state, new Outputs(this), engine.Scripts, Path.Combine(scratch, "state.db"), Run.KeepFailure, rowLimit: rows);

        Status($"{TrialTasks.Name} {task.Name}: at most {rows} row(s) per table");
        Run.Log.LogInformation("A trial of '{Replication}': at most {Rows} row(s) into each table of {Mappings}, through the connections this channel binds. It keeps no position.", task.Name, rows, string.Join(", ", mappings));
        var record = new TrialRecord(task.Name, rows, []);
        foreach (var mapping in mappings)
        {
            var item = new WorkItem(record.Mappings.Count + 1, task.Name, RunKind.BulkLoad, mapping, new FullSegment().Describe(), SegmentSerializer.Serialize(new FullSegment()), Guid.NewGuid(), WorkItemStatus.Claimed, WorkItemKinds.FromConfig);
            var startedAt = DateTimeOffset.UtcNow;
            await executor.RunPlannedItemAsync(item, ct).ConfigureAwait(false);
            var outcome = state.TakeOutcome(item.RunId)
                ?? throw new TaskFailureException(TaskFailureKind.Permanent, $"The trial of '{mapping}' ended without saying how.", mapping);
            Count(DrainCounters.RowsRead, outcome.RowsRead);
            Count(DrainCounters.Rows, outcome.RowsWritten);
            var pass = new PassRecord(item.RunId, Run.Id, task.Name, item.RunKind.ToString(), mapping, item.SegmentLabel, outcome.Status.ToString(), startedAt, DateTimeOffset.UtcNow,
                outcome.RowsRead, outcome.RowsWritten, outcome.Summary, outcome.FailureKind, outcome.Detail, null, outcome.Timing);
            await Step(TrialSteps.Pass, pass).Repeatable().RunAsync(_ => Task.FromResult(pass), ct).ConfigureAwait(false);
            record.Mappings.Add(new TrialMapping(mapping, outcome.Status.ToString(), outcome.RowsRead, outcome.RowsWritten, outcome.Summary));
        }

        await Step(TrialSteps.Trial, record).Repeatable().RunAsync(_ => Task.FromResult(record), ct).ConfigureAwait(false);
        var failed = record.Mappings.Where(m => m.Status != nameof(RunStatus.Succeeded)).ToList();
        if (failed.Count > 0)
            throw new TaskFailureException(TaskFailureKind.Permanent,
                $"The trial of '{task.Name}' did not finish {string.Join(", ", failed.Select(f => $"'{f.Mapping}' ({f.Status}: {f.Summary})"))}.", failed[0].Mapping);
    }

    /// <summary>The replication, the mappings to try (one, or every mapping in name order) and the connections they read and write; a name that is not in the version fails the run, naming it.</summary>
    internal static (ReplicationTaskConfig Task, IReadOnlyList<string> Mappings, IReadOnlyList<string> Connections) Plan(ConfigRepository definition, string replication, string mapping)
    {
        ReplicationTaskConfig task;
        try { task = definition.LoadReplicationTask(replication); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The published version has no replication '{replication}'.", replication, ex);
        }

        var all = definition.ListTableMappings(task.Name);
        IReadOnlyList<string> mappings = mapping.Length == 0 ? [.. all.Order(StringComparer.Ordinal)]
            : all.Contains(mapping, StringComparer.Ordinal) ? [mapping]
            : throw new TaskFailureException(TaskFailureKind.Permanent, $"The replication '{task.Name}' has no mapping '{mapping}' in the published version.", mapping);
        if (mappings.Count == 0) throw new TaskFailureException(TaskFailureKind.Permanent, $"The replication '{task.Name}' has no table mapping to try.", task.Name);

        var connections = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in mappings)
        {
            var loaded = definition.LoadTableMapping(task.Name, name);
            foreach (var source in loaded.Sources) connections.Add(EndpointResolution.ResolveSource(task, source).ConnectionName);
            foreach (var target in loaded.Targets) connections.Add(EndpointResolution.ResolveTarget(task, target).ConnectionName);
        }

        return (task, mappings, [.. connections]);
    }

    /// <summary>The columns of a target a pass created are a step of the run, as a drain records them; the definition is not touched.</summary>
    private sealed class Outputs(TrialJob job) : IRunnerConfig
    {
        public void ReportProvisionedTargetColumns(string replicationName, string mappingName, IReadOnlyList<CachedColumn> columns)
        {
            var report = new ProvisionedColumnsReport(replicationName, mappingName, [.. columns]);
            job.Step(TrialSteps.ProvisionedColumns, report).Repeatable().RunAsync(_ => Task.FromResult(report), CancellationToken.None).GetAwaiter().GetResult();
        }
    }
}

/// <summary>
/// <see cref="IRunnerState"/> for a trial's passes, which the job hands the executor one at a time: no queue, no lock but the pass's own, and no position. A bulk-load pass never reads or writes a position; a call that
/// would (a request to move one, a request for more work) throws <see cref="InvalidOperationException"/> naming it, so a trial can never move a position by a path that was not meant for it.
/// </summary>
internal sealed class TrialRunnerState(ILogger log) : IRunnerState
{
    private readonly Dictionary<Guid, PassOutcome> _outcomes = [];

    /// <summary>The outcome the pass with this run id reported, once; null when it reported none.</summary>
    public PassOutcome? TakeOutcome(Guid runId)
    {
        lock (_outcomes) return _outcomes.Remove(runId, out var outcome) ? outcome : null;
    }

    private static InvalidOperationException Refused(string member) =>
        new($"IRunnerState.{member} was called during a trial, which runs one bulk-load pass per mapping and keeps no position or queue.");

    public void UpsertTask(string taskName, bool enabled)
    {
    }

    public bool HasOutstandingWork(string taskName, RunLane lane) => throw Refused(nameof(HasOutstandingWork));

    /// <summary>The run's own token stops a trial; there is no per-pass cancel.</summary>
    public bool IsCancelRequested(Guid runId) => false;

    public WorkItem? TryClaimNext(string taskName, string workerId, RunLane lane) => throw Refused(nameof(TryClaimNext));

    public bool TryAcquireLock(string taskName, RunKind runKind, string mappingName, Guid runId) => true;

    public string? GetWatermark(string taskName, string mappingName, string sourceTable) => throw Refused(nameof(GetWatermark));

    public MappingReadState? GetReadState(string taskName, string mappingName, string sourceTable) => throw Refused(nameof(GetReadState));

    public void BeginRun(Guid runId, int? pid)
    {
    }

    public void SetRunSegment(Guid runId, string label) => log.LogInformation("Pass {RunId} reads segment {Segment}.", runId, label);

    public void RequestInitialLoad(string taskName, string mappingName, string sourceTable, string capturedPosition, DateTimeOffset? capturedPositionTimeUtc) => throw Refused(nameof(RequestInitialLoad));

    public string? RequestSegmentedLoad(string taskName, string mappingName, string segmentsJson) => throw Refused(nameof(RequestSegmentedLoad));

    public void MarkRunning(long workItemId)
    {
    }

    public void MarkDone(long workItemId)
    {
    }

    public void MarkFailed(long workItemId)
    {
    }

    public void ReleaseClaim(long workItemId)
    {
    }

    public void ReleaseLock(string taskName, RunKind runKind, string mappingName)
    {
    }

    public void CompleteRun(
        Guid runId, RunStatus status, long rowsRead, long rowsWritten, string? errorSummary,
        string? failureKind = null, RunTiming? timing = null, string? previousWatermark = null, string? newWatermark = null, string? errorDetail = null)
    {
        lock (_outcomes) _outcomes[runId] = new PassOutcome(runId, status, rowsRead, rowsWritten, errorSummary, failureKind, errorDetail, timing);
    }

    public void SetWatermark(string taskName, string mappingName, string sourceTable, string watermark, DateTimeOffset? watermarkTimeUtc = null) => throw Refused(nameof(SetWatermark));

    public void SetReadIntent(string taskName, string mappingName, string sourceTable, ReadIntent intent) => throw Refused(nameof(SetReadIntent));

    public void SetReadHold(string taskName, string mappingName, string sourceTable, ReadHold hold) => throw Refused(nameof(SetReadHold));

    public void RecordVerificationResult(VerificationResultRecord result) => throw Refused(nameof(RecordVerificationResult));

    public void Log(Guid runId, LogSeverity level, string message) => log.Log(ProtocolRunnerState.LevelOf(level), "{Message}", message);

    public void Flush()
    {
    }
}
