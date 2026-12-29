using System.Buffers.Binary;
using System.Formats.Tar;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.Sandbox;

/// <summary>
/// The parts of the host API's sandboxed runs that both ends speak: a service container asks for a run, a share or the ceilings on its endpoint
/// (<see cref="HostSandboxClient"/>), and the host answers (<c>HostRuns</c> in <c>DbDataKit.Host</c>). Requests and answers are JSON lines; files
/// travel as a tar archive cut into chunks, each a big-endian length of 4 bytes and at most <see cref="MaxChunk"/> bytes, a chunk of length 0 ending
/// the archive. The host carries each connection a run makes to its relay into the caller's container, to <see cref="CallerSocket"/>, and first
/// writes a line that names the run, <c>{"run":"&lt;id&gt;"}</c>.
/// Design: docs/host-service.md#sandboxed-runs
/// </summary>
public static class HostRunProtocol
{
    /// <summary>The host service's program, as a person types it on the machine.</summary>
    public const string HostProgram = DbDataKit.Hosting.Startup.ServicePaths.HostProgram;

    /// <summary>
    /// The socket in a service container where the host carries the connections of that service's runs: the container's relay connects each
    /// connection the host opens to it, and the service's client listens on it while it has runs.
    /// </summary>
    public const string CallerSocket = "/tmp/dbdatakit-host/runs.sock";

    /// <summary>The most bytes one chunk of an archive holds.</summary>
    public const int MaxChunk = 64 * 1024;

    /// <summary>The longest line the client reads from the host: a run's result carries the run's output, up to the host's ceiling of each stream.</summary>
    public const int MaxAnswerLine = 8 * 1024 * 1024;

