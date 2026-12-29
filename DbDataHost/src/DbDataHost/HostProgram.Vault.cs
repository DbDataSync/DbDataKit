using DbDataKit.Host;

namespace DbDataHost;

/// <summary>
/// <c>dbdatakit vault reset</c>: on the machine of a zone's first OpenBao node, asks the host to set the zone's cluster up again once it finds its node
/// not initialised, after the node lost its volume and the person running the command chose to start the cluster again with no secrets rather than
/// restore a snapshot. The host never decides that itself: a node it finds not initialised after its set-up is refused until a person restores a
/// snapshot or runs this command.
/// Design: docs/vaults.md#a-node-that-lost-its-cluster
/// </summary>
public static partial class HostProgram
{
    private const string VaultUsage = "Usage: dbdatakit vault reset [--settings <file>]   (on the machine of a zone's first OpenBao node: the host sets the zone's cluster up again, with no secrets, once it finds its node not initialised)";

    [DbDataKit.Failures.FailureEdge("the host's vault command, before it exits")]
    private static async Task<int> VaultAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length < 2 || args[1] != "reset")
        {
            await error.WriteLineAsync(VaultUsage);
            return 2;
        }
        var path = HostSettingsFile.MachineDefaultPath;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] != "--settings" || i + 1 == args.Length)
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of vault reset. {VaultUsage}");
                return 2;
            }
            path = args[++i];
        }
        HostSettings settings;
        try
        {
            settings = HostSettingsFile.Load(path);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        try
        {
            var secrets = new HostVaultSecrets(settings.KeyFolder, HostMasterKey.For(settings, path));
            if (secrets.RecoveryZone() is not { } zone || secrets.RecoveryRecord(zone) is not { } kept)
            {
                await error.WriteLineAsync($"dbdatakit: this host keeps no recovery key of an OpenBao cluster in {settings.Describe(settings.KeyFolder)}, so it set no cluster up: run the command on the machine of the zone's first node.");
                return 1;
            }
            if (!kept.Configured)
            {
                await output.WriteLineAsync($"The host has not finished setting up the OpenBao cluster of the zone '{zone}': it initialises a node it finds not initialised itself, so nothing is to be reset.");
                return 0;
            }
            secrets.MarkReset(zone, true);
            await output.WriteLineAsync($"At its next look, if its OpenBao node is not initialised, the host sets up the cluster of the zone '{zone}' again: a new cluster with no secrets, " +
                "a new recovery key, and the zone's rules written again. If the node still holds the cluster the host set up, the host changes nothing. " +
                "`dbdatakit status` shows the link vault-rules once the host has done either.");
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or HostSettingsException)
        {
            await error.WriteLineAsync($"dbdatakit: the host's record of its OpenBao cluster in {settings.Describe(settings.KeyFolder)} cannot be read or written: {e.Message}");
            return 1;
        }
    }
}
