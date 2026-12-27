using System.Formats.Tar;
using System.Text;
using DbDataKit.Host;

namespace DbDataKit.Host.Tests;

/// <summary>A share's archive passes on its way into the share's volume only with folders and regular files, with the shared folders' modes.</summary>
public sealed class HostShareArchiveTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task Folders_and_files_pass_with_mode_0755_for_folders_and_executables_and_0644_for_the_rest()
    {
        var archive = await ArchiveAsync(
            new PaxTarEntry(TarEntryType.Directory, "./lib/") { Mode = (UnixFileMode)0x1C0 },
            File("lib/job.dll", "dll", 0x180),
            File("lib/tool", "tool", 0x1C0),
            File("readme.txt", "open to all", 0x1B6));
        using var copied = new MemoryStream();

        var refused = await HostShareArchive.CopyAsync(archive, copied, Cancel);

        Assert.Null(refused);
        var entries = await ReadAsync(copied);
        Assert.Equal(
            ["./ Directory 755", "lib/ Directory 755", "lib/job.dll RegularFile 644 dll", "lib/tool RegularFile 755 tool", "readme.txt RegularFile 644 open to all"],
            entries);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task An_archive_read_and_written_as_streams_that_cannot_seek_passes_whole()
    {
        var big = new string('x', 300_000);
        var archive = await ArchiveAsync(File("big.txt", big, 0x1A4), File("small.txt", "small", 0x1A4));
        using var copied = new MemoryStream();

        var refused = await HostShareArchive.CopyAsync(new OneWay(archive), new OneWay(copied), Cancel);

        Assert.Null(refused);
        Assert.Equal(["./ Directory 755", $"big.txt RegularFile 644 {big}", "small.txt RegularFile 644 small"], await ReadAsync(copied));
    }

    [Theory(Timeout = HostTestTimeouts.Ordinary)]
    [InlineData(TarEntryType.SymbolicLink)]
    [InlineData(TarEntryType.HardLink)]
    [InlineData(TarEntryType.Fifo)]
    [InlineData(TarEntryType.CharacterDevice)]
    [InlineData(TarEntryType.BlockDevice)]
    public async Task A_link_a_device_or_a_pipe_refuses_the_share_as_the_launcher_does(TarEntryType kind)
    {
        var other = new PaxTarEntry(kind, "lib/other");
        if (kind is TarEntryType.SymbolicLink or TarEntryType.HardLink) other.LinkName = "/etc/passwd";
        var archive = await ArchiveAsync(File("lib/job.dll", "dll", 0x1A4), other, File("later.txt", "after", 0x1A4));
        using var copied = new MemoryStream();

        var refused = await HostShareArchive.CopyAsync(archive, copied, Cancel);

        Assert.Equal("The folder to share holds lib/other, which is a link or not a file or a folder; a shared folder holds only files and folders.", refused);
        // what passed before the refusal is a whole archive, which the host throws away with its volume; nothing after it is copied
        Assert.Equal(["./ Directory 755", "lib/job.dll RegularFile 644 dll"], await ReadAsync(copied));
    }

    [Theory(Timeout = HostTestTimeouts.Ordinary)]
    [InlineData("/etc/cron.d/job")]
    [InlineData("../outside.txt")]
    [InlineData("lib/../../outside.txt")]
    public async Task A_name_outside_the_share_refuses_it(string name)
    {
        var archive = await ArchiveAsync(File(name, "x", 0x1A4));
        using var copied = new MemoryStream();

        var refused = await HostShareArchive.CopyAsync(archive, copied, Cancel);

        Assert.Equal($"The folder to share names '{name}', which is not a path inside it; a shared folder holds only its own files and folders.", refused);
    }

    // a connection's stream: it reads or writes in one pass and cannot seek
    private sealed class OneWay(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }

    private static PaxTarEntry File(string name, string text, int mode) =>
        new(TarEntryType.RegularFile, name) { Mode = (UnixFileMode)mode, DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) };

    private static async Task<MemoryStream> ArchiveAsync(params PaxTarEntry[] entries)
    {
        var archive = new MemoryStream();
        await using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
            foreach (var entry in entries) await writer.WriteEntryAsync(entry, Cancel);
        archive.Position = 0;
        return archive;
    }

    private static async Task<List<string>> ReadAsync(MemoryStream copied)
    {
        copied.Position = 0;
        var entries = new List<string>();
        await using var reader = new TarReader(copied);
        while (await reader.GetNextEntryAsync(copyData: true, Cancel) is { } entry)
        {
            var text = entry.DataStream is { } data ? " " + await new StreamReader(data).ReadToEndAsync(Cancel) : "";
            entries.Add($"{entry.Name} {entry.EntryType} {Convert.ToString((int)entry.Mode, 8)}{text}");
        }
        return entries;
    }
}
