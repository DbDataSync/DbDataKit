using DbDataKit.Catalog;
using DbDataKit.Metadata;
using TableRef = DbDataKit.Sync.Core.Config.TableRef;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;

namespace DbDataKit.Sync.Provisioning;

/// <summary>
/// The plan of what a replication needs of its two databases, made offline. The state of the target comes from the catalog cache of the project (<c>catalog-cache.yaml</c> at the root of the repository, format
/// <c>catalog-cache/2</c>, which has the databases, schemas, tables, columns and keys of each connection and where each was read, and no index or row) in place of the live catalog a Runner's planner reads, and the source's
/// columns are the mapping's own column cache. The statements are the product's own: <see cref="CreateTargetTablePlanner"/> and <see cref="AlterTargetTablePlanner"/>, which every driver's <see cref="IProvisioner"/> calls with
/// its dialect, so the DDL shown is the DDL a run would apply. It never opens a connection and writes nothing.
/// <para>
/// What it cannot say from a cache, it says: a reader that needs the source's cooperation (change tracking, a trigger, a logical slot) depends on the live server. With the source database's settings (the Runner's <c>facts</c>) a setting that is off is <c>missing</c> or
/// <c>unsupported</c>; what the settings do not say, and everything without them, is <c>unknown</c> with the reason; a connection
/// or table the cache does not hold is <c>unknown</c> (no entry for the connection) or planned as a create (the connection is cached and the table is not there).
/// </para>
/// </summary>
public static class CachedProvisioningPlan
{
    /// <summary>A step as the plan shows it: <see cref="DbDataKit.Schema.Planning.StructureStep"/>'s object, description, statement, risk (<c>safe</c>, <c>risky</c> or <c>destructive</c>) and reasons, and the step's scope (<c>database</c> or <c>table</c>).</summary>
    public sealed record Step(string Object, string Description, string Text, string Risk, IReadOnlyList<string> Reasons, string Scope);

    public sealed record SidePlan(string Action, string State, IReadOnlyList<Step> Steps, IReadOnlyList<string> Warnings);

    public sealed record Endpoint(string Connection, string Table);

    public sealed record MappingPlan(string Mapping, Endpoint? Source, Endpoint? Target, SidePlan? SourcePlan, SidePlan? TargetPlan, string? Excluded);

    public sealed record PlanReport(string Replication, string? CacheGeneratedAt, string? CacheServer, IReadOnlyList<MappingPlan> Mappings);

    /// <summary>What the Runner's <c>facts</c> read of one source connection: the database it opens and that database's settings (<see cref="ServerSettingNames"/>).</summary>
    public sealed record SourceSettings(string? Database, IReadOnlyDictionary<string, string> Settings);

    /// <summary>The plan of every mapping of the replication, offline; <paramref name="sources"/> holds what was read of a source connection, by its name.</summary>
    public static PlanReport Plan(ConfigRepository repository, ReplicationTaskConfig task, CatalogCacheFile cache, IReadOnlyDictionary<string, SourceSettings>? sources = null)
    {
        var mappings = new List<MappingPlan>();
        foreach (var mappingName in repository.ListTableMappings(task.Name).Order(StringComparer.Ordinal))
        {
            TableMappingConfig mapping;
            try { mapping = repository.LoadTableMapping(task.Name, mappingName); }
            catch (Exception ex) when (ex is ConfigValidationException or FileNotFoundException) { mappings.Add(new(mappingName, null, null, null, null, ex.Message)); continue; }
            if (mapping.Targets.Count < 2) { mappings.Add(PlanMapping(repository, task, mapping, cache, sources)); continue; }
            // one plan for each target of a mapping of several targets, each made from the same source
            foreach (var target in mapping.Targets)
                mappings.Add(PlanMapping(repository, task, mapping.WithOnlyTarget(target), cache, sources));
        }
        return new(task.Name, cache.GeneratedAt, string.Join(", ", cache.Connections.Values.Select(c => c.Read?.Server).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), mappings);
    }

