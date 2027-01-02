using System.Text.Json;
using DbDataKit.Jobs.Api;
using DbDataKit.Build.Execution;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Runner;
using DbDataKit.Jobs;
using DbDataKit.Tracking.Build;
using DbDataKit.Build.Commands;
using DbDataKit.Build.Commands.Runner;

namespace DbDataKit.Build.Runner;

/// <summary>What a refresh task is started with: the connection and the plan (the manifest's inputs `connection` and `plan`, with the plan's default `default`).</summary>
public sealed record RefreshInput(string Connection, string Plan = "default");

public static class RefreshUnits
{
    /// <summary>One unit per load of the plan, keyed `model.load`.</summary>
    public static readonly Unit<LoadResult> Load = Unit.Of<LoadResult>("load", l => l.Name);
}

public static class RefreshCounters
{
    public static readonly Counter Rows = new("rows");
}

/// <summary>
/// One load of a refresh as the command's JSON document reports it (`data.results`), or a mapping run before the loads (<paramref name="Mapping"/>, then named by the mapping). <paramref name="Reason"/> is the reason after
/// the state (`upstream failed`, `busy`), when the load did not end `done`.
/// </summary>
public sealed record LoadResult(string Name, string State, string? Detail, long Rows, string? Mapping = null, string? Reason = null)
{
    /// <summary>Why a load that is not `done` or `failed` did not run, as its unit records it: the reason and the detail (`upstream failed: the run of the mapping ... failed`).</summary>
    public string SkipReason => string.Join(": ", new[] { Reason ?? (State == "skipped" ? null : State), Detail }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } said ? said : State;
}

/// <summary>
/// One refresh plan as a runner task: runs `connection refresh &lt;connection&gt; &lt;plan&gt;` in this process with the command's own class (<see cref="BuildCall.Refresh"/>), so the rows written to the target
/// and the tracking rows are exactly what the same command gives, and maps the command's document onto the run's end: no failed load is `Succeeded`, some failed loads with others done (`on_failure: continue`) is `CompletedWithFailures`,
/// and a refused or failed plan is `Failed` with the diagnostic code or the load named. The logins come from `DBDATAKIT_BUILD_&lt;CONNECTION&gt;_&lt;READ|WRITE&gt;` in the environment, as for the command.
/// </summary>
[RunnerTask("refresh")]
public sealed class RefreshJob : RunnerJob<RefreshInput, NoProgress, NoSlots>
{
    /// <summary>Where the project (the published `rendered/` and `dbdatabuild.yml`) is: the runner's read-only view of the package.</summary>
    public const string PackageDirectoryVariable = DbDataKit.Runner.Protocol.RunnerProtocolNames.PackageDirectoryVariable;

