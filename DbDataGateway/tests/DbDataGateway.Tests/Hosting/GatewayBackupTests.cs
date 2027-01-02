using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataKit.Recovery;
using DbDataKit.Secrets.Store;
using DbDataKit.State.Engines.Housekeeping;

namespace DbDataGateway.Tests.Hosting;

/// <summary>
/// The Gateway's part of the suite's backup set under the host's variables: each snapshot copies its volume (the secret store there), reads the
/// console's set from its configuration folder in the data folder, and writes where the host mounts the set.
/// </summary>
public sealed class GatewayBackupTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gateway-backup-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_snapshot_copies_the_volume_and_not_the_data_folder()
    {
        var data = Path.Combine(_root, "data");
        var volume = Path.Combine(_root, "volume");
        var backup = Path.Combine(_root, "backup");
        var store = Path.Combine(volume, SecretKeys.StoreFolderName, EncryptedFileSecretStore.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(store)!);
        File.WriteAllText(store, "encrypted");
        Directory.CreateDirectory(GatewayConfigFile.DirectoryIn(data));
        File.WriteAllText(GatewayConfigFile.PathIn(data), "gateway: {}\n");
        File.WriteAllText(Path.Combine(GatewayConfigFile.DirectoryIn(data), BackupSet.FileName), new BackupSet(null, TimeSpan.FromHours(6), 3).Write());
        var variables = new Dictionary<string, string>
        {
            ["DBDATAKIT_DATA_GATEWAY"] = data,
            ["DBDATAKIT_VOLUME_GATEWAY"] = volume,
            [BackupPlan.FolderVariable] = backup,
        };

        var gateway = GatewayHost.BackupOf(new GatewayOptions(), environment: name => variables.GetValueOrDefault(name));
        var plan = gateway.Plan();
        Assert.Equal((Path.GetFullPath(backup), TimeSpan.FromHours(6), 3), (plan.Folder, plan.Every, plan.Keep));

        var snapshot = Path.Combine(backup, "state-20270102T030000Z.partial");
        Directory.CreateDirectory(snapshot);
        var line = await gateway.CopyVolumeAsync(snapshot, CancellationToken.None);

        Assert.Contains("copied 1 files", line, StringComparison.Ordinal);
        var copy = RecoveryVolumeCopy.Read(snapshot)!;
        Assert.Equal(("gateway", $"{SecretKeys.StoreFolderName}/{EncryptedFileSecretStore.FileName}"), (copy.Service, copy.Files.Single().Path));
    }
}
