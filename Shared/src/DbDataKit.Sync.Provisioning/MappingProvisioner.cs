using DbDataKit.Dialect;
using System.Data.Common;
using System.Diagnostics;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Config.Git;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Core.Sql;

namespace DbDataKit.Sync.Provisioning;

/// <summary>
/// Plans (and, once an operator confirms, applies) the DDL a table mapping's Setup card previews. Follows
/// the Sync API's <c>MetadataService</c> and <c>DriverConnectionFactory</c> for connection and credential
/// handling: opens what it needs, closes it, no data movement.
/// <para>
/// Both plans come from the same code path <c>DbDataKit.Sync.Engine.RunExecutor</c>'s automatic
/// <c>CreateTargetTableIfMissing</c> uses (<see cref="ProvisioningColumnBuilder"/>,
/// <see cref="CreateTargetTablePlanner"/>), so the DDL an operator previews here is the same DDL a run
/// would generate unattended — never a second implementation that could quietly disagree.
/// </para>
/// </summary>
/// <param name="afterApply">What an apply records about the mapping: saved and committed on the Sync server, reported as run outputs by the provisioning task on a runner (plan 28c E21).</param>
public class MappingProvisioner(
    ConfigRepository configRepository, IConnectionFactory connections, IMappingAfterApply afterApply,
    MappingColumnReader columnReader, DriverRegistry driverRegistry)
{
    /// <summary>The Sync server's provisioner: a mapping changed by an apply is saved and committed as <paramref name="author"/>.</summary>
    public MappingProvisioner(
        ConfigRepository configRepository, IConnectionFactory connections, Func<GitAuthor> author,
        MappingColumnReader columnReader, DriverRegistry driverRegistry)
        : this(configRepository, connections, new SavedMappingAfterApply(configRepository, author), columnReader, driverRegistry)
    {
    }

    public async Task<ProvisioningPlanReport> GetPlansAsync(
        string replicationName, string mappingName, CancellationToken cancellationToken)
    {
        var (task, mapping, source, target) = LoadMapping(replicationName, mappingName);

        // One source connection, used for both the change-capture plan and (inside PlanTargetAsync)
        // reading the source's columns — the redundant second source connection this used to open per
        // GET is exactly the cost of a connection per mapping, and it disappears here for free
        // once both planners take a connection rather than opening their own.
        // planning only reads, with the read login (plan 28c, E20)
        var (sourceConnection, sourceDriver) = await connections.OpenAsync(source.ConnectionName, CredentialRole.Read, cancellationToken);
        try
        {
            var sourcePlan = await PlanEnableSourceChangeCaptureAsync(
                task, mapping, source, sourceConnection, sourceDriver, cancellationToken);

            var (targetConnection, targetDriver) = await connections.OpenAsync(target.ConnectionName, CredentialRole.Read, cancellationToken);
            try
            {
                var targetPlan = await PlanTargetAsync(
                    task, mapping, source, target, sourceConnection, sourceDriver, targetConnection, targetDriver,
                    cancellationToken);
                return new ProvisioningPlanReport(sourcePlan, targetPlan);
            }
            finally
            {
                await targetConnection.DisposeAsync();
            }
        }
        finally
        {
            await sourceConnection.DisposeAsync();
        }
    }

    /// <summary>
    /// The statements <see cref="ApplyAsync"/> of <paramref name="action"/> would run now, planned against the live databases with the read login: what a person reads and approves before the apply runs.
    /// Nothing is changed. The apply plans again and runs its statements only when <c>approve</c> accepts them, so a database that changed in between stops it before a statement runs.
    /// Design: docs/publishing.md#runs-of-a-deployed-build
    /// </summary>
    public async Task<IReadOnlyList<ProvisioningStep>> PlanApplyAsync(
        string replicationName, string mappingName, string action, CancellationToken cancellationToken)
    {
        var (task, mapping, source, target) = LoadMapping(replicationName, mappingName);
        if (action is not (ProvisioningActions.EnableSourceChangeCapture or ProvisioningActions.CreateTargetTable or ProvisioningActions.AlterTargetTable))
            throw new ConfigValidationException($"Unknown provisioning action '{action}'.");

        var (sourceConnection, sourceDriver) = await connections.OpenAsync(source.ConnectionName, CredentialRole.Read, cancellationToken);
        try
        {
            if (action == ProvisioningActions.EnableSourceChangeCapture)
                return (await PlanEnableSourceChangeCaptureAsync(task, mapping, source, sourceConnection, sourceDriver, cancellationToken)).Steps;

            var (targetConnection, targetDriver) = await connections.OpenAsync(target.ConnectionName, CredentialRole.Read, cancellationToken);
            try
            {
                return (await PlanTargetAsync(task, mapping, source, target, sourceConnection, sourceDriver, targetConnection, targetDriver, cancellationToken)).Steps;
            }
            finally
            {
                await targetConnection.DisposeAsync();
            }
        }
        finally
        {
            await sourceConnection.DisposeAsync();
        }
    }

    /// <summary>
    /// The statements <see cref="ApplyReplicationPlanAsync"/> of <paramref name="stepIds"/> would run now, in the order it runs them, planned with the read login. A selected id the fresh plan no longer has runs nothing.
    /// </summary>
    public async Task<IReadOnlyList<ReplicationProvisioningStep>> PlanReplicationApplyAsync(
        string replicationName, IReadOnlyList<string> stepIds, CancellationToken cancellationToken) =>
        SelectedSteps(await GetReplicationPlanAsync(replicationName, cancellationToken), stepIds);

    /// <summary>The steps of <paramref name="plan"/> that <paramref name="stepIds"/> select, group by group, in the order an apply runs them.</summary>
    private static IReadOnlyList<ReplicationProvisioningStep> SelectedSteps(ReplicationProvisioningPlan plan, IReadOnlyList<string> stepIds)
    {
        var selected = new HashSet<string>(stepIds);
        return [.. plan.Groups.SelectMany(g => g.Steps).Where(s => selected.Contains(s.Id))];
    }

    /// <param name="approve">
    /// Given the statements the apply is about to run, before it runs any; it throws to stop the apply with nothing changed (a run on a Runner checks them against the statements the person approved).
    /// </param>
    public async Task<ApplyResult> ApplyAsync(
        string replicationName, string mappingName, string action, CancellationToken cancellationToken, Action<IReadOnlyList<string>>? approve = null)
    {
        var (task, mapping, source, target) = LoadMapping(replicationName, mappingName);

        if (action == ProvisioningActions.EnableSourceChangeCapture)
        {
            var (sourceConnection, sourceDriver) = await connections.OpenAsync(source.ConnectionName, CredentialRole.Run, cancellationToken);
            try
            {
                var plan = await PlanEnableSourceChangeCaptureAsync(
                    task, mapping, source, sourceConnection, sourceDriver, cancellationToken);
                approve?.Invoke([.. plan.Steps.Select(s => s.CommandText)]);
                var (results, finalState) = await RunStepsAsync(sourceConnection, plan, cancellationToken);

                if (finalState == ProvisioningState.Satisfied)
                    MarkRenamesApplied(replicationName, mapping);

                return new ApplyResult(results, finalState);
            }
            finally
            {
                await sourceConnection.DisposeAsync();
            }
        }

        if (action is ProvisioningActions.CreateTargetTable or ProvisioningActions.AlterTargetTable)
        {
            // the source is only read to work out the target's DDL; the target is written (plan 28c, E20)
            var (sourceConnection, sourceDriver) = await connections.OpenAsync(source.ConnectionName, CredentialRole.Read, cancellationToken);
            try
            {
                var (targetConnection, targetDriver) = await connections.OpenAsync(target.ConnectionName, CredentialRole.Run, cancellationToken);
                try
                {
                    var plan = await PlanTargetAsync(
                        task, mapping, source, target, sourceConnection, sourceDriver, targetConnection, targetDriver,
                        cancellationToken);
                    approve?.Invoke([.. plan.Steps.Select(s => s.CommandText)]);
                    var (results, finalState) = await RunStepsAsync(targetConnection, plan, cancellationToken);

                    if (finalState == ProvisioningState.Satisfied)
                    {
                        MarkRenamesApplied(replicationName, mapping);

                        // Whoever creates the table records what it created — the principle,
                        // applied to the other path that creates one.
                        await CacheTargetColumnsAsync(replicationName, mapping.Name, target, cancellationToken);
                    }

                    return new ApplyResult(results, finalState);
                }
                finally
                {
                    await targetConnection.DisposeAsync();
                }
            }
            finally
            {
                await sourceConnection.DisposeAsync();
            }
        }

        throw new ConfigValidationException($"Unknown provisioning action '{action}'.");
    }

    /// <summary>
    /// Runs a plan's steps in order against the connection they were planned for, stopping at the first
    /// one that fails. Shared by the per-mapping Apply above and the replication-wide batch below, so
    /// "what happens when a step fails" is answered once.
    /// </summary>
    private static async Task<(IReadOnlyList<ApplyStepResult> Results, ProvisioningState State)> RunStepsAsync(
        DbConnection connection, ProvisioningPlan plan, CancellationToken cancellationToken)
    {
        var results = new List<ApplyStepResult>();
        foreach (var step in plan.Steps)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                using var cmd = connection.CreateTimedCommand();
                cmd.CommandText = step.CommandText;
                await cmd.ExecuteNonQueryAsync(cancellationToken);
                results.Add(new ApplyStepResult(step.Title, true, null, Stopwatch.GetElapsedTime(started).TotalMilliseconds));
            }
            catch (DbException ex)
            {
                // The enterprise-normal path: a least-privileged connection cannot run ALTER
                // DATABASE, and that permission error is the expected outcome, not a defect — it's
                // surfaced intact rather than swallowed, and Copy exists for exactly this case.
                results.Add(new ApplyStepResult(step.Title, false, DriverFailures.Describe(ex), Stopwatch.GetElapsedTime(started).TotalMilliseconds));
                break;
            }
        }

        var finalState = results.Count > 0 && results.All(r => r.Succeeded) ? ProvisioningState.Satisfied : plan.State;
        return (results, finalState);
    }

    /// <summary>
    /// Every table mapping's provisioning, aggregated. Grouped by
    /// <c>(connectionName, database)</c> (one script per server; a replication's source and target are
    /// usually different ones), deduplicated by statement within a group (so N mappings sharing a
    /// source database do not repeat its <c>ALTER DATABASE</c> N times,
    /// which this deliberately revisits), and ordered <see cref="ProvisioningStepScope.Database"/>
    /// before <see cref="ProvisioningStepScope.Table"/> within each group.
    /// <para>
    /// Uses the exact same <see cref="PlanEnableSourceChangeCaptureAsync"/> and <see cref="PlanTargetAsync"/>
    /// the per-mapping Setup card calls, so this page and that card can never disagree about what a
    /// mapping needs — only how connections are acquired differs, through <see cref="ConnectionCache"/>,
    /// which opens one connection per distinct endpoint across every mapping rather than one pair per
    /// mapping.
    /// </para>
    /// <para>
    /// A mapping that cannot be planned at all — not 1:1, an endpoint that fails to resolve, a column
    /// mapping referencing a column that is not there — is excluded with its reason rather than
    /// aborting the whole page; so is a mapping whose plan comes back
    /// <see cref="ProvisioningState.Unsupported"/> or <see cref="ProvisioningState.Unknown"/>. A script
    /// covering most of a replication's mappings that looks complete is worse than one that says what
    /// it left out.
    /// </para>
    /// </summary>
    public async Task<ReplicationProvisioningPlan> GetReplicationPlanAsync(
        string replicationName, CancellationToken cancellationToken)
    {
        var task = configRepository.LoadReplicationTask(replicationName);
        var mappingNames = configRepository.ListTableMappings(replicationName);

        var builder = new ReplicationPlanBuilder();
        await using var cache = new ConnectionCache(connections, CredentialRole.Read);

        foreach (var mappingName in mappingNames)
        {
            TableMappingConfig mapping;
            IReadOnlyList<SourceTableRef> sources;
            IReadOnlyList<TableRef> targets;
            try
            {
                mapping = configRepository.LoadTableMapping(replicationName, mappingName);
                if (mapping.Sources.Count == 0 || mapping.Targets.Count == 0)
                {
                    builder.Exclude(mappingName, null,
                        $"Has {mapping.Sources.Count} source(s) and {mapping.Targets.Count} target(s) — " +
                        "provisioning plans a mapping of one or more sources and one or more targets.");
                    continue;
                }

                sources = [.. mapping.Sources.Select(s => EndpointResolution.ResolveSource(task, s, configRepository.LoadConnection))];
                targets = [.. MappingTargets.Of(task, mapping, configRepository.LoadConnection).Select(t => t.At)];
            }
            catch (ConfigValidationException ex)
            {
                builder.Exclude(mappingName, null, DriverFailures.Describe(ex));
                continue;
            }

            try
            {
                // what each source's reader needs of it; the target is made from the first source's columns, which every source shares
                foreach (var each in sources)
                {
                    var (eachConnection, eachDriver) = await cache.GetAsync(each.ConnectionName, each.Database, cancellationToken);
                    var eachPlan = await PlanEnableSourceChangeCaptureAsync(task, mapping, each, eachConnection, eachDriver, cancellationToken);
                    builder.Absorb(eachPlan, each.ConnectionName, each.Database, ProvisioningEndpointSide.Source, mappingName, automatic: false);
                }

                var source = sources[0];
                var (sourceConnection, sourceDriver) =
                    await cache.GetAsync(source.ConnectionName, source.Database, cancellationToken);

                // each target of a mapping of several targets is made alike, from the same source
                foreach (var target in targets)
                {
                    var (targetConnection, targetDriver) =
                        await cache.GetAsync(target.ConnectionName, target.Database, cancellationToken);
                    var targetPlan = await PlanTargetAsync(
                        task, mapping, source, target, sourceConnection, sourceDriver, targetConnection, targetDriver,
                        cancellationToken);

                    // Whether RunExecutor would run this exact statement unattended on the pass after this
                    // one — the two target auto-flags, resolved for this mapping specifically (the
                    // per-mapping override applies here exactly as it does to a live run).
                    var automatic =
                        (targetPlan.Action == ProvisioningActions.CreateTargetTable
                            && ProvisioningResolution.CreateTargetTableIfMissing(task, mapping))
                        || (targetPlan.Action == ProvisioningActions.AlterTargetTable
                            && ProvisioningResolution.AlterTargetTableColumns(task, mapping));
                    builder.Absorb(
                        targetPlan, target.ConnectionName, target.Database, ProvisioningEndpointSide.Target,
                        mappingName, automatic);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ConfigValidationException)
            {
                // A source that cannot be read yet, a column mapping naming a column that is not there
                // — real, mapping-specific reasons a plan cannot be computed. One bad mapping does not
                // get to take the whole page down.
                builder.Exclude(mappingName, null, DriverFailures.Describe(ex));
            }
        }

        return builder.Build();
    }

    /// <summary>
    /// Applies a subset of a freshly-recomputed replication-wide plan. Re-plans first,
    /// exactly as the per-mapping Apply does and for the same reason: applying stale DDL is exactly the
    /// failure the preview exists to prevent, and re-planning is also what makes two operators applying
    /// at once safe — the second one's plan is simply shorter, and any id it selected that the first
    /// already satisfied comes back <see cref="ProvisioningStepOutcome.NoLongerNeeded"/> rather than a
    /// conflict.
    /// <para>
    /// Not a transaction — cannot be, across servers. Stops at the first failure; everything selected
    /// after it comes back <see cref="ProvisioningStepOutcome.NotAttempted"/>, because a later step
    /// commonly depends on an earlier one and running it anyway would bury the real error under a
    /// cascade of consequences it caused.
    /// </para>
    /// </summary>
    /// <param name="approve">Given the statements of the selected steps the fresh plan has, in the order they run, before any runs; it throws to stop the apply with nothing changed.</param>
    public async Task<ReplicationProvisioningApplyResult> ApplyReplicationPlanAsync(
        string replicationName, IReadOnlyList<string> stepIds, CancellationToken cancellationToken, Action<IReadOnlyList<string>>? approve = null)
    {
        var plan = await GetReplicationPlanAsync(replicationName, cancellationToken);
        approve?.Invoke([.. SelectedSteps(plan, stepIds).Select(s => s.CommandText)]);
        var selected = new HashSet<string>(stepIds);
        var matched = new HashSet<string>();
        var results = new List<ReplicationProvisioningStepResult>();
        var stopped = false;

        // the steps are executed: the run login (plan 28c, E20); the plan above was made with the read login
        await using var cache = new ConnectionCache(connections, CredentialRole.Run);
        foreach (var group in plan.Groups)
        {
            var selectedInGroup = group.Steps.Where(s => selected.Contains(s.Id)).ToList();
            if (selectedInGroup.Count == 0)
                continue;

            // The one declared dependency rule: a selected Table-scope step warns, but
            // still runs, when this group's own Database-scope step exists in the fresh plan and was
            // not selected. A Database step absent from the fresh plan means its prerequisite is
            // already satisfied, which is not a warning at all.
            var unselectedDatabaseSteps = group.Steps
                .Where(s => s.Scope == ProvisioningStepScope.Database && !selected.Contains(s.Id))
                .ToList();

            DbConnection? connection = stopped
                ? null
                : (await cache.GetAsync(group.ConnectionName, group.Database, cancellationToken)).Connection;

            foreach (var step in group.Steps)
            {
                if (!selected.Contains(step.Id))
                    continue;
                matched.Add(step.Id);

                if (stopped)
                {
                    results.Add(new ReplicationProvisioningStepResult(
                        step.Id, step.Title, ProvisioningStepOutcome.NotAttempted, null, null, 0));
                    continue;
                }

                var warning = step.Scope == ProvisioningStepScope.Table && unselectedDatabaseSteps.Count > 0
                    ? "This step's database-level prerequisite was not selected. If it has not already " +
                      "been applied out of band, this statement may fail."
                    : null;

                var started = Stopwatch.GetTimestamp();
                try
                {
                    using var cmd = connection!.CreateTimedCommand();
                    cmd.CommandText = step.CommandText;
                    await cmd.ExecuteNonQueryAsync(cancellationToken);
                    results.Add(new ReplicationProvisioningStepResult(
                        step.Id, step.Title, ProvisioningStepOutcome.Applied, null, warning,
                        Stopwatch.GetElapsedTime(started).TotalMilliseconds));
                }
                catch (DbException ex)
                {
                    results.Add(new ReplicationProvisioningStepResult(
                        step.Id, step.Title, ProvisioningStepOutcome.Failed, DriverFailures.Describe(ex), warning,
                        Stopwatch.GetElapsedTime(started).TotalMilliseconds));
                    stopped = true;
                }
            }
        }

        // An id the operator selected that the fresh plan does not contain at all — someone else
        // already satisfied it between preview and Apply, which is the normal outcome on a database
        // this replication shares rather than a failure.
        foreach (var id in stepIds)
            if (!matched.Contains(id))
                results.Add(new ReplicationProvisioningStepResult(
                    id, id, ProvisioningStepOutcome.NoLongerNeeded, null, null, 0));

        // Whoever creates or alters a target's shape records what it created — the same rule the
        // per-mapping Apply already follows (ApplyAsync above). Without this, a mapping
        // provisioned only through this aggregate page would create its target correctly and then fail
        // its own first run against an uncached target shape, exactly the bug once fixed for the
        // Setup card's own Apply button.
        //
        // A mapping earns the cache refresh when every Table-scope, Target-side step it contributed to
        // this call actually applied — never for a step that is merely absent from the fresh plan
        // (NoLongerNeeded), since that case has no ContributingMappings to read here at all: the step
        // vanished from the plan before this loop ever saw it.
        var outcomeById = results.ToDictionary(r => r.Id, r => r.Outcome);
        var provisionedMappings = plan.Groups
            .Where(g => g.Side == ProvisioningEndpointSide.Target)
            .SelectMany(g => g.Steps)
            .Where(s => s.Scope == ProvisioningStepScope.Table && selected.Contains(s.Id))
            .SelectMany(s => s.ContributingMappings.Select(mapping => (Mapping: mapping, s.Id)))
            .GroupBy(x => x.Mapping);

        foreach (var group in provisionedMappings)
        {
            var allApplied = group.All(x =>
                outcomeById.TryGetValue(x.Id, out var outcome) && outcome == ProvisioningStepOutcome.Applied);
            if (!allApplied)
                continue;

            var (_, mapping, _, target) = LoadMapping(replicationName, group.Key);
            MarkRenamesApplied(replicationName, mapping);
            await CacheTargetColumnsAsync(replicationName, group.Key, target, cancellationToken);
        }

        return new ReplicationProvisioningApplyResult(results);
    }

    /// <summary>
    /// Opens at most one connection per distinct <c>(connectionName, database)</c> pair for the whole
    /// call it is used within, and disposes every one of them together — "forty mappings
    /// must not mean eighty connections". A test substitutes a counting <see cref="IConnectionFactory"/>
    /// here to pin the guarantee, since it is otherwise invisible in behaviour and would regress
    /// silently.
    /// </summary>
    private sealed class ConnectionCache(IConnectionFactory connections, CredentialRole role) : IAsyncDisposable
    {
        private readonly Dictionary<(string ConnectionName, string Database), (DbConnection Connection, IDriver Driver)>
            _opened = [];

        public async Task<(DbConnection Connection, IDriver Driver)> GetAsync(
            string connectionName, string database, CancellationToken cancellationToken)
        {
            var key = (connectionName, database);
            if (_opened.TryGetValue(key, out var existing))
                return existing;

            var opened = await connections.OpenAsync(connectionName, role, cancellationToken);
            _opened[key] = opened;
            return opened;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var (connection, _) in _opened.Values)
                await connection.DisposeAsync();
        }
    }

    /// <summary>
    /// Merges every mapping's per-side plan into <see cref="ReplicationProvisioningPlan"/>'s groups —
    /// the dedup-by-statement, group-by-endpoint, order-by-scope machinery, kept
    /// off <see cref="GetReplicationPlanAsync"/> itself so that method reads as the planning loop it is.
    /// </summary>
    private sealed class ReplicationPlanBuilder
    {
        private sealed class StepAccumulator(
            string id, string title, string commandText, string? rationale, ProvisioningStepScope scope,
            ProvisioningEndpointSide side)
        {
            public string Id { get; } = id;
            public string Title { get; } = title;
            public string CommandText { get; } = commandText;
            public string? Rationale { get; } = rationale;
            public ProvisioningStepScope Scope { get; } = scope;
            public ProvisioningEndpointSide Side { get; } = side;
            public bool Automatic { get; set; }
            public List<string> ContributingMappings { get; } = [];
        }

        private readonly Dictionary<string, StepAccumulator> _stepsById = [];
        private readonly List<(string ConnectionName, string Database, ProvisioningEndpointSide Side)> _groupOrder = [];
        private readonly Dictionary<(string, string, ProvisioningEndpointSide), List<StepAccumulator>> _groups = [];
        private readonly List<ExcludedMapping> _excluded = [];

        public void Exclude(string mappingName, ProvisioningEndpointSide? side, string reason) =>
            _excluded.Add(new ExcludedMapping(mappingName, side, reason));

        /// <summary>
        /// Folds one mapping's one-side plan in. Deduping happens here, keyed by
        /// <see cref="ProvisioningStepId.Compute"/> — the same key Apply matches a selection back
        /// against, so two mappings that would run the identical statement against the identical
        /// endpoint collapse to one row naming both, rather than one row per mapping.
        /// </summary>
        public void Absorb(
            ProvisioningPlan plan, string connectionName, string database, ProvisioningEndpointSide side,
            string mappingName, bool automatic)
        {
            if (plan.State is ProvisioningState.Unsupported or ProvisioningState.Unknown)
            {
                var reason = plan.Warnings.Count > 0
                    ? string.Join(" ", plan.Warnings)
                    : $"'{plan.Action}' is not supported for this connection.";
                Exclude(mappingName, side, reason);
                return;
            }

            foreach (var step in plan.Steps)
            {
                var id = ProvisioningStepId.Compute(connectionName, database, step.Scope, step.CommandText);
                if (!_stepsById.TryGetValue(id, out var accumulator))
                {
                    accumulator = new StepAccumulator(id, step.Title, step.CommandText, step.Rationale, step.Scope, side);
                    _stepsById[id] = accumulator;

                    var key = (connectionName, database, side);
                    if (!_groups.TryGetValue(key, out var steps))
                    {
                        steps = [];
                        _groups[key] = steps;
                        _groupOrder.Add(key);
                    }
                    steps.Add(accumulator);
                }

                if (!accumulator.ContributingMappings.Contains(mappingName))
                    accumulator.ContributingMappings.Add(mappingName);
                accumulator.Automatic |= automatic;
            }
        }

        public ReplicationProvisioningPlan Build()
        {
            var groups = _groupOrder.Select(key =>
            {
                var (connectionName, database, side) = key;
                // OrderBy is a stable sort (documented LINQ behaviour), so Database-scope steps move
                // ahead of Table-scope ones without disturbing first-appearance order within either
                // scope — the ordering rule, in one line rather than a custom comparer.
                var steps = _groups[key]
                    .OrderBy(s => s.Scope == ProvisioningStepScope.Database ? 0 : 1)
                    .Select(s => new ReplicationProvisioningStep(
                        s.Id, s.Title, s.CommandText, s.Rationale, s.Scope, s.Side, s.Automatic,
                        s.ContributingMappings))
                    .ToList();
                return new ReplicationProvisioningGroup(connectionName, database, side, steps);
            }).ToList();

            return new ReplicationProvisioningPlan(groups, _excluded);
        }
    }

    /// <summary>
    /// What each of the source's columns would become on the target, if nobody overrode it.
    /// <para>
    /// The column mapping editor needs this because the canonical type system lives entirely on this
    /// side: the SPA has no way to work out that a SQL Server <c>nvarchar(50)</c> lands as a Postgres
    /// <c>varchar(50)</c>, and an editor that showed the source's type and an empty box would be
    /// asking the operator to do that translation in their head. Every source column is answered, not
    /// just the mapped ones, so adding a mapping shows its type immediately.
    /// </para>
    /// <para>
    /// Deliberately the same translation <see cref="PlanTargetAsync"/> uses rather than a second one,
    /// so what the editor shows and what the DDL says cannot drift apart.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<InferredColumnType>> GetInferredTargetTypesAsync(
        string replicationName, string mappingName, CancellationToken cancellationToken)
    {
        var (_, _, source, target) = LoadMapping(replicationName, mappingName);

        var (sourceConnection, sourceDriver) = await connections.OpenAsync(source.ConnectionName, CredentialRole.Read, cancellationToken);
        IReadOnlyList<ColumnMetadata> sourceColumns;
        try
        {
            sourceColumns = await sourceDriver.ListColumnsAsync(
                sourceConnection, source.Database, source.Schema, source.Table, cancellationToken);
        }
        finally
        {
            await sourceConnection.DisposeAsync();
        }

        var sourceDialect = ResolveDialect(sourceDriver);
        var targetDialect = ResolveDialect(
            driverRegistry.Get(configRepository.LoadConnection(target.ConnectionName).DriverType));

        return MappingInference.TargetTypes(sourceDialect.ReadColumnType, targetDialect, sourceColumns);
    }

    /// <summary>
    /// What the SCD Type 2 writer's natural key would be for this mapping if nobody stated one — the
    /// source's primary key, said in the target's column names.
    /// <para>
    /// Beside <see cref="GetInferredTargetTypesAsync"/> because it is the same job: read the source's
    /// <see cref="ColumnMetadata"/> and answer a per-mapping question the SPA has no way to work out
    /// for itself. And through the same <see cref="NaturalKeyDerivation"/> helper
    /// <c>RunExecutor</c> injects with at run time, so what the Pipeline tab says would happen and what
    /// happens cannot quietly disagree.
    /// </para>
    /// <para>
    /// Reports why it derived nothing rather than answering with an empty list and no explanation:
    /// "there is no natural key here" and "you have not looked" are different answers, and only one of
    /// them means the operator has to type one.
    /// </para>
    /// </summary>
    public async Task<InferredNaturalKey> GetInferredNaturalKeyAsync(
        string replicationName, string mappingName, CancellationToken cancellationToken)
    {
        var (_, mapping, source, _) = LoadMapping(replicationName, mappingName);

        var (sourceConnection, sourceDriver) = await connections.OpenAsync(source.ConnectionName, CredentialRole.Read, cancellationToken);
        IReadOnlyList<ColumnMetadata> sourceColumns;
        try
        {
            sourceColumns = await sourceDriver.ListColumnsAsync(
                sourceConnection, source.Database, source.Schema, source.Table, cancellationToken);
        }
        finally
        {
            await sourceConnection.DisposeAsync();
        }

        return MappingInference.NaturalKey(sourceColumns, mapping, $"{source.Schema}.{source.Table}");
    }

    private (ReplicationTaskConfig Task, TableMappingConfig Mapping, SourceTableRef Source, TableRef Target) LoadMapping(
        string replicationName, string mappingName)
    {
        var task = configRepository.LoadReplicationTask(replicationName);
        var mapping = configRepository.LoadTableMapping(replicationName, mappingName);
        if (mapping.Sources.Count == 0 || mapping.Targets.Count == 0)
            throw new ConfigValidationException(
                $"Table mapping '{mapping.Name}' has {mapping.Sources.Count} source(s) and " +
                $"{mapping.Targets.Count} target(s) — provisioning plans a mapping of one or more sources and one or more targets.");

        // a mapping of several sources is planned from its first source: the target's shape is the same for every source (the replication-wide plan adds each source's own side);
        // a mapping of several targets is planned into its first target here, and the replication-wide plan plans every target
        var source = EndpointResolution.ResolveSource(task, mapping.Sources[0], configRepository.LoadConnection);
        var target = EndpointResolution.ResolveTarget(task, mapping.Targets[0], configRepository.LoadConnection);
        return (task, mapping, source, target);
    }

    /// <summary>
    /// Plans <see cref="ProvisioningActions.EnableSourceChangeCapture"/> against an already-open source
    /// connection.
    /// <para>
    /// Static, and taking the connection rather than opening one: the per-mapping
    /// Setup card and the replication-wide aggregate must plan from the exact same code, and the only
    /// way to guarantee that is for neither of them to own connection acquisition. See
    /// <see cref="GetReplicationPlanAsync"/>'s <see cref="ConnectionCache"/> for the caller that opens
    /// one connection per distinct source instead of one per mapping.
    /// </para>
    /// </summary>
    private static async Task<ProvisioningPlan> PlanEnableSourceChangeCaptureAsync(
        ReplicationTaskConfig task, TableMappingConfig mapping, SourceTableRef source,
        DbConnection sourceConnection, IDriver sourceDriver, CancellationToken cancellationToken)
    {
        if (sourceDriver is not IProvisioner provisioner)
            return Unsupported(ProvisioningActions.EnableSourceChangeCapture, sourceDriver.DriverType);

        // This mapping's effective reader — enabling change capture is planned for the reader that
        // will actually read this table, which a mapping may override.
        var reader = PipelineResolution.Reader(task, mapping);
        var request = new ProvisioningRequest(
            ProvisioningActions.EnableSourceChangeCapture, source, reader.Kind, reader.Options, []);
        return await provisioner.PlanAsync(sourceConnection, request, cancellationToken);
    }

    /// <summary>
    /// The target side's one plan.
    /// <para>
    /// "Create it" and "fix it" are two answers to one question — make the target fit — and which one
    /// applies is decided by whether the table exists, not by the operator. So this asks the driver for
    /// whichever is applicable and returns a single plan, which is why the card shows one Target panel
    /// rather than two that are never both relevant.
    /// </para>
    /// <para>
    /// **Not gated by the provisioning settings.** Those govern what a *pass* may do unattended; this
    /// card is where a person presses Apply deliberately, and refusing to show them what the change
    /// would be because automation is switched off would answer a question nobody asked.
    /// </para>
    /// </summary>
    /// <summary>
    /// Plans the target's one applicable action (create or alter) against already-open source and
    /// target connections. Static for the same reason as <see cref="PlanEnableSourceChangeCaptureAsync"/>
    /// beside it — see that method's doc.
    /// </summary>
    private static async Task<ProvisioningPlan> PlanTargetAsync(
        ReplicationTaskConfig task, TableMappingConfig mapping, SourceTableRef source, TableRef target,
        DbConnection sourceConnection, IDriver sourceDriver, DbConnection targetConnection, IDriver targetDriver,
        CancellationToken cancellationToken)
    {
        var sourceColumns = await sourceDriver.ListColumnsAsync(
            sourceConnection, source.Database, source.Schema, source.Table, cancellationToken);

        if (targetDriver is not IProvisioner provisioner)
            return Unsupported(ProvisioningActions.CreateTargetTable, targetDriver.DriverType);

        var (columns, identityWarnings) = ProvisioningColumnBuilder.Build(
            ResolveDialect(sourceDriver), ProvisioningColumnBuilder.WithLacking(sourceColumns, mapping).WithKey(mapping.PrimaryKey), mapping.ColumnMappings);

        // Extended with whatever the configured writer needs beyond the mapped columns — a snapshot's
        // marker, an SCD Type 2 target's version key and validity range. The same list the create and
        // alter planners already work from, rather than a second provisioning path.
        // The mapping's effective writer, not the replication's: a mapping that overrides its way onto
        // Scd2 needs the version columns in this plan, and the run that creates the table unattended
        // resolves the same way (see RunExecutor.EnsureTargetTableProvisionedAsync).
        var writerKind = PipelineResolution.Writer(task, mapping).Kind;
        var provisioned = HistorizedProvisioning.Extend(ProvisioningColumnBuilder.WithSourceColumn(columns, mapping.SourceColumn), writerKind);

        ProvisioningRequest Request(string action) => new(
            action, target, ReaderKind: null, ReaderOptions: new Dictionary<string, string>(), provisioned,
            writerKind);

        // Create first: its plan comes back Satisfied when the table already exists, which is exactly
        // when the alter plan is the one with something to say. The two are mutually exclusive, which
        // is why one panel is the right shape rather than two that are never both relevant.
        var create = await provisioner.PlanAsync(
            targetConnection, Request(ProvisioningActions.CreateTargetTable), cancellationToken);

        var plan = create.State is ProvisioningState.Missing or ProvisioningState.Unsupported
            ? create
            : await provisioner.PlanAsync(
                targetConnection, Request(ProvisioningActions.AlterTargetTable), cancellationToken);

        return plan with { Warnings = [.. identityWarnings, .. plan.Warnings] };
    }

    /// <summary>
    /// Records that the target has caught up with a mapping's pending renames.
    /// <para>
    /// Bookkeeping, not a latch. The planner reads the target's actual columns, so a step left
    /// unapplied because this write did not happen plans nothing next time round — the rename has
    /// already been done and the old name is gone. What it buys is a history that says what happened,
    /// rather than one that says a rename is still outstanding forever.
    /// </para>
    /// <para>
    /// Only after every step succeeded. A part-applied plan is exactly when the flags would be a lie,
    /// and re-planning against the target tells the truth for free.
    /// </para>
    /// </summary>
    private void MarkRenamesApplied(string replicationName, TableMappingConfig mapping)
    {
        var pending = mapping.ColumnMappings.SelectMany(c => c.Renames).Where(r => !r.Applied).ToList();
        if (pending.Count == 0)
            return;

        foreach (var rename in pending)
            rename.Applied = true;

        afterApply.RenamesApplied(replicationName, mapping, pending);
    }

    /// <summary>
    /// Puts the target's shape into the mapping's column cache (<c>TargetColumns</c>), now that Apply has vouched for it.
    /// <para>
    /// Writers read that cache and nowhere else, and the *unattended*
    /// provisioning path fills it. The Apply button runs the identical DDL through the
    /// identical planner and filled nothing — so the deliberate flow, previewing the DDL before
    /// running it, created its target correctly and then failed its own first run on an empty cache.
    /// </para>
    /// <para>
    /// **Read back from the catalog, not taken from the plan** — the same three reasons
    /// <c>RunExecutor.CacheProvisionedTargetColumnsAsync</c> gives: a <c>ProvisioningColumn</c> carries
    /// a canonical type rather than the native one the target rendered it to, carries no identity
    /// flag, and on the alter path names only the mapped columns. Through
    /// <see cref="MappingColumnReader"/> specifically, so what Apply caches is the same answer Refresh
    /// metadata would have given — one introspection path, so a cache cannot disagree with the editor
    /// beside it.
    /// </para>
    /// <para>
    /// What happens to the shape is <see cref="IMappingAfterApply.TargetColumnsRead"/>'s: on the Sync
    /// server one field of the current mapping file is updated (the same rule <c>LocalRunnerConfig</c>
    /// follows), on a runner it is a run output.
    /// </para>
    /// </summary>
    private async Task CacheTargetColumnsAsync(
        string replicationName, string mappingName, TableRef target, CancellationToken cancellationToken)
    {
        var read = await columnReader.ReadAsync(target, cancellationToken);

        // Nothing to record, on either count. A target that could not be read is not a target with no
        // columns, and an empty capture is a state the pipeline acts on — writing one would replace a
        // usable picture with a worse answer than the one that is there.
        if (read.Shape is not { } shape)
            return;

        afterApply.TargetColumnsRead(replicationName, mappingName, shape);
    }

    private static ProvisioningPlan Unsupported(string action, string driverType) =>
        new(action, ProvisioningState.Unknown, [], [$"The '{driverType}' driver does not support provisioning."]);

    /// <summary>
    /// Was a hardcoded per-engine switch here — MsSql/Postgres/DuckDb only, so it threw for MySQL,
    /// Oracle, and any descriptor/YAML-based driver (a JDBC connector included) the moment a mapping
    /// editor opened, regardless of anything the operator had configured. <c>RunExecutor.ResolveDialect</c>
    /// generalized via <see cref="IDialectProvider"/> specifically so a new driver never
    /// has to be remembered here; this one was never migrated to match, and MsSql-only setups never
    /// noticed because they never exercised any other branch. Same shape as
    /// <c>DbDataKit.Sync.Engine.RunExecutor.ResolveDialect</c> now, not just documented to match it.
    /// </summary>
    private static SqlDialect ResolveDialect(IDriver driver) =>
        (driver as IDialectProvider)?.Dialect
        ?? throw new InvalidOperationException($"The '{driver.DriverType}' driver does not name a SQL dialect.");
}