    private static MappingPlan PlanMapping(ConfigRepository repository, ReplicationTaskConfig task, TableMappingConfig mapping, CatalogCacheFile cache, IReadOnlyDictionary<string, SourceSettings>? sources)
    {
        if (mapping.Sources.Count == 0 || mapping.Targets.Count != 1)
            return new(mapping.Name, null, null, null, null, $"The mapping has {mapping.Sources.Count} source(s) and {mapping.Targets.Count} target(s): provisioning plans a mapping of one or more sources and one target.");
        // a mapping of several sources is planned from its first source, whose columns make the target (each source shares them)
        var source = EndpointResolution.ResolveSource(task, mapping.Sources[0], repository.LoadConnection);
        var target = EndpointResolution.ResolveTarget(task, mapping.Targets[0], repository.LoadConnection);
        var from = new Endpoint(source.ConnectionName, $"{source.Schema}.{source.Table}");
        var to = new Endpoint(target.ConnectionName, $"{target.Schema}.{target.Table}");
        try
        {
            var sourceDialect = DialectOf(repository, source.ConnectionName, out var sourceNote);
            var targetDialect = DialectOf(repository, target.ConnectionName, out var targetNote);
            var sourcePlan = SourceSide(task, mapping, source, sources?.GetValueOrDefault(source.ConnectionName));
            if (targetDialect is null || sourceDialect is null)
                return new(mapping.Name, from, to, sourcePlan, Unknown(ProvisioningActions.CreateTargetTable, sourceNote ?? targetNote ?? "A driver of this mapping names no SQL dialect."), null);
            return new(mapping.Name, from, to, sourcePlan, TargetSide(task, mapping, target, sourceDialect, targetDialect, cache), null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ConfigValidationException or NotSupportedException or FileNotFoundException or ArgumentException)   // a planner refuses what it cannot write (a table with no column) with an ArgumentException
        {
            return new(mapping.Name, from, to, null, null, ex.Message);
        }
    }

    private static SqlDialect? DialectOf(ConfigRepository repository, string connectionName, out string? note)
    {
        note = null;
        var connection = repository.LoadConnection(connectionName);
        if (BuiltInSqlDialects.Find(connection.DriverType) is { } dialect) return dialect;
        note = $"The '{connection.DriverType}' driver of connection '{connectionName}' is not a built-in driver whose dialect is known offline (a descriptor or plugin driver is planned by the server).";
        return null;
    }

    /// <summary>
    /// The source's side: a reader that only reads (<see cref="BuiltInReaderEffects.OnlyReads"/>) needs nothing of the source, as every driver's planner answers; any other needs the live server. The database settings, when they were read of
    /// this database, settle what they can; the table's own state is never in them.
    /// </summary>
    private static SidePlan SourceSide(ReplicationTaskConfig task, TableMappingConfig mapping, TableRef source, SourceSettings? read)
    {
        const string Action = ProvisioningActions.EnableSourceChangeCapture;
        var reader = PipelineResolution.Reader(task, mapping);
        if (BuiltInReaderEffects.OnlyReads(reader.Kind))
            return new(Action, "satisfied", [], []);

        var apply = "Apply it on the Runner, or run the set's preflight to see the statements.";
        if (read is null || (!string.IsNullOrEmpty(source.Database) && !string.Equals(source.Database, read.Database, StringComparison.OrdinalIgnoreCase)))
            return Unknown(Action, $"The reader '{reader.Kind}' needs the source's own settings (change tracking, a trigger, wal_level), which a catalog cache does not hold: read the source's settings, or run the set's preflight.");

        bool? On(string name) => read.Settings.TryGetValue(name, out var value) ? value == ServerSettingNames.On : null;
        SidePlan Off(string what) => new(Action, "missing", [], [$"{what} is off for the database {read.Database}, and the reader '{reader.Kind}' needs it. {apply}"]);
        SidePlan Rest(string what) => Unknown(Action, $"The database {read.Database} has {what}. Whether the table does is the live server's to say: run the set's preflight.");

        switch (reader.Kind)
        {
            case BuiltInDriverKinds.MsSqlChangeTracking:
                if (On(ServerSettingNames.ChangeTracking) is false) return Off("Change tracking");
                if (reader.Options.TryGetValue(BuiltInDriverOptions.SnapshotIsolation, out var snapshot) && bool.TryParse(snapshot, out var wanted) && wanted && On(ServerSettingNames.SnapshotIsolation) is false)
                    return Off("Snapshot isolation");
                if (On(ServerSettingNames.ChangeTracking) is true) return Rest("change tracking on");
                break;
            case BuiltInDriverKinds.MsSqlCdc:
                if (On(ServerSettingNames.ChangeDataCapture) is false) return Off("Change data capture");
                if (On(ServerSettingNames.ChangeDataCapture) is true) return Rest("change data capture on");
                break;
            case BuiltInDriverKinds.PgLogicalSlot when read.Settings.TryGetValue(ServerSettingNames.WalLevel, out var level):
                if (!string.Equals(level, "logical", StringComparison.OrdinalIgnoreCase))
                    return new(Action, "unsupported", [], [$"The server's wal_level is '{level}', and logical decoding needs 'logical': a server setting that takes a restart."]);
                if (read.Settings.TryGetValue(ServerSettingNames.OutputPluginLibraries, out var allowed) && !allowed.Split(',').Select(a => a.Trim()).Contains(BuiltInDriverOptions.LogicalSlotPlugin, StringComparer.Ordinal))
                    return new(Action, "unsupported", [], [$"The server's output_plugin_libraries is '{allowed}', which does not include '{BuiltInDriverOptions.LogicalSlotPlugin}', so no slot can be made with it: add it and reload."]);
                return Rest("wal_level logical");
        }

        return Unknown(Action, $"The reader '{reader.Kind}' needs state of the source that its settings do not say: run the set's preflight.");
    }

    private static SidePlan TargetSide(ReplicationTaskConfig task, TableMappingConfig mapping, TableRef target, SqlDialect sourceDialect, SqlDialect targetDialect, CatalogCacheFile cache)
    {
        if (!cache.Connections.TryGetValue(target.ConnectionName, out var cached))
            return Unknown(ProvisioningActions.CreateTargetTable, $"The catalog cache has no entry for the connection '{target.ConnectionName}', so it cannot say whether the target table exists: refresh the cache of that connection.");
        var sourceColumns = mapping.SourceColumns.Select(c => new ColumnMetadata(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity) with { KeyOrdinal = c.KeyOrdinal }).ToList();
        if (sourceColumns.Count == 0)
            return Unknown(ProvisioningActions.CreateTargetTable, "The mapping has no cache of its source columns (sourceColumns), so the columns to create are not known: refresh the mapping's columns first.");
        var (columns, warnings) = ProvisioningColumnBuilder.Build(sourceDialect, sourceColumns.WithKey(mapping.PrimaryKey), mapping.ColumnMappings);
        var provisioned = HistorizedProvisioning.Extend(ProvisioningColumnBuilder.WithSourceColumn(columns, mapping.SourceColumn), PipelineResolution.Writer(task, mapping).Kind);

        var table = cached.Tables.FirstOrDefault(t => string.Equals(t.Schema, target.Schema, StringComparison.OrdinalIgnoreCase) && string.Equals(t.Name, target.Table, StringComparison.OrdinalIgnoreCase));
        ProvisioningPlan plan;
        if (table is null) plan = CreateTargetTablePlanner.Plan(targetDialect, target, provisioned);
        else
        {
            var existing = table.Columns.Select(c => new ColumnMetadata(c.Name, c.Type, c.Nullable, c.Key, false)).ToList();
            plan = AlterTargetTablePlanner.Plan(targetDialect, target, provisioned, existing);
        }
        return Describe(plan with { Warnings = [.. warnings, .. plan.Warnings, .. table is null ? [] : (IEnumerable<string>)["The catalog cache holds columns, types and nullability only: no index, foreign key or default is compared."], .. WhoRuns(task, mapping, plan)] });
    }

    /// <summary>
    /// Who runs the target's statements, as a pass of the run decides it: with <c>createTargetTableIfMissing</c> (or <c>alterTargetTableColumnsIfMissingOrChanged</c>) on, the first pass runs
    /// them; with it off, a pass never does and fails until the table is in shape, so the statements are applied by hand (the set's <c>provision</c> task) or the table is made otherwise.
    /// Design: docs/authoring-metadata.md#checking-before-production-preflight
    /// </summary>
    private static IEnumerable<string> WhoRuns(ReplicationTaskConfig task, TableMappingConfig mapping, ProvisioningPlan plan)
    {
        if (plan.State != ProvisioningState.Missing || plan.Steps.Count == 0) yield break;
        if (plan.Action == ProvisioningActions.CreateTargetTable)
            yield return ProvisioningResolution.CreateTargetTableIfMissing(task, mapping)
                ? "Create target table if missing is on: the first pass creates the table with this statement, or apply it now."
                : "Create target table if missing is off: a pass does not create the table and fails until it exists. Apply this statement (the replication's provisioning), create the table yourself, or turn the setting on.";
        else if (plan.Action == ProvisioningActions.AlterTargetTable)
            yield return ProvisioningResolution.AlterTargetTableColumns(task, mapping)
                ? "Alter target columns if missing or changed is on: each pass runs these statements before it writes, or apply them now."
                : "Alter target columns if missing or changed is off: a pass does not change the table. Apply these statements (the replication's provisioning), change the table yourself, or turn the setting on.";
    }

    private static SidePlan Describe(ProvisioningPlan plan) =>
        new(plan.Action, plan.State.ToString().ToLowerInvariant(), [.. plan.Steps.Select(s => new Step(s.Step.Object, s.Step.Description, s.Step.Text, s.Step.Risk.ToString().ToLowerInvariant(), s.Step.Reasons, s.Scope.ToString().ToLowerInvariant()))], plan.Warnings);

    private static SidePlan Unknown(string action, string why) => new(action, "unknown", [], [why]);
}
