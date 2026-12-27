using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using SharpCompress.Compressors.ZStandard;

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

    // A tar.xz file of ./usr/lib/libfont.so.1.12.0 ("the library") and the link ./usr/lib/libfont.so.1 -> libfont.so.1.12.0, made with Python's
    // tarfile and lzma modules (.NET has no xz writer).
    private const string SafeTarXz = "/Td6WFoAAATm1rRGAgAhARYAAAB0L+Wj4Cf/AJhdABcLyyeJ8u0j3mAIICccZY4uppHWSzPlh+Dz0zxZMS80KUNt439D/ZIqubLg2jLOEpiIqKUJDg1Z0nhjl6CrlXd1jCekzEA24qNmesO42uXqajN8TaoWML/+fMgcoD26sVCPLW9VAS++sva8gbwnQEaD1y6ZJ/Bvqf2EIEwjrr1NuUHNu+mbONfGqbCqBWR03OSiYukbTvAAABJhHUGl9CeWAAG0AYBQAACFNIv+scRn+wIAAAAABFla";

    // A tar.xz file of the one entry ../evil.so, made the same way.
    private const string UnsafeTarXz = "/Td6WFoAAATm1rRGAgAhARYAAAB0L+Wj4Cf/AGRdABdguMp2M67AFn9K4Y1yTLSyRFXAVsq+TgJr2bmdUHCR4QUVfHGiGQkSmdE6KX1JoU5HbtvwJjCYRMSOUYVk1BRAf0py4xg+grGJBIll7/eYK1BUz5lDmcf0d3lIuITkxFDhVgAAVzBfseluh9AAAYABgFAAAD5xYGGxxGf7AgAAAAAEWVo=";

    private static byte[] TarBytes(params TarEntry[] entries)
    {
        using var bytes = new MemoryStream();
        using (var writer = new TarWriter(bytes, TarEntryFormat.Pax, leaveOpen: true))
            foreach (var entry in entries) writer.WriteEntry(entry);
        return bytes.ToArray();
    }

    private static byte[] Gzip(byte[] data)
    {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(data);
        return bytes.ToArray();
    }

    private static byte[] Zstd(byte[] data)
    {
        using var bytes = new MemoryStream();
        using (var zstd = new CompressionStream(bytes, 3, 0, true)) zstd.Write(data);
        return bytes.ToArray();
    }

    /// <summary>A Debian package: an ar file of its members, each a 60-byte header and its bytes padded to an even length.</summary>
    private string Deb(params (string Name, byte[] Data)[] members)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".deb");
        using var file = System.IO.File.Create(path);
        file.Write("!<arch>\n"u8);
        foreach (var (name, data) in members)
        {
            file.Write(Encoding.ASCII.GetBytes($"{name,-16}{"0",-12}{"0",-6}{"0",-6}{"100644",-8}{data.Length,-10}`\n"));
            file.Write(data);
            if (data.Length % 2 == 1) file.WriteByte((byte)'\n');
        }

        return path;
    }

    private string Save(byte[] data, string extension)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + extension);
        System.IO.File.WriteAllBytes(path, data);
        return path;
    }

    private static byte[] ControlTar() => Gzip(TarBytes(Entry("./control", "Package: libfont1"), Entry("./postinst", "#!/bin/sh\ntouch /tmp/ran")));

    [Fact]
    public void A_plain_tar_file_unpacks_and_one_with_an_unsafe_entry_is_refused()
    {
        var archive = Save(TarBytes(Entry("lib/libdep.so.2", "dependency"), Link("lib/libdep.so", "libdep.so.2")), ".bin");

        Assert.Equal(ArchiveKind.Tar, ArchiveUnpacker.Detect(archive));
        Assert.Equal(["lib/libdep.so", "lib/libdep.so.2"], ArchiveUnpacker.Unpack(archive, ArchiveKind.Tar, Out, Generous));
        Assert.Equal("dependency", Read("lib/libdep.so"));

        var unsafeArchive = Save(TarBytes(Entry("../evil.so", "x")), ".bin");
        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(unsafeArchive, ArchiveKind.Tar, Path.Combine(_root, "other"), Generous));
        Assert.Contains("goes up a folder", refused.Message);
    }

    [Fact]
    public void A_tar_xz_file_unpacks_and_one_with_an_unsafe_entry_is_refused()
    {
        var archive = Save(Convert.FromBase64String(SafeTarXz), ".bin");

        Assert.Equal(ArchiveKind.TarXz, ArchiveUnpacker.Detect(archive));
        Assert.Equal(["usr/lib/libfont.so.1", "usr/lib/libfont.so.1.12.0"], ArchiveUnpacker.Unpack(archive, ArchiveKind.TarXz, Out, Generous));
        Assert.Equal("the library", Read("usr/lib/libfont.so.1"));

        var unsafeArchive = Save(Convert.FromBase64String(UnsafeTarXz), ".bin");
        Assert.Equal(ArchiveKind.TarXz, ArchiveUnpacker.Detect(unsafeArchive));
        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(unsafeArchive, ArchiveKind.TarXz, Path.Combine(_root, "other"), Generous));
        Assert.Contains("../evil.so", refused.Message);
    }

    [Fact]
    public void A_tar_zst_file_unpacks_and_one_with_an_unsafe_entry_is_refused()
    {
        var archive = Save(Zstd(TarBytes(Entry("lib/libdep.so.2", "dependency"), Link("lib/libdep.so", "libdep.so.2"))), ".bin");

        Assert.Equal(ArchiveKind.TarZst, ArchiveUnpacker.Detect(archive));
        Assert.Equal(["lib/libdep.so", "lib/libdep.so.2"], ArchiveUnpacker.Unpack(archive, ArchiveKind.TarZst, Out, Generous));
        Assert.Equal("dependency", Read("lib/libdep.so"));

        var unsafeArchive = Save(Zstd(TarBytes(Link("lib/libdep.so", "/etc/passwd"))), ".bin");
        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(unsafeArchive, ArchiveKind.TarZst, Path.Combine(_root, "other"), Generous));
        Assert.Contains("absolute path outside the archive", refused.Message);
    }

    [Fact]
    public void A_tar_zst_file_that_unpacks_to_more_than_the_limit_is_stopped()
    {
        var archive = Save(Zstd(TarBytes(Entry("a.bin", new string('a', 600)), Entry("b.bin", new string('b', 600)))), ".bin");

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.TarZst, Out, new UnpackLimits(1024)));

        Assert.Contains("more than 1 KiB", refused.Message);
    }

    [Fact]
    public void Of_a_deb_file_only_its_data_tar_is_unpacked_and_its_scripts_are_neither_written_nor_run()
    {
        var archive = Deb(("debian-binary", "2.0\n"u8.ToArray()), ("control.tar.gz", ControlTar()), ("data.tar.xz", Convert.FromBase64String(SafeTarXz)));

        Assert.Equal(ArchiveKind.Deb, ArchiveUnpacker.Detect(archive));
        var files = ArchiveUnpacker.Unpack(archive, ArchiveKind.Deb, Out, Generous);

        Assert.Equal(["usr/lib/libfont.so.1", "usr/lib/libfont.so.1.12.0"], files);
        Assert.Equal("the library", Read("usr/lib/libfont.so.1"));
        Assert.False(System.IO.File.Exists(Path.Combine(Out, "postinst")));
    }

    [Theory]
    [InlineData("gz")]
    [InlineData("zst")]
    [InlineData("")]
    public void A_deb_file_reads_its_data_tar_by_its_bytes_and_an_absolute_link_names_a_file_of_the_package(string compression)
    {
        var tar = TarBytes(Entry("./usr/lib/libz.so.1.3", "zlib"), Link("./usr/lib/libz.so.1", "/usr/lib/libz.so.1.3"), Link("./usr/lib/libz.so", "libz.so.1"));
        var data = compression switch { "gz" => Gzip(tar), "zst" => Zstd(tar), _ => tar };
        var archive = Deb(("debian-binary", "2.0\n"u8.ToArray()), ("control.tar.xz", Convert.FromBase64String(UnsafeTarXz)), ($"data.tar{(compression.Length > 0 ? "." + compression : "")}", data));

        var files = ArchiveUnpacker.Unpack(archive, ArchiveKind.Deb, Out, Generous);

        Assert.Equal(["usr/lib/libz.so", "usr/lib/libz.so.1", "usr/lib/libz.so.1.3"], files);
        Assert.Equal("zlib", Read("usr/lib/libz.so"));
    }

    [Fact]
    public void A_deb_file_whose_data_tar_has_an_unsafe_entry_or_that_has_none_is_refused()
    {
        var unsafeArchive = Deb(("debian-binary", "2.0\n"u8.ToArray()), ("data.tar.gz", Gzip(TarBytes(Entry("../../evil.so", "x")))));
        var empty = Deb(("debian-binary", "2.0\n"u8.ToArray()), ("control.tar.gz", ControlTar()));
        var outside = Deb(("data.tar", TarBytes(Entry("./usr/lib/a.so", "a"), Link("./usr/lib/b.so", "/../../etc/passwd"))));

        Assert.Contains("goes up a folder", Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(unsafeArchive, ArchiveKind.Deb, Out, Generous)).Message);
        Assert.Contains("no data.tar member", Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(empty, ArchiveKind.Deb, Path.Combine(_root, "b"), Generous)).Message);
        Assert.Contains("outside the archive", Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(outside, ArchiveKind.Deb, Path.Combine(_root, "c"), Generous)).Message);
        Assert.False(System.IO.File.Exists(Path.Combine(_root, "evil.so")));
    }

    [Fact]
    public void A_deb_file_with_more_entries_than_the_limit_is_refused()
    {
        var archive = Deb(("data.tar.gz", Gzip(TarBytes(Entry("a", "1"), Entry("b", "2"), Entry("c", "3")))));

        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(archive, ArchiveKind.Deb, Out, new UnpackLimits(1 << 20, MaxEntries: 2)));

        Assert.Contains("more than 2 entries", refused.Message);
    }

    [Fact]
    public void A_file_that_is_none_of_the_kinds_is_not_an_archive()
    {
        var path = Path.Combine(_root, "plain.txt");
        System.IO.File.WriteAllText(path, "hello");

        Assert.Null(ArchiveUnpacker.Detect(path));
    }

    [Fact]
    public void Select_takes_one_named_file_and_writes_no_other()
    {
        var archive = Tar(Entry("./include/duckdb.h", "header"), Entry("./libduckdb.so", "engine"), new PaxTarEntry(TarEntryType.Fifo, "pipe"));

        var files = ArchiveUnpacker.Unpack(archive, ArchiveKind.TarGz, Out, Generous, name => name.TrimStart('.', '/') == "libduckdb.so" ? "libduckdb.so" : null);

        Assert.Equal(["libduckdb.so"], files);
        Assert.Equal("engine", Read("libduckdb.so"));
        Assert.False(Directory.Exists(Path.Combine(Out, "include")));
    }

    [Fact]
    public void Select_renames_entries_and_a_decoded_name_that_leaves_the_folder_is_refused()
    {
        var archive = Zip(("lib%2Fnet10.0%2FA.dll", "assembly", false), ("[Content_Types].xml", "<Types/>", false));

        var files = ArchiveUnpacker.Unpack(archive, ArchiveKind.Zip, Out, Generous, name => name == "[Content_Types].xml" ? null : Uri.UnescapeDataString(name));

        Assert.Equal(["lib/net10.0/A.dll"], files);
        var hostile = Zip(("%2E%2E%2Fescape.txt", "x", false));
        var refused = Assert.Throws<ArchiveRefusedException>(() => ArchiveUnpacker.Unpack(hostile, ArchiveKind.Zip, Path.Combine(_root, "b"), Generous, Uri.UnescapeDataString));
        Assert.Contains("goes up a folder", refused.Message);
        Assert.False(System.IO.File.Exists(Path.Combine(_root, "escape.txt")));
    }
}
