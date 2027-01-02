using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Recovery;

/// <summary>One file of a volume copy: its path in the volume, with <c>/</c>, its size and its SHA-256.</summary>
public sealed record VolumeCopyFile(string Path, long Size, string Sha256);

/// <summary>What one copy of a volume holds: the service and each file, and the paths left out because the service said so (a project that follows a git remote).</summary>
public sealed record VolumeCopyResult(string Service, IReadOnlyList<VolumeCopyFile> Files, IReadOnlyList<string> LeftOut)
{
    /// <summary>The line the snapshot's run records.</summary>
    public string Summary => $"copied {Files.Count.ToString(CultureInfo.InvariantCulture)} files ({Files.Sum(f => f.Size).ToString(CultureInfo.InvariantCulture)} bytes) of the volume, verified" +
                             (LeftOut.Count > 0 ? $", left out {string.Join(", ", LeftOut)}" : "");
}

/// <summary>A volume copy that does not match its manifest, or cannot be read or put back; the message names the file.</summary>
public sealed class VolumeCopyException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>
/// The part of a server's volume that a restore needs, copied into a snapshot of the backup set beside its state: <c>volume/</c> in the snapshot's
/// folder, with the manifest <c>volume.json</c> (<c>volume-copy/1</c>: each file's path, size and SHA-256). What is copied is read from the suite's list
/// of kept files (<see cref="RecoveryFiles"/>): each file of the service's volume whose kind is secrets (as stored, encrypted), configuration, content or
/// a copy of the volume. Keys are never copied: the key ring stays with the host's master key, and the signer's records with the host's sealed copies.
/// The state is the snapshot's own; certificates, caches, logs and locks are made again. A file the list does not name is not copied.
/// <para>
/// The copy is taken while the service runs. A repository's objects are copied after everything else, so the references copied before them name
/// objects the copy holds: git writes an object before a reference to it, and never changes one.
/// </para>
/// Design: docs/backup-and-recovery.md#the-backup-set
/// </summary>
public static class RecoveryVolumeCopy
{
    /// <summary>The folder of the copy in a snapshot.</summary>
    public const string Folder = "volume";

    /// <summary>The manifest of the copy in a snapshot.</summary>
    public const string ManifestName = "volume.json";

    /// <summary>The manifest's format and version (<c>volume-copy/1</c>).</summary>
    public const string Format = "volume-copy";

    public const int Version = 1;

    public static string Schema => $"{Format}/{Version.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Whether a file of <paramref name="kind"/> is copied.</summary>
    public static bool Copied(string kind) => kind is RecoveryFiles.Secrets or RecoveryFiles.Configuration or RecoveryFiles.Content or RecoveryFiles.VolumeCopy;

    /// <summary>
    /// Copies the files of <paramref name="service"/>'s <paramref name="volume"/> that a restore needs into <paramref name="snapshot"/>, writes the
    /// manifest and checks the copy against it.
    /// </summary>
    /// <param name="service">The service's short name, as the list names it (<c>runner</c>).</param>
    /// <param name="volume">The service's volume.</param>
    /// <param name="snapshot">The snapshot's folder.</param>
    /// <param name="leaveOut">The paths (relative, with <c>/</c>, a folder ending in <c>/</c>) the service leaves out although the list keeps them: a Workspace project that follows a git remote, which the remote holds.</param>
    /// <param name="ct">Stops the copy between two files.</param>
    public static VolumeCopyResult Write(string service, string volume, string snapshot, Func<string, bool>? leaveOut = null, CancellationToken ct = default)
    {
        var target = Path.Combine(snapshot, Folder);
        Directory.CreateDirectory(target);
        var files = new List<string>();
        var leftOut = new List<string>();
        if (Directory.Exists(volume)) Walk(service, Path.GetFullPath(volume), "", false, leaveOut, files, leftOut);

        // a repository's objects last: every reference copied before them names an object that was already written
        var ordered = files.OrderBy(f => IsObject(f) ? 1 : 0).ThenBy(f => f, StringComparer.Ordinal).ToList();
        var copied = new List<VolumeCopyFile>();
        foreach (var relative in ordered)
        {
            ct.ThrowIfCancellationRequested();
            var from = Path.Combine(volume, relative);
            var to = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            try { File.Copy(from, to, overwrite: true); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                // recovery: a file removed while the copy runs is not part of it
                continue;
            }
            copied.Add(new VolumeCopyFile(relative, new FileInfo(to).Length, Hash(to)));
        }

        var manifest = new JsonObject
        {
            ["schema"] = Schema,
            ["service"] = service,
            ["files"] = new JsonArray([.. copied.Select(f => (JsonNode)new JsonObject { ["path"] = f.Path, ["size"] = f.Size, ["sha256"] = f.Sha256 })]),
            ["left_out"] = new JsonArray([.. leftOut.Select(p => (JsonNode)p)]),
        };
        File.WriteAllText(Path.Combine(snapshot, ManifestName), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        var result = new VolumeCopyResult(service, copied, leftOut);
        Verify(snapshot);
        return result;
    }

    /// <summary>Reads the manifest of the copy in <paramref name="snapshot"/>; null when the snapshot holds no copy.</summary>
    /// <exception cref="VolumeCopyException">The manifest does not read.</exception>
    public static VolumeCopyResult? Read(string snapshot)
    {
        var path = Path.Combine(snapshot, ManifestName);
        if (!File.Exists(path)) return null;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? throw new JsonException("the file is empty");
            if (root["schema"]?.GetValue<string>() is var schema && schema != Schema)
                throw new VolumeCopyException($"{path}: the copy is `{schema}`, and this program reads `{Schema}`.");
            return new VolumeCopyResult(root["service"]!.GetValue<string>(),
                [.. root["files"]!.AsArray().Select(f => new VolumeCopyFile(f!["path"]!.GetValue<string>(), f["size"]!.GetValue<long>(), f["sha256"]!.GetValue<string>()))],
                [.. (root["left_out"]?.AsArray() ?? []).Select(p => p!.GetValue<string>())]);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException or FormatException)
        {
            if (e is VolumeCopyException) throw;
            throw new VolumeCopyException($"{path}: the manifest of the volume's copy cannot be read ({e.Message}).", e);
        }
    }

