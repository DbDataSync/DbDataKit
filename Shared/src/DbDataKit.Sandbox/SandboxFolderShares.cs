using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.Sandbox;

/// <summary>
/// A folder of programs or files shared once for runs to read: under <c>&lt;prefix&gt;/&lt;hash of its files&gt;</c> of the launcher's <c>shared</c> folder, so a changed folder is a new share and an unchanged one is shared once.
/// The Runner shares its task host and each package this way, and the Workspace its test host.
/// </summary>
public static class SandboxFolderShares
{
    // the hash of a folder's files by its path, the number of its files, their total size and the latest change, so a run does not read the folder again
    private static readonly ConcurrentDictionary<(string Path, int Files, long Bytes, DateTime Changed), string> FolderHashes = new();

    // the shared folders this process has checked against the files they were made from
    private static readonly ConcurrentDictionary<string, bool> CheckedShares = new(StringComparer.Ordinal);

    /// <summary>
    /// Shares the files of <paramref name="folder"/> under <c>&lt;prefix&gt;/&lt;hash of its files&gt;</c> once, and checks the shared copy against them once per process (another account the launcher serves may have
    /// shared the path first; the host keeps each service's shares to its own runs, and its copy is not checked). <paramref name="program"/> is a file of the folder that must stay a program in the copy. Returns the path under <c>shared</c>.
    /// </summary>
    public static async Task<string> ShareAsync(ISandboxClient launcher, string prefix, string folder, string? program, CancellationToken ct)
    {
        var hash = FolderHash(folder);
        var path = prefix + "/" + hash;
        var shared = await launcher.ShareOnceAsync(path, staging => CopyFolder(folder, staging, program), ct).ConfigureAwait(false);
        if (shared is null || CheckedShares.ContainsKey(path)) return path;
        if (ComputeFolderHash(shared) != hash)
            throw new InvalidOperationException($"The shared copy of {folder} ({shared}) does not hold the same files; nothing was run. Remove the folder {shared} as the launcher's administrator and run it again.");
        CheckedShares[path] = true;
        return path;
    }

    private static void CopyFolder(string from, string to, string? program)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
            if (OperatingSystem.IsWindows()) continue;
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
            if (program is not null && relative.Replace('\\', '/') == program.Replace('\\', '/')) mode |= UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            File.SetUnixFileMode(target, mode);
        }
    }

    /// <summary>The SHA-256 of a folder's files (their paths and contents, in order), in lower-case hexadecimal; remembered while the files stay as they were.</summary>
    public static string FolderHash(string folder)
    {
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
        var key = (Path.GetFullPath(folder), files.Count, files.Sum(f => f.Length), files.Count == 0 ? DateTime.MinValue : files.Max(f => f.LastWriteTimeUtc));
        return FolderHashes.GetOrAdd(key, _ => ComputeFolderHash(folder));
    }

    /// <summary>
    /// The path under <c>shared</c> that <see cref="ShareAsync"/> gives a folder of these files (each file's path relative to the folder, with <c>/</c>, and the SHA-256
    /// of its contents in hexadecimal), so a caller names a share it made without the files at hand.
    /// </summary>
    public static string PathOf(string prefix, IEnumerable<(string Path, string Sha256)> files) =>
        prefix + "/" + HashOf(files.Select(f => (f.Path.Replace('\\', '/'), Convert.FromHexString(f.Sha256))));

    private static string ComputeFolderHash(string folder) =>
        HashOf(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f =>
        {
            using var stream = File.OpenRead(f);
            return (Path.GetRelativePath(folder, f).Replace('\\', '/'), SHA256.HashData(stream));
        }));

    // the hash of a folder's files: each path, in ordinal order, followed by a line break and the SHA-256 of its contents
    private static string HashOf(IEnumerable<(string Path, byte[] Sha256)> files)
    {
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, sha256) in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            all.AppendData(Encoding.UTF8.GetBytes(path + "\n"));
            all.AppendData(sha256);
        }

        return Convert.ToHexStringLower(all.GetHashAndReset());
    }
}
