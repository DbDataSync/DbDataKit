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
    [InlineData("schema: backup-set/1\nkeep: 0\n", "keep")]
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
        Assert.Equal(1, RecoveryVolumeCopy.Restore(snapshot, volume));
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
}
