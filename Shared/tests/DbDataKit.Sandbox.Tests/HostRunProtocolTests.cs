using System.Formats.Tar;

namespace DbDataKit.Sandbox.Tests;

/// <summary>
/// The files of a run the host service starts travel as a tar archive in chunks: the caller's inputs out, the run's outputs back. What comes back is
/// the run's, so it is untrusted: only folders and regular files are written, and nothing is written outside the run's folder or through a link.
/// </summary>
public sealed class HostRunProtocolTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("host-run-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task An_empty_folder_travels_as_an_empty_archive_which_tar_takes()
    {
        var from = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        await File.WriteAllTextAsync(Path.Combine(from, "runner.sock"), "", Cancel);

        var wire = new MemoryStream();
        await HostRunProtocol.WriteFolderAsync(from, wire, ["runner.sock"], Cancel);

        // the archive's two zero blocks in one chunk, then the end
        Assert.Equal(4 + 1024 + 4, wire.Length);
        wire.Position = 0;
        var to = Directory.CreateDirectory(Path.Combine(root, "to")).FullName;
        await HostRunProtocol.ExtractAsync(wire, to, Cancel);
        Assert.Empty(Directory.EnumerateFileSystemEntries(to));
    }

    [Fact]
    public async Task A_folder_travels_in_chunks_with_its_folders_files_and_modes_and_without_the_entries_named_to_skip()
    {
        var from = Directory.CreateDirectory(Path.Combine(root, "from")).FullName;
        Directory.CreateDirectory(Path.Combine(from, "src", "deep"));
        await File.WriteAllTextAsync(Path.Combine(from, "src", "deep", "main.ts"), "export {};", Cancel);
        var big = new byte[200_000];
        new Random(7).NextBytes(big);
        await File.WriteAllBytesAsync(Path.Combine(from, "big.bin"), big, Cancel);
        await File.WriteAllTextAsync(Path.Combine(from, "runner.sock"), "", Cancel);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(from, "big.bin"), (UnixFileMode)0x1ED);
            File.CreateSymbolicLink(Path.Combine(from, "node_modules"), "/input/store/node_modules");
        }

        var wire = new MemoryStream();
        await HostRunProtocol.WriteFolderAsync(from, wire, ["runner.sock"], Cancel);
        wire.Position = 0;

        // the caller's own archive: its link is a link, and the skipped socket is not in it
        var names = new List<(string Name, TarEntryType Type)>();
        await using (var tar = new TarReader(new HostRunProtocol.ChunkReader(wire), leaveOpen: true))
            while (await tar.GetNextEntryAsync(cancellationToken: Cancel) is { } entry) names.Add((entry.Name, entry.EntryType));
        Assert.DoesNotContain(names, n => n.Name == "runner.sock");
        Assert.Contains(names, n => n.Name == "src/deep/main.ts");
        if (!OperatingSystem.IsWindows()) Assert.Contains(names, n => n is { Name: "node_modules", Type: TarEntryType.SymbolicLink });

        wire.Position = 0;
        var to = Directory.CreateDirectory(Path.Combine(root, "to")).FullName;
        await HostRunProtocol.ExtractAsync(wire, to, Cancel);

        Assert.Equal("export {};", await File.ReadAllTextAsync(Path.Combine(to, "src", "deep", "main.ts"), Cancel));
        Assert.Equal(big, await File.ReadAllBytesAsync(Path.Combine(to, "big.bin"), Cancel));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal((UnixFileMode)0x1ED, File.GetUnixFileMode(Path.Combine(to, "big.bin")));
            // a link the archive names is not made on this side
            Assert.False(Path.Exists(Path.Combine(to, "node_modules")));
        }
        Assert.Equal(-1, wire.ReadByte());
    }

    [Theory]
    [InlineData("../escaped.txt")]
    [InlineData("/etc/escaped.txt")]
    [InlineData("a/../../escaped.txt")]
    public async Task A_name_outside_the_run_s_folder_stops_the_copy_naming_it(string name)
    {
        var wire = await ArchiveAsync(writer => writer.WriteEntryAsync(Entry(name, "x"), Cancel));
        var to = Directory.CreateDirectory(Path.Combine(root, "to")).FullName;

        var e = await Assert.ThrowsAsync<InvalidDataException>(() => HostRunProtocol.ExtractAsync(wire, to, Cancel));

        Assert.Contains($"'{name}'", e.Message);
        Assert.False(File.Exists(Path.Combine(root, "escaped.txt")));
    }

    [Fact]
    public async Task A_file_the_run_names_under_a_link_of_the_caller_s_folder_is_not_written_through_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "links in the run's folder are a Linux matter here");
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        var to = Directory.CreateDirectory(Path.Combine(root, "to")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(to, "node_modules"), outside);
        var wire = await ArchiveAsync(writer => writer.WriteEntryAsync(Entry("node_modules/planted.js", "x"), Cancel));

        var e = await Assert.ThrowsAsync<InvalidDataException>(() => HostRunProtocol.ExtractAsync(wire, to, Cancel));

        Assert.Contains("would be written through the link", e.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }

    [Fact]
    public async Task A_chunk_longer_than_the_most_a_chunk_holds_or_an_archive_cut_short_fails()
    {
        var wire = new MemoryStream([0, 1, 0, 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => new HostRunProtocol.ChunkReader(wire).CopyToAsync(Stream.Null, Cancel));
        var cut = new MemoryStream([0, 0, 0, 9, 1, 2]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => new HostRunProtocol.ChunkReader(cut).CopyToAsync(Stream.Null, Cancel));
    }

    [Fact]
    public void A_service_in_a_host_container_asks_the_host_and_any_other_asks_the_launcher()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the host service's containers run Linux");
        var file = Path.Combine(root, "server.yaml");
        File.WriteAllText(file, "sandbox:\n  missing: allow\n");

        var hosted = SandboxServiceSettings.Load(file, name => name == "DBDATAKIT_HOST_ENDPOINT" ? "unix:/tmp/dbdatakit-host/host.sock" : null);
        var alone = SandboxServiceSettings.Load(file, _ => null);

        Assert.Equal(SandboxMissing.Allow, hosted.Missing);
        var client = Assert.IsType<HostSandboxClient>(hosted.Client());
        Assert.True(client.Relayed);
        Assert.Equal("/tmp/dbdatakit-host/host.sock", hosted.Address);
        Assert.IsType<SandboxClient>(alone.Client());
        Assert.Equal(alone.Socket, alone.Address);
    }

    private static PaxTarEntry Entry(string name, string text) =>
        new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)) };

    private static async Task<MemoryStream> ArchiveAsync(Func<TarWriter, Task> write)
    {
        var wire = new MemoryStream();
        await using (var chunks = new HostRunProtocol.ChunkWriter(wire))
        {
            await using (var writer = new TarWriter(chunks, TarEntryFormat.Pax, leaveOpen: true))
                await write(writer);
            await chunks.EndAsync(Cancel);
        }
        wire.Position = 0;
        return wire;
    }
}
