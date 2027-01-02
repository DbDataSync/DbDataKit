using System.Text.RegularExpressions;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Hosting.Local;
using DbDataKit.Hosting.Startup;
using DbDataKit.Logs;
using DbDataKit.Secrets.Store;
using DbDataKit.Signer;
using DbDataKit.Trust;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;

namespace DbDataKit.Recovery;

/// <summary>One way a kind of file is backed up.</summary>
/// <param name="Id">The kind as an entry names it, such as <c>keys</c>.</param>
/// <param name="Title">Its name on the screen.</param>
/// <param name="BackedUpBy">How it is backed up today.</param>
public sealed record RecoveryBackupKind(string Id, string Title, string BackedUpBy);

/// <summary>Where a file is kept.</summary>
public enum RecoveryPlace
{
    /// <summary>A service's data folder: <c>/data</c> in its container, the host folder <c>/etc/dbdatakit/&lt;service&gt;</c> on the machine.</summary>
    DataFolder,

    /// <summary>A service's volume: <c>/volume</c> in its container, the container volume <c>dbdatakit-&lt;service&gt;</c> on the machine.</summary>
    Volume,

    /// <summary>The host service's folder, <c>/etc/dbdatakit</c>.</summary>
    HostFolder,

    /// <summary>
    /// The machine's shared logs folder (<see cref="SuiteServices.LogsRootFor"/>): <c>/var/log/dbdatakit</c>, <c>C:\ProgramData\DbDataKit\logs</c>, or
    /// <c>logs</c> beside the services' folders when they sit under one folder of their own.
    /// </summary>
    LogsFolder,
}

/// <summary>One file or folder a service, the signer or the host keeps, with how it is backed up.</summary>
/// <param name="Owner">Who writes it: a service's short name (<c>runner</c>), <c>signer</c>, <c>host</c>, or a volume the host makes (<c>vault</c>, <c>state</c>).</param>
/// <param name="Place">Where it is kept.</param>
/// <param name="Path">
/// Its path in that place, with <c>/</c> between names: a folder ends in <c>/</c> and covers everything in it; <c>*</c> stands for any part of one
/// name; an empty path is the whole place.
/// </param>
/// <param name="Kind">How it is backed up (<see cref="RecoveryFiles.Kinds"/>).</param>
/// <param name="Holds">What it holds.</param>
/// <param name="Why">Why it is not backed up; null for every other kind.</param>
public sealed record RecoveryFile(string Owner, RecoveryPlace Place, string Path, string Kind, string Holds, string? Why = null);

/// <summary>
/// Every file and folder the suite keeps on a machine, each with the way it is backed up: the services' data folders and volumes, the signer's folder and
/// the host's folder. A service that writes a file this list does not name fails the servers suite's test, and the host's folder is checked the same way
/// by the host image's check, so new code that writes a new file has to say how it is backed up. The console's Restore screens show the list, and
/// <c>docs/backup-and-recovery.md</c> holds it word for word (a test keeps the two the same).
/// Design: docs/backup-and-recovery.md#every-file-and-folder-and-its-backup
/// </summary>
public static class RecoveryFiles
{
    public const string Keys = "keys";
    public const string Secrets = "secrets";
    public const string Configuration = "configuration";
    public const string Content = "content";
    public const string VolumeCopy = "volume-copy";
    public const string State = "state";
    public const string NotBackedUp = "not-backed-up";

    /// <summary>The owner of the host's folder.</summary>
    public const string Host = "host";

    /// <summary>The owner of the OpenBao node's volume.</summary>
    public const string Vault = "vault";

    /// <summary>The owner of the machine's shared logs folder.</summary>
    public const string Logs = "logs";

    /// <summary>The owner of the state container's volume.</summary>
    public const string StateContainer = "state";

    /// <summary>The SQLite state of a service whose settings name no state database.</summary>
    public const string SqliteState = "state.db";

    /// <summary>The settings file of the Runner and the Workspace, in their data folders.</summary>
    public const string ServerSettingsFile = "server.yaml";

    /// <summary>The console's settings file, in its data folder.</summary>
    public const string ConsoleSettingsFile = "settings.yaml";

    /// <summary>The servers the console manages, in its volume.</summary>
    public const string ConsoleInstancesFile = "instances.yaml";

    /// <summary>The state connections the console can move its state to, in its volume.</summary>
    public const string ConsoleStateConnectionsFile = "state-connections.json";

