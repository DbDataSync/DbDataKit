using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Config.Git;

/// <summary>A change a server made to its copy (through its own API, recorded with <see cref="LocalConfigCopy.CommitChanges"/>) that the console has not taken yet.</summary>
public sealed record ConfigCopyChange(string Id, string Message, string AuthorName, string AuthorEmail, DateTimeOffset At, IReadOnlyList<string> Paths);

/// <summary>What a server holds of the console's configuration: the central commit its files are, their digest, when they came and from which console.</summary>
public sealed record ConfigCopyHeld(string Commit, string Digest, DateTimeOffset ReceivedAt, string? From);

/// <summary>
/// A copy as it stands: what it holds (null before the console first sent anything), the digest of the files on disk now, the changes made here since
/// (<paramref name="Changes"/> recorded with an author, <paramref name="Unrecorded"/> made by hand), the text of each changed file (null when deleted), and
/// why the console last held this server's configuration back (<paramref name="Problem"/>: a conflict or a secret's value, <see cref="LocalConfigCopy.Report"/>;
/// null once it sent the folder again).
/// </summary>
public sealed record ConfigCopyStatus(ConfigCopyHeld? Held, string LocalDigest, IReadOnlyList<ConfigCopyChange> Changes, IReadOnlyList<string> Unrecorded, IReadOnlyDictionary<string, string?> Changed,
    string? Problem = null);

/// <summary>A copy refused what it was sent, or could not be read; <see cref="Status"/> is the HTTP status that says which (400, 409, 413, 422, 500).</summary>
public sealed class ConfigCopyException(int status, string message, Exception? inner = null) : Exception(message, inner)
{
    public int Status { get; } = status;
}

/// <summary>
/// A server's local copy of its configuration folder in the console's configuration repository (<c>servers/&lt;instance id&gt;/</c>): the files the server runs from, kept in its own data folder, so it starts
/// and runs from them while the console is down. The console sends the folder's files (<see cref="Apply"/>) with the central commit it is; the manifest
/// <c>.config-copy.json</c> beside the files records that commit, the digest of the files and each file's hash as it came. A change the server makes itself
/// is written to the file as before and recorded here (<see cref="CommitChanges"/>, in place of a commit of a repository of its own); a file edited by hand
/// shows as changed against its hash. The console reads both (<see cref="Status"/>), commits them into the central repository in the name of who made them,
/// and sends the folder back, so the copy holds a central commit again.
/// <para>
/// The copy owns only the paths under <see cref="Roots"/> (a folder ends in <c>/</c>, any other root is one file such as <c>runner.yaml</c>; the empty
/// root is the whole folder); a path with a part that starts with
/// a dot (<c>.git</c>, the manifest) and a file being written beside its target (<c>*.tmp-*</c>) are never part of it.
/// </para>
/// Design: DbDataKit/README.md#the-servers-configuration
/// </summary>
public sealed class LocalConfigCopy : IConfigChangeLog
{
    /// <summary>The manifest's format and version (<c>config-copy/1</c>).</summary>
    public const string Format = "config-copy";

    public const int Version = 1;

    public const string ManifestName = ".config-copy.json";

    /// <summary>The largest file a copy takes: configuration is text of a few kilobytes, and a configuration folder travels whole in one call.</summary>
    public const int MaxFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly object _lock = new();
    private readonly TimeProvider _clock;

