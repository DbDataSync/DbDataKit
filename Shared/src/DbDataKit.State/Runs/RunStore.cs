using System.Data.Common;
using System.Text;
using DbDataKit.Monitoring;

namespace DbDataKit.State;

/// <summary>
/// The <c>runs</c> module (plan 29 section 3.4): the one run model of the suite (<see cref="RunRecord"/>: job, start, end, outcome, rows, the item that failed, the failure classified)
/// and each run's log, for every service of an install in one place, so the console reads a Build run and a Sync run with one query. Build's tracking tables stay on its target and
/// are read into this later (plan 29 section 4a); this holds what a service keeps for itself. History: removed after the retention age (30 days).
/// </summary>
public static class RunsModule
{
    public const string Name = "runs";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Install,
        [
            """
            -- One run of a job. service is the service that ran it; job_id is what it schedules (a replication, a refresh plan). outcome is Running until the run ends.
            -- failure_kind and failure_message classify a failure and never hold a secret. rows_moved is set when the product counts.
            CREATE TABLE {table:run} (
                id               {{uuid}} PRIMARY KEY,
                service          {{key}} NOT NULL,
                job_id           {{key}} NOT NULL,
                started_at       {{time}} NOT NULL,
                finished_at      {{time}} NULL,
                outcome          {{key}} NOT NULL,
                rows_moved       {{int}} NULL,
                failed_item      {{text}} NULL,
                failure_kind     {{key}} NULL,
                failure_message  {{text}} NULL
            );
            CREATE INDEX {index:run_by_job} ON {table:run}(service, job_id, started_at);
            CREATE INDEX {index:run_by_outcome} ON {table:run}(outcome, started_at);

            -- What a run said while it ran, in order; read in pages by id.
            CREATE TABLE {table:run_log} (
                {{identity:id}},
                run_id     {{uuid}} NOT NULL,
                logged_at  {{time}} NOT NULL,
                level      {{key}} NOT NULL,
                item       {{text}} NULL,
                message    {{text}} NOT NULL
            );
            CREATE INDEX {index:run_log_by_run} ON {table:run_log}(run_id, id);
            """,
            """
            -- What the runner (plan 28) records about a run: the package, the version of it that ran, the channel it ran on and which attempt this was (1 is the first). Null for a run of a product
            -- that has no packages, and for every run written before this migration.
            ALTER TABLE {table:run} {{addcolumn}} package {{key}} NULL;
            ALTER TABLE {table:run} {{addcolumn}} package_version {{key}} NULL;
            ALTER TABLE {table:run} {{addcolumn}} channel {{key}} NULL;
            ALTER TABLE {table:run} {{addcolumn}} attempt {{int}} NULL;
            CREATE INDEX {index:run_by_package} ON {table:run}(package, channel, started_at);
            """,
            """
            -- Names a log line that came from a journal as '<run>:<sequence>' (a runner's or a worker's state journal, replayed after a crash). A line with a source key is written once: the second write of the
            -- same key is ignored, so replaying a journal twice is harmless. Null for a line logged live, and null counts as different from null in the index, so two identical live lines are two lines.
            ALTER TABLE {table:run_log} {{addcolumn}} source_key {{key}} NULL;
            CREATE UNIQUE INDEX {index:run_log_by_source} ON {table:run_log}(source_key) WHERE source_key IS NOT NULL;
            """,
            """
            -- How a runner ran a run of a package: suite (code the suite ships), sandboxed (author code in the sandbox launcher's container) or unsandboxed (author code in a process of its own, because an
            -- administrator allowed the version or because no sandbox answered and sandbox.missing is allow); isolation_note says who allowed it and when, or why. Null for a run of a product that has no
            -- packages, and for every run written before this migration.
            ALTER TABLE {table:run} {{addcolumn}} isolation {{key}} NULL;
            ALTER TABLE {table:run} {{addcolumn}} isolation_note {{text}} NULL;
            """,
            """
            -- The detail of a run's failures, which only an administrator of the service reads: the exceptions, their stacks and a database's own message, redacted, as the JSON document of a
            -- failure's detail. id is the failure's id, which the run's failure (failure_id), a step's or a unit's error and a preflight's finding name. A run keeps at most a few of them.
            ALTER TABLE {table:run} {{addcolumn}} failure_id {{key}} NULL;
            CREATE TABLE {table:run_failure} (
                id       {{key}} PRIMARY KEY,
                run_id   {{uuid}} NOT NULL,
                kept_at  {{time}} NOT NULL,
                detail   {{text}} NOT NULL
            );
            CREATE INDEX {index:run_failure_by_run} ON {table:run_failure}(run_id, kept_at);
            """,
            """
            -- The run that started this one (a runner's run that started a task of another package and waited for it), which the run history names; null for a run a schedule, a trigger or a person started.
            ALTER TABLE {table:run} {{addcolumn}} parent_run_id {{uuid}} NULL;
            """,
            """
            -- The deployment a runner's run ran in and its task: the key a Runner keeps a task's records under (a named deployment's name, or channel:<channel id> for a channel's
            -- implicit deployment), so the runs of a task stay together when its channel is renamed and two deployments in one channel keep their own. channel stays the channel's
            -- name when the run ran, as the run history shows it. Null for a run of a product that has no packages, and for every run written before this migration: those runs
            -- stay in the service's list and belong to no deployment's history.
            ALTER TABLE {table:run} {{addcolumn}} deployment {{key}} NULL;
            ALTER TABLE {table:run} {{addcolumn}} task {{key}} NULL;
            CREATE INDEX {index:run_by_deployment} ON {table:run}(package, deployment, task, started_at);
            """,
        ],
        retention:
        [
            // a run and its log go together; a log line also goes on its own age, for a run that is still going after the age
            new RetentionRule("run", "started_at", Children: [new RetentionChild("run_log", "run_id"), new RetentionChild("run_failure", "run_id")]),
            new RetentionRule("run_log", "logged_at"),
            new RetentionRule("run_failure", "kept_at"),
        ]);
}

