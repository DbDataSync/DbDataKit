namespace DbDataKit.Hosting.Startup;

/// <summary>
/// The names of the files and folders the host service keeps in its folder (<c>/etc/dbdatakit</c>), defined once here so the host and the suite's
/// list of kept files (<c>DbDataKit.Recovery.RecoveryFiles</c>) use the same names.
/// Design: docs/backup-and-recovery.md#every-file-and-folder-and-its-backup
/// </summary>
public static class HostFolderNames
{
    /// <summary>The host's settings file.</summary>
    public const string SettingsFile = "host.yaml";

    /// <summary>The host's folders on a machine when its settings name no other.</summary>
    public const string DefaultRoot = "/etc/dbdatakit";

    /// <summary>
    /// The mark of a machine that is to join a console on another machine and has not: the host starts no service while it is there. The install
    /// writes it, and <c>dbdatakit join</c> removes it once the machine joined.
    /// </summary>
    public const string JoinPendingFile = "join-pending";

    /// <summary>The folder of the host's keys, which only root reaches and no container mounts.</summary>
    public const string KeyFolder = "host-keys";

    /// <summary>The host's suite certificate, the suite's root and the policy, in <see cref="KeyFolder"/>.</summary>
    public const string SuiteFolder = "suite";

    /// <summary>The parts of the policy imported on the machine from a file, one file a part, in <see cref="SuiteFolder"/>.</summary>
    public const string ImportedPolicyFolder = "imported";

    /// <summary>The key of the host's suite certificate, wrapped under the master key, in <see cref="SuiteFolder"/>.</summary>
    public const string SuiteKeyFile = "key.json";

    /// <summary>A suite key in a plain file in <see cref="SuiteFolder"/>, which the host refuses.</summary>
    public const string PlainSuiteKeyFile = "key.pem";

    /// <summary>The machine key, in <see cref="KeyFolder"/>.</summary>
    public const string MachineKeyFolder = "machine";

    /// <summary>The record of a rotation of the master key that has not finished, in <see cref="KeyFolder"/>.</summary>
    public const string RotationFile = "rotation.json";

    /// <summary>A zone's OpenBao seal key, wrapped under the master key, in <see cref="KeyFolder"/>.</summary>
    public const string VaultSealFile = "vault-seal.json";

    /// <summary>The OpenBao node's certificate and key, wrapped under the master key, in <see cref="KeyFolder"/>.</summary>
    public const string VaultNodeFile = "vault-node.json";

    /// <summary>The certificate and key of the zone's reconciler on this machine, wrapped under the master key, in <see cref="KeyFolder"/>.</summary>
    public const string VaultReconcilerFile = "vault-reconciler.json";

    /// <summary>The cluster's recovery key, on the zone's first node, wrapped under the master key, in <see cref="KeyFolder"/>.</summary>
    public const string VaultRecoveryFile = "vault-recovery.json";

    /// <summary>The folder of an upgrade's way back.</summary>
    public const string RollbackFolder = "rollback";

    /// <summary>The machine's part of the suite's backup set: a folder for each service, mounted in its container.</summary>
    public const string BackupsFolder = "backups";

    /// <summary>Each service's outbound list as the console last gave it.</summary>
    public const string EgressListsFile = "egress-lists.json";

    /// <summary>What the host keeps of the vault node's audit log: the console's settings it was last given and how far its rotation and copy have come.</summary>
    public const string VaultAuditFile = "vault-audit.json";

    /// <summary>The host's record of its own container.</summary>
    public const string HostContainerFolder = "host-container";

    /// <summary>The lock an upgrade holds.</summary>
    public const string HostLockFile = "host.lock";

    /// <summary>The lock of one service, <c>&lt;service&gt;.lock</c>, held while a command changes the service.</summary>
    public const string ServiceLockExtension = ".lock";

    /// <summary>The program that serves each container's endpoint, mounted read-only in every container.</summary>
    public const string RelayFolder = "relay";

    /// <summary>The releases the host fetched for an upgrade.</summary>
    public const string ReleasesFolder = "releases";

    /// <summary>The signer's host folder: its secret store and its records.</summary>
    public const string SignerFolder = "signer";

    /// <summary>The folder of the VM keeper's VM, on Windows.</summary>
    public const string VmFolder = "vm";
}
