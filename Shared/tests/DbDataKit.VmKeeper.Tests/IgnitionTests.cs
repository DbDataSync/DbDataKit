using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Host;

namespace DbDataKit.VmKeeper.Tests;

/// <summary>
/// The Ignition configuration the keeper writes: the data disk's file system kept when it is there, its folders mounted where the container platform
/// and the Linux host keep their files, the host's own unit as the install writes it, the channel's listener and key, the system's own updates turned off,
/// and an administrator's configuration merged in only when it is Ignition 3.
/// </summary>
public sealed class IgnitionTests
{
    private static readonly byte[] Key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    private static JsonNode Config(string os = OsSystems.Flatcar, string? extra = null) => JsonNode.Parse(Ignition.Write("dbdatakit", os, Key, extra))!;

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
        Assert.Contains("ExecStart=/usr/bin/mkdir -p -m 0755 /var/lib/dbdatakit/docker /var/lib/dbdatakit/containerd /var/lib/dbdatakit/etc /var/lib/dbdatakit/opt\n",
            UnitOf(config, Ignition.FoldersUnit)["contents"]!.GetValue<string>());
        foreach (var (folder, at, unit) in new[] { ("docker", "/var/lib/docker", "var-lib-docker.mount"), ("containerd", "/var/lib/containerd", "var-lib-containerd.mount"), ("etc", "/etc/dbdatakit", "etc-dbdatakit.mount"), ("opt", "/opt/dbdatakit", "opt-dbdatakit.mount") })
        {
            var contents = UnitOf(config, unit)["contents"]!.GetValue<string>();
            Assert.Contains($"What=/var/lib/dbdatakit/{folder}\n", contents);
            Assert.Contains($"Where={at}\n", contents);
            Assert.Contains("Options=bind", contents);
            Assert.Contains($"After={Ignition.FoldersUnit}\n", contents);
        }
    }

    [Fact]
    public void On_fedora_coreos_the_program_folder_is_mounted_where_the_opt_link_leads_and_the_units_wait_for_that_mount()
    {
        var config = Config(OsSystems.FedoraCoreOs);
        Assert.Contains("Where=/var/opt/dbdatakit\n", UnitOf(config, "var-opt-dbdatakit.mount")["contents"]!.GetValue<string>());
        Assert.DoesNotContain(config["systemd"]!["units"]!.AsArray(), u => u!["name"]!.GetValue<string>() == "opt-dbdatakit.mount");
        Assert.Contains("RequiresMountsFor=/var/lib/dbdatakit /var/opt/dbdatakit /etc/dbdatakit", UnitOf(config, "dbdatakit-seed.service")["contents"]!.GetValue<string>());
        // the program is still started at its usual path, through the link
        Assert.Contains("ExecStart=/opt/dbdatakit/dbdatakit serve", UnitOf(config, "dbdatakit.service")["contents"]!.GetValue<string>());
    }

    [Fact]
    public void On_fedora_coreos_the_data_disks_folders_get_their_selinux_labels_once_before_docker_and_the_seed()
    {
        var labels = UnitOf(Config(OsSystems.FedoraCoreOs), Ignition.LabelsUnit)["contents"]!.GetValue<string>();
        Assert.Contains("ExecStart=/usr/sbin/restorecon -R /var/lib/docker/ /var/lib/containerd/ /etc/dbdatakit/ /var/opt/dbdatakit/\n", labels);
        Assert.Contains("Before=docker.service dbdatakit-seed.service dbdatakit-channel.service", labels);
        Assert.Contains("ConditionPathExists=!/var/lib/dbdatakit/selinux-labelled", labels);
        Assert.DoesNotContain(Config()["systemd"]!["units"]!.AsArray(), u => u!["name"]!.GetValue<string>() == Ignition.LabelsUnit);
        Assert.Contains("selinuxenabled; then restorecon -R /opt/dbdatakit/", Ignition.SeedScript(GuestPlatform.Virtio.SeedDevice));
    }

    [Fact]
    public void The_host_runs_from_the_unit_the_install_writes_after_the_seed_and_the_channel_serves_one_command_per_connection_with_its_key()
    {
        var config = Config();
        var host = UnitOf(config, "dbdatakit.service");
        var unit = HostInstall.Unit("/opt/dbdatakit/dbdatakit", "/etc/dbdatakit/host.yaml", "/etc/dbdatakit");
        Assert.Equal(unit.TrimEnd('\n'), host["contents"]!.GetValue<string>().TrimEnd('\n'));
        Assert.True(host["enabled"]!.GetValue<bool>());
        var dropin = host["dropins"]!.AsArray().Single()!["contents"]!.GetValue<string>();
        Assert.Contains("After=dbdatakit-seed.service", dropin);
        Assert.Contains("ConditionPathExists=/etc/dbdatakit/host.yaml", dropin);
        var channel = UnitOf(config, "dbdatakit-channel.service")["contents"]!.GetValue<string>();
        Assert.Contains("ExecStart=/opt/dbdatakit/dbdatakit channel listen", channel);
        Assert.Contains("Restart=always", channel);
        Assert.Equal(Convert.ToBase64String(Key), FileText(config, GuestLayout.ChannelKeyFile));
        var key = config["storage"]!["files"]!.AsArray().Single(f => f!["path"]!.GetValue<string>() == GuestLayout.ChannelKeyFile)!;
        Assert.Equal(0x180, key["mode"]!.GetValue<int>());
        Assert.Equal(Ignition.SeedScript(GuestPlatform.Virtio.SeedDevice), FileText(config, GuestLayout.SeedScript));
        Assert.Equal("dbdatakit\n", FileText(config, "/etc/hostname"));
    }

    [Theory]
    [InlineData(OsSystems.Flatcar, "update-engine.service,locksmithd.service")]
    [InlineData(OsSystems.FedoraCoreOs, "zincati.service")]
    public void The_systems_own_updates_are_masked_since_the_keeper_upgrades_by_swapping_the_image(string os, string units)
    {
        var config = Config(os);
        foreach (var unit in units.Split(',')) Assert.True(UnitOf(config, unit)["mask"]!.GetValue<bool>());
    }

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
        Assert.Contains("flatcar and fedora-coreos", refused.Message);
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