    /// <summary>Checks each file of the copy in <paramref name="snapshot"/> against its manifest: its size and its SHA-256.</summary>
    /// <exception cref="VolumeCopyException">A file is missing or changed; the message names it.</exception>
    public static void Verify(string snapshot)
    {
        var copy = Read(snapshot) ?? throw new VolumeCopyException($"{snapshot} holds no copy of a volume ({ManifestName}).");
        foreach (var file in copy.Files)
        {
            var path = Path.Combine(snapshot, Folder, file.Path);
            if (!File.Exists(path)) throw new VolumeCopyException($"{path} is in the copy's manifest and not in the copy.");
            if (new FileInfo(path).Length != file.Size || Hash(path) != file.Sha256)
                throw new VolumeCopyException($"{path} is not the file the copy's manifest names: its size or its SHA-256 differs.");
        }
    }

    /// <summary>
    /// Puts the copy in <paramref name="snapshot"/> back into <paramref name="volume"/>, with the service stopped: each file of the copy is written over
    /// the volume's, after the copy was checked against its manifest. Files the copy does not hold (the key ring, the certificates, the caches) stay.
    /// </summary>
    /// <returns>How many files were put back.</returns>
    public static int Restore(string snapshot, string volume)
    {
        Verify(snapshot);
        var copy = Read(snapshot)!;
        foreach (var file in copy.Files)
        {
            var to = Path.Combine(volume, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(snapshot, Folder, file.Path), to, overwrite: true);
        }
        return copy.Files.Count;
    }

    // every file under `relative` the list keeps; `kept` when a folder above was kept whole
    private static void Walk(string service, string root, string relative, bool kept, Func<string, bool>? leaveOut, List<string> files, List<string> leftOut)
    {
        var folder = relative.Length == 0 ? root : Path.Combine(root, relative);
        IEnumerable<FileSystemInfo> entries;
        try { entries = new DirectoryInfo(folder).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal).ToList(); }
        catch (DirectoryNotFoundException) { return; }   // recovery: a folder removed while the copy runs is not part of it
        foreach (var entry in entries)
        {
            if (entry.LinkTarget is not null) continue;   // a link is not followed: what it names is another place's
            var isFolder = entry is DirectoryInfo;
            var path = (relative.Length == 0 ? entry.Name : relative + "/" + entry.Name) + (isFolder ? "/" : "");
            if (leaveOut?.Invoke(path) == true)
            {
                leftOut.Add(path);
                continue;
            }
            var whole = kept;
            if (!kept)
            {
                // the most specific entry decides; a folder with entries inside it is looked into
                var named = RecoveryFiles.Find(service, path, RecoveryPlace.Volume);
                var deeper = isFolder && RecoveryFiles.All.Any(e => e.Owner == service && e.Place == RecoveryPlace.Volume && e.Path.Length > path.Length && e.Path.StartsWith(path, StringComparison.Ordinal));
                if (named is not null && !deeper)
                {
                    if (!Copied(named.Kind)) continue;
                    whole = true;
                }
                else if (!deeper) continue;
            }
            if (isFolder) Walk(service, root, path.TrimEnd('/'), whole, leaveOut, files, leftOut);
            else if (whole) files.Add(path);
        }
    }

    private static bool IsObject(string path) => path.Contains("/objects/", StringComparison.Ordinal) || path.StartsWith("objects/", StringComparison.Ordinal);

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
