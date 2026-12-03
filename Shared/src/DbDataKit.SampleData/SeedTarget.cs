using System.Data.Common;
using System.Globalization;
using DbDataKit.Dialect;
using DbDataKit.Transfer;

namespace DbDataKit.SampleData;

/// <summary>
/// What loading a seed does, or would do, to its table in the target: the seed's rows and how many target rows are inserted, updated and deleted.
/// <paramref name="TargetRows"/> is how many rows the table held before the load; <paramref name="GuardRefuses"/> says the seed's delete guard refuses
/// the deletes and the load waits for a confirmation of this seed.
/// </summary>
public sealed record SeedChanges(string Table, string File, long Rows, long Inserted, long Updated, long Deleted, long TargetRows = 0, bool GuardRefuses = false);

/// <summary>
/// How a load treats deletes: the delete guard of each seed by its table (<c>schema.table</c>; a seed with none gets the default, at most half of its
/// table's rows), and the seeds a person confirmed, whose guard is not checked on this load.
/// </summary>
public sealed record SeedLoadOptions(IReadOnlyDictionary<string, DeleteGuard>? Guards = null, IReadOnlySet<string>? Confirmed = null)
{
    public static readonly SeedLoadOptions Default = new();

    /// <summary>The guard of a seed's table: its own, or the default ratio guard (0.5).</summary>
    public DeleteGuard GuardOf(string table) =>
        Guards is not null && Guards.FirstOrDefault(g => string.Equals(g.Key, table, StringComparison.OrdinalIgnoreCase)) is { Value: { } found } ? found : new DeleteGuard();

