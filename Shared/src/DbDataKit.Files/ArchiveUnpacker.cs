using System.Formats.Tar;
using System.IO.Compression;

namespace DbDataKit.Files;

/// <summary>An archive that is not unpacked: an entry that would land outside the folder, a link that points outside the archive, a kind of entry that is not a file, or more than the limits allow.</summary>
public sealed class ArchiveRefusedException(string message) : IOException(message);

/// <summary>The kinds of archive <see cref="ArchiveUnpacker"/> reads.</summary>
public enum ArchiveKind
{
    Zip,
    TarGz,
}

/// <summary>How much an archive may unpack to: <paramref name="MaxBytes"/> in all (the copies that stand for links included) and <paramref name="MaxEntries"/> entries.</summary>
public sealed record UnpackLimits(long MaxBytes, int MaxEntries = 100_000);

/// <summary>
/// Unpacks a <c>.zip</c> or <c>.tar.gz</c> archive that nobody vouched for into an empty folder. Every entry must stay inside the folder: a name that is absolute, has a drive letter or a <c>..</c> part is refused.
/// A link (a symbolic or hard link of a tar file, a symbolic link of a zip file) becomes a copy of the file it names, so the folder holds plain files only; a link whose target is outside the archive, is missing or
/// is a folder is refused. The bytes written are counted as they are written, so an archive that claims small sizes and unpacks to more is stopped at the limit. Devices, pipes and other entry kinds are refused.
/// A zip file is checked whole before anything is written: its entry count, every entry's name and the sizes it declares. On Linux and macOS a file keeps the permission bits the archive gives it
/// (a program keeps its execute bit), less write for the group and others, and always readable and writable by its owner; a copy that stands for a link gets the bits of the file it names.
/// </summary>
/// <remarks>Each refusal names the entry and the reason. The folder may hold a part of a tar file after a refusal; the caller removes it.</remarks>
public static class ArchiveUnpacker
{
    /// <summary>The kind of archive <paramref name="file"/> is, read from its first bytes (a zip file starts with <c>PK</c>, a gzip stream with <c>1F 8B</c>), so an address need not end in the archive's extension; null when it is neither.</summary>
    public static ArchiveKind? Detect(string file)
    {
        Span<byte> magic = stackalloc byte[2];
        using var stream = File.OpenRead(file);
        if (stream.ReadAtLeast(magic, 2, throwOnEndOfStream: false) < 2) return null;
        if (magic[0] == (byte)'P' && magic[1] == (byte)'K') return ArchiveKind.Zip;
        if (magic[0] == 0x1F && magic[1] == 0x8B) return ArchiveKind.TarGz;
        return null;
    }

    /// <summary>Unpacks <paramref name="archive"/> into <paramref name="folder"/> (created when missing) and returns the files written, relative to it with <c>/</c>, in order.</summary>
    public static IReadOnlyList<string> Unpack(string archive, ArchiveKind kind, string folder, UnpackLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(folder);
        var state = new State(folder, limits);
        if (kind == ArchiveKind.Zip) UnpackZip(archive, state);
        else UnpackTar(archive, state);
        state.ResolveLinks();
        return [.. state.Files.Order(StringComparer.Ordinal)];
    }

    private static void UnpackZip(string archive, State state)
    {
        using var zip = ZipFile.OpenRead(archive);
        // the central directory lists every entry, so a bad name or a declared size over the limit is refused before the first file is written
        long declared = 0;
        foreach (var entry in zip.Entries)
        {
            state.Count(entry.FullName);
            if (Normalize(entry.FullName) is { Length: > 0 } checkedName) state.PathOf(checkedName, entry.FullName);
            if (!IsFolder(entry) && ZipType(entry) is not (0 or 0x8000 or 0xA000))
                throw new ArchiveRefusedException($"The entry '{entry.FullName}' is not a file or a folder; an archive is unpacked into plain files only.");
            declared += entry.Length;
            if (declared > state.Limits.MaxBytes)
                throw new ArchiveRefusedException($"The archive declares more than {Size(state.Limits.MaxBytes)} (at '{entry.FullName}'), the most one is unpacked to.");
        }

        foreach (var entry in zip.Entries)
        {
            var name = Normalize(entry.FullName);
            if (name.Length == 0 || IsFolder(entry))
            {
                if (name.Length > 0) Directory.CreateDirectory(state.PathOf(name, entry.FullName));
                continue;
            }

            // a symbolic link keeps its target as the entry's content
            if (ZipType(entry) == 0xA000)
            {
                using var reader = new StreamReader(entry.Open());
                state.Link(name, entry.FullName, reader.ReadToEnd(), symbolic: true);
                continue;
            }

            using var data = entry.Open();
            var mode = (entry.ExternalAttributes >> 16) & 0x1FF;
            state.Write(name, entry.FullName, data, mode == 0 ? null : (UnixFileMode)mode);
        }
    }

