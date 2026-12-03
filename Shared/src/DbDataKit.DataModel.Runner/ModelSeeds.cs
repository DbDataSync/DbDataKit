using System.Data.Common;

namespace DbDataKit.DataModel.Runner;

/// <summary>What loading one seed did, or would do, to its entity's table: the seed's rows and the rows inserted, updated and deleted.</summary>
public sealed record ModelSeedChange(string Table, string File, long Rows, long Inserted, long Updated, long Deleted);

/// <summary>
/// Loads a model's seeds into its tables. The deploy task calls it after it created or expanded the tables; the runtime that runs the task gives it
/// (<see cref="ModelSeeds.Loader"/>), so this library runs no seed query and references no engine.
/// </summary>
public interface IModelSeedLoader
{
    /// <summary>
    /// Makes each entity table of <paramref name="schema"/> that has a seed under <paramref name="seedsRoot"/> (<c>seeds/&lt;model&gt;/&lt;entity&gt;</c>) hold exactly the seed's rows, on <paramref name="connection"/>, in one
    /// transaction; on a dry run, counts what it would change and changes nothing.
    /// </summary>
    Task<IReadOnlyList<ModelSeedChange>> LoadAsync(DataModel model, string schema, string engine, string seedsRoot, DbConnection connection, bool dryRun, CancellationToken ct);
}

/// <summary>
/// The seeds of a Store model: the rows of its reference entities (a status list, a set of codes) kept in the project's <c>seeds/</c> folder, one folder per model (<c>seeds/&lt;model&gt;/&lt;entity&gt;.yaml</c> or <c>.sql</c>, with
/// <c>seeds/macros.sql</c> and the data files under <c>seeds/files/</c>), carried by the model's package under <c>files/seeds/</c> and loaded by its <c>deploy</c> task.
/// </summary>
public static class ModelSeeds
{
    /// <summary>The folder of the seeds, in a project and in a package's files.</summary>
    public const string Folder = "seeds";

    /// <summary>The loader the runtime gives the deploy task; null in a process that does not load seeds (a deploy of a package with seeds then fails, saying so).</summary>
    public static IModelSeedLoader? Loader { get; set; }

    /// <summary>
    /// The seed files of <paramref name="model"/> in the project at <paramref name="projectRoot"/>, by their path under the project (<c>seeds/...</c>, <c>/</c> separators): the model's own folder <c>seeds/&lt;model&gt;/</c>, and
    /// <c>seeds/macros.sql</c>, <c>seeds/delete-guards.yaml</c> and <c>seeds/files/</c> when the model has a seed (its queries may use them; the guards hold for its load). Empty when the model has none.
    /// </summary>
    public static IReadOnlyList<(string Path, string Source)> FilesOf(string projectRoot, string model)
    {
        var seeds = Path.Combine(projectRoot, Folder);
        var own = Path.Combine(seeds, model);
        if (!Directory.Exists(own)) return [];
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Add(string full) => files[Path.GetRelativePath(projectRoot, full).Replace('\\', '/')] = full;
        foreach (var file in Directory.EnumerateFiles(own, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".sql" or ".yaml" or ".yml")) Add(file);
        if (files.Count == 0) return [];
        if (File.Exists(Path.Combine(seeds, "macros.sql"))) Add(Path.Combine(seeds, "macros.sql"));
        if (File.Exists(Path.Combine(seeds, "delete-guards.yaml"))) Add(Path.Combine(seeds, "delete-guards.yaml"));
        if (Directory.Exists(Path.Combine(seeds, "files")))
            foreach (var file in Directory.EnumerateFiles(Path.Combine(seeds, "files"), "*", SearchOption.AllDirectories)) Add(file);
        return [.. files.Select(f => (f.Key, f.Value))];
    }

    /// <summary>Whether the package's files at <paramref name="packageRoot"/> carry seeds of <paramref name="model"/>.</summary>
    public static bool Has(string packageRoot, string model) =>
        Directory.Exists(Path.Combine(packageRoot, Folder, model)) && Directory.EnumerateFiles(Path.Combine(packageRoot, Folder, model), "*", SearchOption.AllDirectories).Any();
}