    /// <summary>Writes one JSON object as a line.</summary>
    public static async Task WriteLineAsync(Stream stream, JsonObject message, CancellationToken cancel)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(message.ToJsonString() + "\n"), cancel).ConfigureAwait(false);
        await stream.FlushAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>Reads one line of at most <paramref name="max"/> bytes, without its newline; null when the stream ends first.</summary>
    public static async Task<string?> ReadLineAsync(Stream stream, int max, CancellationToken cancel)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one, cancel).ConfigureAwait(false) == 0) return null;
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            if (buffer.Length >= max) throw new InvalidDataException($"a line longer than {max} bytes");
            buffer.WriteByte(one[0]);
        }
    }

    /// <summary>
    /// Writes the files of <paramref name="folder"/> as a tar archive in chunks: its folders, files and links, with their modes, and the end chunk.
    /// <paramref name="skip"/> names entries at the top of the folder that stay out, such as the socket the caller listens on there.
    /// </summary>
    public static async Task WriteFolderAsync(string folder, Stream stream, IReadOnlyCollection<string> skip, CancellationToken cancel)
    {
        await using (var chunks = new ChunkWriter(stream))
        {
            var written = 0;
            await using (var tar = new TarWriter(chunks, TarEntryFormat.Pax, leaveOpen: true))
                written = await WriteEntriesAsync(tar, folder, "", skip, cancel).ConfigureAwait(false);
            // a writer with no entry writes nothing at all, which tar refuses as no archive; an empty archive is its two zero blocks
            if (written == 0) await chunks.WriteAsync(new byte[1024], cancel).ConfigureAwait(false);
            await chunks.EndAsync(cancel).ConfigureAwait(false);
        }
    }

    private static async Task<int> WriteEntriesAsync(TarWriter tar, string folder, string prefix, IReadOnlyCollection<string> skip, CancellationToken cancel)
    {
        var written = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(folder).Order(StringComparer.Ordinal))
        {
            var name = prefix + Path.GetFileName(path);
            if (prefix.Length == 0 && skip.Contains(name)) continue;
            var info = new FileInfo(path);
            var isFolder = info.Attributes.HasFlag(FileAttributes.Directory) && info.LinkTarget is null;
            await tar.WriteEntryAsync(path, isFolder ? name + "/" : name, cancel).ConfigureAwait(false);
            written++;
            if (isFolder) written += await WriteEntriesAsync(tar, path, name + "/", skip, cancel).ConfigureAwait(false);
        }
        return written;
    }

    /// <summary>
    /// Reads a tar archive in chunks into <paramref name="folder"/>. The archive comes from a run, so it is untrusted: only folders and regular files
    /// are written, never a link or a device; a name that is absolute or holds <c>..</c>, or a path through a link in <paramref name="folder"/>, stops
    /// the copy with <see cref="InvalidDataException"/>; a file's mode keeps its read, write and execute bits only.
    /// </summary>
    public static async Task ExtractAsync(Stream stream, string folder, CancellationToken cancel)
    {
        var chunks = new ChunkReader(stream);
        await using (var tar = new TarReader(chunks, leaveOpen: true))
            while (await tar.GetNextEntryAsync(copyData: false, cancel).ConfigureAwait(false) is { } entry)
            {
                var name = entry.Name.Replace('\\', '/');
                while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
                name = name.TrimEnd('/');
                if (name is "" or ".") continue;
                var parts = name.Split('/');
                if (name.StartsWith('/') || parts.Any(p => p is "" or "." or ".."))
                    throw new InvalidDataException($"The run's files name '{entry.Name}', which is not a path inside its folder; nothing more was copied.");
                var target = Path.Combine([folder, .. parts]);
                var parent = folder;
                foreach (var part in parts[..^1])
                {
                    parent = Path.Combine(parent, part);
                    if (new DirectoryInfo(parent).LinkTarget is not null)
                        throw new InvalidDataException($"The run's file '{name}' would be written through the link {parent}; nothing more was copied.");
                    Directory.CreateDirectory(parent);
                }
                var existing = new FileInfo(target);
                if (existing.LinkTarget is not null) existing.Delete();
                switch (entry.EntryType)
                {
                    case TarEntryType.Directory:
                        Directory.CreateDirectory(target);
                        break;
                    case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                        await using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                            if (entry.DataStream is { } data) await data.CopyToAsync(file, cancel).ConfigureAwait(false);
                        if (!OperatingSystem.IsWindows())
                            File.SetUnixFileMode(target, (entry.Mode & (UnixFileMode)0x1FF) | UnixFileMode.UserRead | UnixFileMode.UserWrite);
                        break;
                    default:
                        // a link, a hard link, a device or a pipe made by the run is not made on the caller's side
                        break;
                }
            }
        // what follows the archive's end blocks, up to the end chunk
        await chunks.CopyToAsync(Stream.Null, cancel).ConfigureAwait(false);
    }

    /// <summary>Copies an archive's chunks from one stream to another as they come, up to and with the end chunk.</summary>
    public static async Task CopyChunksAsync(Stream from, Stream to, CancellationToken cancel)
    {
        await using var writer = new ChunkWriter(to);
        await new ChunkReader(from).CopyToAsync(writer, MaxChunk, cancel).ConfigureAwait(false);
        await writer.EndAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>Writes what is written to it as chunks on the stream under it; <see cref="EndAsync"/> writes the end chunk. Disposing it leaves the stream open.</summary>
    public sealed class ChunkWriter(Stream stream) : Stream
    {
        private readonly byte[] header = new byte[4];

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (buffer.Length > 0)
            {
                var piece = buffer[..Math.Min(buffer.Length, MaxChunk)];
                BinaryPrimitives.WriteInt32BigEndian(header, piece.Length);
                await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                await stream.WriteAsync(piece, cancellationToken).ConfigureAwait(false);
                buffer = buffer[piece.Length..];
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count).GetAwaiter().GetResult();

        /// <summary>Writes the end chunk.</summary>
        public async Task EndAsync(CancellationToken cancel)
        {
            BinaryPrimitives.WriteInt32BigEndian(header, 0);
            await stream.WriteAsync(header, cancel).ConfigureAwait(false);
            await stream.FlushAsync(cancel).ConfigureAwait(false);
        }

        public override void Flush() => stream.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => stream.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Reads the bytes of the chunks on the stream under it, and ends at the end chunk; a chunk longer than <see cref="MaxChunk"/> or a stream that ends inside one fails.</summary>
    public sealed class ChunkReader(Stream stream) : Stream
    {
        private readonly byte[] header = new byte[4];
        private int left;
        private bool ended;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            while (left == 0)
            {
                if (ended) return 0;
                await FillAsync(header, cancellationToken).ConfigureAwait(false);
                var length = BinaryPrimitives.ReadInt32BigEndian(header);
                if (length is < 0 or > MaxChunk) throw new InvalidDataException($"a chunk of {length} bytes, outside 0 to {MaxChunk}");
                if (length == 0) ended = true;
                left = length;
            }
            var n = await stream.ReadAsync(buffer[..Math.Min(buffer.Length, left)], cancellationToken).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException("The connection ended inside a chunk of files.");
            left -= n;
            return n;
        }

        private async Task FillAsync(Memory<byte> target, CancellationToken cancel)
        {
            var at = 0;
            while (at < target.Length)
            {
                var n = await stream.ReadAsync(target[at..], cancel).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException("The connection ended before the end of the files.");
                at += n;
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