public sealed record ProvisioningPlanReport(ProvisioningPlan Source, ProvisioningPlan Target);

/// <param name="Fidelity">What the translation loses or approximates, when it does — the same note
/// the generated DDL carries as a warning, shown next to the type rather than only after a plan.</param>
/// <param name="Problem">Why there is no inferred type, when there isn't. Null and
/// <paramref name="TargetType"/> are never both set.</param>
public sealed record InferredColumnType(
    string SourceColumn, string SourceType, string? TargetType, string? Fidelity, string? Problem);

/// <param name="Columns">Target column names, in the order the source lists them. Empty when nothing
/// could be derived, in which case <paramref name="Problem"/> says why.</param>
/// <param name="Problem">Why there is no derived key, when there isn't. Never set alongside a
/// non-empty <paramref name="Columns"/>.</param>
public sealed record InferredNaturalKey(IReadOnlyList<string> Columns, string? Problem);

public sealed record ApplyStepResult(string Title, bool Succeeded, string? Error, double ElapsedMs);

public sealed record ApplyResult(IReadOnlyList<ApplyStepResult> Steps, ProvisioningState State);

// ---- One provisioning plan for the whole replication -----------------------------------

/// <summary>Which side of a mapping a step or exclusion belongs to — a source connection's DDL and a
/// target connection's DDL are never the same script, so every group and every excluded
/// mapping says which one it is.</summary>
public enum ProvisioningEndpointSide
{
    Source,
    Target,
}

