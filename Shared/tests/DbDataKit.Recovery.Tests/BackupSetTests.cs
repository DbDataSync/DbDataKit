using DbDataKit.State;
using DbDataKit.State.Engines.Housekeeping;

namespace DbDataKit.Recovery.Tests;

/// <summary>
/// The suite's backup set: <c>backup.yml</c> reads and writes, a server finds its folder (the host's mount, then the set, then its own settings),
/// and each snapshot holds a copy of the part of the volume the list keeps, never a key.
/// </summary>
public sealed class BackupSetTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("backup-set-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string path, string text = "x")
    {
        var full = Path.Combine(_folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    [Fact]
    public void The_set_reads_what_it_writes()
    {
        var set = new BackupSet("/srv/backups", TimeSpan.FromHours(6), 3);
        var read = BackupSet.Parse(set.Write(), BackupSet.FileName);
        Assert.Equal(set, read);
        Assert.Contains("schema: backup-set/1", set.Write(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_examples_of_the_formats_read()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "DbDataKit.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var examples = Path.Combine(folder.FullName, "Shared", "tests", "DbDataKit.Recovery.Tests", "examples");
        Assert.Equal(new BackupSet("/srv/dbdatakit-backups", TimeSpan.FromHours(24), 7), BackupSet.ReadIn(examples));
        var snapshot = Path.Combine(_folder, "example");
        Directory.CreateDirectory(snapshot);
        File.Copy(Path.Combine(examples, RecoveryVolumeCopy.ManifestName), Path.Combine(snapshot, RecoveryVolumeCopy.ManifestName));
        var copy = RecoveryVolumeCopy.Read(snapshot)!;
        Assert.Equal(("runner", "runner.yaml", "connections/"), (copy.Service, copy.Files.Single().Path, copy.LeftOut.Single()));
    }

    [Theory]
    [InlineData("schema: backup-set/2\ndirectory: /srv\n", "backup-set/2")]
    [InlineData("schema: backup-set/1\ndirectory: backups\n", "absolute")]
    [InlineData("schema: backup-set/1\nevery_hours: 0\n", "every_hours")]
    [InlineData("schema: backup-set/1\nevery_hours: 0.5\n", "every_hours")]
    [InlineData("schema: backup-set/1\nevery_hours: 1e300\n", "every_hours")]
    [InlineData("schema: backup-set/1\nevery_hours: NaN\n", "every_hours")]
    [InlineData("schema: backup-set/1\nkeep: 0\n", "keep")]
    [InlineData("schema: backup-set/1\nkeep: 101\n", "keep")]
    [InlineData("schema: backup-set/1\nfolder: /srv\n", "folder")]
    public void A_set_that_does_not_read_is_refused_naming_the_file(string text, string named)
    {
        var e = Assert.Throws<BackupSetException>(() => BackupSet.Parse(text, "backup.yml"));
        Assert.Contains("backup.yml", e.Message, StringComparison.Ordinal);
        Assert.Contains(named, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_host_mount_comes_before_the_set_and_the_set_before_the_servers_own_settings()
    {
        var local = new StateHousekeepingSettings { BackupDirectory = "own", BackupEvery = TimeSpan.FromHours(12), BackupKeep = 2 };
        var set = new BackupSet("/srv/backups", TimeSpan.FromHours(6), 3);
        string? Mounted(string name) => name == BackupPlan.FolderVariable ? "/backup" : null;

        var host = BackupPlan.For("runner", _folder, local, set, Mounted);
        Assert.Equal((Path.GetFullPath("/backup"), TimeSpan.FromHours(6), 3, BackupPlan.FromHost), (host.Folder, host.Every, host.Keep, host.From));

        var console = BackupPlan.For("runner", _folder, local, set, _ => null);
        Assert.Equal(Path.GetFullPath("/srv/backups/runner"), console.Folder);
        Assert.Equal(BackupPlan.FromConsole, console.From);

        var own = BackupPlan.For("runner", _folder, local, null, _ => null);
        Assert.Equal(Path.Combine(_folder, "own"), own.Folder);
        Assert.Equal((TimeSpan.FromHours(12), 2, BackupPlan.FromSettings), (own.Every, own.Keep, own.From));

        var none = BackupPlan.For("runner", _folder, null, null, _ => null);
        Assert.Null(none.Folder);
        Assert.Equal(BackupPlan.FromNothing, none.From);
    }

    [Fact]
    public void A_server_reads_its_copy_of_the_set_and_a_copy_that_does_not_read_falls_back()
    {
        var volume = Path.Combine(_folder, "volume");
        Directory.CreateDirectory(volume);
        File.WriteAllText(Path.Combine(volume, BackupSet.FileName), new BackupSet("/srv/backups", TimeSpan.FromHours(1), 4).Write());
        var backup = new ServerBackup("runner", _folder, volume, null, volume, environment: _ => null);
        Assert.Equal(Path.GetFullPath("/srv/backups/runner"), backup.Plan().Folder);

        File.WriteAllText(Path.Combine(volume, BackupSet.FileName), "schema: backup-set/9\n");
        Assert.Null(backup.Set());
        Assert.Equal(BackupPlan.FromNothing, backup.Plan().From);
    }

    [Fact]
    public void The_copy_of_a_volume_holds_its_configuration_and_encrypted_secrets_and_never_a_key()
    {
        var volume = Path.Combine(_folder, "volume");
        Write("volume/runner.yaml", "group: g1");
        Write("volume/secrets/secrets.yaml", "encrypted");
        Write("volume/secrets/keys/active", "key");
        Write("volume/connections/sales.yaml", "driver: postgres");
        Write("volume/runner.pfx", "certificate");
        var snapshot = Path.Combine(_folder, "state-20270102T030000Z");

        var copy = RecoveryVolumeCopy.Write("runner", volume, snapshot);

        var paths = copy.Files.Select(f => f.Path).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["connections/sales.yaml", "runner.yaml", "secrets/secrets.yaml"], paths);
        Assert.False(File.Exists(Path.Combine(snapshot, RecoveryVolumeCopy.Folder, "secrets", "keys", "active")));
        Assert.Equal(copy.Files.Count, RecoveryVolumeCopy.Read(snapshot)!.Files.Count);

        File.WriteAllText(Path.Combine(snapshot, RecoveryVolumeCopy.Folder, "runner.yaml"), "changed");
        var e = Assert.Throws<VolumeCopyException>(() => RecoveryVolumeCopy.Verify(snapshot));
        Assert.Contains("runner.yaml", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_the_server_leaves_out_is_named_in_the_manifest_and_a_restore_puts_back_what_was_copied()
    {
        var volume = Path.Combine(_folder, "volume");
        Write("volume/runner.yaml", "group: g1");
        Write("volume/connections/sales.yaml", "driver: postgres");
        var snapshot = Path.Combine(_folder, "snapshot");

        var copy = RecoveryVolumeCopy.Write("runner", volume, snapshot, p => p == "connections/");
        Assert.Equal(["connections/"], copy.LeftOut);

        File.WriteAllText(Path.Combine(volume, "runner.yaml"), "lost");
        Assert.Equal(1, RecoveryVolumeCopy.Restore(snapshot, volume, "runner"));
        Assert.Equal("group: g1", File.ReadAllText(Path.Combine(volume, "runner.yaml")));
    }

    [Fact]
    public async Task A_servers_snapshot_gets_the_copy_of_its_volume_in_its_subfolder_of_the_set()
    {
        var volume = Path.Combine(_folder, "volume");
        Write("volume/runner.yaml", "group: g1");
        var set = Path.Combine(_folder, "set");
        File.WriteAllText(Path.Combine(volume, BackupSet.FileName), new BackupSet(set, TimeSpan.FromHours(1), 1).Write());
        var backup = new ServerBackup("runner", _folder, volume, null, volume, environment: _ => null);
        var snapshot = Path.Combine(backup.Plan().Folder!, "state-20270102T030000Z.partial");
        Directory.CreateDirectory(snapshot);

        var line = await backup.CopyVolumeAsync(snapshot, CancellationToken.None);

        Assert.Contains("copied 2 files", line, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(snapshot, RecoveryVolumeCopy.ManifestName)));
        Assert.Equal(Path.Combine(set, "runner"), backup.Plan().Folder);
    }

    [Fact]
    public void A_set_folder_inside_the_servers_own_volume_is_refused_with_the_reason()
    {
        var volume = Path.Combine(_folder, "volume");
        var set = new BackupSet(volume, TimeSpan.FromHours(6), 3);

        var plan = BackupPlan.For("runner", _folder, null, set, _ => null, volume);

        Assert.Null(plan.Folder);
        Assert.Contains("inside the server's own volume", plan.Problem, StringComparison.Ordinal);
        Assert.Equal(Path.GetFullPath(Path.Combine(_folder, "elsewhere", "runner")), BackupPlan.For("runner", _folder, null, set with { Directory = Path.Combine(_folder, "elsewhere") }, _ => null, volume).Folder);
        // under the host the mount is its own folder, never the volume
        Assert.Equal(Path.GetFullPath("/backup"), BackupPlan.For("runner", _folder, null, set, n => n == BackupPlan.FolderVariable ? "/backup" : null, volume).Folder);
    }

    [Fact]
    public void A_configuration_file_with_a_secrets_value_written_out_is_left_out_of_the_copy_and_named()
    {
        var volume = Path.Combine(_folder, "volume");
        Write("volume/servers/g1/server.yaml", "state:\n  engine: postgres\n  connection: \"Host=db;Username=gateway;Password=hunter2\"\n");
        Write("volume/servers/g2/server.yaml", "state:\n  engine: postgres\n  connection: \"Host=db;Username=gateway;Password=secret:state-db\"\n");
        Write("volume/connections/crm.yaml", "password: hunter2\n");
        var snapshot = Path.Combine(_folder, "snapshot");

        var copy = RecoveryVolumeCopy.Write("console", volume, snapshot);

        Assert.Equal(["servers/g2/server.yaml"], copy.Files.Select(f => f.Path));
        Assert.Equal(["connections/crm.yaml" + RecoveryVolumeCopy.SecretValueNote, "servers/g1/server.yaml" + RecoveryVolumeCopy.SecretValueNote], copy.LeftOut.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("hunter2", string.Concat(Directory.EnumerateFiles(snapshot, "*", SearchOption.AllDirectories).Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("../outside.yaml")]
    [InlineData("connections/../../outside.yaml")]
    [InlineData("connections\\..\\x.yaml")]
    public void A_manifest_that_names_a_path_outside_the_volume_is_refused(string path)
    {
        var snapshot = Path.Combine(_folder, "snapshot");
        Directory.CreateDirectory(snapshot);
        File.WriteAllText(Path.Combine(snapshot, RecoveryVolumeCopy.ManifestName),
            $$"""{"schema": "volume-copy/1", "service": "runner", "files": [{"path": {{System.Text.Json.JsonSerializer.Serialize(path)}}, "size": 1, "sha256": "00"}], "left_out": []}""");

        var e = Assert.Throws<VolumeCopyException>(() => RecoveryVolumeCopy.Restore(snapshot, Path.Combine(_folder, "volume"), "runner"));
        Assert.Contains("not a path inside the volume", e.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_folder, "outside.yaml")));
    }

    [Fact]
    public void A_restore_refuses_the_copy_of_another_service_and_a_path_the_list_does_not_copy()
    {
        var volume = Path.Combine(_folder, "volume");
        Write("volume/runner.yaml", "group: g1");
        var snapshot = Path.Combine(_folder, "snapshot");
        RecoveryVolumeCopy.Write("runner", volume, snapshot);

        var other = Assert.Throws<VolumeCopyException>(() => RecoveryVolumeCopy.Restore(snapshot, volume, "workspace"));
        Assert.Contains("not the workspace's", other.Message, StringComparison.Ordinal);

        // a manifest rewritten to put a key ring file back: it checks against its own hash, and the list never copies it
        Write("snapshot/volume/secrets/keys/active", "planted");
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(snapshot, RecoveryVolumeCopy.ManifestName)))!.AsObject();
        manifest["files"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject { ["path"] = "secrets/keys/active", ["size"] = 7, ["sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("planted"u8)) });
        File.WriteAllText(Path.Combine(snapshot, RecoveryVolumeCopy.ManifestName), manifest.ToJsonString());
        var key = Assert.Throws<VolumeCopyException>(() => RecoveryVolumeCopy.Restore(snapshot, volume, "runner"));
        Assert.Contains("secrets/keys/active", key.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(volume, "secrets", "keys", "active")));
    }

    [Fact]
    public void A_restore_follows_no_link_in_the_snapshot_or_in_the_volume()
    {
        if (OperatingSystem.IsWindows()) return;   // links need a privilege there; the services run on Linux
        var volume = Path.Combine(_folder, "volume");
        Write("volume/runner.yaml", "group: g1");
        var snapshot = Path.Combine(_folder, "snapshot");
        RecoveryVolumeCopy.Write("runner", volume, snapshot);
        var outside = Write("outside.txt", "not the runner's");

        // the volume's file is a link to a file outside it: the restore writes nothing through it
        File.Delete(Path.Combine(volume, "runner.yaml"));
        File.CreateSymbolicLink(Path.Combine(volume, "runner.yaml"), outside);
        var target = Assert.Throws<VolumeCopyException>(() => RecoveryVolumeCopy.Restore(snapshot, volume, "runner"));
        Assert.Contains("is a link", target.Message, StringComparison.Ordinal);
        Assert.Equal("not the runner's", File.ReadAllText(outside));

        // the snapshot's file is a link to a file outside it, with the same content: refused as well
        File.Delete(Path.Combine(volume, "runner.yaml"));
        var copied = Path.Combine(snapshot, RecoveryVolumeCopy.Folder, "runner.yaml");
        File.WriteAllText(outside, "group: g1");
        File.Delete(copied);
        File.CreateSymbolicLink(copied, outside);
        var source = Assert.Throws<VolumeCopyException>(() => RecoveryVolumeCopy.Restore(snapshot, volume, "runner"));
        Assert.Contains("link", source.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(volume, "runner.yaml")));
    }

    [Fact]
    public void The_copy_skips_links_in_the_volume()
    {
        if (OperatingSystem.IsWindows()) return;   // links need a privilege there; the services run on Linux
        var volume = Path.Combine(_folder, "volume");
        Write("volume/runner.yaml", "group: g1");
        Directory.CreateDirectory(Path.Combine(volume, "connections"));
        var outside = Write("outside.yaml", "password-free but not the runner's");
        File.CreateSymbolicLink(Path.Combine(volume, "connections", "crm.yaml"), outside);
        Directory.CreateSymbolicLink(Path.Combine(volume, "projects"), _folder);

        var copy = RecoveryVolumeCopy.Write("runner", volume, Path.Combine(_folder, "snapshot"));

        Assert.Equal(["runner.yaml"], copy.Files.Select(f => f.Path));
    }

    [Fact]
    public void A_file_swapped_for_a_link_after_the_walk_fails_the_copy()
    {
        if (OperatingSystem.IsWindows()) return;   // links need a privilege there; the services run on Linux
        var volume = Path.Combine(_folder, "volume");
        var sales = Write("volume/connections/sales.yaml", "driver: postgres");
        Write("volume/runner.yaml", "group: g1");
        var outside = Write("outside.yaml", "not the runner's");
        // the walk asks the service about each path in order: by the time it reaches runner.yaml, connections/sales.yaml was listed as a file
        bool LeaveOut(string path)
        {
            if (path != "runner.yaml") return false;
            File.Delete(sales);
            File.CreateSymbolicLink(sales, outside);
            return false;
        }

        var e = Assert.Throws<VolumeCopyException>(() => RecoveryVolumeCopy.Write("runner", volume, Path.Combine(_folder, "snapshot"), LeaveOut));

        Assert.Contains("sales.yaml", e.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_folder, "snapshot", RecoveryVolumeCopy.Folder, "connections", "sales.yaml")));
    }
}
