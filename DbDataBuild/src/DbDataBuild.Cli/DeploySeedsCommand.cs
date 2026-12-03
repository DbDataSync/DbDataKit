using System.Globalization;
using DbDataBuild.Core;
using DbDataBuild.Execution;
using DbDataBuild.Models;
using DbDataBuild.Sample;
using DbDataBuild.Targets;
using DbDataBuild.Targets.Ddl;
using DbDataKit.Dialect;
using DbDataKit.SampleData;
using DbDataKit.Transfer;

namespace DbDataBuild.Cli;

/// <summary>
/// `dbdatabuild connection deploy &lt;connection&gt; --seeds` (effect: target writes): makes the tables of the project's seeds on a connection hold exactly the seeds' rows (`seeds/`, the layout of `samples/`;
/// `Shared/src/DbDataKit.SampleData/README.md`, "Seeds"). A seed fills a mapped model: its columns, types and grain (the key) are the model's, and the table is on the connections the model names (the project's default
/// connections without them). The seeds run in DuckDB first, so a seed that is refused (it reads `seed` or `scale`, its columns differ from the model, a key repeats) changes nothing. A seed table the connection does not have
/// yet is created from the mapped model, as `connection sample-data` creates one; then the rows are matched by key in one transaction: new keys inserted, changed rows updated, keys the seed no longer has deleted.
/// A dry run runs the seeds and counts what the load would change without changing it (the counts need the write login; without it, it lists the seeds and their rows).
/// </summary>
internal static class DeploySeedsCommand
{
    /// <summary>The seeds of a project, run and checked, and the part of them whose tables are on one connection.</summary>
    internal sealed class Prepared(SeedData all, SeedData here, IReadOnlyDictionary<string, DeclaredModel> models) : IDisposable
    {
        public SeedData Here { get; } = here;
        public IReadOnlyDictionary<string, DeclaredModel> Models { get; } = models;
        public void Dispose() { Here.Dispose(); all.Dispose(); }
    }

    /// <summary>
    /// The project's seeds run in DuckDB and checked against its mapped models, with the tables of <paramref name="connection"/> picked out; null when the project has no seed. A seed that is refused throws
    /// <see cref="SampleDataException"/> naming its file.
    /// </summary>
    internal static Prepared? Prepare(string root, ProjectConfig config, string connection, TextWriter error)
    {
        var set = Seeds.Load(root);
        if (set.IsEmpty) return null;
        foreach (var warning in set.Warnings) error.WriteLine($"warning: {warning}");
        var mapped = ProjectContext.Load(root).Project.MappedModels;
        foreach (var name in set.Queries.Select(q => (q.Name, q.File)).Concat(set.Tables.Select(t => (t.Name, t.File))))
            if (!mapped.Any(m => string.Equals(m.Name, name.Name, StringComparison.OrdinalIgnoreCase)))
                throw new SampleDataException($"{name.File} is a seed for `{name.Name}`, which is not a mapped model of the project (there is no models/{name.Name.Replace('.', '/')}.yml with kind: mapped); a seed supplies the rows of a table the project declares.");
        var models = mapped.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var all = Seeds.Run(set, SampleShapes.Of(mapped));
        var here = all.Only(t => (models[t.Name].Connections ?? config.DefaultConnections).Contains(connection, StringComparer.Ordinal));
        return new Prepared(all, here, models);
    }