    protected override async Task RunAsync(CancellationToken ct)
    {
        var project = Environment.GetEnvironmentVariable(PackageDirectoryVariable);
        if (string.IsNullOrWhiteSpace(project) || !Directory.Exists(project))
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The package directory ({PackageDirectoryVariable}) is not set or does not exist; a refresh task runs from the project the package holds.");

        var actor = $"runner {Run.Package}/{Run.Channel}";
        // the view of the package is read-only: what the command writes beside the project (its statement log) goes to the run's scratch directory
        var scratch = Environment.GetEnvironmentVariable(DbDataKit.Runner.Protocol.RunnerProtocolNames.ScratchVariable);
        string? Env(string name) =>
            name == Actor.Variable ? actor
            : name == InitCommand.StatementLogVariable && !string.IsNullOrEmpty(scratch) ? Path.Combine(scratch, "statement-log")
            : Environment.GetEnvironmentVariable(name);
        try
        {
            await RefreshAsync(project, Env, ct).ConfigureAwait(false);
        }
        finally
        {
            await CopyTrackingAsync(project, Env, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The follower step after a refresh: the tracking rows the refresh wrote are copied into the runner's state. Never fails the run, and never takes longer than a minute.</summary>
    private async Task CopyTrackingAsync(string project, Func<string, string?> env, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(1));
            foreach (var line in await RunnerTrackingCopy.CopyAsync(Tracking, project, Input.Connection, env, TimeSpan.FromSeconds(50), limit.Token).ConfigureAwait(false)) Console.Out.WriteLine("tracking " + line);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // a copy that could not be made is the next run's, or the catch-up task's, to make
        }
    }

    private async Task RefreshAsync(string project, Func<string, string?> Env, CancellationToken ct)
    {
        var call = BuildCall.Refresh(Input.Connection, Input.Plan, project);
        Status($"refresh {Input.Connection} {Input.Plan}");
        // a project whose tracking is state-first writes each record to the runner's state, through the protocol, before it writes the target
        using var journalState = TrackingJournalSource.Use(new RemoteBuildTrackingSink(Tracking));
        // the checks of the models that loaded are evaluated after the loads, in this process, and recorded in the Runner's quality module under this run
        using var qualityResults = ModelQuality.UseRunner(Quality);
        // the replication mappings the loads read run before them, each as a run of its Sync package's task in this channel, which this run waits for
        using var mappingRuns = DbDataKit.Build.Apply.MappingRuns.Use(RunMappingAsync);
        var invoked = await Task.Run(() => Invoke(call, Env, Run, slots: Slots), ct).ConfigureAwait(false);
        var (exit, document) = (invoked.Exit, invoked.Document);
        using var _ = document;

        var data = document.RootElement.TryGetProperty("data", out var d) ? d : default;
        if (exit == CommandExit.Busy) throw new TaskFailureException(TaskFailureKind.Temporary, $"Another refresh of `{Input.Connection}` holds the lock ({Describe(document)}).");

        var results = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array ? Results(r) : null;
        if (results is null) throw FailureOf(exit, document);

        long rows = 0;
        foreach (var l in results) if (l.State == "done") rows += l.Rows;
        Count(RefreshCounters.Rows, rows);
        ReportLineage(project, Env, document);
        await ForEachAsync(RefreshUnits.Load, results, parallelism: 1, (load, _) =>
        {
            if (load.State == "failed")
                throw new TaskFailureException(TaskFailureKind.Permanent, $"{(load.Mapping is null ? "The load" : "The run of the mapping")} `{load.Mapping ?? load.Name}` failed{(string.IsNullOrEmpty(load.Detail) ? "" : ": " + load.Detail)}", load.Name);
            // a load the refresh did not run (its upstream failed, another refresh held it, the plan stopped) is recorded skipped with its reason, never completed, so a retry of the run loads it
            if (load.State is "skipped" or "not run") throw new UnitSkippedException(load.SkipReason);
            return Task.CompletedTask;
        }, ct).ConfigureAwait(false);

        var outcome = data.TryGetProperty("outcome", out var o) ? o.GetString() : null;
        if (outcome is "failed" or "stopped" || (exit != CommandExit.Ok && !results.Any(l => l.State == "failed")))
        {
            var first = results.FirstOrDefault(l => l.State == "failed");
            throw new TaskFailureException(TaskFailureKind.Permanent, first is null ? $"The refresh ended {outcome ?? "with exit code " + exit}: {Describe(document)}" : $"The load `{first.Name}` failed and no load of the plan finished", first?.Name);
        }
    }

    /// <summary>
    /// Runs one mapping the refresh's loads read: the task named after its replication, in the Sync package, with <c>run_all</c> and the mapping (<see cref="DbDataKit.Build.Models.ReplicationStarts.Inputs"/>), in this run's channel.
    /// The Runner checks the start against this package's record of the mappings its models read, waits behind a run of the task that is already going, and answers when the started run has ended. A refusal is the end's words.
    /// Design: DbDataBuild/DESIGN.md#107-mapping-runs-in-a-refresh
    /// </summary>
    private async Task<DbDataKit.Build.Apply.MappingRunEnd> RunMappingAsync(DbDataKit.Build.Planning.RefreshReplication mapping, CancellationToken ct)
    {
        var target = $"{mapping.Package}/{Run.Channel}/{mapping.Replication}";
        Console.Out.WriteLine($"mapping {mapping.Reference}: starting {target} for the mapping `{mapping.Mapping}`");
        StartedRun ended;
        try { ended = await Run.StartTaskAsync(mapping.Package, mapping.Replication, DbDataKit.Build.Models.ReplicationStarts.Inputs([mapping.Mapping]), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is DbDataKit.Jobs.RunnerProtocolException or InvalidOperationException)
        {
            // recovery: the Runner refused the start (the package is not served, the record does not allow it, this Runner starts no task) and its sentence is the step's failure, so the readers' skip names it
            return new DbDataKit.Build.Apply.MappingRunEnd(false, ex.Message);
        }
        var said = $"run {ended.RunId:D} of {target} ended {ended.Outcome}";
        return new DbDataKit.Build.Apply.MappingRunEnd(ended.Succeeded, ended.Succeeded || string.IsNullOrEmpty(ended.Failure) ? said : $"{said}: {ended.Failure}");
    }

    /// <summary>
    /// The loads that finished, as the run's lineage: the Runner keeps the tables and its <c>RunnerDataChanges</c> tells the Gateway groups it is linked with that they changed, under the names lineage gives them
    /// (<see cref="BuildLineage.LoadedDatasets"/>). A dry run and a refresh that loaded nothing report nothing; a failure to name them is a line of the log,
    /// never a failure of the run.
    /// </summary>
    private void ReportLineage(string project, Func<string, string?> env, JsonDocument document)
    {
        try
        {
            var loaded = RefreshOutput.LoadedModels(document.RootElement.GetRawText());
            if (loaded.Count == 0) return;
            var datasets = BuildLineage.LoadedDatasets(ProjectContext.Load(project).Config, env, loaded);
            if (datasets.Count > 0) Run.Lineage([], datasets);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"The tables the refresh loaded could not be reported as the run's lineage ({ex.GetType().Name}).");
        }
    }

    /// <summary>
    /// Runs the command in this process and keeps its JSON document; what it said is printed to the run's log as it would be on a terminal. A failure the command's guard catches is kept
    /// with <paramref name="run"/> (for an administrator of the Runner), and its id is <c>Failure</c>; null when nothing was kept. <paramref name="slots"/> opens the connections of the sources behind the ODBC proxy.
    /// </summary>
    internal static (int Exit, JsonDocument Document, string? Failure) Invoke(BuildCall call, Func<string, string?> env, DbDataKit.Jobs.Api.IRun? run = null, bool keepMessages = true, Slots? slots = null)
    {
        string? failure = null;
        CommandGuard.FailureKeeper.Value = run is null ? null : (ex, where) => failure = run.KeepFailure(ex, where).Id;
        int exit;
        string output, error;
        // a source behind the ODBC proxy is read through the connection the Runner opens for its slot
        using var proxy = slots is null ? null : ProxySources.Use((slot, token) => slots.OpenAsync<IDatabaseConnection>(slot, token));
        try { (exit, output, error) = call.Run(env); }
        finally { CommandGuard.FailureKeeper.Value = null; }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(output);
        }
        catch (JsonException)
        {
            // a command that failed before it wrote its document (the guard writes text); keep what it said
            document = JsonDocument.Parse(JsonSerializer.Serialize(new { exit_code = exit, messages = output.Split('\n', StringSplitOptions.RemoveEmptyEntries), errors = error.Split('\n', StringSplitOptions.RemoveEmptyEntries) }));
        }

        // messages of a command that answers rows can repeat values, so they are not written to the run's log
        if (keepMessages) foreach (var line in Lines(document, "messages")) Console.Out.WriteLine(line);
        foreach (var line in Lines(document, "errors")) Console.Error.WriteLine(line);
        return (exit, document, failure);
    }