/// <summary>
/// A step's id is a hash of what it *is* — never a position — because Apply re-plans from scratch and
/// matches the operator's selection back onto the fresh plan by this id. A position-based
/// id would make that match meaningless the instant the plan's shape changed between preview and Apply,
/// which on a page aggregating forty mappings is closer to the rule than the exception.
/// </summary>
public static class ProvisioningStepId
{
    // The ASCII Unit Separator — vanishingly unlikely to appear in a connection name, a database name
    // or generated DDL, so joining the four fields on it cannot make two distinct inputs hash the same.
    private const char SeparatorChar = '';

    public static string Compute(
        string connectionName, string database, ProvisioningStepScope scope, string commandText)
    {
        var input = string.Join(SeparatorChar, connectionName, database, scope, commandText);
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash);
    }
}

/// <param name="ContributingMappings">Every table mapping whose plan produced this exact statement
/// against this exact endpoint — a database-scope step commonly names several; a table-scope one
/// commonly names one.</param>
/// <param name="Automatic">True when the target's own <c>CreateTargetTableIfMissing</c> or
/// <c>AlterTargetTableColumnsIfMissingOrChanged</c> flag would apply this exact statement anyway on the
/// next unattended pass, for at least one contributing mapping. Shown and ticked regardless,
/// because a copied script that quietly omits a step the app *might* do later is a
/// half-configured database to whoever runs it by hand.</param>
public sealed record ReplicationProvisioningStep(
    string Id,
    string Title,
    string CommandText,
    string? Rationale,
    ProvisioningStepScope Scope,
    ProvisioningEndpointSide Side,
    bool Automatic,
    IReadOnlyList<string> ContributingMappings);