    private static bool IsFolder(ZipArchiveEntry entry) => entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');

    /// <summary>The file type of a zip entry made on Unix, kept in the upper half of its external attributes: <c>0x8000</c> a file, <c>0xA000</c> a symbolic link, <c>0</c> when not recorded.</summary>
    private static int ZipType(ZipArchiveEntry entry) => (entry.ExternalAttributes >> 16) & 0xF000;

    private static void UnpackTar(string archive, State state)
    {
        using var file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (reader.GetNextEntry() is { } entry)
        {
            switch (entry.EntryType)
            {
                case TarEntryType.GlobalExtendedAttributes:
                    continue;
                case TarEntryType.Directory:
                    state.Count(entry.Name);
                    if (Normalize(entry.Name) is { Length: > 0 } folder) Directory.CreateDirectory(state.PathOf(folder, entry.Name));
                    continue;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    state.Count(entry.Name);
                    state.Write(Normalize(entry.Name), entry.Name, entry.DataStream ?? Stream.Null, entry.Mode);
                    continue;
                case TarEntryType.SymbolicLink or TarEntryType.HardLink:
                    state.Count(entry.Name);
                    state.Link(Normalize(entry.Name), entry.Name, entry.LinkName, symbolic: entry.EntryType == TarEntryType.SymbolicLink);
                    continue;
                default:
                    throw new ArchiveRefusedException($"The entry '{entry.Name}' is a {entry.EntryType} entry; an archive is unpacked into plain files only.");
            }
        }
    }

    /// <summary>An entry's name with <c>/</c> separators and no leading <c>./</c>; refused when it is absolute, has a drive letter, a NUL or a <c>..</c> part.</summary>
    internal static string Normalize(string entryName)
    {
        if (entryName.Contains('\0')) throw new ArchiveRefusedException($"An entry's name holds a NUL character: '{entryName.Replace("\0", "\\0", StringComparison.Ordinal)}'.");
        var name = entryName.Replace('\\', '/');
        if (name.StartsWith('/') || (name.Length >= 2 && name[1] == ':')) throw new ArchiveRefusedException($"The entry '{entryName}' has an absolute path; an archive's entries are relative to its folder.");
        var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        if (parts.Contains("..")) throw new ArchiveRefusedException($"The entry '{entryName}' goes up a folder (`..`) and would land outside the archive's folder.");
        return string.Join('/', parts);
    }