    internal static IEnumerable<string> Lines(JsonDocument document, string name) => CommandDocument.Lines(document, name);

    private static List<LoadResult> Results(JsonElement results) => results.EnumerateArray().Select(e =>
    {
        string Text(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        var model = Text("model");
        var load = Text("member") is { Length: > 0 } member ? member : Text("load");
        var mapping = Text("mapping") is { Length: > 0 } reference ? reference : null;
        return new LoadResult(mapping is null ? model + "." + load : DbDataKit.Build.Apply.MappingRuns.LoadName + " " + mapping, Text("state"), Text("detail") is { Length: > 0 } detail ? detail : null,
            e.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Number ? rows.GetInt64() : 0, mapping, Text("reason") is { Length: > 0 } reason ? reason : null);
    }).ToList();

    internal static string Describe(JsonDocument document) => CommandDocument.Describe(document);

    /// <summary>A command that ran no loads: refused (usage or findings, with the diagnostic named) or failed (the database or the tool).</summary>
    private TaskFailureException FailureOf(int exit, JsonDocument document)
    {
        var said = Describe(document);
        // a command that printed no diagnostic (usage errors print text) says what it printed
        if (said.Length == 0) said = string.Join(" ", Lines(document, "messages").Concat(Lines(document, "errors")).Take(5));
        var temporary = said.Contains("DDB-242", StringComparison.Ordinal);   // the database refused or lost a command: the connection may be back
        return new TaskFailureException(temporary ? TaskFailureKind.Temporary : TaskFailureKind.Permanent, $"`connection refresh {Input.Connection} {Input.Plan}` ended with exit code {exit} and ran no load. {said}".TrimEnd());
    }
}

/// <summary>What the catch-up task is started with: one connection, or every connection of the project that is tracked and whose read login the run holds (the default, empty).</summary>
public sealed record CatchUpInput(string Connection = "");

/// <summary>
/// The follower on its own: copies the tracking tables of the project's connections into the runner's <c>build_tracking</c> module, so a copy that was down catches up without a refresh, and a project whose
/// refreshes are run by another tool still has its tracking in the runner's state. Reads each target with the read login the run holds; writes only through the runner protocol; never fails because a target or the copy is down
/// (it says so in its log), only because the project is not there.
/// </summary>
[RunnerTask(TaskName)]
public sealed class CatchUpJob : RunnerJob<CatchUpInput, NoProgress, NoSlots>
{
    public const string TaskName = RunnerProject.CatchUpTask;

