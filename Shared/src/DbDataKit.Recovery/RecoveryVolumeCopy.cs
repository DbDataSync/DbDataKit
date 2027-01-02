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
/// The state is the snapshot's own; certificates, caches, logs and locks are made again. A file the list does not name is not copied, and a
/// configuration file that holds a secret's value written out (a literal password) is left out and named, so no snapshot holds one in clear.
/// <para>
/// The copy is taken while the service runs. A repository's objects are copied after everything else, so the references copied before them name
/// objects the copy holds: git writes an object before a reference to it, and never changes one. No link is followed: the walk skips links, and each
/// file is opened and then checked to be the file at its path in the volume, so a link put in its place after the walk fails the copy.
/// </para>
/// <para>
/// A restore trusts nothing in the manifest: each path must be relative, without <c>..</c>, and one the list copies for the manifest's service, which
/// must be the service restored; no link is followed in the snapshot or in the volume.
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

    /// <summary>What <c>left_out</c> adds after a file's path when the file holds a secret's value written out.</summary>
    public const string SecretValueNote = " (it holds a secret's value)";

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
    /// <exception cref="VolumeCopyException">A file became a link, or a file reached through one, while the copy ran.</exception>
    public static VolumeCopyResult Write(string service, string volume, string snapshot, Func<string, bool>? leaveOut = null, CancellationToken ct = default)
    {
        var target = Path.Combine(snapshot, Folder);
        Directory.CreateDirectory(target);
        var files = new List<(string Path, string Kind)>();
        var leftOut = new List<string>();
        var root = Directory.Exists(volume) ? RealPath(volume) : null;
        if (root is not null) Walk(service, root, "", null, leaveOut, files, leftOut);

        // a repository's objects last: every reference copied before them names an object that was already written
        var ordered = files.OrderBy(f => IsObject(f.Path) ? 1 : 0).ThenBy(f => f.Path, StringComparer.Ordinal).ToList();
        var copied = new List<VolumeCopyFile>();
        foreach (var (relative, kind) in ordered)
        {
            ct.ThrowIfCancellationRequested();
            using var from = OpenNoLinks(root!, relative, out var gone);
            if (from is null)
            {
                if (gone) continue;   // recovery: a file removed while the copy runs is not part of it
                throw new VolumeCopyException($"{Path.Combine(volume, relative)} is a link, or is reached through one, now: it was a file when the copy began. The copy follows no link.");
            }
            if (kind == RecoveryFiles.Configuration && HoldsSecretValue(relative, from))
            {
                leftOut.Add(relative + SecretValueNote);
                continue;
            }
            var to = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            copied.Add(new VolumeCopyFile(relative, Copy(from, to, FileMode.Create), Hash(to)));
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
    /// <exception cref="VolumeCopyException">The manifest does not read, or names a path that is not a plain relative one (rooted, with <c>..</c> or <c>\</c>).</exception>
    public static VolumeCopyResult? Read(string snapshot)
    {
        var path = Path.Combine(snapshot, ManifestName);
        if (!File.Exists(path)) return null;
        VolumeCopyResult read;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? throw new JsonException("the file is empty");
            if (root["schema"]?.GetValue<string>() is var schema && schema != Schema)
                throw new VolumeCopyException($"{path}: the copy is `{schema}`, and this program reads `{Schema}`.");
            read = new VolumeCopyResult(root["service"]!.GetValue<string>(),
                [.. root["files"]!.AsArray().Select(f => new VolumeCopyFile(f!["path"]!.GetValue<string>(), f["size"]!.GetValue<long>(), f["sha256"]!.GetValue<string>()))],
                [.. (root["left_out"]?.AsArray() ?? []).Select(p => p!.GetValue<string>())]);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException or FormatException)
        {
            if (e is VolumeCopyException) throw;
            throw new VolumeCopyException($"{path}: the manifest of the volume's copy cannot be read ({e.Message}).", e);
        }
        foreach (var file in read.Files)
            if (!IsPlainRelative(file.Path))
                throw new VolumeCopyException($"{path}: the manifest names '{file.Path}', which is not a path inside the volume: a path is relative, with `/` between its parts and no `..`.");
        return read;
    }

    /// <summary>Checks each file of the copy in <paramref name="snapshot"/> against its manifest: its size and its SHA-256.</summary>
    /// <exception cref="VolumeCopyException">A file is missing, changed or a link; the message names it.</exception>
    public static void Verify(string snapshot)
    {
        var copy = Read(snapshot) ?? throw new VolumeCopyException($"{snapshot} holds no copy of a volume ({ManifestName}).");
        var root = RealPath(Path.Combine(snapshot, Folder));
        foreach (var file in copy.Files)
        {
            var path = Path.Combine(snapshot, Folder, file.Path);
            using var stream = OpenNoLinks(root, file.Path, out var gone);
            if (stream is null)
                throw new VolumeCopyException(gone ? $"{path} is in the copy's manifest and not in the copy." : $"{path} is a link, or is reached through one; a copy holds no link.");
            if (stream.Length != file.Size || Convert.ToHexStringLower(SHA256.HashData(stream)) != file.Sha256)
                throw new VolumeCopyException($"{path} is not the file the copy's manifest names: its size or its SHA-256 differs.");
        }
    }

    /// <summary>
    /// Puts the copy in <paramref name="snapshot"/> back into <paramref name="volume"/>, with the service stopped: each file of the copy is written over
    /// the volume's, after the copy was checked against its manifest. Files the copy does not hold (the key ring, the certificates, the caches) stay.
    /// </summary>
    /// <param name="snapshot">The snapshot's folder.</param>
    /// <param name="volume">The service's volume.</param>
    /// <param name="service">The service restored (<c>runner</c>): the manifest must name it, and each path must be one the list copies for it.</param>
    /// <returns>How many files were put back.</returns>
    /// <exception cref="VolumeCopyException">
    /// The copy is of another service, names a path the list does not copy for it, or a link is on the way of a file in the snapshot or in the volume.
    /// Nothing is written then.
    /// </exception>
    public static int Restore(string snapshot, string volume, string service)
    {
        Verify(snapshot);
        var copy = Read(snapshot)!;
        if (copy.Service != service)
            throw new VolumeCopyException($"{Path.Combine(snapshot, ManifestName)} is the copy of the {copy.Service}'s volume, not the {service}'s; restore each service from its own subfolder of the set.");
        var refused = copy.Files.FirstOrDefault(f => !Kept(service, f.Path));
        if (refused is not null)
            throw new VolumeCopyException($"{Path.Combine(snapshot, ManifestName)} names '{refused.Path}', which a copy of the {service}'s volume never holds; nothing was put back.");
        Directory.CreateDirectory(volume);
        var target = RealPath(volume);
        var source = RealPath(Path.Combine(snapshot, Folder));
        var linked = copy.Files.FirstOrDefault(f => LinkOnTheWay(target, f.Path) is not null);
        if (linked is not null)
            throw new VolumeCopyException($"{LinkOnTheWay(target, linked.Path)} is a link; a restore writes no file through a link, and nothing was put back.");
        foreach (var file in copy.Files)
        {
            using var from = OpenNoLinks(source, file.Path, out _)
                             ?? throw new VolumeCopyException($"{Path.Combine(snapshot, Folder, file.Path)} is a link, or is reached through one, or is gone since it was checked.");
            var to = Path.Combine(target, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (LinkOnTheWay(target, file.Path) is { } link)
                throw new VolumeCopyException($"{link} is a link now; a restore writes no file through a link.");
            // a new file in place of the old one: CreateNew fails rather than follow a link put there since the check
            File.Delete(to);
            Copy(from, to, FileMode.CreateNew);
        }
        return copy.Files.Count;
    }

    /// <summary>
    /// Whether a copy of <paramref name="service"/>'s volume holds <paramref name="path"/> (relative, with <c>/</c>): the list's most specific entry for it
    /// or a folder above it is of a kind that is copied, the same rule the copy itself follows.
    /// </summary>
    public static bool Kept(string service, string path)
    {
        if (!IsPlainRelative(path)) return false;
        var parts = path.Split('/');
        for (var i = 1; i <= parts.Length; i++)
        {
            var prefix = string.Join('/', parts[..i]) + (i < parts.Length ? "/" : "");
            var named = RecoveryFiles.Find(service, prefix, RecoveryPlace.Volume);
            var deeper = i < parts.Length && RecoveryFiles.All.Any(e => e.Owner == service && e.Place == RecoveryPlace.Volume && e.Path.Length > prefix.Length && e.Path.StartsWith(prefix, StringComparison.Ordinal));
            if (named is not null && !deeper) return Copied(named.Kind);
            if (!deeper && i < parts.Length) return false;
            if (i == parts.Length) return named is not null && Copied(named.Kind);
        }
        return false;
    }

    // every file under `relative` the list keeps, with the kind that keeps it; `kept` is the kind of a folder above that was kept whole
    private static void Walk(string service, string root, string relative, string? kept, Func<string, bool>? leaveOut, List<(string, string)> files, List<string> leftOut)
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
            if (kept is null)
            {
                // the most specific entry decides; a folder with entries inside it is looked into
                var named = RecoveryFiles.Find(service, path, RecoveryPlace.Volume);
                var deeper = isFolder && RecoveryFiles.All.Any(e => e.Owner == service && e.Place == RecoveryPlace.Volume && e.Path.Length > path.Length && e.Path.StartsWith(path, StringComparison.Ordinal));
                if (named is not null && !deeper)
                {
                    if (!Copied(named.Kind)) continue;
                    whole = named.Kind;
                }
                else if (!deeper) continue;
            }
            if (isFolder) Walk(service, root, path.TrimEnd('/'), whole, leaveOut, files, leftOut);
            else if (whole is not null) files.Add((path, whole));
        }
    }

    // relative, `/` between the parts, no empty part, no `.` or `..`, no `\` and no drive
    private static bool IsPlainRelative(string path) =>
        path.Length > 0 && !path.StartsWith('/') && !path.Contains('\\') && !path.Contains(':') && !Path.IsPathRooted(path)
        && path.Split('/').All(part => part.Length > 0 && part is not "." and not "..");

    /// <summary>
    /// Opens the file at <paramref name="relative"/> under <paramref name="root"/> (a path with no link in it) for reading, following no link: null when
    /// it is gone (<paramref name="gone"/>) or when it, or a folder on its way, is a link. The file is opened first and then checked to be the file at
    /// that path, so a link put in its place between a check and the open is caught.
    /// </summary>
    private static FileStream? OpenNoLinks(string root, string relative, out bool gone)
    {
        gone = false;
        var expected = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        if (LinkOnTheWay(root, relative) is not null) return null;
        FileStream stream;
        try { stream = new FileStream(expected, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // recovery: a file removed since the walk; the caller leaves it out
            gone = true;
            return null;
        }
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // the path the kernel opened: any link on the way makes it another path
                var opened = new FileInfo("/proc/self/fd/" + stream.SafeFileHandle.DangerousGetHandle().ToInt64().ToString(CultureInfo.InvariantCulture)).LinkTarget;
                if (opened == expected) return stream;
                gone = opened is not null && opened.EndsWith(" (deleted)", StringComparison.Ordinal);
            }
            else if (LinkOnTheWay(root, relative) is null) return stream;
        }
        catch (IOException)
        {
            // recovery: a handle whose path cannot be read is not trusted; the caller refuses the file
        }
        stream.Dispose();
        return null;
    }

    // the first part of `relative` under `root` that is a link, as a full path; null when there is none (a part that does not exist is no link)
    private static string? LinkOnTheWay(string root, string relative)
    {
        var current = root;
        foreach (var part in relative.Split('/'))
        {
            current = Path.Combine(current, part);
            var info = new FileInfo(current);
            if (!info.Exists && !Directory.Exists(current) && info.LinkTarget is null) return null;
            if (info.LinkTarget is not null) return current;
        }
        return null;
    }

    // the path with every link in it resolved, so a file's real path can be compared with it
    private static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, part);
            current = new DirectoryInfo(next).ResolveLinkTarget(returnFinalTarget: true) is { } target ? RealPath(target.FullName) : next;
        }
        return current;
    }

    // a YAML configuration file with a secret's value written out (a literal password, or one inside a connection string); the stream is read to its end and put back at its start
    private static bool HoldsSecretValue(string relative, FileStream stream)
    {
        if (!relative.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !relative.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)) return false;
        using var reader = new StreamReader(stream, leaveOpen: true);
        var found = DbDataKit.Secrets.CredentialKeyDetector.FindLiteralInYaml(reader.ReadToEnd()) is not null;
        stream.Position = 0;
        return found;
    }

    private static long Copy(FileStream from, string to, FileMode mode)
    {
        using var target = new FileStream(to, mode, FileAccess.Write, FileShare.None);
        from.CopyTo(target);
        return target.Length;
    }

    private static bool IsObject(string path) => path.Contains("/objects/", StringComparison.Ordinal) || path.StartsWith("objects/", StringComparison.Ordinal);

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