    public LocalConfigCopy(string folder, IReadOnlyList<string> roots, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (roots.Count == 0) throw new ArgumentException("A copy owns at least one root.", nameof(roots));
        Folder = Path.GetFullPath(folder);
        Roots = roots;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The folder the files are in.</summary>
    public string Folder { get; }

    /// <summary>The paths, relative to <see cref="Folder"/>, the copy owns: a folder ends in <c>/</c>, any other root is one file, and the empty root is the whole folder.</summary>
    public IReadOnlyList<string> Roots { get; }

    public string ManifestPath => Path.Combine(Folder, ManifestName);

    /// <summary>Why <paramref name="relative"/> cannot be a path of a copy, or null when it can: relative, with <c>/</c>, no empty, dot or dot-dot part, no part that starts with a dot.</summary>
    public static string? CheckPath(string relative)
    {
        if (string.IsNullOrEmpty(relative)) return "A path is empty.";
        if (relative.Length > 400) return $"The path '{relative[..40]}...' is longer than 400 characters.";
        if (relative.Contains('\\') || relative.Contains(':') || relative.StartsWith('/') || relative.Any(char.IsControl))
            return $"The path '{relative}' is not a relative path written with '/'.";
        foreach (var part in relative.Split('/'))
            if (part.Length == 0 || part.StartsWith('.')) return $"The path '{relative}' has an empty part or a part that starts with a dot.";
        return null;
    }

    /// <summary>Whether <paramref name="relative"/> is under one of <see cref="Roots"/>.</summary>
    public bool Manages(string relative) => CheckPath(relative) is null && !IsTemporary(relative) && Roots.Any(r => Under(r, relative));

    // a folder root holds every path that starts with it; a file root is that one path
    private static bool Under(string root, string relative) =>
        root.Length == 0 || (root.EndsWith('/') ? relative.StartsWith(root, StringComparison.Ordinal) : relative == root);

    private static bool IsTemporary(string relative) => Path.GetFileName(relative).Contains(".tmp-", StringComparison.Ordinal);

    /// <summary>The hash of one file's text, as the manifest keeps it.</summary>
    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The digest of a set of files: the same on the console and on the server for the same paths and texts, whatever their order.</summary>
    public static string Digest(IReadOnlyDictionary<string, string> files)
    {
        var text = new StringBuilder();
        foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal)) text.Append(path).Append('\n').Append(Hash(content)).Append('\n');
        return "sha256:" + Hash(text.ToString());
    }

    /// <summary>The files of the copy on disk now, by relative path.</summary>
    public IReadOnlyDictionary<string, string> Files()
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in Roots.Distinct(StringComparer.Ordinal))
        {
            var start = root.Length == 0 ? Folder : Path.Combine(Folder, root.TrimEnd('/'));
            // a file root (runner.yaml) is read as itself: missing it here would report a file the console sent as deleted on this machine
            if (root.Length > 0 && !root.EndsWith('/'))
            {
                if (File.Exists(start) && Manages(root)) files[root] = File.ReadAllText(start);
                continue;
            }
            if (!Directory.Exists(start)) continue;
            foreach (var file in Directory.EnumerateFiles(start, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(Folder, file).Replace('\\', '/');
                if (Manages(relative)) files[relative] = File.ReadAllText(file);
            }
        }
        return files;
    }

    /// <summary>The central commit the copy holds, read from the manifest alone; null before the console first sent one. Throws <see cref="ConfigCopyException"/> when the manifest does not read.</summary>
    public ConfigCopyHeld? Held()
    {
        lock (_lock) return ReadManifest().Held;
    }

    /// <summary>What the copy holds and what changed here since; throws <see cref="ConfigCopyException"/> when the manifest does not read.</summary>
    public ConfigCopyStatus Status()
    {
        lock (_lock)
        {
            var manifest = ReadManifest();
            var current = Files();
            var changed = ChangedPaths(manifest.Files, current);
            // each changed path goes with the last recorded change that named it; a change whose paths all went to later ones has nothing left to say
            var owner = new Dictionary<string, ConfigCopyChange>(StringComparer.Ordinal);
            foreach (var change in manifest.Changes)
                foreach (var path in changed.Where(p => change.Paths.Any(c => Covers(c, p)))) owner[path] = change;
            var changes = manifest.Changes.Where(c => owner.Values.Any(o => ReferenceEquals(o, c)))
                .Select(c => c with { Paths = [.. owner.Where(o => ReferenceEquals(o.Value, c)).Select(o => o.Key).Order(StringComparer.Ordinal)] }).ToList();
            var unrecorded = changed.Where(p => !owner.ContainsKey(p)).ToList();
            var texts = changed.ToDictionary(p => p, p => current.TryGetValue(p, out var t) ? t : null, StringComparer.Ordinal);
            return new ConfigCopyStatus(manifest.Held, Digest(current), changes, unrecorded, texts, manifest.Problem);
        }
    }

    /// <summary>
    /// Records why the console holds this server's configuration back (<paramref name="problem"/>: the files both sides changed, or a secret's value in a
    /// file), so the server reports it in its own read and log until the console sends the folder again; null clears it. Returns true when that changed what
    /// the copy reports.
    /// </summary>
    public bool Report(string? problem)
    {
        lock (_lock)
        {
            var manifest = ReadManifest();
            if (manifest.Problem == problem) return false;
            WriteManifest(manifest with { Problem = problem });
            return true;
        }
    }

    /// <summary>Every change recorded since the console last sent the copy, oldest first, whether or not its files still differ.</summary>
    public IReadOnlyList<ConfigCopyChange> Recorded()
    {
        lock (_lock) return ReadManifest().Changes;
    }

    /// <summary>
    /// Records a change the server made to files of the copy, for the console to take with its message and author. Paths outside the copy are left out;
    /// the id of the record, or null when no path was the copy's.
    /// </summary>
    public string? CommitChanges(IReadOnlyCollection<string> absoluteFilePaths, string message, GitAuthor author)
    {
        ArgumentNullException.ThrowIfNull(absoluteFilePaths);
        ArgumentNullException.ThrowIfNull(author);
        var paths = absoluteFilePaths.Select(p => Path.GetRelativePath(Folder, Path.GetFullPath(p)).Replace('\\', '/'))
            .Where(p => CheckPath(p) is null && !IsTemporary(p) && Roots.Any(r => Overlaps(r, p)))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (paths.Count == 0) return null;
        lock (_lock)
        {
            var manifest = ReadManifest();
            var change = new ConfigCopyChange(Guid.NewGuid().ToString("N")[..12], message, author.Name, author.Email, _clock.GetUtcNow(), paths);
            WriteManifest(manifest with { Changes = [.. manifest.Changes, change] });
            return change.Id;
        }
    }

    /// <summary>
    /// Puts the console's <paramref name="files"/> in place as central commit <paramref name="commit"/>: each file that differs is written beside its target
    /// and moved over it, each file of the copy not sent is removed, and the manifest records the commit and forgets the changes made here (the console took
    /// them before it sent this). Refused, writing nothing, when a path is not the copy's or the files are not <paramref name="digest"/> (400), a file is
    /// too large (413), the files on disk are no longer <paramref name="basis"/>, the digest the console read with the changes it took (409), or
    /// <paramref name="check"/>, the server's own reading of the files, says why it cannot run from them (422).
    /// <para>
    /// <paramref name="adjust"/> gives the text this server writes for a file it is sent, for the few values that belong to each machine of a group (a
    /// Gateway instance's own listen address). The manifest keeps the hash of the text written, so the adjusted file does not count as changed here, and
    /// the digest the copy holds stays <paramref name="digest"/>, the folder as the console has it.
    /// </para>
    /// </summary>
    public ConfigCopyHeld Apply(string commit, string digest, string basis, IReadOnlyDictionary<string, string> files, string? from, Func<IReadOnlyDictionary<string, string>, string?>? check = null,
        Func<string, string, string>? adjust = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (string.IsNullOrWhiteSpace(commit) || commit.Length is < 7 or > 64 || !commit.All(char.IsAsciiHexDigit)) throw new ConfigCopyException(400, "The commit is not a commit id.");
        foreach (var (path, text) in files)
        {
            if (CheckPath(path) is { } problem) throw new ConfigCopyException(400, problem);
            if (!Manages(path)) throw new ConfigCopyException(400, $"The path '{path}' is not part of this server's copy, which holds {string.Join(", ", Roots.Select(r => r.Length == 0 ? "its whole folder" : r))}.");
            if (Encoding.UTF8.GetByteCount(text) > MaxFileBytes) throw new ConfigCopyException(413, $"The file '{path}' is larger than {MaxFileBytes / 1024} KiB.");
        }
        if (Digest(files) != digest) throw new ConfigCopyException(400, "The files sent are not the digest sent with them; nothing was written.");

        lock (_lock)
        {
            var manifest = ReadManifest();
            var current = Files();
            if (Digest(current) != basis)
                throw new ConfigCopyException(409, "The files of this server's copy changed since the console read them; the console takes the change first, then sends the configuration folder again.");
            var written = adjust is null ? files : files.ToDictionary(f => f.Key, f => adjust(f.Key, f.Value), StringComparer.Ordinal);
            if (check?.Invoke(written) is { } refused) throw new ConfigCopyException(422, refused);

            foreach (var (path, text) in written)
            {
                if (current.TryGetValue(path, out var held) && held == text) continue;
                var target = Path.Combine(Folder, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var temp = target + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                ConfigFileReplace.Replace(temp, target);
            }
            foreach (var path in current.Keys.Where(p => !files.ContainsKey(p))) File.Delete(Path.Combine(Folder, path));

            var received = new ConfigCopyHeld(commit.ToLowerInvariant(), digest, _clock.GetUtcNow(), from);
            WriteManifest(new Manifest(received, written.ToDictionary(f => f.Key, f => Hash(f.Value), StringComparer.Ordinal), [], null));
            return received;
        }
    }

    // a root and a recorded path (a file, or a folder of files) overlap when one is under the other
    private static bool Overlaps(string root, string path) =>
        root.Length == 0 || (path + "/").StartsWith(root, StringComparison.Ordinal) || root.StartsWith(path + "/", StringComparison.Ordinal);

    private static bool Covers(string recorded, string path) => recorded == path || path.StartsWith(recorded + "/", StringComparison.Ordinal);

    private static List<string> ChangedPaths(IReadOnlyDictionary<string, string> hashes, IReadOnlyDictionary<string, string> current) =>
        [.. current.Keys.Union(hashes.Keys, StringComparer.Ordinal)
            .Where(p => !(current.TryGetValue(p, out var text) && hashes.TryGetValue(p, out var hash) && Hash(text) == hash))
            .Order(StringComparer.Ordinal)];

    private sealed record Manifest(ConfigCopyHeld? Held, IReadOnlyDictionary<string, string> Files, IReadOnlyList<ConfigCopyChange> Changes, string? Problem)
    {
        public static readonly Manifest Empty = new(null, new Dictionary<string, string>(), [], null);
    }

    private Manifest ReadManifest()
    {
        if (!File.Exists(ManifestPath)) return Manifest.Empty;
        JsonObject json;
        try { json = JsonNode.Parse(File.ReadAllText(ManifestPath)) as JsonObject ?? throw new JsonException("not an object"); }
        catch (JsonException ex) { throw new ConfigCopyException(500, $"{ManifestPath} is not the JSON of a configuration copy ({ex.Message}); remove it and the console sends the copy again.", ex); }
        var format = (string?)json["format"];
        if (format != $"{Format}/{Version}")
            throw new ConfigCopyException(500, $"{ManifestPath} is format '{format}', and this release reads {Format}/{Version}; remove it and the console sends the copy again.");
        try
        {
            var held = (string?)json["commit"] is { } commit
                ? new ConfigCopyHeld(commit, (string?)json["digest"] ?? "", json["received_at"]!.GetValue<DateTimeOffset>(), (string?)json["from"])
                : null;
            var files = (json["files"] as JsonObject ?? []).ToDictionary(f => f.Key, f => (string?)f.Value ?? "", StringComparer.Ordinal);
            var changes = (json["changes"] as JsonArray ?? []).OfType<JsonObject>().Select(c => new ConfigCopyChange((string)c["id"]!, (string?)c["message"] ?? "",
                (string?)c["author"]?["name"] ?? "", (string?)c["author"]?["email"] ?? "", c["at"]!.GetValue<DateTimeOffset>(),
                [.. (c["paths"] as JsonArray ?? []).Select(p => (string)p!)])).ToList();
            return new Manifest(held, files, changes, (string?)json["problem"]);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or NullReferenceException or JsonException)
        {
            throw new ConfigCopyException(500, $"{ManifestPath} does not read as a configuration copy ({ex.Message}); remove it and the console sends the copy again.", ex);
        }
    }

    private void WriteManifest(Manifest manifest)
    {
        var json = new JsonObject
        {
            ["format"] = $"{Format}/{Version}",
            ["commit"] = manifest.Held?.Commit,
            ["digest"] = manifest.Held?.Digest,
            ["received_at"] = manifest.Held?.ReceivedAt,
            ["from"] = manifest.Held?.From,
            ["files"] = new JsonObject(manifest.Files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))),
            ["changes"] = new JsonArray([.. manifest.Changes.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["message"] = c.Message, ["author"] = new JsonObject { ["name"] = c.AuthorName, ["email"] = c.AuthorEmail }, ["at"] = c.At,
                ["paths"] = new JsonArray([.. c.Paths.Select(p => (JsonNode)p)]),
            })]),
            ["problem"] = manifest.Problem,
        };
        Directory.CreateDirectory(Folder);
        var temp = ManifestPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temp, json.ToJsonString(Indented), new UTF8Encoding(false));
        ConfigFileReplace.Replace(temp, ManifestPath);
    }
}
