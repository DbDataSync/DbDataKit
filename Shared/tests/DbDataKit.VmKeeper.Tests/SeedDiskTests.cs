using System.Formats.Tar;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The seed disk: a tar archive whose first entries are the release's version, the seed's id, its action and the host image, then the release's files,
/// the first settings and the image archives, padded to whole MiB; it carries no program, and a file that is not there is named.
/// </summary>
public sealed class SeedDiskTests : IDisposable
{
    private const string HostImage = "ghcr.io/example/dbdatakit-host@sha256:0000000000000000000000000000000000000000000000000000000000000000";
    private readonly string root = Directory.CreateTempSubdirectory("vm-seed-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private string Text(string name, string text)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_seed_lists_the_commits_it_trusts_a_release_of_in_a_file_and_a_seed_with_none_has_no_file()
    {
        var seed = Path.Combine(root, "seed.img");
        SeedDisk.Write(seed, "1.2.3", HostImage, [Text("images.json", "{}")], null, [], ["aa", "bb"]);
        Assert.Equal("aa\nbb\n", Entry(seed, SeedDisk.TrustedCommitsFile));
        SeedDisk.Write(seed, "1.2.3", HostImage, [Text("images.json", "{}")], null, []);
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
    public void The_seed_carries_its_version_id_action_and_host_image_first_then_its_release_files_the_settings_and_the_images_in_whole_mib()
    {
        var seed = Path.Combine(root, "seed.img");
        var id = SeedDisk.Write(seed, "1.2.3", HostImage, [Text("images.json", "{}"), Text("SHA256SUMS", "sums")], Text("host.yaml", "schema: host/1\n"), [Text("services.tar", "images")]);

        Assert.Equal(0, new FileInfo(seed).Length % (1 << 20));
        var entries = new List<(string Name, string? Text)>();
        using (var stream = File.OpenRead(seed))
        using (var reader = new TarReader(stream))
        {
            while (reader.GetNextEntry() is { } entry)
                entries.Add((entry.Name, entry.DataStream is null ? null : new StreamReader(entry.DataStream).ReadToEnd()));
        }
        Assert.Equal(("version", "1.2.3\n"), entries[0]);
        Assert.Equal(("id", id + "\n"), entries[1]);
        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.Equal(("action", SeedDisk.Install + "\n"), entries[2]);
        Assert.Equal(("host-image", HostImage + "\n"), entries[3]);
        Assert.Equal("{}", entries.Single(e => e.Name == "release/images.json").Text);
        Assert.Equal("sums", entries.Single(e => e.Name == "release/SHA256SUMS").Text);
        Assert.Equal("schema: host/1\n", entries.Single(e => e.Name == "host.yaml").Text);
        Assert.Equal("images", entries.Single(e => e.Name == "images/services.tar").Text);
        Assert.DoesNotContain(entries, e => e.Name.StartsWith("program", StringComparison.Ordinal));
    }

    [Fact]
    public void The_seed_of_a_machine_that_is_to_join_a_console_says_so()
    {
        var seed = Path.Combine(root, "join.img");
        SeedDisk.Write(seed, "1.2.3", HostImage, [], null, [], joinPending: true);
        using var stream = File.OpenRead(seed);
        using var reader = new TarReader(stream);
        var names = new List<string>();
        while (reader.GetNextEntry() is { } entry) names.Add(entry.Name);
        Assert.Contains("join-pending", names);
    }

    [Fact]
    public void Each_seed_has_an_id_of_its_own_so_the_guest_applies_it_once() =>
        Assert.NotEqual(SeedDisk.Write(Path.Combine(root, "a.img"), "1.2.3", HostImage, [], null, []), SeedDisk.Write(Path.Combine(root, "b.img"), "1.2.3", HostImage, [], null, []));

    [Fact]
    public void A_host_image_with_a_space_is_refused() =>
        Assert.Contains("is not an image", Assert.Throws<VmKeeperException>(() => SeedDisk.Write(Path.Combine(root, "seed.img"), "1.2.3", "a b", [], null, [])).Message);

    [Fact]
    public void A_file_that_is_not_there_is_named()
    {
        var missing = Path.Combine(root, "nothing.tar");
        var refused = Assert.Throws<VmKeeperException>(() => SeedDisk.Write(Path.Combine(root, "seed.img"), "1.2.3", HostImage, [], null, [missing]));
        Assert.Contains(missing, refused.Message);
        Assert.False(File.Exists(Path.Combine(root, "seed.img")));
    }
}
