using DbDataKit.State;
using DbDataKit.State.Engines.Housekeeping;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Recovery;

/// <summary>
/// A server's part of the suite's backup set, as each server composes it: where its snapshots go (<see cref="Plan"/>, from the console's
/// <c>backup.yml</c> the server holds, the host's mount or its own settings) and the copy of its volume each snapshot holds beside its state
/// (<see cref="CopyVolumeAsync"/>). <see cref="StateHousekeeping"/> asks both; the server's recovery report reads the same plan.
/// Design: docs/backup-and-recovery.md#the-backup-set
/// </summary>
/// <param name="service">The service's short name (<c>runner</c>): its subfolder of the set and its part of the list of kept files.</param>
/// <param name="directory">The server's directory: a relative <c>backup_directory</c> of its own settings is read from it.</param>
/// <param name="volume">The server's volume, copied into each snapshot.</param>
/// <param name="local">The server's own <c>state.housekeeping</c>.</param>
/// <param name="setFolder">The folder that holds the server's copy of <c>backup.yml</c> (the console's repository for the console itself).</param>
/// <param name="leaveOut">The paths of the volume the server leaves out of the copy although the list keeps them (relative, with <c>/</c>).</param>
/// <param name="log">Where a set that does not read is told.</param>
/// <param name="environment">Reads an environment variable (the host's mount); null reads the process's.</param>
public sealed class ServerBackup(string service, string directory, string volume, StateHousekeepingSettings? local, string setFolder, Func<string, bool>? leaveOut = null,
    ILogger? log = null, Func<string, string?>? environment = null)
{
    private string? _lastProblem;

    /// <summary>The console's set as the server holds it now; null when it holds none or the file does not read (which is logged once).</summary>
    public BackupSet? Set()
    {
        try
        {
            var set = BackupSet.ReadIn(setFolder);
            _lastProblem = null;
            return set;
        }
        catch (Exception ex) when (ex is BackupSetException or IOException or UnauthorizedAccessException)
        {
            // recovery: the server keeps writing by its own settings until the console sends a file that reads
            if (_lastProblem != ex.Message) log?.LogWarning(ex, "The backup set {Service} holds does not read; it writes its snapshots by its own settings: {Message}", service, ex.Message);
            _lastProblem = ex.Message;
            return null;
        }
    }

    /// <summary>Where the server's snapshots go, how often and how many stay, now; a set's folder inside the server's volume is refused (<see cref="BackupPlan.Problem"/>).</summary>
    public BackupPlan Plan() => BackupPlan.For(service, directory, local, Set(), environment, volume);

    /// <summary>Copies the part of the volume a restore needs into <paramref name="snapshot"/>; answers the line the run records.</summary>
    public Task<string?> CopyVolumeAsync(string snapshot, CancellationToken ct) =>
        Task.Run(() => (string?)RecoveryVolumeCopy.Write(service, volume, snapshot, leaveOut, ct).Summary, ct);
}