    protected override async Task RunAsync(CancellationToken ct)
    {
        var project = Environment.GetEnvironmentVariable(RefreshJob.PackageDirectoryVariable);
        if (string.IsNullOrWhiteSpace(project) || !Directory.Exists(project))
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The package directory ({RefreshJob.PackageDirectoryVariable}) is not set or does not exist; the catch-up task runs from the project the package holds.");
        Status("catch up the tracking copy");
        foreach (var line in await RunnerTrackingCopy.CopyAsync(Tracking, project, Input.Connection, Environment.GetEnvironmentVariable, TimeSpan.FromMinutes(4), ct).ConfigureAwait(false))
            Console.Out.WriteLine("tracking " + line);
    }
}

/// <summary>What the document of <c>connection refresh</c> says it loaded.</summary>
internal static class RefreshOutput
{
    /// <summary>The datasets a refresh changed, from the document <c>connection refresh --format json</c> printed (<paramref name="output"/>); empty for anything else.</summary>
    internal static IReadOnlyList<(string Connection, string Model)> LoadedModels(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return [];
        System.Text.Json.Nodes.JsonObject? data;
        try { data = (System.Text.Json.Nodes.JsonNode.Parse(output) as System.Text.Json.Nodes.JsonObject)?["data"] as System.Text.Json.Nodes.JsonObject; }
        catch (System.Text.Json.JsonException) { return []; }
        if (data is null || data["dry_run"] is System.Text.Json.Nodes.JsonValue { } dry && dry.TryGetValue<bool>(out var isDry) && isDry) return [];
        if (data["connection"] is not System.Text.Json.Nodes.JsonValue c || !c.TryGetValue<string>(out var connection) || connection.Length == 0 || data["results"] is not System.Text.Json.Nodes.JsonArray results) return [];
        var loaded = new List<(string, string)>();
        foreach (var result in results.OfType<System.Text.Json.Nodes.JsonObject>())
            // a mapping run is left out: the Sync package's run reports the table it wrote
            if (result["mapping"] is not System.Text.Json.Nodes.JsonValue && result["state"] is System.Text.Json.Nodes.JsonValue s && s.TryGetValue<string>(out var state) && state == "done" && result["model"] is System.Text.Json.Nodes.JsonValue m && m.TryGetValue<string>(out var model) && model.Length > 0)
                loaded.Add((connection, model));
        return loaded;
    }
}
