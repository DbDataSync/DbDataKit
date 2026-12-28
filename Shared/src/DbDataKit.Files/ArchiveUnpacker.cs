using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using SharpCompress.Compressors.Xz;
using SharpCompress.Compressors.ZStandard;

namespace DbDataKit.Files;

/// <summary>An archive that is not unpacked: an entry that would land outside the folder, a link that points outside the archive, a kind of entry that is not a file, or more than the limits allow.</summary>
public sealed class ArchiveRefusedException(string message) : IOException(message);

/// <summary>The kinds of archive <see cref="ArchiveUnpacker"/> reads, each told by its first bytes (<see cref="ArchiveUnpacker.Detect"/>).</summary>
public enum ArchiveKind
{
    /// <summary>A zip file.</summary>
    Zip,

    /// <summary>A tar file compressed with gzip.</summary>
    TarGz,

    /// <summary>A tar file with no compression.</summary>
    Tar,

    /// <summary>A tar file compressed with xz.</summary>
    TarXz,

    /// <summary>A tar file compressed with zstd.</summary>
    TarZst,

    /// <summary>A Debian package: an <c>ar</c> file whose <c>data.tar</c> member (with no compression, gzip, xz or zstd) is unpacked; nothing else of it is read or run.</summary>
    Deb,
}

/// <summary>How much an archive may unpack to: <paramref name="MaxBytes"/> in all (the copies that stand for links included) and <paramref name="MaxEntries"/> entries.</summary>
public sealed record UnpackLimits(long MaxBytes, int MaxEntries = 100_000);

/// <summary>
/// Unpacks an archive that nobody vouched for (a <c>.zip</c>, <c>.tar</c>, <c>.tar.gz</c>, <c>.tar.xz</c>, <c>.tar.zst</c> or <c>.deb</c> file) into an empty folder. Every entry must stay inside the folder: a name that is absolute, has a drive letter or a <c>..</c> part is refused.
/// A link (a symbolic or hard link of a tar file, a symbolic link of a zip file) becomes a copy of the file it names, so the folder holds plain files only; a link whose target is outside the archive, is missing or
/// is a folder is refused. The bytes written are counted as they are written, so an archive that claims small sizes and unpacks to more is stopped at the limit. Devices, pipes and other entry kinds are refused.
/// A zip file is checked whole before anything is written: its entry count, and the name, kind and declared size of every entry it unpacks. On Linux and macOS a file keeps the permission bits the archive gives it
/// (a program keeps its execute bit), less write for the group and others, and always readable and writable by its owner; a copy that stands for a link gets the bits of the file it names.
/// Of a <c>.deb</c> file only the files of its <c>data.tar</c> member are unpacked, as a tar file is; its control files and maintainer scripts are skipped and nothing is run. The package's files are
/// installed at the system's root, so in a <c>.deb</c> a link with an absolute target (<c>/usr/lib/x86_64-linux-gnu/libfontconfig.so.1.12.1</c>) names a file of the archive from its root; in any other archive it is refused.
/// </summary>
/// <remarks>Each refusal names the entry and the reason. The folder may hold a part of a tar file after a refusal; the caller removes it.</remarks>
public static class ArchiveUnpacker
{
    /// <summary>The kinds read, in words, for a message about a file that is none of them.</summary>
    public const string KindsInWords = "a zip, tar, tar.gz, tar.xz, tar.zst or deb file";

    /// <summary>The first bytes that tell each kind; the one place they are written.</summary>
    private static class Signature
    {
        public static ReadOnlySpan<byte> Zip => "PK"u8;
        public static ReadOnlySpan<byte> Gzip => [0x1F, 0x8B];
        public static ReadOnlySpan<byte> Xz => [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00];
        public static ReadOnlySpan<byte> Zstd => [0x28, 0xB5, 0x2F, 0xFD];
        public static ReadOnlySpan<byte> Ar => "!<arch>\n"u8;

        /// <summary>A POSIX or GNU tar file has <c>ustar</c> in its first header, at <see cref="UstarAt"/>.</summary>
        public static ReadOnlySpan<byte> Ustar => "ustar"u8;

        public const int UstarAt = 257;

        /// <summary>How many first bytes tell every kind.</summary>
        public const int Length = UstarAt + 5;
    }