/// <summary>A run as stored: which service ran it, and the run itself.</summary>
/// <param name="Package">The package a runner ran, or null for a run that had none.</param>
/// <param name="PackageVersion">The version of the package that ran.</param>
/// <param name="Channel">The name of the channel it ran on, when it ran.</param>
/// <param name="Attempt">Which attempt of the work item this run was (1 is the first), or null when not recorded.</param>
/// <param name="Isolation">How a runner ran it (<see cref="RunIsolation"/>), or null when not recorded.</param>
/// <param name="IsolationNote">Who allowed an unsandboxed run and when, or why it ran unsandboxed.</param>
/// <param name="ParentRunId">The run that started this one, or null for a run a schedule, a trigger or a person started.</param>
/// <param name="Deployment">The key of the deployment it ran in (a named deployment's name, or <c>channel:&lt;channel id&gt;</c> for a channel's implicit deployment), or null for a run that had none.</param>
/// <param name="Task">The task of the package it ran, or null for a run that had none.</param>
public sealed record StoredRun(Guid Id, string Service, RunRecord Run, string? Package = null, string? PackageVersion = null, string? Channel = null, int? Attempt = null, string? Isolation = null, string? IsolationNote = null,
    Guid? ParentRunId = null, string? Deployment = null, string? Task = null)
{
    /// <summary>
    /// The job as a person reads it: a runner's task by its package, its channel's name when it ran and its name, with the deployment when it is a named one
    /// (<see cref="TaskJobs.Label"/>); the job id of any other run.
    /// </summary>
    public string Label => Package is { } package && Channel is { } channel && Task is { } task ? TaskJobs.Label(package, channel, task, Deployment) : Run.JobId;

    /// <summary>The named deployment the run ran in, or null for a channel's own deployment and a run that had none (<see cref="TaskJobs.NamedDeployment"/>).</summary>
    public string? NamedDeployment => TaskJobs.NamedDeployment(Channel, Deployment);
}

