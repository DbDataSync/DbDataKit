using System.Formats.Tar;

namespace DbDataKit.Host;

/// <summary>
/// The check of a share's files on their way into the share's volume, the same rules the launcher applies when it seals a shared folder
/// (<c>SandboxShare</c>): a share holds only folders and regular files, never a link, a hard link, a device or a pipe, and no name outside the
/// share; its folders and executable files get mode 0755 and its other files 0644, whatever modes they came with. The service's archive is read
/// entry by entry and written again for <c>tar -x</c>, so only what passed the check reaches the volume.
/// Design: docs/host-service.md#sandboxed-runs
/// </summary>
internal static class HostShareArchive
{
    private const UnixFileMode Executable = (UnixFileMode)0x1ED; // 0755
    private const UnixFileMode Readable = (UnixFileMode)0x1A4;   // 0644
    private const UnixFileMode AnyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>
    /// Copies the archive <paramref name="archive"/> to <paramref name="into"/> as long as each entry passes; null when the whole archive passed, else
    /// why the share is refused. What was copied before a refusal is written as a complete archive, so the reader of <paramref name="into"/> ends
    /// cleanly; the caller throws that copy away. What follows the archive's end blocks in <paramref name="archive"/> is left unread.
    /// </summary>
    public static async Task<string?> CopyAsync(Stream archive, Stream into, CancellationToken cancel)
    {
        await using var reader = new TarReader(archive, leaveOpen: true);
        await using var writer = new TarWriter(into, TarEntryFormat.Pax, leaveOpen: true);
        // the share's own folder: tar gives the folder it unpacks into the mode of this entry
        await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, "./") { Mode = Executable }, cancel);
        while (await reader.GetNextEntryAsync(copyData: false, cancel) is { } entry)
        {
            if (entry.EntryType == TarEntryType.GlobalExtendedAttributes) continue;
            var name = entry.Name.Replace('\\', '/');
            while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
            name = name.TrimEnd('/');
            if (name is "" or ".") continue;
            if (name.StartsWith('/') || name.Split('/').Any(p => p is "" or "." or ".."))
                return $"The folder to share names '{entry.Name}', which is not a path inside it; a shared folder holds only its own files and folders.";
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, name + "/") { Mode = Executable, ModificationTime = entry.ModificationTime }, cancel);
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    var file = new PaxTarEntry(TarEntryType.RegularFile, name)
                    {
                        Mode = (entry.Mode & AnyExecute) != 0 ? Executable : Readable,
                        ModificationTime = entry.ModificationTime,
                        DataStream = entry.DataStream is { } data ? new Sized(data, entry.Length) : null,
                    };
                    await writer.WriteEntryAsync(file, cancel);
                    break;
                default:
                    return $"The folder to share holds {name}, which is a link or not a file or a folder; a shared folder holds only files and folders.";
            }
        }
        return null;
    }

    /// <summary>
    /// A file's data as the archive it is read from gives it, read once from its start, with the size its header gave: a writer to a stream that cannot
    /// seek takes only data whose length it knows.
    /// </summary>
    private sealed class Sized(Stream data, long length) : Stream
    {
        private long position;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;

        public override long Position
        {
            get => position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(data.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await data.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        // the data is read in one pass: a seek may only name where the reading is
        public override long Seek(long offset, SeekOrigin origin)
        {
            var to = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => position + offset, _ => length + offset };
            if (to != position) throw new NotSupportedException("A shared file's data is read once, from its start.");
            return position;
        }

        public override void Flush() { }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int read)
        {
            position += read;
            return read;
        }
    }
}