    /// <summary>The framework's key ring of the console, in its volume.</summary>
    public const string ConsoleDataProtectionFolder = "dataprotection";

    /// <summary>The last report of each server the console manages, in its volume.</summary>
    public const string ConsoleRecoveryFolder = "recovery";

    /// <summary>The console's knowledge project, in its volume.</summary>
    public const string ConsoleKnowledgeFolder = "knowledge";

    /// <summary>The install's guardrails, a knowledge project of the administrators, in the console's volume.</summary>
    public const string ConsoleInstallKnowledgeFolder = "install-knowledge";

    /// <summary>What exists for the knowledge to be about, in the console's volume.</summary>
    public const string ConsoleKnowledgeSubjectsFile = "knowledge-subjects.json";

    /// <summary>The marker that the knowledge index was asked for, in the console's volume.</summary>
    public const string ConsoleKnowledgeIndexMarker = "knowledge-index.on";

    /// <summary>The last check of each connection, in the console's volume.</summary>
    public const string ConsoleConnectionHealthFile = "connection-health.json";

    /// <summary>The records of a signer that runs in the console's process, in the console's volume.</summary>
    public const string ConsoleSignerFolder = "signer";

    /// <summary>The folder of the servers' configuration folders in the console's configuration repository: <c>servers/&lt;instance id&gt;/</c>.</summary>
    public const string ConsoleServersFolder = "servers/";

    /// <summary>The console's own <c>logs:</c> section (the level and the days of its log), at the root of its configuration repository.</summary>
    public const string ConsoleLogsFile = "logs.yml";

    /// <summary>
    /// The paths of the console's volume its configuration repository keeps in git, relative to the volume; a folder ends in <c>/</c>. Everything
    /// else in the volume is kept out of git by the repository's <c>.gitignore</c>.
    /// </summary>
    public static IReadOnlyList<string> ConsoleRepository { get; } =
        ["connections/", "agents/", "skills/", "agent-policy.yml", "bindings.yml", "alerts.yml", DbDataKit.Connections.Bindings.LifecycleFile.Folder + "/", ConsoleLogsFile, OutboundListFile.Console.FileName, TrustPolicy.FileName,
         DbDataKit.State.Engines.Housekeeping.BackupSet.FileName, ConsoleServersFolder];

    /// <summary>
    /// The sealed export of the suite's root as the docs write it in the host's folder (<c>dbdatakit signer export-root /etc/dbdatakit/suite-root.sealed</c>):
    /// the command takes any file name in a folder the host's container mounts, and this is the one the docs and the host image's check use.
    /// </summary>
    public const string RootExportFile = "suite-root.sealed";

    /// <summary>The Gateway's folder of its configuration, in its data folder.</summary>
    public const string GatewayConfigFolder = "config";

    /// <summary>The data sources the Gateway's group publishes, written from its state, in its data folder.</summary>
    public const string GatewayGroupFolder = "group";

    /// <summary>The Gateway's identity home's first-run file, in its data folder.</summary>
    public const string GatewayIdentityFolder = "identity";

    /// <summary>The Gateway's own self-signed certificate, in its volume; its public half has the same name with <c>.cer</c>.</summary>
    public const string GatewaySelfSignedFile = "dbdatagateway-selfsigned.pfx";

    /// <summary>The Gateway's self-signed certificate for its host names, in its volume.</summary>
    public const string GatewayPublicSelfSignedFile = "dbdatagateway-public-selfsigned.pfx";

    /// <summary>The token of a Gateway run for development, in its volume.</summary>
    public const string GatewayDevelopmentToken = "development-token";

    /// <summary>The views export component a Gateway installed, in its volume.</summary>
    public const string GatewayExportFolder = "export-component";

    /// <summary>The settings of a Runner's group, in its volume.</summary>
    public const string RunnerGroupFile = "runner.yaml";

    /// <summary>The packages the Runner's integration commands fetched, in its volume.</summary>
    public const string RunnerBuildCacheFolder = "build-cache";

    /// <summary>The Runner's cache of package versions, in its volume.</summary>
    public const string RunnerCacheFolder = "cache";

    /// <summary>The Runner's folder of each run's scratch files, in its volume.</summary>
    public const string RunnerScratchFolder = "scratch";

    /// <summary>The Workspace's projects, each a git repository, in its volume.</summary>
    public const string WorkspaceProjectsFolder = "projects";

    /// <summary>The Workspace's workspaces, each a worktree of a project, in its volume.</summary>
    public const string WorkspaceWorkspacesFolder = "workspaces";

