using DbDataKit.Build.Core;
using DbDataKit.Build.Models;

namespace DbDataKit.Build.Commands.Runner;

/// <summary>
/// The files of a project that a definition package carries, the refresh package (<see cref="RunnerProject"/>) and the operations package (<see cref="OperationsPackage"/>) alike: the project file, the dialect lock,
/// the connection files and the folders in <see cref="Folders"/>. A task runs the project's commands on the package's folder as if it were the project, so the package carries what those commands read: the tests
/// read `tests/`, compare finds a table's key in `models/`, the semantic check reads `semantic/`, the status of a connection and the preflight plan from `models/`, a deploy plan checks that `rendered/` matches the
/// sources, and `ack definition`, `sample_data` and `seeds` read the sources and samples.
/// </summary>
internal static class PackageSources
{
    /// <summary>The folders of the project a package carries whole, beside the project file, the dialect lock and `connections/`.</summary>
    public static readonly string[] Folders = ["models", "samples", "seeds", "macros", "hooks", "views", "semantic", "tests", RenderCommand.RenderedDir];

    /// <summary>The files of the project in <paramref name="root"/> a package carries, and <paramref name="extra"/> (paths relative to the project, such as a hook script `loads.yml` names outside these folders), in path order.</summary>
    public static List<PackageFile> Files(string root, IEnumerable<string> extra)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Add(string relative, string full) { if (File.Exists(full)) files[relative] = full; }
        Add(ProductInfo.ConfigFile, Path.Combine(root, ProductInfo.ConfigFile));
        Add(ProductInfo.DialectLockFile, Path.Combine(root, ProductInfo.DialectLockFile));
        foreach (var folder in new[] { "connections" }.Concat(Folders))
        {
            var directory = Path.Combine(root, folder);
            if (!Directory.Exists(directory)) continue;
            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)) files[Path.GetRelativePath(root, path).Replace('\\', '/')] = path;
        }

        foreach (var file in extra) Add(file, Path.GetFullPath(Path.Combine(root, file)));
        // the package's record of the replication mappings is made when the package is (Replications), never copied from the project
        files.Remove(RecordedReplications.Path);
        return [.. files.Select(f => new PackageFile(f.Key, f.Value))];
    }

    /// <summary>
    /// The text of <see cref="RecordedReplications.Path"/> for the package: each replication mapping a model of the project refers to, as the loader resolved it (in the Workspace, from the Sync project of the same draft),
    /// so a Runner loads the same models; null when no model refers to one.
    /// Design: DbDataBuild/docs/models.md#reading-the-table-a-replication-mapping-writes
    /// </summary>
    public static string? Replications(string root)
    {
        var referred = ProjectValidator.Validate(root).DeclaredModels.Select(d => d.Replication).OfType<ReplicationMapping>().ToList();
        return referred.Count == 0 ? null : RecordedReplications.Write(referred);
    }
}
