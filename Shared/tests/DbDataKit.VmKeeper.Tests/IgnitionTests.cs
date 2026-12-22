using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Host;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The Ignition configuration the keeper writes: the data disk's file system kept when it is there, its folders mounted where the container platform
/// and the host keep their files, Docker started at each boot, the seed's unit and script, the channel's key, no unit that runs the host (its container
/// does), the system's own updates turned off, and an administrator's configuration merged in only when it is Ignition 3.
/// </summary>
public sealed class IgnitionTests
{
    private static readonly byte[] Key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    private static JsonNode Config(string os = OsSystems.FedoraCoreOs, string? extra = null) => JsonNode.Parse(Ignition.Write("dbdatakit", os, Key, extra))!;

    private static JsonObject UnitOf(JsonNode config, string name) =>
        config["systemd"]!["units"]!.AsArray().Select(u => u!.AsObject()).Single(u => u["name"]!.GetValue<string>() == name);

    private static string FileText(JsonNode config, string path)
    {
        var file = config["storage"]!["files"]!.AsArray().Single(f => f!["path"]!.GetValue<string>() == path)!;
        var source = file["contents"]!["source"]!.GetValue<string>();
        return Encoding.UTF8.GetString(Convert.FromBase64String(source["data:;base64,".Length..]));
    }

    [Fact]
    public void The_data_disk_is_made_once_and_kept_and_its_folders_are_mounted_where_docker_and_the_host_keep_their_files()
    {
        var config = Config();
        Assert.Equal(Ignition.SpecVersion, config["ignition"]!["version"]!.GetValue<string>());
        var disk = config["storage"]!["filesystems"]!.AsArray().Single()!;
        Assert.Equal("/dev/disk/by-id/virtio-dbdatakit-data", disk["device"]!.GetValue<string>());
        Assert.False(disk["wipeFilesystem"]!.GetValue<bool>());
        // Ignition makes the file system and leaves it alone: a path it mounted would get its label on every file of the disk at each upgrade
        Assert.Null(disk["path"]);
        Assert.Null(config["storage"]!["directories"]);
        Assert.Contains("Where=/var/lib/dbdatakit", UnitOf(config, "var-lib-dbdatakit.mount")["contents"]!.GetValue<string>());
        Assert.Contains("ExecStart=/usr/bin/mkdir -p -m 0755 /var/lib/dbdatakit/docker /var/lib/dbdatakit/containerd /var/lib/dbdatakit/etc\n",
            UnitOf(config, Ignition.FoldersUnit)["contents"]!.GetValue<string>());
        foreach (var (folder, at, unit) in new[] { ("docker", "/var/lib/docker", "var-lib-docker.mount"), ("containerd", "/var/lib/containerd", "var-lib-containerd.mount"), ("etc", "/etc/dbdatakit", "etc-dbdatakit.mount") })
        {
            var contents = UnitOf(config, unit)["contents"]!.GetValue<string>();
            Assert.Contains($"What=/var/lib/dbdatakit/{folder}\n", contents);
            Assert.Contains($"Where={at}\n", contents);
            Assert.Contains("Options=bind", contents);
            Assert.Contains($"After={Ignition.FoldersUnit}\n", contents);
        }
    }

    [Fact]
    public void Docker_starts_at_each_boot_and_the_seed_waits_for_the_data_disk_and_no_unit_runs_the_host()
    {
        var config = Config();
        var docker = UnitOf(config, "docker.service");
        Assert.True(docker["enabled"]!.GetValue<bool>());
        Assert.Contains("RequiresMountsFor=/var/lib/dbdatakit /etc/dbdatakit", UnitOf(config, "dbdatakit-seed.service")["contents"]!.GetValue<string>());
        var names = config["systemd"]!["units"]!.AsArray().Select(u => u!["name"]!.GetValue<string>()).ToList();
        Assert.DoesNotContain("dbdatakit.service", names);
        Assert.DoesNotContain("dbdatakit-channel.service", names);
        Assert.DoesNotContain(names, n => n.Contains("opt", StringComparison.Ordinal));
    }

    [Fact]
    public void The_data_disks_folders_get_their_selinux_labels_once_before_docker_and_the_seed()
    {
        var labels = UnitOf(Config(), Ignition.LabelsUnit)["contents"]!.GetValue<string>();
        Assert.Contains("ExecStart=/usr/sbin/restorecon -R /var/lib/docker/ /var/lib/containerd/ /etc/dbdatakit/\n", labels);
        Assert.Contains("Before=docker.service dbdatakit-seed.service\n", labels);
        Assert.Contains("ConditionPathExists=!/var/lib/dbdatakit/selinux-labelled", labels);
    }

    [Fact]
    public void The_seed_script_and_the_channels_key_are_written_and_the_seed_names_a_vsock_channel()
    {
        var config = Config();
        Assert.Equal(Convert.ToBase64String(Key), FileText(config, GuestLayout.ChannelKeyFile));
        var key = config["storage"]!["files"]!.AsArray().Single(f => f!["path"]!.GetValue<string>() == GuestLayout.ChannelKeyFile)!;
        Assert.Equal(0x180, key["mode"]!.GetValue<int>());
        Assert.Equal(Ignition.SeedScript(GuestPlatform.Virtio.SeedDevice), FileText(config, GuestLayout.SeedScript));
        Assert.Contains("'  listen: vsock'", Ignition.SeedScript(GuestPlatform.Virtio.SeedDevice));
        Assert.Equal("dbdatakit\n", FileText(config, "/etc/hostname"));
    }

    [Fact]
    public void The_systems_own_updates_are_masked_since_the_keeper_upgrades_by_swapping_the_image() =>
        Assert.True(UnitOf(Config(), "zincati.service")["mask"]!.GetValue<bool>());

    [Fact]
    public void An_administrators_configuration_of_ignition_3_is_merged_in_and_another_is_refused_naming_its_version()
    {
        const string extra = """{"ignition":{"version":"3.3.0"},"passwd":{"users":[{"name":"core","sshAuthorizedKeys":["ssh-ed25519 AAAA test"]}]}}""";
        var merge = Config(extra: extra)["ignition"]!["config"]!["merge"]!.AsArray().Single()!["source"]!.GetValue<string>();
        Assert.Equal(extra, Encoding.UTF8.GetString(Convert.FromBase64String(merge["data:;base64,".Length..])));
        var refused = Assert.Throws<VmKeeperException>(() => Config(extra: """{"ignition":{"version":"2.3.0"}}"""));
        Assert.Contains("2.3.0", refused.Message);
        Assert.Throws<VmKeeperException>(() => Config(extra: "not json"));
    }

    [Fact]
    public void A_system_the_keeper_does_not_know_is_refused_naming_the_ones_it_does()
    {
        var refused = Assert.Throws<VmKeeperException>(() => Config("ubuntu"));
        Assert.Contains("it boots fedora-coreos", refused.Message);
        Assert.Throws<VmKeeperException>(() => Config("flatcar"));
    }

    [Theory]
    [InlineData("/var/lib/docker", "var-lib-docker.mount")]
    [InlineData("/etc/dbdatakit", "etc-dbdatakit.mount")]
    public void A_mount_units_name_is_its_path_with_dashes(string path, string unit) => Assert.Equal(unit, Ignition.MountUnitName(path));

    [Theory]
    [InlineData("var/lib")]
    [InlineData("/var/lib-x")]
    [InlineData("/var/")]
    public void A_path_systemd_would_escape_is_refused(string path) => Assert.Throws<ArgumentException>(() => Ignition.MountUnitName(path));
}