    /// <summary>The kind of archive <paramref name="file"/> is, read from its first bytes, so an address or a file named by its hash need not end in the archive's extension; null when it is none of them.</summary>
    public static ArchiveKind? Detect(string file)
    {
        var head = new byte[Signature.Length];
        using var stream = File.OpenRead(file);
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return DetectHead(head.AsSpan(0, read));
    }

    private static ArchiveKind? DetectHead(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith(Signature.Zip)) return ArchiveKind.Zip;
        if (head.StartsWith(Signature.Gzip)) return ArchiveKind.TarGz;
        if (head.StartsWith(Signature.Xz)) return ArchiveKind.TarXz;
        if (head.StartsWith(Signature.Zstd)) return ArchiveKind.TarZst;
        if (head.StartsWith(Signature.Ar)) return ArchiveKind.Deb;
        if (head.Length >= Signature.Length && head[Signature.UstarAt..].StartsWith(Signature.Ustar)) return ArchiveKind.Tar;
        return null;
    }

    /// <summary>Unpacks <paramref name="archive"/> into <paramref name="folder"/> (created when missing) and returns the files written, relative to it with <c>/</c>, in order.</summary>
    /// <param name="archive">The archive file.</param>
    /// <param name="kind">Its kind, from <see cref="Detect"/> or known to the caller.</param>
    /// <param name="folder">Where its files go.</param>
    /// <param name="limits">How much it may unpack to.</param>
    /// <param name="select">
    /// Which entries are unpacked and under what name: it gets each entry's name as the archive writes it and returns the name to unpack it under, or
    /// null to skip the entry (a skipped entry still counts towards <see cref="UnpackLimits.MaxEntries"/>). The returned name is checked as any entry's
    /// name is, so a name it decodes (a <c>.nupkg</c> file's <c>%2E%2E/</c>) cannot leave the folder. Null unpacks every entry under its own name.
    /// </param>
    public static IReadOnlyList<string> Unpack(string archive, ArchiveKind kind, string folder, UnpackLimits limits, Func<string, string?>? select = null)
    {
        ArgumentNullException.ThrowIfNull(limits);
        folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(folder);
        var state = new State(folder, limits, select ?? (name => name));
        switch (kind)
        {
            case ArchiveKind.Zip:
                UnpackZip(archive, state);
                break;
            case ArchiveKind.Deb:
                UnpackDeb(archive, state);
                break;
            default:
                using (var file = File.OpenRead(archive))
                using (var tar = Decompress(file, kind))
                    UnpackTar(tar, state, linksFromRoot: false);
                break;
        }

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
            if (state.Select(entry.FullName) is not { } selected) continue;
            if (Normalize(selected) is { Length: > 0 } checkedName) state.PathOf(checkedName, entry.FullName);
            if (!IsFolder(entry) && ZipType(entry) is not (0 or 0x8000 or 0xA000))
                throw new ArchiveRefusedException($"The entry '{entry.FullName}' is not a file or a folder; an archive is unpacked into plain files only.");
            declared += entry.Length;
            if (declared > state.Limits.MaxBytes)
                throw new ArchiveRefusedException($"The archive declares more than {Size(state.Limits.MaxBytes)} (at '{entry.FullName}'), the most one is unpacked to.");
        }

        foreach (var entry in zip.Entries)
        {
            if (state.Select(entry.FullName) is not { } selected) continue;
            var name = Normalize(selected);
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

    /// <summary>The tar stream inside a compressed one.</summary>
    private static Stream Decompress(Stream stream, ArchiveKind kind) => kind switch
    {
        ArchiveKind.Tar => stream,
        ArchiveKind.TarGz => new GZipStream(stream, CompressionMode.Decompress),
        ArchiveKind.TarXz => new XZStream(stream),
        ArchiveKind.TarZst => new DecompressionStream(stream),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of tar file."),
    };

    /// <summary>
    /// The <c>data.tar</c> member of a Debian package, unpacked as a tar file. An <c>ar</c> file is its signature, then members, each a 60-byte header
    /// (name in bytes 0 to 15, size in decimal in bytes 48 to 57, <c>`\n</c> at 58) and its bytes, padded to an even length.
    /// </summary>
    private static void UnpackDeb(string archive, State state)
    {
        using var file = File.OpenRead(archive);
        var signature = new byte[Signature.Ar.Length];
        if (file.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) < signature.Length || !signature.AsSpan().SequenceEqual(Signature.Ar))
            throw new ArchiveRefusedException("The file is not a deb file: it does not start with an ar file's signature.");
        var header = new byte[60];
        var found = false;
        while (file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) is var read and > 0)
        {
            if (read < header.Length || header[58] != (byte)'`' || header[59] != (byte)'\n')
                throw new ArchiveRefusedException("The deb file's list of members is damaged.");
            var name = Encoding.ASCII.GetString(header, 0, 16).TrimEnd(' ').TrimEnd('/');
            if (!long.TryParse(Encoding.ASCII.GetString(header, 48, 10).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size > file.Length - file.Position)
                throw new ArchiveRefusedException($"The deb file's member '{name}' has a size that does not fit the file.");
            var start = file.Position;
            if (name.StartsWith("data.tar", StringComparison.Ordinal))
            {
                if (found) throw new ArchiveRefusedException("The deb file has two data.tar members.");
                found = true;
                var head = new byte[(int)Math.Min(size, Signature.Length)];
                file.ReadExactly(head);
                var kind = DetectHead(head);
                if (kind is not (ArchiveKind.Tar or ArchiveKind.TarGz or ArchiveKind.TarXz or ArchiveKind.TarZst))
                    throw new ArchiveRefusedException($"The deb file's member '{name}' is not a tar file with no compression, gzip, xz or zstd.");
                file.Position = start;
                using var member = new MemberStream(file, size);
                using var tar = Decompress(member, kind.Value);
                UnpackTar(tar, state, linksFromRoot: true);
            }

            file.Position = start + size + (size % 2);
        }

        if (!found) throw new ArchiveRefusedException("The deb file has no data.tar member, so it holds no files.");
    }

    /// <summary>The next <c>length</c> bytes of a stream, read without closing it.</summary>
    private sealed class MemberStream(Stream inner, long length) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        // xz's reader asks where it is in the stream it reads
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_read >= length) return 0;
            var read = inner.Read(buffer[..(int)Math.Min(buffer.Length, length - _read)]);
            _read += read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static void UnpackTar(Stream tar, State state, bool linksFromRoot)
    {
        using var reader = new TarReader(tar, leaveOpen: true);
        while (reader.GetNextEntry() is { } entry)
        {
            switch (entry.EntryType)
            {
                case TarEntryType.GlobalExtendedAttributes:
                    continue;
                case TarEntryType.Directory:
                    state.Count(entry.Name);
                    if (state.Select(entry.Name) is { } folderName && Normalize(folderName) is { Length: > 0 } folder) Directory.CreateDirectory(state.PathOf(folder, entry.Name));
                    continue;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    state.Count(entry.Name);
                    if (state.Select(entry.Name) is { } fileName) state.Write(Normalize(fileName), entry.Name, entry.DataStream ?? Stream.Null, entry.Mode);
                    continue;
                case TarEntryType.SymbolicLink or TarEntryType.HardLink:
                    state.Count(entry.Name);
                    if (state.Select(entry.Name) is { } linkName)
                        state.Link(Normalize(linkName), entry.Name, entry.LinkName, symbolic: entry.EntryType == TarEntryType.SymbolicLink, fromRoot: linksFromRoot);
                    continue;
                default:
                    if (state.Select(entry.Name) is null) { state.Count(entry.Name); continue; }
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

    private sealed class State(string folder, UnpackLimits limits, Func<string, string?> select)
    {
        public UnpackLimits Limits => limits;

        /// <summary>The name an entry is unpacked under, or null when it is skipped.</summary>
        public string? Select(string entry) => select(entry);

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

        public void Link(string name, string entry, string target, bool symbolic, bool fromRoot = false)
        {
            if (name.Length == 0) throw new ArchiveRefusedException($"The link '{entry}' has no name.");
            if (string.IsNullOrEmpty(target) || target.Contains('\0')) throw new ArchiveRefusedException($"The link '{entry}' names no target.");
            var to = target.Replace('\\', '/');
            var absolute = to.StartsWith('/');
            if ((absolute && !fromRoot) || (to.Length >= 2 && to[1] == ':')) throw new ArchiveRefusedException($"The link '{entry}' points to '{target}', an absolute path outside the archive.");
            // a symbolic link is read from its own folder, a hard link and an absolute target from the archive's root
            var parts = symbolic && !absolute ? name.Split('/')[..^1].ToList() : [];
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