    /// <summary>The Workspace's build output, in its volume.</summary>
    public const string WorkspaceBuildsFolder = "builds";

    /// <summary>The packages of integrations the Workspace fetched, in its volume.</summary>
    public const string WorkspaceIntegrationCacheFolder = "integration-cache";

    /// <summary>Every kind, in the order the screens list them.</summary>
    public static IReadOnlyList<RecoveryBackupKind> Kinds { get; } =
    [
        new(Keys, "Keys", "each one its own way, which its entry names: `dbdatakit key export` for the host's master key (the master key only) and `dbdatakit signer export-root` for the suite's root, both by hand; the host's sealed daily copies for the signer's records; `secret key-backup` for a service's key ring without the host; and a copy of its folder or volume for every other key. A key backup encrypted to the suite's recovery key is planned."),
        new(Secrets, "Secrets", "a copy of the service's volume, taken while the service is stopped: the values are encrypted, and the keys that open them are backed up as keys."),
        new(Configuration, "Configuration", "the console's configuration repository, in git on the console's machine; the files a service reads before it reaches the console are copied by hand."),
        new(Content, "Content", "each repository's own git history; push it to a remote of your own."),
        new(VolumeCopy, "Copy of the volume", "only a copy of the service's volume, taken while the service is stopped; no product makes it."),
        new(State, "State", "`state backup` of each service, and the database's own backups."),
        new(NotBackedUp, "Not backed up", "nothing: it is made again, fetched again or given again, or it is a cache, a lock or a log."),
    ];

    /// <summary>Every file and folder, by owner and place.</summary>
    public static IReadOnlyList<RecoveryFile> All { get; } = Build();