/// <summary>One script for one server: every step sharing this connection, database and side, ordered
/// database-scope before table-scope.</summary>
public sealed record ReplicationProvisioningGroup(
    string ConnectionName,
    string Database,
    ProvisioningEndpointSide Side,
    IReadOnlyList<ReplicationProvisioningStep> Steps);

/// <param name="Side">Null when the mapping itself could not be planned at all (not 1:1, an endpoint
/// that does not resolve) — the exclusion is not about either side in particular. Set when one side's
/// plan came back <see cref="ProvisioningState.Unsupported"/> or <see cref="ProvisioningState.Unknown"/>
/// while the other side may still have contributed steps normally.</param>
public sealed record ExcludedMapping(string MappingName, ProvisioningEndpointSide? Side, string Reason);

public sealed record ReplicationProvisioningPlan(
    IReadOnlyList<ReplicationProvisioningGroup> Groups, IReadOnlyList<ExcludedMapping> Excluded);

public enum ProvisioningStepOutcome
{
    Applied,
    Failed,

    /// <summary>The id was not in the freshly-recomputed plan at all — normal on a database this
    /// replication shares, meaning someone else already satisfied it between preview and Apply. Never a
    /// failure.</summary>
    NoLongerNeeded,

    /// <summary>Selected, but never reached because an earlier step in the batch failed:
    /// the batch is not a transaction and stops at the first failure rather than burying it under a
    /// cascade of consequences.</summary>
    NotAttempted,
}

/// <param name="Warning">Set when this is a <see cref="ProvisioningStepScope.Table"/> step and its
/// group's own <see cref="ProvisioningStepScope.Database"/> step(s) existed in the fresh plan but were
/// not selected — warned, never blocked, because the commonest reason to leave the database statement
/// unticked is that a DBA already ran it out of band.</param>
public sealed record ReplicationProvisioningStepResult(
    string Id, string Title, ProvisioningStepOutcome Outcome, string? Error, string? Warning, double ElapsedMs);

public sealed record ReplicationProvisioningApplyResult(IReadOnlyList<ReplicationProvisioningStepResult> Steps);