    /// <summary>The permission bits a file may take from an archive: no set-user or set-group bit, nothing the group or others may write.</summary>
    private const UnixFileMode Kept = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                                      | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private sealed class State(string folder, UnpackLimits limits)
    {
        public UnpackLimits Limits => limits;

        private readonly string _root = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        private readonly List<(string Name, string Entry, string Target)> _links = [];
        private readonly Dictionary<string, UnixFileMode> _modes = new(StringComparer.Ordinal);
        private int _entries;
        private long _written;

        public HashSet<string> Files { get; } = new(StringComparer.Ordinal);

        public void Count(string entry)
        {
            if (++_entries > limits.MaxEntries) throw new ArchiveRefusedException($"The archive has more than {limits.MaxEntries} entries (at '{entry}'), the most one is unpacked with.");
        }

        /// <summary>The path of an entry under the folder, checked once more after the full path is made.</summary>
        public string PathOf(string name, string entry)
        {
            var full = Path.GetFullPath(Path.Combine(_root, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(_root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new ArchiveRefusedException($"The entry '{entry}' would land outside the archive's folder.");
            return full;
        }

        public void Write(string name, string entry, Stream data, UnixFileMode? mode)
        {
            if (name.Length == 0) throw new ArchiveRefusedException($"The entry '{entry}' has no name.");
            var path = PathOf(name, entry);
            if (Directory.Exists(path)) throw new ArchiveRefusedException($"The entry '{entry}' is a file where the archive has a folder of that name.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var target = File.Create(path)) Copy(data, target, entry);
            Files.Add(name);
            if (mode is { } bits)
            {
                bits = (bits & Kept) | UnixFileMode.UserRead | UnixFileMode.UserWrite;
                _modes[name] = bits;
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, bits);
            }
        }

        public void Link(string name, string entry, string target, bool symbolic)
        {
            if (name.Length == 0) throw new ArchiveRefusedException($"The link '{entry}' has no name.");
            if (string.IsNullOrEmpty(target) || target.Contains('\0')) throw new ArchiveRefusedException($"The link '{entry}' names no target.");
            var to = target.Replace('\\', '/');
            if (to.StartsWith('/') || (to.Length >= 2 && to[1] == ':')) throw new ArchiveRefusedException($"The link '{entry}' points to '{target}', an absolute path outside the archive.");
            // a symbolic link is read from its own folder, a hard link from the archive's root
            var parts = symbolic ? name.Split('/')[..^1].ToList() : [];
            foreach (var part in to.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == ".") continue;
                if (part != "..") { parts.Add(part); continue; }
                if (parts.Count == 0) throw new ArchiveRefusedException($"The link '{entry}' points to '{target}', which is outside the archive.");
                parts.RemoveAt(parts.Count - 1);
            }

            if (parts.Count == 0) throw new ArchiveRefusedException($"The link '{entry}' points to the archive's own folder.");
            _links.Add((name, entry, string.Join('/', parts)));
        }

        /// <summary>Makes each link a copy of the file it names, following a link to a link, once every entry was read (a link may come before its target).</summary>
        public void ResolveLinks()
        {
            var targets = _links.ToDictionary(l => l.Name, l => l.Target, StringComparer.Ordinal);
            foreach (var (name, entry, target) in _links)
            {
                var at = target;
                for (var hops = 0; targets.TryGetValue(at, out var next); hops++)
                {
                    if (hops >= 40) throw new ArchiveRefusedException($"The link '{entry}' goes through more than 40 links, or round in a circle.");
                    at = next;
                }

                var source = PathOf(at, entry);
                if (Directory.Exists(source)) throw new ArchiveRefusedException($"The link '{entry}' points to the folder '{at}'; only a link to a file is unpacked (as a copy of it).");
                if (!Files.Contains(at)) throw new ArchiveRefusedException($"The link '{entry}' points to '{at}', which the archive does not hold.");
                using var data = File.OpenRead(source);
                Write(name, entry, data, _modes.TryGetValue(at, out var mode) ? mode : null);
            }
        }

        private void Copy(Stream from, Stream to, string entry)
        {
            var buffer = new byte[81920];
            int read;
            while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
            {
                _written += read;
                if (_written > limits.MaxBytes)
                    throw new ArchiveRefusedException($"The archive unpacks to more than {Size(limits.MaxBytes)} (at '{entry}'), the most one is unpacked to.");
                to.Write(buffer, 0, read);
            }
        }
    }

    /// <summary>A size in words: <c>1 GiB</c>, <c>200 MiB</c>, <c>512 KiB</c>, <c>17 bytes</c>.</summary>
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 when bytes % (1L << 30) == 0 => $"{bytes >> 30} GiB",
        >= 1L << 20 when bytes % (1L << 20) == 0 => $"{bytes >> 20} MiB",
        >= 1L << 10 when bytes % (1L << 10) == 0 => $"{bytes >> 10} KiB",
        _ => $"{bytes} bytes",
    };
}
