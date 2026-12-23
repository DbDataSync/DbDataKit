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

namespace DbDataStore.Runtime;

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
            // the model's own seeds, named for the schema, refused for dated entities and shared-table instances as the Workspace's preview refuses them
            var set = ModelSeedSet.Of(Seeds.Load(seedsRoot), model, schema);
            if (set.IsEmpty) return [];

            var shapes = ModelSeedSet.Shapes(model, schema);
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
