using DbDataKit.State.Engines.Housekeeping;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>The suite's backup set on the console: <c>backup.yml</c> is saved in the repository and copied into each server's configuration folder.</summary>
public sealed class ConsoleBackupSetTests : IAsyncLifetime
{
    private readonly ConsoleRunnerRelay rig = new();

    public ValueTask InitializeAsync() => rig.InitializeAsync();

    public ValueTask DisposeAsync() => rig.DisposeAsync();

    private ConsoleBackupSet Set => rig.App.Services.GetRequiredService<ConsoleBackupSet>();

    private string RunnerCopy => Path.Combine(rig.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), ConsoleRunnerRelay.Id, BackupSet.FileName);

    [Fact]
    public void A_saved_set_is_in_the_repository_and_in_each_servers_folder()
    {
        Assert.Null(Set.Show().Directory);
        Assert.Equal(24, Set.Show().EveryHours);

        Set.Save(new BackupSet("/srv/backups", TimeSpan.FromHours(6), 3));

        var shown = Set.Show();
        Assert.Equal(("/srv/backups", 6d, 3), (shown.Directory, shown.EveryHours, shown.Keep));
        Assert.Equal(File.ReadAllText(Set.File), File.ReadAllText(RunnerCopy));
        Assert.Equal(new BackupSet("/srv/backups", TimeSpan.FromHours(6), 3), BackupSet.Parse(File.ReadAllText(RunnerCopy), RunnerCopy));
    }

    [Fact]
    public void A_server_whose_copy_is_missing_gets_it_again_and_a_file_that_does_not_read_is_not_copied()
    {
        Set.Save(new BackupSet(null, TimeSpan.FromHours(12), 5));
        File.Delete(RunnerCopy);
        Set.KeepCopies();
        Assert.True(File.Exists(RunnerCopy));

        File.WriteAllText(Set.File, "schema: backup-set/9\n");
        Set.KeepCopies();
        Assert.Contains("every_hours: 12", File.ReadAllText(RunnerCopy), StringComparison.Ordinal);
        Assert.Contains("backup-set/9", Set.Show().Problem, StringComparison.Ordinal);
    }
}
