using System.Data.Common;
using System.Globalization;
using DbDataKit.DataModel;
using DbDataKit.DataModel.Runner;
using DbDataKit.DataModel.Storage;
using DbDataKit.Dialect;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.SampleData;
using DbDataKit.Transfer;

namespace DbDataStore.Server;

/// <summary>
/// The seed loader of a model's deploy task in this runtime: the model's seeds (<c>seeds/&lt;model&gt;/&lt;entity&gt;</c>, the layout of sample data; <c>Shared/src/DbDataKit.SampleData/README.md</c>, "Seeds") run in DuckDB
/// against the entities' attributes (their types as DuckDB's, the entity's key), and each entity's table is made to hold exactly the seed's rows by key through the shared gate, in one transaction. The table's version column is the
/// target's own: an inserted row starts at 1 and an updated row's version goes up by one, as a write through the Store does. A seed is refused, naming its file, for an entity that keeps its history in dated versions (a key
/// has several rows there) and for a model whose instances share tables (every key starts with the instance). The rows are written without an audit row and without the model's rules: the seed is the project's own data.
/// </summary>
public sealed class StoreSeeds : IModelSeedLoader
{
    public async Task<IReadOnlyList<ModelSeedChange>> LoadAsync(DataModel model, string schema, string engine, string seedsRoot, DbConnection connection, bool dryRun, CancellationToken ct)
    {
        try
        {
            var set = Seeds.Load(seedsRoot);
            set = InSchema(Only(set, model.Name), model.Name, schema);
            if (set.IsEmpty) return [];
            if (model.Instances == InstanceMode.Column)
                throw new SampleDataException($"{FirstFile(set)}: the model {model.Name} keeps its instances in shared tables, where every key starts with the instance; seeds are loaded into a model whose instances have tables of their own.");
            foreach (var entity in model.Entities.Where(e => e.History == HistoryMode.EffectiveDated))
                if (set.Fills($"{schema}.{entity.Name}"))
                    throw new SampleDataException($"{FileOf(set, $"{schema}.{entity.Name}")}: `{entity.Name}` keeps its history in dated versions, so a key has several rows; a seed fills an entity that keeps one row per key.");

            var shapes = Shapes(model, schema);
            using var data = DbDataKit.SampleData.Seeds.Run(set, shapes);
            var dialect = DialectCatalog.For(new EngineId(engine));
            var gate = new WriteGate(new KeepOpen(new AdoWriteExecutor(connection, dialect)), new WriteGateOptions("store-seeds", new MemoryStatementLog()));
            await using (gate)
            {
                // the project's delete guards (seeds/delete-guards.yaml) by the model's tables, named for the schema the deploy writes; a seed with none gets the default
                var guards = SeedGuards.Load(seedsRoot)
                    .Where(g => g.Key.StartsWith(model.Name + ".", StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(g => schema + g.Key[model.Name.Length..], g => g.Value, StringComparer.OrdinalIgnoreCase);
                var options = new SeedLoadOptions(Guards: guards, VersionColumn: ModelStorage.VersionColumn);
                if (!dryRun)
                    return [.. (await SeedTarget.ApplyAsync(gate, dialect, data, options, ct).ConfigureAwait(false)).Select(Change)];
                // a dry run of a model whose tables are not there yet counts every seed row as an insert
                var missing = new List<string>();
                foreach (var t in data.Tables)
                    if (!await ExistsAsync(gate, dialect, t.Name, ct).ConfigureAwait(false)) missing.Add(t.Name);
                using var existing = data.Only(t => !missing.Contains(t.Name, StringComparer.OrdinalIgnoreCase));
                var planned = existing.Tables.Count > 0 ? await SeedTarget.PlanAsync(gate, dialect, existing, options, ct).ConfigureAwait(false) : [];
                return [.. data.Tables.Select(t => planned.FirstOrDefault(p => p.Table == t.Name) is { } p ? Change(p) : new ModelSeedChange(t.Name, t.File, t.Rows, t.Rows, 0, 0))];
            }
        }
        catch (SampleDataException ex)
        {
            throw new TaskFailureException(TaskFailureKind.Permanent, $"The seeds of {model.Name} were not loaded: {ex.Message}", inner: ex);
        }
    }

    private static ModelSeedChange Change(SeedChanges c) => new(c.Table, c.File, c.Rows, c.Inserted, c.Updated, c.Deleted);

    /// <summary>The seeds of one model: its own folder's queries and table files (a model's seeds are named <c>&lt;model&gt;.&lt;entity&gt;</c> by their folder).</summary>
    private static TableQuerySet Only(TableQuerySet set, string model)
    {
        bool Mine(string name) => name.StartsWith(model + ".", StringComparison.OrdinalIgnoreCase);
        return set with { Queries = [.. set.Queries.Where(q => Mine(q.Name))], Tables = [.. set.Tables.Where(t => Mine(t.Name))] };
    }

    /// <summary>
    /// The seeds named for the schema the deploy writes (the model's name by default, another for a copy or an instance in a schema of its own). A seed query that reads another seed's table by the model's name reads it
    /// under the schema it is loaded into only when the two are the same.
    /// </summary>
    private static TableQuerySet InSchema(TableQuerySet set, string model, string schema)
    {
        if (string.Equals(model, schema, StringComparison.Ordinal)) return set;
        string Renamed(string name) => schema + name[model.Length..];
        return set with { Queries = [.. set.Queries.Select(q => q with { Name = Renamed(q.Name) })], Tables = [.. set.Tables.Select(t => t with { Name = Renamed(t.Name) })] };
    }

    /// <summary>The entities of the model as the seed runner's table shapes: <c>schema.entity</c>, the attributes with DuckDB's type for each, NOT NULL for a required or key attribute, and the entity's key.</summary>
    internal static IReadOnlyList<TableShape> Shapes(DataModel model, string schema)
    {
        var duck = DialectCatalog.For(EngineId.DuckDb);
        return [.. model.Entities.Select(e => new TableShape($"{schema}.{e.Name}",
            [.. e.Attributes.Select(a =>
            {
                var type = duck.ColumnType(a.Canonical);
                if (!type.IsMapped) throw new SampleDataException($"`{e.Name}.{a.Name}` is `{a.Type}`, which a seed cannot hold ({type.Note}).");
                return new ColumnShape(a.Name, type.Result!, !(a.Required || e.Key.Contains(a.Name)));
            })],
            e.Key))];
    }

    private static string FirstFile(TableQuerySet set) => set.Queries.Select(q => q.File).Concat(set.Tables.Select(t => t.File)).First();

    private static string FileOf(TableQuerySet set, string table) => set.Find(table)?.File ?? set.FindTable(table)?.File ?? table;

    private static async Task<bool> ExistsAsync(WriteGate gate, ISqlDialect d, string table, CancellationToken ct)
    {
        var dot = table.IndexOf('.');
        var s = d.ParameterName(0, "table_schema");
        var n = d.ParameterName(1, "table_name");
        var statement = new SqlStatement($"seed:{table}:exists", $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = {s} AND table_name = {n}",
            [new SqlParameter(s, "table_schema", CanonicalType.String(), table[..dot]), new SqlParameter(n, "table_name", CanonicalType.String(), table[(dot + 1)..])],
            new WriteIntent($"seed:{table}:exists", WriteKind.None, table), StatementRole.Scalar);
        return Convert.ToInt64(await gate.ScalarAsync(statement, ct).ConfigureAwait(false) ?? 0L, CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>The gate over the deploy's own connection: disposing the gate leaves the connection to the task, which closes it.</summary>
    private sealed class KeepOpen(IWriteExecutor inner) : IWriteExecutor
    {
        public Task BeginAsync(CancellationToken ct) => inner.BeginAsync(ct);
        public Task CommitAsync(CancellationToken ct) => inner.CommitAsync(ct);
        public Task RollbackAsync(CancellationToken ct) => inner.RollbackAsync(ct);
        public Task<long> ExecuteAsync(SqlStatement s, CancellationToken ct) => inner.ExecuteAsync(s, ct);
        public Task<object?> ScalarAsync(SqlStatement s, CancellationToken ct) => inner.ScalarAsync(s, ct);
        public Task<bool> TryLockAsync(string r, bool shared, CancellationToken ct) => inner.TryLockAsync(r, shared, ct);
        public Task UnlockAsync(string r, bool shared, CancellationToken ct) => inner.UnlockAsync(r, shared, ct);
        public ValueTask DisposeAsync() => new(inner.RollbackAsync(CancellationToken.None));
    }
}