/// <summary>
/// The job id a runner's run of a task is recorded under, and how a person reads it. The job id holds the key of the deployment the task ran in, so two named deployments of one
/// channel are two jobs (a failed-run alert, the health of a job, anything grouped by job id tells them apart) and a task's job stays the same when its channel is renamed.
/// Design: docs/publishing.md#deployments-and-the-channel-id
/// </summary>
public static class TaskJobs
{
    /// <summary>The job id of a task's runs: <c>&lt;package&gt;/&lt;deployment key&gt;/&lt;task&gt;</c>, such as <c>orders/sales-eu/extract</c> or <c>orders/channel:0f3a…/extract</c>.</summary>
    public static string JobId(string package, string deployment, string task) => $"{package}/{deployment}/{task}";

    /// <summary>
    /// A task's job as a person reads it: <c>orders/prod/extract</c> in the channel's own deployment, <c>orders/prod/extract in deployment sales-eu</c> in a named one.
    /// <paramref name="deployment"/> is the deployment's key (or null); a key that is the channel's implicit deployment, or the channel's name (a state without deployments),
    /// names no deployment.
    /// </summary>
    public static string Label(string package, string channel, string task, string? deployment) =>
        NamedDeployment(channel, deployment) is { } named ? $"{package}/{channel}/{task} in deployment {named}" : $"{package}/{channel}/{task}";

    /// <summary>
    /// The name of the named deployment a deployment key is, or null when it is a channel's implicit deployment (<c>channel:&lt;channel id&gt;</c>), the channel's name (a state
    /// without deployments) or null.
    /// </summary>
    public static string? NamedDeployment(string? channel, string? deployment) =>
        deployment is null || deployment.StartsWith(DefinitionDeployments.ImplicitPrefix, StringComparison.Ordinal) || deployment == channel ? null : deployment;
}

/// <summary>The values of <c>runs.run.isolation</c>: how a runner ran a run of a package. The console and the audit show them as labels.</summary>
public static class RunIsolation
{
    /// <summary>Provided by the suite: code the suite ships (an engine run by a runtime package, a built-in package, a program of the suite).</summary>
    public const string Suite = "suite";

    /// <summary>Sandboxed: author code in a container of the sandbox launcher, reaching outside systems only through hosted connections.</summary>
    public const string Sandboxed = "sandboxed";

    /// <summary>Unsandboxed (allowed): author code in a process of its own, because an administrator allowed its version, or because no sandbox answered and <c>sandbox.missing</c> is <c>allow</c>.</summary>
    public const string Unsandboxed = "unsandboxed";

    /// <summary>The label people read: Provided by the suite, Sandboxed, Unsandboxed (allowed).</summary>
    public static string Label(string? isolation) => isolation switch
    {
        Suite => "Provided by the suite",
        Sandboxed => "Sandboxed",
        Unsandboxed => "Unsandboxed (allowed)",
        _ => "",
    };
}

/// <summary>One line of a run's log.</summary>
public sealed record RunLogLine(long Id, Guid RunId, DateTimeOffset At, string Level, string? Item, string Message);

/// <summary>One line to write with <see cref="RunStore.LogMany"/>. <paramref name="SourceKey"/> is set for a line replayed from a journal: a key already stored is ignored.</summary>
public sealed record RunLogEntry(Guid RunId, DateTimeOffset At, string Level, string Message, string? Item = null, string? SourceKey = null);

/// <summary>Which runs to read, newest first; every field narrows.</summary>
/// <param name="StartedBefore">Page by passing the <c>Started</c> of the last run seen.</param>
/// <param name="Channel">The channel the runs ran in, by its name when each ran: a channel's implicit deployment and the named deployments in it.</param>
/// <param name="Deployment">The key of the deployment the runs ran in (<see cref="StoredRun.Deployment"/>).</param>
/// <param name="Task">The task of the package the runs ran (<see cref="StoredRun.Task"/>).</param>
public sealed record RunQuery(string? Service = null, string? JobId = null, RunOutcome? Outcome = null, DateTimeOffset? StartedSince = null, DateTimeOffset? StartedBefore = null, int Limit = 100, string? Package = null,
    string? Channel = null, string? Deployment = null, string? Task = null);