    public static int Run(CommandSpec spec, string root, string? targetArg, bool dryRun, TextWriter output, TextWriter error, Func<string, string?> env)
    {
        var diags = new List<Diagnostic>();
        var config = ProjectConfigLoader.LoadFromProject(root, diags);
        foreach (var d in diags.Where(d => d.Severity == Severity.Error)) error.Diag(d);
        if (diags.Any(d => d.Severity == Severity.Error)) return CliApp.ExitFindings;
        var connection = CommandTargets.Resolve(config, targetArg, error);
        if (connection == null) return CliApp.ExitUsage;

        var (write, missing) = LoginSettings.FromEnvironment(connection, Login.Write, env);
        if (missing != null && !dryRun)
        {
            output.WriteLine($"{ProductInfo.Cli} {spec.Name} --seeds  |  effect: {spec.Effect.Describe()}  |  {spec.Marks}  |  connection: {connection.Name}  |  login: none");
            error.Diag(missing);
            return CliApp.ExitFindings;
        }
        output.WriteLine($"{ProductInfo.Cli} {spec.Name} --seeds  |  effect: {spec.Effect.Describe()}  |  {spec.Marks}{(dryRun ? " (DRY RUN: nothing will be changed)" : "")}  |  connection: {connection.Name}  |  login: {write?.Describe() ?? "none"}");
        output.Payload("connection", connection.Name);
        output.Payload("dry_run", dryRun);

        Prepared? prepared;
        try { prepared = Prepare(root, config, connection.Name, error); }
        catch (SampleDataException ex) { error.WriteLine(ex.Message); output.WriteLine("Nothing was changed."); return CliApp.ExitFindings; }
        using var _ = prepared;
        if (prepared is null || prepared.Here.Tables.Count == 0)
        {
            output.Payload("seeds", Array.Empty<object>());
            output.WriteLine(prepared is null ? $"The project has no seeds ({Seeds.Folder}/)." : $"No seed fills a table on `{connection.Name}`.");
            return CliApp.ExitOk;
        }

        if (write is null)
        {
            // a dry run without the write login: the seeds ran and were checked; what they would change is counted on the target with the write login
            output.Payload("seeds", prepared.Here.Tables.Select(t => new { table = t.Name, file = t.File, rows = t.Rows }).ToList());
            output.WriteLine($"{prepared.Here.Tables.Count} seed(s) checked:");
            foreach (var t in prepared.Here.Tables) output.WriteLine($"  {t.Name,-32} {t.Rows,10} row(s)  {t.File}");
            output.WriteLine("Nothing was changed. The write login counts what a load would insert, update and delete.");
            return CliApp.ExitOk;
        }

        var runId = Guid.NewGuid();
        IReadOnlyList<SeedChanges> changes;
        IReadOnlyList<string> created;
        try
        {
            using var log = new FileStatementLog(InitCommand.StatementLogPath(root, env), dryRun ? "deploy-seeds-dry-run" : "deploy-seeds", runId);
            output.WriteLine($"Statement log: {Path.GetRelativePath(root, log.Path)}");
            (changes, created) = Task.Run(() => LoadAsync(prepared, config, connection.Name, write, dryRun, log, runId)).GetAwaiter().GetResult();
        }
        catch (SampleDataException ex) { error.WriteLine(ex.Message); output.WriteLine("Nothing was changed."); return CliApp.ExitFindings; }
        catch (DbDataKit.Transfer.GateRefusedException ex) { error.WriteLine(ex.Message); output.WriteLine("Nothing was changed."); return CliApp.ExitFindings; }
        catch (DdlUnsupportedException ex) { error.Diag(ex.Diagnostic); output.WriteLine("Nothing was changed."); return CliApp.ExitFindings; }

        output.Payload("seeds", changes.Select(c => new { table = c.Table, file = c.File, rows = c.Rows, inserted = c.Inserted, updated = c.Updated, deleted = c.Deleted, created = created.Contains(c.Table, StringComparer.OrdinalIgnoreCase) }).ToList());
        output.WriteLine($"{changes.Count} seed(s){(dryRun ? ", what a load would change" : "")}:");
        foreach (var c in changes)
            output.WriteLine($"  {c.Table,-32} {c.Rows,10} row(s): {c.Inserted} inserted, {c.Updated} updated, {c.Deleted} deleted{(created.Contains(c.Table, StringComparer.OrdinalIgnoreCase) ? (dryRun ? " (the table would be created)" : " (the table was created)") : "")}");
        output.WriteLine(dryRun ? "Nothing was changed." : "The seed tables match their seeds.");
        return CliApp.ExitOk;
    }

    /// <summary>
    /// Creates the seed tables the connection lacks (not in a dry run: there a missing table counts every seed row as an insert) and makes each table match its seed, through the shared gate on the write login.
    /// Returns what changed, or would change, per table, and the tables that were (or would be) created.
    /// </summary>
    internal static async Task<(IReadOnlyList<SeedChanges> Changes, IReadOnlyList<string> Created)> LoadAsync(Prepared seeds, ProjectConfig config, string connection, LoginSettings write, bool dryRun, IStatementLog log, Guid runId, CancellationToken ct = default)
    {
        var dialect = DialectCatalog.For(new EngineId(write.Engine));
        var ddl = TargetRegistry.Get(write.Engine).CreateDdl(config.ForConnection(connection));
        await using var gate = await MutationGate.OpenSharedAsync(write, dialect, "deploy-seeds", StatementKind.Ddl | StatementKind.Data, log, runId, ct);
        var missing = new List<SeedTable>();
        foreach (var t in seeds.Here.Tables)
            if (!await ExistsAsync(gate, dialect, t.Name, ct)) missing.Add(t);
        if (!dryRun)
            foreach (var t in missing)
            {
                var source = seeds.Models[t.Name];
                var (schema, name) = DdlGenerator.Split(source.Name);
                var columns = source.Columns.Select(c => ddl.Map(source.Name, c)).ToList();
                await gate.ExecuteAsync(Ddl($"seed:{t.Name}:schema", ddl.CreateSchema(schema), t.Name), ct);
                await gate.ExecuteAsync(Ddl($"seed:{t.Name}:create", ddl.CreateTable(schema, name, columns), t.Name), ct);
            }
        var created = missing.Select(t => t.Name).ToList();
        if (!dryRun) return (await SeedTarget.ApplyAsync(gate, dialect, seeds.Here, ct), created);

        // a dry run counts on the tables that exist; a table it would create gets every row of its seed
        using var existing = seeds.Here.Only(t => !created.Contains(t.Name, StringComparer.OrdinalIgnoreCase));
        var planned = existing.Tables.Count > 0 ? await SeedTarget.PlanAsync(gate, dialect, existing, ct) : [];
        return ([.. seeds.Here.Tables.Select(t => planned.FirstOrDefault(p => p.Table == t.Name) ?? new SeedChanges(t.Name, t.File, t.Rows, t.Rows, 0, 0))], created);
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
        return Convert.ToInt64(await gate.ScalarAsync(statement, ct) ?? 0L, CultureInfo.InvariantCulture) > 0;
    }
}