    public bool IsConfirmed(string table) => Confirmed is not null && Confirmed.Any(c => string.Equals(c, table, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A seed load that would delete more of a table's rows than the seed's delete guard allows; nothing was changed. Counts only, never values.</summary>
public sealed class SeedDeleteGuardException(string table, string file, long targetRows, long deleted, double maxRatio)
    : SampleDataException($"{file}: loading `{table}` would delete {deleted} of its {targetRows} row(s), more than its delete guard allows ({maxRatio:P0}). Nothing was changed. Confirm this seed to load it anyway, or set its guard in {SeedGuards.File}.")
{
    public string Table { get; } = table;
    public long TargetRows { get; } = targetRows;
    public long Deleted { get; } = deleted;
}

/// <summary>
/// Makes the tables of a target hold exactly the rows of their seeds, matched by the key of each table's model: a row whose key the table does not
/// hold is inserted, a row whose key it holds with other values is updated, and a row of the table whose key no seed row has is deleted. The seed
/// owns the whole table. Every statement runs through the caller's <see cref="WriteGate"/> (its checks and its statement log), and all the tables
/// of one load change in one transaction: a load that fails changes nothing.
/// </summary>
/// <remarks>
/// Built from the shared transfer pieces: each seed's rows go into a temporary staging table (<see cref="GenericStagingProvider"/>, batched
/// INSERTs), the strategy <c>key_reconcile_delete</c> deletes the keys the seed no longer has (the seed's delete guard, <see cref="SeedLoadOptions"/>,
/// is checked from the staged counts before any delete), and the staged update and insert of <see cref="ScopedStatements"/> write the rest, each engine's own UPDATE form
/// included. Before them, the staged rows that the table already holds unchanged are marked, so the update touches only changed rows and the
/// counts say what changed. The target tables exist already: the deploy that loads the seeds creates the model's tables first.
/// </remarks>
public static class SeedTarget
{
    /// <summary>The staging table's column that marks a seed row the target already holds with the same values.</summary>
    internal const string MarkerColumn = "__seed_row";
    private const string Unchanged = "same";
    private const string Staged = "load";

    /// <summary>The changes <c>ApplyAsync</c> would make, counted without changing the target: the seeds are staged in a transaction that is rolled back.</summary>
    public static Task<IReadOnlyList<SeedChanges>> PlanAsync(WriteGate gate, ISqlDialect dialect, SeedData seeds, CancellationToken ct = default) =>
        RunAsync(gate, dialect, seeds, SeedLoadOptions.Default, apply: false, ct);

    /// <summary>The changes a load would make, with each seed's delete guard checked: <see cref="SeedChanges.GuardRefuses"/> marks a seed that needs a confirmation.</summary>
    public static Task<IReadOnlyList<SeedChanges>> PlanAsync(WriteGate gate, ISqlDialect dialect, SeedData seeds, SeedLoadOptions options, CancellationToken ct = default) =>
        RunAsync(gate, dialect, seeds, options, apply: false, ct);

    /// <summary>Makes each seed's table in the target match the seed, in one transaction, and returns what changed per table.</summary>
    public static Task<IReadOnlyList<SeedChanges>> ApplyAsync(WriteGate gate, ISqlDialect dialect, SeedData seeds, CancellationToken ct = default) =>
        RunAsync(gate, dialect, seeds, SeedLoadOptions.Default, apply: true, ct);

    /// <summary>
    /// Loads the seeds with their delete guards: a seed that would delete more of its table than its guard allows, and that <paramref name="options"/>
    /// does not confirm, stops the load with a <see cref="SeedDeleteGuardException"/> before anything is deleted, and nothing changes.
    /// </summary>
    public static Task<IReadOnlyList<SeedChanges>> ApplyAsync(WriteGate gate, ISqlDialect dialect, SeedData seeds, SeedLoadOptions options, CancellationToken ct = default) =>
        RunAsync(gate, dialect, seeds, options, apply: true, ct);

    private sealed record StagedSeed(SeedTable Seed, TableName Target, TransferSchema Schema, StagingTable Stage, ScopedApplySpec Spec)
    {
        public long Inserted { get; set; }
        public long Updated { get; set; }
        public long Deleted { get; set; }
        public long TargetRows { get; set; }
        public bool GuardRefuses { get; set; }
    }

    private static async Task<IReadOnlyList<SeedChanges>> RunAsync(WriteGate gate, ISqlDialect d, SeedData seeds, SeedLoadOptions options, bool apply, CancellationToken ct)
    {
        var staging = new GenericStagingProvider(gate, d, new StagingPolicy { Prefix = "seed_", RunScoped = true, Lifecycle = StagingLifecycle.DropAlways });
        var schemas = seeds.Tables.Select(t => (Seed: t, Schema: SchemaOf(t))).ToList();
        await gate.BeginTransactionAsync("seeds", ct);
        var open = true;
        try
        {
            var staged = new List<StagedSeed>();
            foreach (var (seed, schema) in schemas)
                staged.Add(await Step(seed, () => StageAsync(gate, d, staging, seeds, seed, schema, ct)));
            foreach (var s in staged)
            {
                var guard = options.GuardOf(s.Seed.Name);
                s.GuardRefuses = !options.IsConfirmed(s.Seed.Name) && !guard.Allows(s.TargetRows, s.Deleted);
            }
            if (apply && staged.FirstOrDefault(s => s.GuardRefuses) is { } refused)
                throw new SeedDeleteGuardException(refused.Seed.Name, refused.Seed.File, refused.TargetRows, refused.Deleted, options.GuardOf(refused.Seed.Name).MaxRatio);
            if (apply)
            {
                // deletes first, the tables read last first; then updates and inserts in the order the seeds ran
                for (var i = staged.Count - 1; i >= 0; i--)
                {
                    var s = staged[i];
                    s.Deleted = await Step(s.Seed, () => DeleteAsync(gate, d, s, ct));
                }
                foreach (var s in staged)
                    (s.Updated, s.Inserted) = await Step(s.Seed, () => WriteAsync(gate, d, s, ct));
            }
            foreach (var s in staged) await Step(s.Seed, async () => { await staging.DropAsync(s.Stage, ct); return 0; });
            if (apply) await gate.CommitAsync("seeds", ct);
            else await gate.RollbackAsync("seeds", ct);
            open = false;
            return staged.Select(s => new SeedChanges(s.Seed.Name, s.Seed.File, s.Seed.Rows, s.Inserted, s.Updated, s.Deleted, s.TargetRows, s.GuardRefuses)).ToList();
        }
        catch
        {
            if (open)
            {
                try { await gate.RollbackAsync("seeds", CancellationToken.None); }
                catch (Exception rollback) when (rollback is DbException or GateRefusedException or InvalidOperationException) { /* the load's own error is the one to report */ }
            }
            throw;
        }
    }

    /// <summary>Runs one table's step; a database error becomes a <see cref="SampleDataException"/> naming the seed's file and table, the driver's error inside it.</summary>
    private static async Task<T> Step<T>(SeedTable seed, Func<Task<T>> step)
    {
        try { return await step(); }
        catch (DbException ex)
        {
            // the type and the driver's error number only: a driver's message can quote the target's rows
            var code = ex.ErrorCode != 0 ? $" (error {ex.ErrorCode.ToString(CultureInfo.InvariantCulture)})" : "";
            throw new SampleDataException($"{seed.File}: `{seed.Name}` could not be loaded into the target: {ex.GetType().Name}{code}. Nothing was changed.", ex);
        }
    }

    /// <summary>The table's columns as the transfer pieces type them, from the DuckDB types of its model; the key from the model.</summary>
    private static TransferSchema SchemaOf(SeedTable seed)
    {
        var duck = DialectCatalog.For(EngineId.DuckDb);
        return new TransferSchema(seed.Shape.Columns.Select(c =>
        {
            var type = duck.ToCanonical(c.Type.Trim());
            if (!type.IsMapped)
                throw new SampleDataException($"{seed.File}: the column `{c.Name}` of `{seed.Name}` is {c.Type}, which cannot be loaded into a target ({type.Note}).");
            return new TransferColumn(c.Name, type.Result!, c.Nullable, seed.Shape.Key.Contains(c.Name, StringComparer.OrdinalIgnoreCase));
        }));
    }

    private static TableName TargetOf(SeedTable seed)
    {
        var i = seed.Name.LastIndexOf('.');
        return i < 0 ? new TableName(null, seed.Name) : new TableName(seed.Name[..i], seed.Name[(i + 1)..]);
    }

    /// <summary>Stages the seed's rows, marks the ones the target holds unchanged and counts what the apply would do.</summary>
    private static async Task<StagedSeed> StageAsync(WriteGate gate, ISqlDialect d, GenericStagingProvider staging, SeedData seeds, SeedTable seed, TransferSchema schema, CancellationToken ct)
    {
        var target = TargetOf(seed);
        await RequireTableAsync(gate, d, seed, target, ct);
        var stageSchema = new TransferSchema([.. schema.Columns, new TransferColumn(MarkerColumn, CanonicalType.String(8, unicode: false))]);
        var stage = await staging.CreateAsync(new StagingRequest(target, stageSchema, gate.RunId.ToString("N"), PreferTemporary: true, Lifecycle: StagingLifecycle.DropAlways), ct);
        await staging.LoadAsync(stage, Rows(seeds, seed, stageSchema), ct);

        var spec = new ScopedApplySpec
        {
            Target = target,
            Stage = stage.Name,
            Columns = [.. schema.Columns.Select(c => c.Name)],
            KeyColumns = [.. schema.Keys.Select(k => k.Name)],
            Marker = new OperationMarker(MarkerColumn, Unchanged),
        };
        var s = new StagedSeed(seed, target, schema, stage, spec);
        await gate.ExecuteAsync(MarkUnchanged(d, s), ct);

        var tgt = d.QuoteQualified(target.Parts);
        var stg = d.QuoteQualified(stage.Name.Parts);
        var match = KeyMatch(d, s, "tgt", "src");
        s.Inserted = await CountAsync(gate, s, "inserts", $"SELECT COUNT(*) FROM {stg} src WHERE NOT EXISTS (SELECT 1 FROM {tgt} tgt WHERE {match})", ct);
        s.Updated = await CountAsync(gate, s, "updates", $"SELECT COUNT(*) FROM {stg} src WHERE src.{d.Quote(MarkerColumn)} <> '{Unchanged}' AND EXISTS (SELECT 1 FROM {tgt} tgt WHERE {match})", ct);
        s.Deleted = await CountAsync(gate, s, "deletes", $"SELECT COUNT(*) FROM {tgt} tgt WHERE NOT EXISTS (SELECT 1 FROM {stg} src WHERE {match})", ct);
        s.TargetRows = await CountAsync(gate, s, "rows", $"SELECT COUNT(*) FROM {tgt} tgt", ct);
        return s;
    }

    /// <summary>
    /// Refuses a seed whose table the target does not have, naming it: the deploy creates the model's tables before it loads the seeds. A table
    /// named with no schema is left to the engine's default schema and not looked up.
    /// </summary>
    private static async Task RequireTableAsync(WriteGate gate, ISqlDialect d, SeedTable seed, TableName target, CancellationToken ct)
    {
        if (target.Schema is null) return;
        var s = d.ParameterName(0, "table_schema");
        var t = d.ParameterName(1, "table_name");
        var text = $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = {s} AND table_name = {t}";
        var statement = new SqlStatement($"seed:{seed.Name}:exists", text,
            [new SqlParameter(s, "table_schema", CanonicalType.String(), target.Schema), new SqlParameter(t, "table_name", CanonicalType.String(), target.Table)],
            new WriteIntent($"seed:{seed.Name}:exists", WriteKind.None, target.ToString()), StatementRole.Scalar);
        if (Convert.ToInt64(await gate.ScalarAsync(statement, ct) ?? 0L, CultureInfo.InvariantCulture) == 0)
            throw new SampleDataException($"{seed.File}: the target has no table `{seed.Name}`; the model's tables are created before their seeds are loaded. Nothing was changed.");
    }

    private static async IAsyncEnumerable<DataBatch> Rows(SeedData seeds, SeedTable seed, TransferSchema stageSchema)
    {
        foreach (var batch in seeds.Batches(seed, 1000))
            yield return new RowDataBatch(stageSchema, batch.Select(r => (object?[])[.. r, Staged]).ToList());
        await Task.CompletedTask;
    }

    /// <summary>
    /// Marks each staged row whose key the target holds with the same values in every column. Values are compared as the engine compares them,
    /// except that text on SQL Server is compared by its binary collation and by its length in bytes, so a change of case or accent and a
    /// trailing space gained or lost are changes there too, as they are on PostgreSQL: SQL Server's <c>=</c> ignores trailing spaces under
    /// every collation. The length is taken of the text as <c>nvarchar</c>, so a <c>varchar</c> target and the staged <c>nvarchar</c> agree;
    /// Fabric has no <c>nvarchar</c> and both sides are its UTF-8 <c>varchar</c>.
    /// </summary>
    private static SqlStatement MarkUnchanged(ISqlDialect d, StagedSeed s)
    {
        var stg = d.QuoteQualified(s.Stage.Name.Parts);
        var tgt = d.QuoteQualified(s.Target.Parts);
        var tsql = d.Id == EngineId.SqlServer || d.Id == EngineId.Fabric;
        IEnumerable<string> Values(string alias, TransferColumn c)
        {
            var column = $"{alias}.{d.Quote(c.Name)}";
            if (!tsql || c.Type.Kind != CanonicalKind.String)
            {
                yield return column;
                yield break;
            }
            yield return column + " COLLATE Latin1_General_100_BIN2";
            yield return d.Id == EngineId.Fabric ? $"DATALENGTH({column})" : $"DATALENGTH(CAST({column} AS NVARCHAR(MAX)))";
        }
        string Select(string alias) => string.Join(", ", s.Schema.Columns.SelectMany(c => Values(alias, c)));
        var same = $"EXISTS (SELECT {Select("tgt")} INTERSECT SELECT {Select("src")})";
        var where = $"WHERE EXISTS (SELECT 1 FROM {tgt} tgt WHERE {KeyMatch(d, s, "tgt", "src")} AND {same})";
        var set = $"{d.Quote(MarkerColumn)} = '{Unchanged}'";
        var text = tsql ? $"UPDATE src SET {set} FROM {stg} src {where}" : $"UPDATE {stg} AS src SET {set} {where}";
        return new SqlStatement($"seed:{s.Seed.Name}:mark", text, [], new WriteIntent($"seed:{s.Seed.Name}:mark", WriteKind.Update, s.Stage.Name.ToString()));
    }

    private static string KeyMatch(ISqlDialect d, StagedSeed s, string left, string right) =>
        string.Join(" AND ", s.Schema.Keys.Select(k => $"{left}.{d.Quote(k.Name)} = {right}.{d.Quote(k.Name)}"));

    private static async Task<long> CountAsync(WriteGate gate, StagedSeed s, string what, string text, CancellationToken ct)
    {
        var id = $"seed:{s.Seed.Name}:{what}";
        var statement = new SqlStatement(id, text, [], new WriteIntent(id, WriteKind.None, s.Target.ToString()), StatementRole.Scalar);
        return Convert.ToInt64(await gate.ScalarAsync(statement, ct) ?? 0L, CultureInfo.InvariantCulture);
    }

    /// <summary>Deletes the target rows whose key the seed does not have: the strategy <c>key_reconcile_delete</c>, inside the load's transaction. The seed's own guard was checked before any delete, so the strategy's is off.</summary>
    private static async Task<long> DeleteAsync(WriteGate gate, ISqlDialect d, StagedSeed s, CancellationToken ct)
    {
        var request = new ApplyRequest(s.Target, s.Stage.Name, s.Schema, Options: new ApplyOptions { Guard = DeleteGuard.None });
        var set = StrategyCatalog.Get(StrategyNames.KeyReconcileDelete).Build(request, d) with { Transactional = false };
        return (await gate.RunAsync(set, ct)).RowsDeleted;
    }

    /// <summary>Updates the changed rows and inserts the new ones (the staged update and insert, which leave out the rows marked unchanged).</summary>
    private static async Task<(long Updated, long Inserted)> WriteAsync(WriteGate gate, ISqlDialect d, StagedSeed s, CancellationToken ct)
    {
        var syntax = StatementSyntax.From(d);
        long updated = 0;
        if (ScopedStatements.StagedUpdate(syntax, s.Spec) is { } update)
            updated = await gate.ExecuteAsync(Statement(update, $"seed:{s.Seed.Name}:update", WriteKind.Update, s), ct);
        var inserted = await gate.ExecuteAsync(Statement(ScopedStatements.StagedInsert(syntax, s.Spec), $"seed:{s.Seed.Name}:insert", WriteKind.Insert, s), ct);
        return (updated, inserted);
    }

    /// <summary>A statement of the staged apply; it has no parameters (no scope and no ordinal slice).</summary>
    private static SqlStatement Statement(BuiltStatement built, string id, WriteKind kind, StagedSeed s) =>
        new(id, built.Text, [], new WriteIntent(id, kind, s.Target.ToString()));
}
