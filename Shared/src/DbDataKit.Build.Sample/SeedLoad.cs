using System.Globalization;
using DbDataKit.Build.Core;
using DbDataKit.Build.Models;
using DbDataKit.Build.Targets.Ddl;
using DbDataKit.Dialect;
using DbDataKit.SampleData;
using DbDataKit.Transfer;

namespace DbDataKit.Build.Sample;

/// <summary>What a seed load changed, or would change, per table, the seed tables it created (or would create) because the connection lacked them, and the statements that create them, in the order they run.</summary>
public sealed record SeedLoadResult(IReadOnlyList<SeedChanges> Changes, IReadOnlyList<string> Created, IReadOnlyList<string> Statements);

/// <summary>
/// The load of a Build project's seeds (`seeds/`, the layout of `samples/`; `Shared/src/DbDataKit.SampleData/README.md`, "Seeds") into one connection, as a library call: the caller gives the seeds, the project's mapped
/// models and a write gate on the connection. A seed fills a mapped model: its columns, types and grain (the key) are the model's, and the table is on the connections the model names (the project's default connections
/// without them). The seeds run in DuckDB first (<see cref="Run"/>), so a seed that is refused (it reads `seed` or `scale`, its columns differ from the model, a key repeats) changes nothing. <see cref="LoadAsync"/> creates a
/// seed table the connection does not have yet from its mapped model, then matches the rows by key in one transaction: new keys inserted, changed rows updated, keys the seed no longer has deleted.
/// </summary>
public static class SeedLoad
{
    /// <summary>
    /// Runs the project's seeds in DuckDB and checks them against its mapped models; null when the project has no seed. A seed for a table that is no mapped model, or one the shared runner refuses, throws
    /// <see cref="SampleDataException"/> naming its file. The result holds every seed, so one seed may read another's table whichever connection each is on.
    /// </summary>
    public static SeedData? Run(TableQuerySet seeds, IReadOnlyList<DeclaredModel> mapped)
    {
        if (seeds.IsEmpty) return null;
        foreach (var (name, file) in seeds.Queries.Select(q => (q.Name, q.File)).Concat(seeds.Tables.Select(t => (t.Name, t.File))))
            if (!mapped.Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new SampleDataException($"{file} is a seed for `{name}`, which is not a mapped model of the project (there is no models/{name.Replace('.', '/')}.yml with kind: mapped); a seed supplies the rows of a table the project declares.");
        return Seeds.Run(seeds, SampleShapes.Of(mapped));
    }

    /// <summary>The seeds whose mapped model is on <paramref name="connection"/>: the model's `connections`, else the project's <paramref name="defaultConnections"/>. A view of <paramref name="all"/>, which keeps the data.</summary>
    public static SeedData On(SeedData all, IReadOnlyList<DeclaredModel> mapped, IReadOnlyList<string> defaultConnections, string connection)
    {
        var models = mapped.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        return all.Only(t => (models[t.Name].Connections ?? defaultConnections).Contains(connection, StringComparer.Ordinal));
    }

    /// <summary>
    /// Makes each table of <paramref name="seeds"/> hold exactly its seed's rows, through <paramref name="gate"/> (the connection's write login; its statements are recorded in the gate's log). A table the connection lacks is
    /// created first from its mapped model with <paramref name="ddl"/>. A dry run creates nothing and changes nothing: it counts on the tables that exist, and a table it would create counts every seed row as an insert.
    /// <paramref name="options"/> carries the seeds' delete guards and the seeds a person confirmed (<see cref="SeedLoadOptions.Default"/> without it: every seed has the default guard). <paramref name="beforeStructure"/>, when given, is
    /// told the statements that create the missing tables (none when every table exists) before anything is written, and stops the load by throwing: a caller that may run only statements a person approved checks them there.
    /// </summary>
    public static async Task<SeedLoadResult> LoadAsync(SeedData seeds, IReadOnlyList<DeclaredModel> mapped, WriteGate gate, ISqlDialect dialect, DdlGenerator ddl, bool dryRun, SeedLoadOptions? options = null, CancellationToken ct = default,
        Action<IReadOnlyList<string>>? beforeStructure = null)
    {
        options ??= SeedLoadOptions.Default;
        var models = mapped.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var missing = new List<SeedTable>();
        foreach (var t in seeds.Tables)
            if (!await ExistsAsync(gate, dialect, t.Name, ct).ConfigureAwait(false)) missing.Add(t);
        var created = missing.Select(t => t.Name).ToList();
        var structure = missing.SelectMany(t =>
        {
            var model = models[t.Name];
            var (schema, name) = DdlGenerator.Split(model.Name);
            var columns = model.Columns.Select(c => ddl.Map(model.Name, c)).ToList();
            return new[] { Ddl($"seed:{t.Name}:schema", ddl.CreateSchema(schema), t.Name), Ddl($"seed:{t.Name}:create", ddl.CreateTable(schema, name, columns), t.Name) };
        }).ToList();
        var statements = structure.Select(s => s.Text).ToList();
        if (!dryRun)
        {
            beforeStructure?.Invoke(statements);
            foreach (var statement in structure)
                await gate.ExecuteAsync(statement, ct).ConfigureAwait(false);
            return new SeedLoadResult(await SeedTarget.ApplyAsync(gate, dialect, seeds, options, ct).ConfigureAwait(false), created, statements);
        }

        // a dry run counts on the tables that exist; a table it would create gets every row of its seed
        using var existing = seeds.Only(t => !created.Contains(t.Name, StringComparer.OrdinalIgnoreCase));
        var planned = existing.Tables.Count > 0 ? await SeedTarget.PlanAsync(gate, dialect, existing, options, ct).ConfigureAwait(false) : [];
        return new SeedLoadResult([.. seeds.Tables.Select(t => planned.FirstOrDefault(p => p.Table == t.Name) ?? new SeedChanges(t.Name, t.File, t.Rows, t.Rows, 0, 0))], created, statements);
    }

    private static SqlStatement Ddl(string id, string text, string table) => new(id, text, [], new WriteIntent(id, WriteKind.Ddl, table));

    private static async Task<bool> ExistsAsync(WriteGate gate, ISqlDialect d, string table, CancellationToken ct)
    {
        var (schema, name) = DdlGenerator.Split(table);
        var s = d.ParameterName(0, "table_schema");
        var n = d.ParameterName(1, "table_name");
        var statement = new SqlStatement($"seed:{table}:exists", $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = {s} AND table_name = {n}",
            [new SqlParameter(s, "table_schema", CanonicalType.String(), schema), new SqlParameter(n, "table_name", CanonicalType.String(), name)],
            new WriteIntent($"seed:{table}:exists", WriteKind.None, table), StatementRole.Scalar);
        return Convert.ToInt64(await gate.ScalarAsync(statement, ct).ConfigureAwait(false) ?? 0L, CultureInfo.InvariantCulture) > 0;
    }
}