/// <summary>
/// Writes and reads runs and their logs for one service (<paramref name="service"/> is recorded on every run it starts). A service that records a run in the same transaction as another
/// change (the queue's claim) passes a connection and transaction.
/// </summary>
public sealed class RunStore(StateDatabase database, string service)
{
    private const string Module = RunsModule.Name;
    private const string RunColumns = "id, service, job_id, started_at, finished_at, outcome, rows_moved, failed_item, failure_kind, failure_message, package, package_version, channel, attempt, isolation, isolation_note, failure_id, parent_run_id, deployment, task";

    /// <summary>The most failure details one run keeps; a run that fails more often than this (a unit per row of a large file) keeps its first ones, and the later failures carry no id.</summary>
    public const int MaxFailuresPerRun = 50;

    /// <summary>
    /// Records that a run began. <paramref name="runId"/> is the queue's run id when the run came from the work queue, so the two records match; a new id otherwise. A runner's run
    /// names its <paramref name="deployment"/> (the key its task's records are kept under) and its <paramref name="task"/>, which a task's run history reads, and the
    /// <paramref name="channel"/>'s name as it was when the run began.
    /// </summary>
    public Guid Start(string jobId, Guid? runId = null, DateTimeOffset? at = null, DbConnection? connection = null, DbTransaction? transaction = null,
        string? package = null, string? packageVersion = null, string? channel = null, int? attempt = null, Guid? parentRunId = null, string? deployment = null, string? task = null)
    {
        var id = runId ?? database.NewId();
        Write(connection, c =>
        {
            using var cmd = database.Command(Module, c, transaction, "INSERT INTO {table:run} (id, service, job_id, started_at, outcome, package, package_version, channel, attempt, parent_run_id, deployment, task) VALUES ($id, $service, $job, $at, $outcome, $package, $package_version, $channel, $attempt, $parent, $deployment, $task);");
            cmd.Bind(database, "id", id).Bind(database, "service", service).Bind(database, "job", jobId).Bind(database, "at", at ?? database.Time.GetUtcNow()).Bind(database, "outcome", RunOutcome.Running.ToString())
                .Bind(database, "package", package, System.Data.DbType.String).Bind(database, "package_version", packageVersion, System.Data.DbType.String)
                .Bind(database, "channel", channel, System.Data.DbType.String).Bind(database, "attempt", attempt, System.Data.DbType.Int32)
                .Bind(database, "parent", parentRunId).Bind(database, "deployment", deployment, System.Data.DbType.String).Bind(database, "task", task, System.Data.DbType.String);
            cmd.ExecuteNonQuery();
        });
        return id;
    }

    /// <summary>Records how a run ended. False when the run is not one that is still running (it was finished already, or there is none): a run ends once.</summary>
    public bool Finish(Guid runId, RunOutcome outcome, long? rows = null, string? failedItem = null, RunFailure? failure = null, DateTimeOffset? at = null, DbConnection? connection = null, DbTransaction? transaction = null)
    {
        if (outcome == RunOutcome.Running) throw new ArgumentException("A run finishes with an outcome other than Running.", nameof(outcome));
        var changed = 0;
        Write(connection, c =>
        {
            using var cmd = database.Command(Module, c, transaction,
                "UPDATE {table:run} SET finished_at = $at, outcome = $outcome, rows_moved = $rows, failed_item = $item, failure_kind = $kind, failure_message = $message, failure_id = $failure WHERE id = $id AND outcome = $running;");
            cmd.Bind(database, "at", at ?? database.Time.GetUtcNow()).Bind(database, "outcome", outcome.ToString()).Bind(database, "rows", rows, System.Data.DbType.Int64)
                .Bind(database, "item", failedItem, System.Data.DbType.String).Bind(database, "kind", failure?.Kind, System.Data.DbType.String)
                .Bind(database, "message", failure?.Message, System.Data.DbType.String).Bind(database, "failure", failure?.Id, System.Data.DbType.String)
                .Bind(database, "id", runId).Bind(database, "running", RunOutcome.Running.ToString());
            changed = cmd.ExecuteNonQuery();
        });
        return changed == 1;
    }

