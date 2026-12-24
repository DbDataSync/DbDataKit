using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace DbDataKit.Files.Tests;

/// <summary>An archive nobody vouched for is unpacked into plain files inside its folder, or refused naming the entry: no path leaves the folder, a link becomes a copy of a file of the archive, and the size is capped.</summary>
public sealed class ArchiveUnpackerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dbdatakit-unpack-" + Guid.NewGuid().ToString("N"));

    public ArchiveUnpackerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a temporary folder */ }
    }

    private static readonly UnpackLimits Generous = new(1 << 20);

    private string Out => Path.Combine(_root, "out");

    private string Tar(params TarEntry[] entries)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".tar.gz");
        using (var file = System.IO.File.Create(path))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax))
            foreach (var entry in entries) writer.WriteEntry(entry);
        return path;
    }

    private static PaxTarEntry Entry(string name, string text) => new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) };

    private static PaxTarEntry Link(string name, string target, TarEntryType type = TarEntryType.SymbolicLink) => new(type, name) { LinkName = target };

    private string Zip(params (string Name, string Text, bool Link)[] entries)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text, link) in entries)
        {
            var entry = zip.CreateEntry(name);
            if (link) entry.ExternalAttributes = unchecked((int)(0xA1FFu << 16));
            using var writer = new StreamWriter(entry.Open());
            writer.Write(text);
        }

        return path;
    }

    private string Read(string relative) => System.IO.File.ReadAllText(Path.Combine(Out, relative.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public void A_tar_file_unpacks_into_plain_files_and_a_link_to_a_library_becomes_a_copy_of_it()
    {
        var archive = Tar(
            Link("lib/libfont.so.1", "libfont.so.1.12.0"),
            Entry("lib/libfont.so.1.12.0", "the library"),
            Link("lib/libfont.so", "libfont.so.1"),
            Link("lib/copy.so", "lib/libfont.so.1.12.0", TarEntryType.HardLink),
            Entry("./share/fonts.conf", "<fontconfig/>"));

        Assert.Equal(ArchiveKind.TarGz, ArchiveUnpacker.Detect(archive));
        var files = ArchiveUnpacker.Unpack(archive, ArchiveKind.TarGz, Out, Generous);

        Assert.Equal(["lib/copy.so", "lib/libfont.so", "lib/libfont.so.1", "lib/libfont.so.1.12.0", "share/fonts.conf"], files);
        Assert.Equal("the library", Read("lib/libfont.so"));
        Assert.Equal("the library", Read("lib/libfont.so.1"));
        Assert.Equal("the library", Read("lib/copy.so"));
        Assert.False(new FileInfo(Path.Combine(Out, "lib", "libfont.so")).Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    [Fact]
    public void A_zip_file_unpacks_and_its_symbolic_link_becomes_a_copy()
    {
        var archive = Zip(("native/libdep.so.2", "dependency", false), ("native/libdep.so", "libdep.so.2", true), ("native/", "", false));

        Assert.Equal(ArchiveKind.Zip, ArchiveUnpacker.Detect(archive));
        var files = ArchiveUnpacker.Unpack(archive, ArchiveKind.Zip, Out, Generous);

        Assert.Equal(["native/libdep.so", "native/libdep.so.2"], files);
        Assert.Equal("dependency", Read("native/libdep.so"));
    }

    [Theory]
    [InlineData("../evil.so", "goes up a folder")]
    [InlineData("lib/../../evil.so", "goes up a folder")]
    [InlineData("/etc/evil.so", "absolute path")]
    [InlineData("C:/evil.dll", "absolute path")]
    [InlineData("..\\evil.so", "goes up a folder")]
    [InlineData("C:\\evil.dll", "absolute path")]
    public void An_entry_that_would_land_outside_the_folder_is_refused_naming_it_before_anything_is_written(string name, string why)
    {
        var archive = Zip(("ok.so", "fine", false), (name, "x", false));

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.Zip, Out, Generous));

        Assert.Contains(name, refused.Message);
        Assert.Contains(why, refused.Message);
        Assert.False(System.IO.File.Exists(Path.Combine(_root, "evil.so")));
        Assert.False(System.IO.File.Exists(Path.Combine(Out, "ok.so")));
    }

    [Fact]
    public void A_zip_file_that_declares_more_than_the_limit_or_too_many_entries_is_refused_before_anything_is_written()
    {
        var archive = Zip(("ok.so", "fine", false), ("big.bin", new string('a', 100_000), false));

        var tooBig = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.Zip, Out, new UnpackLimits(1024)));
        var tooMany = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.Zip, Out, new UnpackLimits(1 << 20, MaxEntries: 1)));

        Assert.Contains("declares more than 1 KiB", tooBig.Message);
        Assert.Contains("big.bin", tooBig.Message);
        Assert.Contains("more than 1 entries", tooMany.Message);
        Assert.False(System.IO.File.Exists(Path.Combine(Out, "ok.so")));
    }

    [Fact]
    public void A_zip_entry_that_is_a_device_is_refused_before_anything_is_written()
    {
        var archive = Path.Combine(_root, "device.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("ok.so").Open())) writer.Write("fine");
            zip.CreateEntry("dev/null").ExternalAttributes = 0x21B6 << 16; // a character device, crw-rw-rw-
        }

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.Zip, Out, Generous));

        Assert.Contains("dev/null", refused.Message);
        Assert.False(System.IO.File.Exists(Path.Combine(Out, "ok.so")));
    }

    [Fact]
    public void A_zip_entry_keeps_its_execute_bit_on_linux_and_macos()
    {
        if (OperatingSystem.IsWindows()) return;
        var archive = Path.Combine(_root, "modes.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var run = zip.CreateEntry("run");
            run.ExternalAttributes = 0x81FF << 16; // -rwxrwxrwx
            using (var writer = new StreamWriter(run.Open())) writer.Write("#!/bin/sh");
            using (var writer = new StreamWriter(zip.CreateEntry("data").Open())) writer.Write("x");
        }

        ArchiveUnpacker.Unpack(archive, ArchiveKind.Zip, Out, Generous);

        var mode = System.IO.File.GetUnixFileMode(Path.Combine(Out, "run"));
        Assert.True(mode.HasFlag(UnixFileMode.UserExecute));
        Assert.False(mode.HasFlag(UnixFileMode.GroupWrite) || mode.HasFlag(UnixFileMode.OtherWrite));
        Assert.False(System.IO.File.GetUnixFileMode(Path.Combine(Out, "data")).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void A_tar_entry_keeps_its_permission_bits_less_set_id_and_write_for_others_and_a_link_copy_takes_them_too()
    {
        if (OperatingSystem.IsWindows()) return;
        var program = Entry("bin/app", "#!/bin/sh");
        program.Mode = UnixFileMode.SetUser | UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        var archive = Tar(program, Link("bin/app-link", "app"));

        ArchiveUnpacker.Unpack(archive, ArchiveKind.TarGz, Out, Generous);

        var expected = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherExecute;
        Assert.Equal(expected, System.IO.File.GetUnixFileMode(Path.Combine(Out, "bin", "app")));
        Assert.Equal(expected, System.IO.File.GetUnixFileMode(Path.Combine(Out, "bin", "app-link")));
    }

    [Theory]
    [InlineData("../../outside.so", "outside the archive")]
    [InlineData("/usr/lib/libc.so.6", "absolute path outside the archive")]
    [InlineData("missing.so", "does not hold")]
    public void A_link_that_points_outside_the_archive_or_nowhere_is_refused(string target, string why)
    {
        var archive = Tar(Entry("lib/libfont.so.1", "x"), Link("lib/libfont.so", target));

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.TarGz, Out, Generous));

        Assert.Contains("lib/libfont.so", refused.Message);
        Assert.Contains(why, refused.Message);
    }

    [Fact]
    public void A_link_in_a_zip_file_that_points_outside_is_refused()
    {
        var archive = Zip(("native/libdep.so", "../../../etc/passwd", true));

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.Zip, Out, Generous));

        Assert.Contains("outside the archive", refused.Message);
    }

    [Fact]
    public void Links_that_go_round_in_a_circle_are_refused()
    {
        var archive = Tar(Link("a.so", "b.so"), Link("b.so", "a.so"));

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.TarGz, Out, Generous));

        Assert.Contains("circle", refused.Message);
    }

    [Fact]
    public void A_device_entry_is_refused()
    {
        var archive = Tar(new PaxTarEntry(TarEntryType.CharacterDevice, "dev/null"));

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.TarGz, Out, Generous));

        Assert.Contains("dev/null", refused.Message);
        Assert.Contains("plain files only", refused.Message);
    }

    [Fact]
    public void An_archive_that_unpacks_to_more_than_the_limit_is_stopped_at_the_limit_with_the_size_in_words()
    {
        var archive = Tar(Entry("a.bin", new string('a', 600)), Entry("b.bin", new string('b', 600)));

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.TarGz, Out, new UnpackLimits(1024)));

        Assert.Contains("more than 1 KiB", refused.Message);
        Assert.Contains("b.bin", refused.Message);
    }

    [Fact]
    public void The_copies_that_stand_for_links_count_toward_the_limit()
    {
        var archive = Tar(Entry("lib.so", new string('a', 600)), Link("lib.so.1", "lib.so"));

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.TarGz, Out, new UnpackLimits(1024)));

        Assert.Contains("lib.so.1", refused.Message);
    }

    [Fact]
    public void An_archive_with_more_entries_than_the_limit_is_refused()
    {
        var archive = Tar(Entry("a", "1"), Entry("b", "2"), Entry("c", "3"));

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.TarGz, Out, new UnpackLimits(1 << 20, MaxEntries: 2)));

        Assert.Contains("more than 2 entries", refused.Message);
    }

    [Fact]
    public void A_file_that_is_neither_zip_nor_gzip_is_not_an_archive()
    {
        var path = Path.Combine(_root, "plain.txt");
        System.IO.File.WriteAllText(path, "hello");

        Assert.Null(ArchiveUnpacker.Detect(path));
    }
}
