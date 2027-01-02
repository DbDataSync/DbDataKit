namespace DbDataKit.Releases;

/// <summary>One path under <c>releases:</c> of the workspace file: a release file's path in the repository, and the line of the workspace file that lists it.</summary>
public sealed record ReleaseFileReference(string Path, int Line);

/// <summary>
/// The release files a workspace file lists under <c>releases:</c>, read together. A path with no file fails naming the workspace file and the line that lists
/// it; two files that name the same release fail naming both.
/// Design: DbDataWorkspace/README.md#releases
/// </summary>
public static class WorkspaceReleases
{
    /// <summary>
    /// Reads each release file <paramref name="releases"/> lists, under <paramref name="repositoryRoot"/>. <paramref name="workspaceFile"/> is how the messages name
    /// the workspace file; <paramref name="workspaceProjects"/> are the projects it lists.
    /// </summary>
    public static IReadOnlyList<ReleaseFile> Read(string repositoryRoot, string workspaceFile, IReadOnlyList<ReleaseFileReference> releases, IReadOnlyCollection<string> workspaceProjects)
    {
        var files = new List<(ReleaseFileReference At, ReleaseFile File)>();
        foreach (var release in releases)
        {
            var path = Path.Combine(repositoryRoot, release.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
                throw new ReleaseFileException($"{workspaceFile}:{release.Line}: the release file '{release.Path}' does not exist; add it, or take its line out of 'releases:'.");
            var file = ReleaseFile.Read(path, release.Path, workspaceProjects);
            if (files.FirstOrDefault(f => f.File.Name == file.Name) is { File: not null } earlier)
                throw new ReleaseFileException($"{release.Path}: the release name '{file.Name}' is taken by {earlier.At.Path}; each release of a workspace has a name of its own.");
            files.Add((release, file));
        }
        return [.. files.Select(f => f.File)];
    }
}
