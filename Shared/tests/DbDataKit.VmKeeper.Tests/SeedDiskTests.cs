using System.Formats.Tar;
using System.IO.Compression;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The seed disk: a tar archive whose first entries are the release's version, the seed's id and its action, the program unpacked from the host's release zip with the program
/// executable, the release's files beside it, the first settings and the image archives, padded to whole MiB; a zip that is not the host's release, or
/// that names a file outside its folder, is refused.
/// </summary>
public sealed class SeedDiskTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vm-seed-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private string Zip(params (string Name, string Text)[] entries)
    {
        var path = Path.Combine(root, "dbdatakit-v1.2.3-linux-x64.zip");
        File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(text);
        }
        return path;
    }

    private string Text(string name, string text)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_seed_lists_the_commits_it_trusts_a_release_of_in_a_file_and_a_seed_with_none_has_no_file()
    {
        var zip = Zip(("dbdatakit", "#!program"));
        var seed = Path.Combine(root, "seed.img");
        SeedDisk.Write(seed, "1.2.3", zip, [Text("images.json", "{}")], null, [], ["aa", "bb"]);
        Assert.Equal("aa\nbb\n", Entry(seed, SeedDisk.TrustedCommitsFile));
        SeedDisk.Write(seed, "1.2.3", zip, [Text("images.json", "{}")], null, []);
        Assert.Null(Entry(seed, SeedDisk.TrustedCommitsFile));
    }

    private static string? Entry(string seed, string name)
    {
        using var stream = File.OpenRead(seed);
        using var reader = new TarReader(stream);
        while (reader.GetNextEntry() is { } entry)
            if (entry.Name == name) return new StreamReader(entry.DataStream!).ReadToEnd();
        return null;
    }

    [Fact]
    public void The_seed_carries_its_version_id_and_action_first_then_the_program_its_release_files_the_settings_and_the_images_in_whole_mib()
    {
        var zip = Zip(("dbdatakit", "#!program"), ("relay/dbdatakit-relay.dll", "relay"), ("LICENSE", "licence"));
        var seed = Path.Combine(root, "seed.img");
        var id = SeedDisk.Write(seed, "1.2.3", zip, [Text("images.json", "{}"), Text("SHA256SUMS", "sums")], Text("host.yaml", "schema: host/1\n"), [Text("services.tar", "images")]);

        Assert.Equal(0, new FileInfo(seed).Length % (1 << 20));
        var entries = new List<(string Name, UnixFileMode Mode, string? Text)>();
        using (var stream = File.OpenRead(seed))
        using (var reader = new TarReader(stream))
        {
            while (reader.GetNextEntry() is { } entry)
                entries.Add((entry.Name, entry.Mode, entry.DataStream is null ? null : new StreamReader(entry.DataStream).ReadToEnd()));
        }
        Assert.Equal(("version", "1.2.3\n"), (entries[0].Name, entries[0].Text));
        Assert.Equal(("id", id + "\n"), (entries[1].Name, entries[1].Text));
        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.Equal(("action", SeedDisk.Install + "\n"), (entries[2].Name, entries[2].Text));
        var program = entries.Single(e => e.Name == "program/dbdatakit");
        Assert.Equal("#!program", program.Text);
        Assert.True(program.Mode.HasFlag(UnixFileMode.UserExecute));
        Assert.Equal("relay", entries.Single(e => e.Name == "program/relay/dbdatakit-relay.dll").Text);
        Assert.Equal("{}", entries.Single(e => e.Name == "program/release/images.json").Text);
        Assert.Equal("sums", entries.Single(e => e.Name == "program/release/SHA256SUMS").Text);
        Assert.Equal("schema: host/1\n", entries.Single(e => e.Name == "host.yaml").Text);
        Assert.Equal("images", entries.Single(e => e.Name == "images/services.tar").Text);
    }

    [Fact]
    public void Each_seed_has_an_id_of_its_own_so_the_guest_applies_it_once()
    {
        var zip = Zip(("dbdatakit", "#!program"));
        Assert.NotEqual(SeedDisk.Write(Path.Combine(root, "a.img"), "1.2.3", zip, [], null, []), SeedDisk.Write(Path.Combine(root, "b.img"), "1.2.3", zip, [], null, []));
    }

    [Fact]
    public void A_hold_seed_carries_only_its_head()
    {
        var seed = Path.Combine(root, "hold.img");
        var id = SeedDisk.WriteHold(seed, "1.2.3");

        Assert.Equal(0, new FileInfo(seed).Length % (1 << 20));
        var entries = new List<(string Name, string? Text)>();
        using (var stream = File.OpenRead(seed))
        using (var reader = new TarReader(stream))
        {
            while (reader.GetNextEntry() is { } entry)
                entries.Add((entry.Name, entry.DataStream is null ? null : new StreamReader(entry.DataStream).ReadToEnd()));
        }
        Assert.Equal([("version", "1.2.3\n"), ("id", id + "\n"), ("action", SeedDisk.Hold + "\n")], entries);
    }

    [Fact]
    public void A_zip_without_the_program_is_not_the_hosts_release()
    {
        var refused = Assert.Throws<VmKeeperException>(() => SeedDisk.Write(Path.Combine(root, "seed.img"), "1.2.3", Zip(("other", "x")), [], null, []));
        Assert.Contains("no program dbdatakit", refused.Message);
        Assert.False(File.Exists(Path.Combine(root, "seed.img")));
    }

    [Fact]
    public void A_zip_naming_a_file_outside_its_folder_is_refused()
    {
        var refused = Assert.Throws<VmKeeperException>(() => SeedDisk.Write(Path.Combine(root, "seed.img"), "1.2.3", Zip(("dbdatakit", "x"), ("../etc/passwd", "x")), [], null, []));
        Assert.Contains("../etc/passwd", refused.Message);
    }

    [Fact]
    public void A_file_that_is_not_there_is_named()
    {
        var missing = Path.Combine(root, "nothing.tar");
        var refused = Assert.Throws<VmKeeperException>(() => SeedDisk.Write(Path.Combine(root, "seed.img"), "1.2.3", Zip(("dbdatakit", "x")), [], null, [missing]));
        Assert.Contains(missing, refused.Message);
    }
}