    private static List<RecoveryFile> Build()
    {
        var store = SecretKeys.StoreFolderName + "/";
        var list = new List<RecoveryFile>();
        void Add(string owner, RecoveryPlace place, string path, string kind, string holds, string? why = null) => list.Add(new(owner, place, path, kind, holds, why));

        // what every service keeps the same way
        foreach (var service in new[] { SuiteServices.Console, SuiteServices.Gateway, SuiteServices.Runner, SuiteServices.Workspace })
        {
            var owner = service.ShortName;
            Add(owner, RecoveryPlace.DataFolder, JoinRequestFile.FileName, NotBackedUp, "The join request, until the service joins.", "It works once: a service that has not joined is given a new one.");
            Add(owner, RecoveryPlace.DataFolder, SuiteServices.LogsFolderName + "/", NotBackedUp, "The startup logs.", "Logs are kept for their retention period.");
            Add(owner, RecoveryPlace.Volume, store + EncryptedFileSecretStore.FileName, Secrets, "The service's secret store: the password of its state login and of its certificate, and every secret stored on it.");
            Add(owner, RecoveryPlace.Volume, store + SecretKeys.KeyRingFolderName + "/", Keys, "The key ring of the secret store, kept by a copy of the volume with the store. Under the host it is wrapped with a key derived from the host's master key, so the copy opens only with that key or its export; without the host, `secret key-backup` exports it.");
            Add(owner, RecoveryPlace.Volume, store + SecretKeys.KeyRingFolderName + ".lock", NotBackedUp, "The lock held while the key ring makes its first key.", "A lock.");
            Add(owner, RecoveryPlace.Volume, SuiteTrustFolder.FolderName + "/", NotBackedUp, service == SuiteServices.Console
                ? "The service's suite certificate, the suite's root and the policy it holds."
                : $"The service's suite certificate, the suite's root, the policy it holds and its links (`{DbDataKit.Monitoring.LinkBook.FileName}`).", "A service that loses it joins again.");
            Add(owner, RecoveryPlace.Volume, LogBook.FileName + "*", NotBackedUp, "The service's log and the detail of each failure.", "Logs are kept for their retention period.");
            Add(owner, RecoveryPlace.Volume, SqliteState + "*", State, "The service's state, when its settings name no state database.");
        }

        // the console
        var console = SuiteServices.Console.ShortName;
        Add(console, RecoveryPlace.DataFolder, ConsoleSettingsFile, Configuration, "The console's settings: its listen address, its state section, its sign-in and delivery settings.");
        Add(console, RecoveryPlace.DataFolder, BootstrapInvite.FileName, NotBackedUp, "The setup link of a new install.", "It works once; `sudo dbdatakit console setup link` makes another.");
        Add(console, RecoveryPlace.Volume, DirectoryCertificate.PfxFileName, NotBackedUp, "The console's certificate, with its password in the secret store.", "The console makes a new one and the servers' links follow the suite's policy.");
        Add(console, RecoveryPlace.Volume, DirectoryCertificate.CerFileName, NotBackedUp, "The public half of the console's certificate.", "It is written again with the certificate.");
        Add(console, RecoveryPlace.Volume, ".git/", Configuration, "The history of the console's configuration repository.");
        Add(console, RecoveryPlace.Volume, ".gitignore", Configuration, "The list of what the configuration repository keeps out of git.");
        Add(console, RecoveryPlace.Volume, ".gitattributes", Configuration, "The repository's rule that no file is text to git.");
        foreach (var kept in ConsoleRepository)
            Add(console, RecoveryPlace.Volume, kept, Configuration, kept == ConsoleServersFolder
                ? "Each Gateway's, Runner's and Workspace's configuration folder, named for the server."
                : "A file or folder of the console's configuration repository.");
        Add(console, RecoveryPlace.Volume, ConsoleInstancesFile, VolumeCopy, "The servers the console manages: each one's address, kind, group and the ceiling of its roles. The configuration repository keeps it out of git.");
        Add(console, RecoveryPlace.Volume, ConsoleStateConnectionsFile, VolumeCopy, "The state connections the console can move its state to, with references to their passwords. The configuration repository keeps it out of git.");
        Add(console, RecoveryPlace.Volume, ConsoleDataProtectionFolder + "/", NotBackedUp, "The framework's key ring, which protects the refresh tokens of people signed in through an identity home.", "Those people sign in again.");
        Add(console, RecoveryPlace.Volume, ConsoleRecoveryFolder + "/", NotBackedUp, "The last report of each server the console manages.", "Each server reports again when the Restore page is opened.");
        Add(console, RecoveryPlace.Volume, ConsoleKnowledgeFolder + "/", VolumeCopy, "The knowledge project about the install's objects, a folder of files with no git history.");
        Add(console, RecoveryPlace.Volume, ConsoleInstallKnowledgeFolder + "/", VolumeCopy, "The install's guardrails, a knowledge project of the administrators, a folder of files with no git history.");
        Add(console, RecoveryPlace.Volume, ConsoleKnowledgeSubjectsFile, VolumeCopy, "What exists for the knowledge to be about, as an administrator said it and as the servers' lineage shows it.");
        Add(console, RecoveryPlace.Volume, ConsoleKnowledgeIndexMarker, NotBackedUp, "The mark that the knowledge index was asked for.", "The index is made again when it is asked for again.");
        Add(console, RecoveryPlace.Volume, ConsoleConnectionHealthFile, NotBackedUp, "The last check of each connection.", "The next check writes it again.");
        Add(console, RecoveryPlace.Volume, DbDataKit.Monitoring.LinkBook.FileName, NotBackedUp, "The console's links and each server's last fetch of the policy.",
            "The next call over each link records it again.");
        Add(console, RecoveryPlace.Volume, ConsoleSignerFolder + "/" + SignerRecords.FileName, Keys,
            "The records of a signer that runs in the console's process: the join tokens, the certificates it issued and revoked, and the policy's number. Only a copy of the console's volume, taken while the console is stopped, keeps them. A signer in its own container keeps them in " +
            ServicePaths.FileIn(HostFolderNames.SignerFolder + "/", ServiceFolder.Settings, ServicePaths.HostService) + ".");
        Add(console, RecoveryPlace.Volume, ConsoleSignerFolder + "/" + SignerRecords.LockName, NotBackedUp, "The lock held while the signer changes its records.", "A lock.");

        // the Gateway
        var gateway = SuiteServices.Gateway.ShortName;
        Add(gateway, RecoveryPlace.DataFolder, GatewayConfigFolder + "/", Configuration,
            "The Gateway's settings (`server.yaml`) and its data sources: a local copy of its configuration folder `servers/<instance id>/` in the console's configuration repository, with `.config-copy.json`, the console's commit the files are.");
        Add(gateway, RecoveryPlace.DataFolder, GatewayGroupFolder + "/", NotBackedUp, "The data sources the Gateway's group publishes.", "Each instance writes them again from the group's state.");
        Add(gateway, RecoveryPlace.DataFolder, GatewayIdentityFolder + "/", NotBackedUp, "The first-run file of the Gateway's identity home.", "It works once.");
        Add(gateway, RecoveryPlace.Volume, Path.GetFileNameWithoutExtension(GatewaySelfSignedFile) + ".*", NotBackedUp, "The Gateway's own certificate, with its password in the secret store.", "The Gateway makes a new one.");
        Add(gateway, RecoveryPlace.Volume, Path.GetFileNameWithoutExtension(GatewayPublicSelfSignedFile) + ".*", NotBackedUp, "The certificate of the Gateway's host names, when no other is given.", "The Gateway makes a new one.");
        Add(gateway, RecoveryPlace.Volume, GatewayDevelopmentToken, NotBackedUp, "The token of a Gateway run for development.", "Development only.");
        Add(gateway, RecoveryPlace.Volume, GatewayExportFolder + "/", NotBackedUp, "The views export component the Gateway installed.", "It is installed again from the release.");
        Add(gateway, RecoveryPlace.Volume, LocalOperationChannel.RunFolderName + "/", NotBackedUp, "The socket of the Gateway's local admin channel.", "A socket.");

        // the Runner
        var runner = SuiteServices.Runner.ShortName;
        Add(runner, RecoveryPlace.DataFolder, ServerSettingsFile, Configuration, "The Runner's settings: its listen address, its group, its state section and its sandbox.");
        Add(runner, RecoveryPlace.Volume, "connections/", Configuration, "The Runner's connection files: a local copy of `servers/<instance id>/connections/` of the console's configuration repository.");
        Add(runner, RecoveryPlace.Volume, RunnerGroupFile, Configuration, "The group's settings: a local copy of `servers/<instance id>/runner.yaml` of the console's configuration repository.");
        Add(runner, RecoveryPlace.Volume, DefinitionBindingsFile.DefaultFileName, Configuration, "The bindings of the group's package slots: a local copy of `servers/<instance id>/bindings.yaml` of the console's configuration repository.");
        Add(runner, RecoveryPlace.Volume, DbDataKit.Connections.Bindings.LifecycleFile.FileName, Configuration, "The install's lifecycle (its channels): a local copy of `servers/<instance id>/lifecycles/default.yaml` of the console's configuration repository.");
        Add(runner, RecoveryPlace.Volume, DbDataKit.State.Engines.Housekeeping.BackupSet.FileName, Configuration, "The suite's backup set: a local copy of `servers/<instance id>/backup.yml` of the console's configuration repository.");
        Add(runner, RecoveryPlace.Volume, DbDataKit.Config.Git.LocalConfigCopy.ManifestName, Configuration, "The console's commit the Runner's copy is.");
        Add(runner, RecoveryPlace.Volume, DirectoryCertificate.PfxFileName, NotBackedUp, "The Runner's certificate, with its password in the secret store.", "The Runner makes a new one.");
        Add(runner, RecoveryPlace.Volume, DirectoryCertificate.CerFileName, NotBackedUp, "The public half of the Runner's certificate.", "It is written again with the certificate.");
        Add(runner, RecoveryPlace.Volume, RunnerCacheFolder + "/", NotBackedUp, "The package versions the Runner runs.", "They are fetched again from the state.");
        Add(runner, RecoveryPlace.Volume, RunnerBuildCacheFolder + "/", NotBackedUp, "The packages the Runner's integration commands fetched.", "A cache.");
        Add(runner, RecoveryPlace.Volume, RunnerScratchFolder + "/", NotBackedUp, "One folder for each run, while it lasts.", "A run's scratch files.");
        Add(runner, RecoveryPlace.Volume, LocalOperationChannel.RunFolderName + "/", NotBackedUp, "The sockets its tasks and its local admin channel use.", "Sockets.");

        // the Workspace
        var workspace = SuiteServices.Workspace.ShortName;
        Add(workspace, RecoveryPlace.DataFolder, ServerSettingsFile, Configuration, "The Workspace's settings: its listen address, its state section and how an app is built.");
        Add(workspace, RecoveryPlace.Volume, WorkspaceConfig.FileName, Configuration, "The Workspace's outbound list: a local copy of `servers/<instance id>/workspace.yaml` of the console's configuration repository.");
        Add(workspace, RecoveryPlace.Volume, DbDataKit.State.Engines.Housekeeping.BackupSet.FileName, Configuration, "The suite's backup set: a local copy of `servers/<instance id>/backup.yml` of the console's configuration repository.");
        Add(workspace, RecoveryPlace.Volume, DbDataKit.Config.Git.LocalConfigCopy.ManifestName, Configuration, "The console's commit the Workspace's copy is.");
        Add(workspace, RecoveryPlace.Volume, DirectoryCertificate.PfxFileName, NotBackedUp, "The Workspace's certificate, with its password in the secret store.", "The Workspace makes a new one.");
        Add(workspace, RecoveryPlace.Volume, DirectoryCertificate.CerFileName, NotBackedUp, "The public half of the Workspace's certificate.", "It is written again with the certificate.");
        Add(workspace, RecoveryPlace.Volume, WorkspaceProjectsFolder + "/", Content, "Each project, a git repository.");
        Add(workspace, RecoveryPlace.Volume, WorkspaceWorkspacesFolder + "/", Content,
            "Each draft, a worktree of a workspace. What is committed there is in the workspace's repository; changes saved and not committed are in no backup.");
        Add(workspace, RecoveryPlace.Volume, WorkspaceBuildsFolder + "/", NotBackedUp, "The output of builds.", "A build makes it again.");
        Add(workspace, RecoveryPlace.Volume, WorkspaceIntegrationCacheFolder + "/", NotBackedUp, "The packages of integrations the Workspace fetched.", "A cache.");

        // the signer in its own container: the host folder /etc/dbdatakit/signer, mounted at /data
        var signer = HostFolderNames.SignerFolder;
        Add(signer, RecoveryPlace.DataFolder, store + EncryptedFileSecretStore.FileName, Keys, "The signer's secret store: the suite's issuing key and policy key, and the root until it is exported. Only a copy of the whole folder, taken while the signer's container is stopped, keeps the keys; the sealed root export replaces a stolen issuing or policy key but cannot bring back a lost one.");
        Add(signer, RecoveryPlace.DataFolder, store + SecretKeys.KeyRingFolderName + "/", Keys, "The key ring of the signer's store, wrapped with a key derived from the host's master key. Only a copy of the whole folder keeps it, and the copy opens only with that master key or its export.");
        Add(signer, RecoveryPlace.DataFolder, store + SecretKeys.KeyRingFolderName + ".lock", NotBackedUp, "The lock held while the key ring makes its first key.", "A lock.");
        Add(signer, RecoveryPlace.DataFolder, SignerService.RecordsFolder + "/" + SignerRecords.FileName, Keys,
            "The signer's records: the join tokens, the certificates it issued and revoked, and the policy's number. The host keeps a sealed copy each day where `signer.backup_directory` says, which `dbdatakit signer restore` puts back; a copy of the whole folder keeps them too.");
        Add(signer, RecoveryPlace.DataFolder, SignerService.RecordsFolder + "/" + SignerRecords.LockName, NotBackedUp, "The lock held while the signer changes its records.", "A lock.");

        // the host's folder, /etc/dbdatakit; each service's host folder in it is that service's data folder, and the signer's is its folder
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.SettingsFile, Configuration, "The host's settings: the services and their images, the platform, the network, the master key's protection and the state section.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.KeyFolder + "/", Keys, "The host's master key, a key ring only root reads, sealed to the TPM when `host.yaml` says `master_key: tpm`. `dbdatakit key export` is its backup.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.KeyFolder + "/" + HostFolderNames.MachineKeyFolder + "/", Keys, "The machine key, the key the host signs its requests to a console on another machine with: a key ring of its own, which `dbdatakit key export` does not hold. Only a copy of the folder keeps it, and a copy of a key sealed to the TPM opens only on the same machine; a host that loses it joins again: forget the machine first (`sudo dbdatakit host forget <machine>` on the console's machine), which revokes its certificate, and run a new join command.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.KeyFolder + "/" + HostFolderNames.RotationFile, Keys, "The record of a rotation of the master key that has not finished. Only a copy of the folder keeps it.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.KeyFolder + "/" + HostFolderNames.VaultSealFile, Keys, "The seal key of the zone of this machine's OpenBao node, wrapped under the master key. Only a copy of the folder keeps it, and the copy opens only with the master key or its export.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.KeyFolder + "/" + HostFolderNames.VaultNodeFile, Keys, "The OpenBao node's certificate and key, wrapped under the master key. Only a copy of the folder keeps them, and the copy opens only with the master key or its export.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.KeyFolder + "/" + HostFolderNames.VaultReconcilerFile, Keys, "The certificate and key with which the host writes its zone's OpenBao rules, wrapped under the master key. A host that loses it asks the signer for a new one.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.KeyFolder + "/" + HostFolderNames.VaultRecoveryFile, Keys, "The cluster's recovery key, on the zone's first node, wrapped under the master key. Only a copy of the folder keeps it, and the copy opens only with the master key or its export.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.KeyFolder + "/" + HostFolderNames.SuiteFolder + "/", Keys, $"The host's suite certificate and its key (`{HostFolderNames.SuiteKeyFile}`, wrapped under the master key), the suite's root, the policy, the host's links (`{DbDataKit.Monitoring.LinkBook.FileName}`) and the parts of the policy imported from a file (`{HostFolderNames.ImportedPolicyFolder}/`). Only a copy of the folder keeps them, and the key opens only with the master key; a host that loses them joins again and imports its parts again: forget the machine first (`sudo dbdatakit host forget <machine>` on the console's machine), which revokes its certificate; the host of the console's machine then joins by itself, and another machine runs a new join command.");
        Add(Host, RecoveryPlace.HostFolder, RootExportFile, NotBackedUp, $"The suite's root, sealed under a passphrase, as `dbdatakit signer export-root` writes it to {ServicePaths.FileIn(RootExportFile, ServiceFolder.Settings, ServicePaths.HostService)}.",
            "It is the root's own backup: move it off the machine, and keep it apart from its passphrase.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.EgressListsFile, NotBackedUp, "Each service's outbound list as the console last gave it.", "The console gives every list again after it starts.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.VaultAuditFile, NotBackedUp, "The audit log's settings as the console last gave them, and how far the host's rotation and copy have come.", "The host asks the console for the settings again; the copy starts again at the beginning of the log's current file, so the syslog server gets that file's lines a second time.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.RollbackFolder + "/", NotBackedUp, "An upgrade's way back: the old images, `host.yaml` and the services' host folders.", "It lasts until the upgrade is finished.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.BackupsFolder + "/", NotBackedUp, "The machine's part of the suite's backup set: a folder for each service, mounted at `/backup` in its container, with its snapshots (its state and the copy of its volume).",
            "It is the backup: keep it on another disk or copy it off the machine.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.HostContainerFolder + "/", NotBackedUp, "The host's record of its own container: its name, image and options.", "The install writes it again.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.RelayFolder + "/", NotBackedUp, "The program that serves each container's endpoint.", "The host writes it again from its image.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.ReleasesFolder + "/", NotBackedUp, "The releases the host fetched for an upgrade.", "They are fetched again.");
        Add(Host, RecoveryPlace.HostFolder, HostFolderNames.HostLockFile, NotBackedUp, "The lock an upgrade holds.", "A lock.");
        Add(Host, RecoveryPlace.HostFolder, "*" + HostFolderNames.ServiceLockExtension, NotBackedUp, "The lock of a service, held while a command changes it.", "A lock.");

        // the machine's shared logs folder: each service's folder of logs, and on Windows its startup-failure file beside them
        foreach (var service in new[] { SuiteServices.Console, SuiteServices.Gateway, SuiteServices.Runner, SuiteServices.Workspace })
        {
            Add(Logs, RecoveryPlace.LogsFolder, service.LogFolder + "/", NotBackedUp, "The service's startup logs and, on Linux, the file its last failed start left.", "Logs are kept for their retention period.");
            Add(Logs, RecoveryPlace.LogsFolder, service.FailureFileName, NotBackedUp, "On Windows, the file the service's last failed start left.", "The next start that fails writes it again.");
        }

        // the volumes the host makes for what is not a service of the suite
        Add(Vault, RecoveryPlace.Volume, "", Secrets, "The OpenBao node's Raft files (the container volume `dbdatakit-vault`): the zone's secrets, encrypted under the zone's seal key. The host snapshots them each day into `vault.backup_directory` when it is set.");
        Add(StateContainer, RecoveryPlace.Volume, "", State, "The database of the state container the host starts (the container volume `dbdatakit-state`).");
        return list;
    }

    /// <summary>The place as the docs and the screens name it.</summary>
    public static string PlaceName(RecoveryPlace place) => place switch
    {
        RecoveryPlace.DataFolder => "data folder",
        RecoveryPlace.Volume => "volume",
        RecoveryPlace.LogsFolder => "logs folder",
        _ => "host folder",
    };

    /// <summary>
    /// The list as the table of <c>docs/backup-and-recovery.md</c>, "Every file and folder and its backup", has it: a header and one row for each
    /// entry. The host image's check reads the table there, so a change to the list is a change to the doc.
    /// </summary>
    public static IReadOnlyList<string> Table() =>
    [
        "| Who | Where | Path | Backed up as | What it holds | Why it is not backed up |",
        "| --- | --- | --- | --- | --- | --- |",
        .. All.Select(e => $"| {e.Owner} | {PlaceName(e.Place)} | {(e.Path.Length == 0 ? "(all of it)" : $"`{e.Path}`")} | {Kind(e.Kind)!.Title} | {e.Holds} | {e.Why ?? ""} |"),
    ];

    /// <summary>The kind <paramref name="id"/>, or null.</summary>
    public static RecoveryBackupKind? Kind(string? id) => Kinds.FirstOrDefault(k => k.Id == id);

    /// <summary>
    /// The entry that names <paramref name="path"/> (relative, with <c>/</c>, a folder ending in <c>/</c>) of <paramref name="owner"/> in one of
    /// <paramref name="places"/>: the one with the longest path when several do; null when none does.
    /// </summary>
    public static RecoveryFile? Find(string owner, string path, params RecoveryPlace[] places) =>
        All.Where(e => e.Owner == owner && places.Contains(e.Place) && Matches(e.Path, path)).OrderByDescending(e => e.Path.Length).FirstOrDefault();

    /// <summary>The owners whose folder sits in the host's folder under their own name: the services and the signer.</summary>
    public static IReadOnlyList<string> HostFolderOwners { get; } =
        [SuiteServices.Console.ShortName, SuiteServices.Gateway.ShortName, SuiteServices.Runner.ShortName, SuiteServices.Workspace.ShortName, HostFolderNames.SignerFolder];

    /// <summary>
    /// The paths in <paramref name="folder"/> that no entry of <paramref name="owner"/> in <paramref name="places"/> names, relative, with <c>/</c>, a
    /// folder ending in <c>/</c>. A folder that holds named paths is looked into; one that holds none is named whole. For the host's folder, a folder
    /// named for a service or the signer is checked against that owner's data folder.
    /// </summary>
    public static IReadOnlyList<string> Unlisted(string owner, string folder, params RecoveryPlace[] places)
    {
        var found = new List<string>();
        Walk(owner, folder, "", places, found);
        return found;
    }

    private static void Walk(string owner, string root, string relative, RecoveryPlace[] places, List<string> found)
    {
        foreach (var entry in new DirectoryInfo(Path.Combine(root, relative)).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var isFolder = entry is DirectoryInfo && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
            var path = (relative.Length == 0 ? entry.Name : relative + "/" + entry.Name) + (isFolder ? "/" : "");
            if (owner == Host && relative.Length == 0 && isFolder && HostFolderOwners.Contains(entry.Name))
            {
                foreach (var inner in Unlisted(entry.Name, entry.FullName, RecoveryPlace.DataFolder)) found.Add(entry.Name + "/" + inner);
                continue;
            }
            if (Find(owner, path, places) is not null) continue;
            if (isFolder && All.Any(e => e.Owner == owner && places.Contains(e.Place) && e.Path.StartsWith(path, StringComparison.Ordinal) || Within(e, owner, places, path)))
                Walk(owner, root, path.TrimEnd('/'), places, found);
            else found.Add(path);
        }
    }

    // an entry with a pattern deeper than the folder whose first names match it
    private static bool Within(RecoveryFile e, string owner, RecoveryPlace[] places, string folder)
    {
        if (e.Owner != owner || !places.Contains(e.Place)) return false;
        var names = folder.TrimEnd('/').Split('/');
        var pattern = e.Path.Split('/');
        return pattern.Length > names.Length && names.Select((n, i) => Name(pattern[i]).IsMatch(n)).All(m => m);
    }

    /// <summary>Whether <paramref name="pattern"/> names <paramref name="path"/>: the same names, a <c>*</c> standing for any part of one, a folder pattern covering what is in it.</summary>
    public static bool Matches(string pattern, string path)
    {
        if (pattern.Length == 0) return true;
        var folder = pattern.EndsWith('/');
        var wanted = pattern.TrimEnd('/').Split('/');
        var given = path.TrimEnd('/').Split('/');
        if (given.Length < wanted.Length) return false;
        if (given.Length > wanted.Length && !folder) return false;
        if (given.Length == wanted.Length && folder != path.EndsWith('/') && !folder) return false;
        for (var i = 0; i < wanted.Length; i++)
            if (!Name(wanted[i]).IsMatch(given[i])) return false;
        return true;
    }

    private static Regex Name(string pattern) => new("^" + string.Join(".*", pattern.Split('*').Select(Regex.Escape)) + "$", RegexOptions.CultureInvariant);
}