    /// <summary>
    /// Keeps the detail of one of a run's failures under its id (<paramref name="detail"/> is the failure's detail as JSON, already redacted). False when the run keeps
    /// <see cref="MaxFailuresPerRun"/> already; keeping the same id again changes nothing.
    /// Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    public bool KeepFailure(Guid runId, string id, string detail, DateTimeOffset? at = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(detail);
        var kept = false;
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var transaction = database.BeginTransaction(connection, Module);
            using (var count = database.Command(Module, connection, transaction, "SELECT COUNT(*) FROM {table:run_failure} WHERE run_id = $run;"))
            {
                count.Bind(database, "run", runId);
                if (Convert.ToInt64(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) >= MaxFailuresPerRun)
                {
                    kept = false;
                    return;
                }
            }

            using var insert = database.Command(Module, connection, transaction, database.Dialect.InsertOrIgnore(
                "{table:run_failure}", "id, run_id, kept_at, detail", "$id, $run, $at, $detail", "id", null));
            insert.Bind(database, "id", id).Bind(database, "run", runId).Bind(database, "at", at ?? database.Time.GetUtcNow()).Bind(database, "detail", detail);
            insert.ExecuteNonQuery();
            transaction.Commit();
            kept = true;
        });
        return kept;
    }

    /// <summary>The detail kept under a failure's id, with the run it belongs to; null when there is none (an unknown id, or one gone with its run).</summary>
    public (Guid RunId, string Detail)? Failure(string id) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "SELECT run_id, detail FROM {table:run_failure} WHERE id = $id;");
            cmd.Bind(database, "id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? (reader.Uuid(0), reader.GetString(1)) : ((Guid, string)?)null;
        });

    /// <summary>Records how a runner ran the run (<see cref="RunIsolation"/>) and the note people read beside the label (who allowed it and when, or why).</summary>
    public void SetIsolation(Guid runId, string isolation, string? note = null) =>
        Write(null, c =>
        {
            using var cmd = database.Command(Module, c, null, "UPDATE {table:run} SET isolation = $isolation, isolation_note = $note WHERE id = $id;");
            cmd.Bind(database, "isolation", isolation).Bind(database, "note", note, System.Data.DbType.String).Bind(database, "id", runId);
            cmd.ExecuteNonQuery();
        });

    /// <summary>Marks every run of this service that is still Running and started before <paramref name="startedBefore"/> as Interrupted (the process that was running them went away); the count.</summary>
    public int InterruptRunning(DateTimeOffset startedBefore) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "UPDATE {table:run} SET outcome = $interrupted, finished_at = $now WHERE service = $service AND outcome = $running AND started_at < $before;");
            cmd.Bind(database, "interrupted", RunOutcome.Interrupted.ToString()).Bind(database, "now", database.Time.GetUtcNow()).Bind(database, "service", service)
                .Bind(database, "running", RunOutcome.Running.ToString()).Bind(database, "before", startedBefore);
            return cmd.ExecuteNonQuery();
        });

    public StoredRun? Get(Guid runId) => Read(new RunQuery(), "id = $id", c => c.Bind(database, "id", runId)).FirstOrDefault();

    /// <summary>The most recent run of a job of this service, or null.</summary>
    public StoredRun? LastRun(string jobId) => Read(new RunQuery(service, jobId, Limit: 1)).FirstOrDefault();

    /// <summary>
    /// The runs of a job of this service that ended at or after <paramref name="since"/>, oldest end first (up to <paramref name="limit"/>): what a trigger that follows the job reads. Ties on the end time are ordered by id
    /// (the text of the id, so the order is the same on every engine).
    /// </summary>
    public IReadOnlyList<StoredRun> FinishedSince(string jobId, DateTimeOffset since, int limit = 200) => FinishedSince(new RunQuery(service, jobId), since, limit);

    /// <summary>The runs the query names (a runner's task by its package, deployment and task) that ended at or after <paramref name="since"/>, in the same order.</summary>
    public IReadOnlyList<StoredRun> FinishedSince(RunQuery query, DateTimeOffset since, int limit = 200)
    {
        var runs = Read(query with { Limit = 1000 }, "finished_at IS NOT NULL AND finished_at >= $finished_since", c => c.Bind(database, "finished_since", since));
        return [.. runs.OrderBy(r => r.Run.Finished).ThenBy(r => r.Id.ToString("N"), StringComparer.Ordinal).Take(Math.Clamp(limit, 1, 1000))];
    }

    /// <summary>Runs newest first, narrowed by the query: one service's, one job's, or everyone's.</summary>
    public IReadOnlyList<StoredRun> Read(RunQuery? query = null) => Read(query ?? new RunQuery(), null, null);

    /// <summary>Records one line of a run's log.</summary>
    public long Log(Guid runId, string level, string message, string? item = null, DateTimeOffset? at = null)
    {
        long id = 0;
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            var sql = "INSERT INTO {table:run_log} (run_id, logged_at, level, item, message) VALUES ($run, $at, $level, $item, $message)" +
                      (database.Dialect.Engine == StateEngineIds.SqlServer ? "; SELECT CAST(SCOPE_IDENTITY() AS BIGINT);" : " RETURNING id;");
            using var cmd = database.Command(Module, connection, sql);
            cmd.Bind(database, "run", runId).Bind(database, "at", at ?? database.Time.GetUtcNow()).Bind(database, "level", level).Bind(database, "item", item, System.Data.DbType.String).Bind(database, "message", message);
            id = Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        });
        return id;
    }

    /// <summary>
    /// Records several lines in one transaction (what a buffered log writer flushes). A line with a <see cref="RunLogEntry.SourceKey"/> that is already stored is ignored, so a journal replayed after a
    /// crash writes each line once; a line with none is always written.
    /// </summary>
    public void LogMany(IReadOnlyList<RunLogEntry> entries)
    {
        if (entries.Count == 0) return;
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var transaction = database.BeginTransaction(connection, Module);
            using var cmd = database.Command(Module, connection, transaction, database.Dialect.InsertOrIgnore(
                "{table:run_log}", "run_id, logged_at, level, item, message, source_key", "$run, $at, $level, $item, $message, $source",
                "source_key", "source_key IS NOT NULL"));
            // one command, bound once and run for each line: a batch is what this is for
            var parameters = new Dictionary<string, System.Data.Common.DbParameter>();
            foreach (var name in new[] { "run", "at", "level", "item", "message", "source" })
            {
                cmd.Bind(database, name, null, name is "item" or "source" ? System.Data.DbType.String : null);
                parameters[name] = cmd.Parameters[^1];
            }

            foreach (var entry in entries)
            {
                parameters["run"].Value = StateValues.ForParameter(database.Dialect, entry.RunId) ?? DBNull.Value;
                parameters["at"].Value = StateValues.ForParameter(database.Dialect, entry.At) ?? DBNull.Value;
                parameters["level"].Value = entry.Level;
                parameters["item"].Value = (object?)entry.Item ?? DBNull.Value;
                parameters["message"].Value = entry.Message;
                parameters["source"].Value = (object?)entry.SourceKey ?? DBNull.Value;
                cmd.ExecuteNonQuery();
            }

            transaction.Commit();
        });
    }

    /// <summary>A run's log in order, a page at a time: pass the last id seen as <paramref name="afterId"/>.</summary>
    public IReadOnlyList<RunLogLine> Logs(Guid runId, long? afterId = null, int limit = 200) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection,
                $"SELECT id, run_id, logged_at, level, item, message FROM {{table:run_log}} WHERE run_id = $run {(afterId is null ? "" : "AND id > $after")} ORDER BY id {database.Limit("limit")};");
            cmd.Bind(database, "run", runId);
            if (afterId is { } after) cmd.Bind(database, "after", after);
            cmd.Bind(database, "limit", (long)Math.Clamp(limit, 1, 1000));
            using var reader = cmd.ExecuteReader();
            var lines = new List<RunLogLine>();
            while (reader.Read())
                lines.Add(new RunLogLine(reader.Int64(0), reader.Uuid(1), reader.Time(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5)));
            return (IReadOnlyList<RunLogLine>)lines;
        });

    private IReadOnlyList<StoredRun> Read(RunQuery query, string? extraWhere, Action<DbCommand>? bindExtra) =>
        database.Retry(() =>
        {
            var where = new StringBuilder("1 = 1");
            if (extraWhere is not null) where.Append(" AND ").Append(extraWhere);
            if (query.Service is not null) where.Append(" AND service = $service");
            if (query.JobId is not null) where.Append(" AND job_id = $job");
            if (query.Outcome is not null) where.Append(" AND outcome = $outcome");
            if (query.StartedSince is not null) where.Append(" AND started_at >= $since");
            if (query.StartedBefore is not null) where.Append(" AND started_at < $before");
            if (query.Package is not null) where.Append(" AND package = $package");
            if (query.Channel is not null) where.Append(" AND channel = $channel");
            if (query.Deployment is not null) where.Append(" AND deployment = $deployment");
            if (query.Task is not null) where.Append(" AND task = $task");

            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, $"SELECT {RunColumns} FROM {{table:run}} WHERE {where} ORDER BY started_at DESC, id DESC {database.Limit("limit")};");
            bindExtra?.Invoke(cmd);
            if (query.Service is { } s) cmd.Bind(database, "service", s);
            if (query.JobId is { } j) cmd.Bind(database, "job", j);
            if (query.Outcome is { } o) cmd.Bind(database, "outcome", o.ToString());
            if (query.StartedSince is { } since) cmd.Bind(database, "since", since);
            if (query.StartedBefore is { } before) cmd.Bind(database, "before", before);
            if (query.Package is { } package) cmd.Bind(database, "package", package);
            if (query.Channel is { } channel) cmd.Bind(database, "channel", channel);
            if (query.Deployment is { } deployment) cmd.Bind(database, "deployment", deployment);
            if (query.Task is { } task) cmd.Bind(database, "task", task);
            cmd.Bind(database, "limit", (long)Math.Clamp(query.Limit, 1, 1000));

            using var reader = cmd.ExecuteReader();
            var runs = new List<StoredRun>();
            while (reader.Read())
            {
                string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
                var id = reader.Uuid(0);
                var failure = Text(8) is { } kind ? new RunFailure(kind, Text(9) ?? "", Text(16)) : null;
                runs.Add(new StoredRun(id, reader.GetString(1), new RunRecord(reader.GetString(2), id.ToString("D"), reader.Time(3), reader.NullableTime(4),
                    Enum.Parse<RunOutcome>(reader.GetString(5)), reader.NullableInt64(6), Text(7), failure), Text(10), Text(11), Text(12), reader.NullableInt32(13), Text(14), Text(15),
                    reader.IsDBNull(17) ? null : reader.Uuid(17), Text(18), Text(19)));
            }

            return (IReadOnlyList<StoredRun>)runs;
        });

    private void Write(DbConnection? connection, Action<DbConnection> work) =>
        database.Retry(() =>
        {
            if (connection is not null)
            {
                work(connection);
                return;
            }

            using var own = database.OpenConnection();
            work(own);
        });
}
