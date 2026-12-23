using DbDataKit.Build.Core;
using DbDataKit.Build.Models;
using DbDataKit.Build.Sample;
using DbDataKit.SampleData;

namespace DbDataKit.Build.Commands;

/// <summary>
/// `dbdatabuild project sample-data` (effect: repo files only; DESIGN.md 15.6). Runs the project's sample queries (`samples/`: DuckDB queries that generate the rows of the mapped models, deterministically from a seed and
/// a scale) and writes the result as a DuckDB database file (default `.dbdatabuild/sample-data.duckdb`), one table per mapped model, so the data can be inspected with any DuckDB tool and is the starting point for
/// loading a target. It connects to no target. The same queries fill the mapped models in `sample`.
/// </summary>
internal static class SampleDataCommand
{
    public const string DefaultFile = ".dbdatabuild/sample-data.duckdb";

    public static int Run(CommandSpec spec, string root, int seed, int? scale, string? outFile, TextWriter output, TextWriter error)
    {
        output.WriteLine($"{ProductInfo.Cli} {spec.Name}  |  effect: {spec.Effect.Describe()}  |  {spec.Marks}  |  connection: none");
        var ctx = ProjectContext.Load(root);
        var queries = TableQueryLoader.Load(root);
        if (queries.IsEmpty) { error.WriteLine($"The project has no sample queries: put a DuckDB query per mapped model in {TableQueryLoader.SamplesFolder}/<schema name>/<table>.sql, or its rows in {TableQueryLoader.SamplesFolder}/<schema name>/<table>.yaml."); return CommandExit.Usage; }
        foreach (var warning in queries.Warnings) error.WriteLine($"warning: {warning}");
        var path = Path.GetFullPath(outFile ?? Path.Combine(root, DefaultFile));
        IReadOnlyList<LoadedTable> loaded;
        try
        {
            SampleShapes.CheckQueries(ctx.Project.MappedModels, queries);
            loaded = TableQueryRunner.WriteFile(path, SampleShapes.Of(ctx.Project.MappedModels), queries, seed, scale);
        }
        catch (SampleDataException ex) { error.WriteLine(ex.Message); return CommandExit.Findings; }

        var without = ctx.Project.MappedModels.Where(d => !queries.Fills(d.Name)).Select(d => d.Name).ToList();
        var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        output.Payload("file", relative);
        output.Payload("seed", seed);
        output.Payload("scale", scale);
        output.Payload("tables", loaded.Select(t => new { name = t.Name, sample_file = t.File, rows = t.Rows }).ToList());
        output.Payload("declared_models_without_a_sample", without);
        output.WriteLine();
        foreach (var t in loaded) output.WriteLine($"{t.Name,-32} {t.Rows,10} row(s)   {t.File}");
        if (without.Count > 0) output.WriteLine($"\nNo sample query for: {string.Join(", ", without)}.");
        output.WriteLine($"\nWrote {relative} (seed {seed}{(scale != null ? $", scale {scale}" : "")}).");
        return CommandExit.Ok;
    }
}
