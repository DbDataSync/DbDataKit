using DbDataKit.Sync.Libraries;

namespace DbDataKit.Sync.Libraries;

/// <summary>A request about a repository's libraries or drivers that cannot be done as asked: a missing version, a name that is not installed, a file already there. The message says what to change.</summary>
public sealed class RepositoryRequestException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One library of a repository as its <c>library.csx</c> names it, and whether its packages are restored on this machine.</summary>
/// <param name="Id">The folder name under <c>libraries/</c>.</param>
/// <param name="Restored">Whether <c>lib/</c> exists: a library in git whose store is not on this machine yet is listed with false, and <see cref="RepositoryLibraries.SyncAsync"/> restores it.</param>
/// <param name="Problem">Why the <c>library.csx</c> could not be read, when it could not; the other fields are then empty.</param>
public sealed record RepositoryLibrary(string Id, string FactoryType, IReadOnlyList<PackageRef> Packages, bool Restored, string? Problem = null);

/// <summary>
/// The libraries of a Sync configuration repository (<c>libraries/&lt;id&gt;/</c>): install, restore, list and remove them. None of these loads an assembly into the
/// process: installing restores packages into the library's store and reads the factory type from the assemblies' metadata, and listing reads the
/// <c>library.csx</c> files and whether the store exists. Whether a library's assemblies load is a question for the process that runs the replication.
/// The command line's <c>library</c> verbs and the Workspace's sync projects both call this.
/// </summary>
public static class RepositoryLibraries
{
    /// <summary>
    /// Installs a library. One package id that is a catalog id (<c>mysql-connector</c>) stands for that entry's package and factory type; the library is
    /// keyed under the real package id either way, unless <paramref name="id"/> names another. A version is always needed: an install is pinned, never "latest".
    /// </summary>
    public static async Task<LibraryInstaller.LibraryInstallResult> InstallAsync(
        string repoRoot, IReadOnlyList<string> packageIds, string? version, string? id = null, string? factoryType = null, string? source = null,
        string? cacheRoot = null, CancellationToken cancellationToken = default, Func<HttpMessageHandler>? httpHandler = null)
    {
        if (packageIds.Count == 0) throw new RepositoryRequestException("Name at least one package to install.");
        if (version is null) throw new RepositoryRequestException("Pass a version: a library install is pinned, never \"latest\".");
        var catalogEntry = packageIds.Count == 1 ? KnownLibraries.TryGetById(packageIds[0]) : null;
        var libraryId = id ?? catalogEntry?.PackageId ?? packageIds[0];
        RequireName(libraryId, "library");
        var factory = factoryType ?? catalogEntry?.FactoryType ?? KnownLibraries.TryGet(packageIds[0]);
        IReadOnlyList<PackageRef> packages = catalogEntry is not null
            ? [new PackageRef(catalogEntry.PackageId, version)]
            : [.. packageIds.Select(p => new PackageRef(p, version))];
        try { return await LibraryInstaller.InstallOrDeferAsync(repoRoot, libraryId, packages, factory, cacheRoot, source, cancellationToken, httpHandler); }
        catch (InvalidOperationException ex) { throw new RepositoryRequestException(ex.Message, ex); }
    }

    /// <summary>Restores the store of one library, or of every library when <paramref name="id"/> is null, from each one's <c>library.csx</c>. Returns the ids restored.</summary>
    public static async Task<IReadOnlyList<string>> SyncAsync(string repoRoot, string? id = null, CancellationToken cancellationToken = default, Func<HttpMessageHandler>? httpHandler = null)
    {
        List<string> ids;
        if (id is not null)
        {
            RequireName(id, "library");
            if (!File.Exists(LibraryPaths.ManifestPath(LibraryPaths.LibraryDir(repoRoot, id)))) throw new RepositoryRequestException($"Library '{id}' is not installed.");
            ids = [id];
        }
        else
        {
            var root = LibraryPaths.LibrariesDir(repoRoot);
            ids = Directory.Exists(root)
                ? [.. Directory.EnumerateDirectories(root).Where(d => File.Exists(LibraryPaths.ManifestPath(d))).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal)]
                : [];
        }
        foreach (var each in ids)
        {
            try { await LibraryInstaller.SyncAsync(repoRoot, each, cancellationToken, httpHandler); }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) { throw new RepositoryRequestException($"Library '{each}': {ex.Message}", ex); }
        }
        return ids;
    }

    /// <summary>Every library of the repository, by id. A folder whose <c>library.csx</c> cannot be read is listed with its problem rather than stopping the list.</summary>
    public static IReadOnlyList<RepositoryLibrary> List(string repoRoot)
    {
        var root = LibraryPaths.LibrariesDir(repoRoot);
        if (!Directory.Exists(root)) return [];
        var list = new List<RepositoryLibrary>();
        foreach (var dir in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            var manifestPath = LibraryPaths.ManifestPath(dir);
            if (!File.Exists(manifestPath)) continue;
            var restored = Directory.Exists(LibraryPaths.LibDir(dir));
            try
            {
                var manifest = LibraryManifest.Read(manifestPath);
                list.Add(new RepositoryLibrary(manifest.Id, manifest.FactoryType, manifest.Packages, restored));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            {
                list.Add(new RepositoryLibrary(Path.GetFileName(dir), "", [], restored, ex.Message));
            }
        }
        return list;
    }

    /// <summary>Removes a library's folder, its store with it. The drivers that name it are left as they are.</summary>
    public static void Uninstall(string repoRoot, string id)
    {
        RequireName(id, "library");
        var dir = LibraryPaths.LibraryDir(repoRoot, id);
        if (!Directory.Exists(dir)) throw new RepositoryRequestException($"Library '{id}' is not installed.");
        Directory.Delete(dir, recursive: true);
    }

    /// <summary>
    /// Refuses a library or driver id that could leave its folder: an id is one folder name under <c>libraries/</c> or <c>drivers/</c>, so it never holds a
    /// separator, is never <c>.</c> or <c>..</c> and never starts with <c>-</c>.
    /// </summary>
    public static void RequireName(string id, string what)
    {
        if (id.Length == 0 || id.Length > 128 || id is "." or ".." || id.StartsWith('-') || id.IndexOfAny(['/', '\\', ':']) >= 0 || id.Any(char.IsControl) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new RepositoryRequestException($"'{id}' is not a {what} id: it is one folder name, with no separator.");
    }
}
