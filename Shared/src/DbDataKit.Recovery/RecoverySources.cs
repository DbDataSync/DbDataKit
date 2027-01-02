using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.State.Engines;
using DbDataKit.State.Engines.Housekeeping;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Recovery;

/// <summary>A certificate a service presents, with the file it is kept in.</summary>
/// <param name="Name">Which one, in words.</param>
/// <param name="Path">The file, as the service sees it.</param>
/// <param name="Current">The certificate as it is now, or null when there is none.</param>
public sealed record RecoveryCertificate(string Name, string Path, Func<X509Certificate2?> Current);

/// <summary>
/// What a service tells <see cref="RecoveryReports"/> to build its report from. The parts every service has are named here; what only one service has
/// (the console's signing key, the Runner's connections folder) it passes in <see cref="MoreKeys"/>, <see cref="Configuration"/> and <see cref="Bootstrap"/>.
/// </summary>
public sealed record RecoverySources
{
    /// <summary>The service's short name, as the suite's table and the host name it (<c>runner</c>).</summary>
    public required string Service { get; init; }

    /// <summary>The product as it reports itself (<c>dbdatakit-runner</c>).</summary>
    public required string Product { get; init; }

    public required string Version { get; init; }

    public string? InstanceId { get; init; }

    /// <summary>The data folder: what a person reads or edits.</summary>
    public required string DataFolder { get; init; }

    /// <summary>The volume: what the service writes for itself. The data folder itself for a service with no volume of its own.</summary>
    public required string Volume { get; init; }

    /// <summary>The settings file the service reads.</summary>
    public required string SettingsFile { get; init; }

    /// <summary>The addresses it listens on.</summary>
    public IReadOnlyList<string> Listen { get; init; } = [];

    /// <summary>Whether the service keeps a secret store in its volume, whose key ring is <c>secrets/keys</c> there.</summary>
    public bool KeyRing { get; init; } = true;

    /// <summary>Reads an environment variable, such as the one that names a key file the platform gives; null reads the process's.</summary>
    public Func<string, string?>? Environment { get; init; }

    /// <summary>The certificates it presents.</summary>
    public IReadOnlyList<RecoveryCertificate> Certificates { get; init; } = [];

    /// <summary>The service's state settings, or null when it has no state database.</summary>
    public StateSettings? State { get; init; }

    /// <summary>Where the state settings were read from, in words (<c>the settings file</c>, <c>the variables DBDATAKIT_STATE_RUNNER_*</c>).</summary>
    public string? StateFrom { get; init; }

    /// <summary>The folder a relative <c>backup_directory</c> is read from: the data folder unless the service reads it from its volume.</summary>
    public string? BackupBase { get; init; }

    /// <summary>Where the service's snapshots go, how often and how many stay, as its housekeeping reads it now; null: its own <c>state.housekeeping</c>.</summary>
    public Func<BackupPlan>? Backup { get; init; }

    /// <summary>The service's state database, where its last snapshot is recorded; null when it has none.</summary>
    public StateDatabase? StateDatabase { get; init; }

    /// <summary>The service name its runs are recorded under in the state (<c>dbdatakit-runner</c>).</summary>
    public string? RunsService { get; init; }

    /// <summary>The modules it keeps in its state.</summary>
    public IReadOnlyList<string> Modules { get; init; } = [];

    /// <summary>The service's own store, whose entries' dates say when a key kept as a secret was last set; null when it has none.</summary>
    public Func<CancellationToken, Task<ISecretAdmin?>>? Store { get; init; }

    /// <summary>The keys kept as secrets in <see cref="Store"/>: each kind with its name in words and its secret's name.</summary>
    public IReadOnlyList<(string Kind, string Name, string Secret)> SecretKeys { get; init; } = [];

    /// <summary>Keys only this service has, as it describes them.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<RecoveryKey>>>? MoreKeys { get; init; }

    /// <summary>The configuration it keeps, past its settings file.</summary>
    public Func<IReadOnlyList<RecoveryConfig>>? Configuration { get; init; }

    /// <summary>Values only this service reads before it starts, past its folders, its settings file and its listen addresses.</summary>
    public IReadOnlyList<RecoveryItem> Bootstrap { get; init; } = [];

    /// <summary>The host's endpoint (<c>DBDATAKIT_HOST_ENDPOINT</c>), or null for a service that runs outside the host service.</summary>
    public string? HostEndpoint { get; init; }

    /// <summary>Asks the host for its report of the machine and this service; null uses the host API's call <c>config</c> on <see cref="HostEndpoint"/>.</summary>
    public Func<string, JsonObject>? AskHost { get; init; }

    /// <summary>Where a part that could not be read is logged with its exception; the report names it in a sentence.</summary>
    public ILogger? Log { get; init; }
}
