using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host;

/// <summary>
/// What the host service reads from its settings file: the container platform it starts the services on, the folder that holds each service's host
/// folder, and the services this machine runs with their images.
/// Design: docs/host-service.md#the-settings-file
/// </summary>
/// <param name="Platform">
/// The container platform's socket: Docker's (<c>/var/run/docker.sock</c>) or rootful Podman's; or, on Windows, <see cref="VmPlatform"/>: the services
/// run in the VM keeper's VM, whose own host names them.
/// </param>
/// <param name="Folders">The folder that holds each service's host folder, <c>&lt;Folders&gt;/&lt;service&gt;</c>, mounted at <c>/data</c>.</param>
/// <param name="Services">The services this machine runs, in their start order.</param>
public sealed record HostSettings(string Platform, string Folders, IReadOnlyList<HostedService> Services)
{
    /// <summary>How often the host looks at its containers, in seconds.</summary>
    public int WatchSeconds { get; init; } = 5;

    /// <summary>
    /// The runtime image of sandboxed runs, pinned like the services' images; null when the file names none, and the host then answers a request
    /// for a run that it has no sandbox (<see cref="HostRuns"/>).
    /// </summary>
    public string? Runtime { get; init; }

    /// <summary>
    /// The prefix of every name the host gives the platform: its containers (<c>dbdatakit-runner</c>), volumes and networks, and the value of its
    /// label <see cref="ServiceContainerSpec.HostLabel"/>; the setting <c>prefix</c>. Two hosts on one platform each have a prefix of their own, so
    /// neither takes the other's containers.
    /// </summary>
    public string Prefix { get; init; } = DefaultPrefix;

    /// <summary>
    /// The platform of a Windows host whose services run in the VM keeper's VM (<c>platform: vm</c>), kept in <c>&lt;Folders&gt;\vm</c>: the Linux host
    /// inside starts them, and the Windows host starts and stops the VM, serves its front and passes its commands to the host inside.
    /// Design: docs/host-service.md#on-windows-in-the-vm-keepers-vm
    /// </summary>
    public const string VmPlatform = "vm";

    /// <summary>Whether the services run in the VM keeper's VM (<see cref="VmPlatform"/>).</summary>
    public bool OnVm => Platform == VmPlatform;

    /// <summary>The folder of the VM keeper's VM when the services run in it, <c>&lt;Folders&gt;\vm</c>.</summary>
    public string VmFolder => Path.Combine(Folders, DbDataKit.Hosting.Startup.HostFolderNames.VmFolder);

    /// <summary>The prefix of a host whose settings name none.</summary>
    public const string DefaultPrefix = "dbdatakit";

    /// <summary>
    /// The console on another machine the services join, the section <c>console:</c> that <c>dbdatakit join</c> writes; null when the console runs
    /// on this machine (<c>services.console</c>) or the machine has not joined one.
    /// </summary>
    public HostConsole? Console { get; init; }

    /// <summary>The longest a stopped container waits before the host starts it again, in seconds; the wait doubles from <see cref="WatchSeconds"/>.</summary>
    public int MaxRestartDelaySeconds { get; init; } = 300;

    /// <summary>
    /// How long the host's start waits for the console to answer its health check before it starts the other services, in seconds. A service started
    /// while the console is not ready is joined once the console is (<see cref="ServiceHost.CheckAsync"/>).
    /// </summary>
    public int JoinWaitSeconds { get; init; } = 180;

    /// <summary>
    /// A file or folder of the host at <paramref name="path"/> as a message names it: "`host-keys` in the settings folder of the host service
    /// (`dbdatakit`) on `db-01`", its path in <see cref="Folders"/>; a path outside it is named as the settings give it.
    /// </summary>
    public string Describe(string path) =>
        DbDataKit.Hosting.Startup.ServicePaths.Describe(path, Folders, DbDataKit.Hosting.Startup.ServiceFolder.Settings,
            DbDataKit.Hosting.Startup.ServicePaths.HostService, DbDataKit.Hosting.Startup.ServicePaths.ThisMachine);

    /// <summary>
    /// The folder of the host's master key, <c>&lt;Folders&gt;/host-keys</c> (<c>/etc/dbdatakit/host-keys</c>): only root reaches it, and no container
    /// mounts it (<see cref="HostMasterKey"/>).
    /// </summary>
    public string KeyFolder => Path.Combine(Folders, DbDataKit.Hosting.Startup.HostFolderNames.KeyFolder);

    /// <summary>
    /// The host's suite trust: its certificate (<c>spiffe://&lt;trust domain&gt;/host/&lt;id&gt;</c>), the suite's root and the published policy in <c>suite/</c> of
    /// <see cref="KeyFolder"/>, its key in <c>suite/key.json</c>, wrapped under the master key (<see cref="HostSuiteKeys"/>). A host joins for it with
    /// <c>dbdatakit join</c> when the console runs on another machine, and by itself when the console runs on this one (<see cref="ConsoleMachineJoin"/>).
    /// Design: docs/host-service.md#joining-a-console-on-another-machine
    /// </summary>
    /// <param name="master">The master key a caller already holds, so a sealed one is not opened twice; else the settings'.</param>
    public DbDataKit.Trust.SuiteTrustFolder SuiteTrust(HostMasterKey? master = null) =>
        new(Path.Combine(KeyFolder, DbDataKit.Hosting.Startup.HostFolderNames.SuiteFolder),
            new HostSuiteKeys(KeyFolder, () => master ?? HostMasterKey.For(this, HostSettingsFile.DefaultPath)));

    /// <summary>
    /// The file of the host's links (its policy and renewal with the console it joined), beside its suite certificate: the serving host writes it, and
    /// <c>dbdatakit status</c> prints it.
    /// Design: docs/host-service.md#the-hosts-links
    /// </summary>
    public string LinksPath => Path.Combine(KeyFolder, DbDataKit.Hosting.Startup.HostFolderNames.SuiteFolder, DbDataKit.Monitoring.LinkBook.FileName);

    /// <summary>The folder of an upgrade's way back, <c>&lt;Folders&gt;/rollback</c>: the record and the copies of the host folders. Only root reaches it.</summary>
    public string RollbackFolder => Path.Combine(Folders, RollbackFolderName);

    /// <summary>The name of the way back's folder in <see cref="Folders"/>.</summary>
    public const string RollbackFolderName = DbDataKit.Hosting.Startup.HostFolderNames.RollbackFolder;

    /// <summary>The name of the way back's record in <see cref="RollbackFolder"/> (<c>host-rollback/1</c>).</summary>
    public const string WayBackRecordName = "rollback.json";

    /// <summary>The file of each service's outbound list as the console gave it, <c>&lt;Folders&gt;/egress-lists.json</c> (<see cref="EgressLists"/>). Only root reaches it.</summary>
    public string EgressListsPath => EgressLists.PathIn(Folders);

    /// <summary>
    /// The state database every service of this machine keeps its state in, each with its own login and schemas; null when the file names none, and
    /// each service's own settings file then names its database.
    /// </summary>
    public HostStateDatabase? State { get; init; }

    /// <summary>
    /// The OpenBao image the host runs a zone's node from (<see cref="HostVaultNode"/>) when the trust policy names this machine for one
    /// (<see cref="HostVaultPlace"/>); null when the file names none, and the host then runs no node.
    /// </summary>
    public string? VaultImage { get; init; }

    /// <summary>
    /// The folder of the machine the host keeps a snapshot of its zone's OpenBao cluster in each day (<c>vault.backup_directory</c>,
    /// <see cref="HostVaultSnapshots"/>); null when the file names none, and no snapshots are kept.
    /// </summary>
    public string? VaultBackupDirectory { get; init; }

    /// <summary>
    /// Where the host keeps a sealed copy of the signer's records each day (<see cref="HostSignerCopies"/>); null when the file names none, and
    /// <c>dbdatakit status</c> then warns on the machine that runs the signer.
    /// </summary>
    public HostSignerSettings? Signer { get; init; }

    /// <summary>
    /// Where the host fetches a release's <c>images.json</c> and <c>SHA256SUMS</c> when the console asks for an upgrade to it: the address before
    /// <c>/dbdatakit/v&lt;version&gt;/&lt;file&gt;</c>, an https address or a <c>file://</c> folder (<see cref="HostReleaseSource"/>).
    /// </summary>
    public string Releases { get; init; } = HostReleaseSource.DefaultBase;

    /// <summary>
    /// How the service containers reach the outside: <see cref="HostNetwork.Relay"/>, through their networks as any container does, or
    /// <see cref="HostNetwork.Gateway"/>, only through the egress sidecar, to the names and ports each service's outbound list names (<see cref="EgressLists"/>).
    /// </summary>
    public HostNetwork Network { get; init; } = HostNetwork.Relay;

    /// <summary>The image of the egress sidecar of the gateway network, pinned like the services' images; null when the file names none.</summary>
    public string? Egress { get; init; }

    /// <summary>
    /// How the host keeps its master key in <see cref="KeyFolder"/>: <see cref="HostKeyProtection.File"/>, a file only root reads, or
    /// <see cref="HostKeyProtection.Tpm"/>, sealed to the machine's TPM with systemd-creds (<see cref="HostMasterKey"/>).
    /// </summary>
    public HostKeyProtection MasterKey { get; init; } = HostKeyProtection.File;

    /// <summary>
    /// Further commits this machine trusts a release of (<c>trusted_release_commits</c>, full commit ids in lower case): a release the suite's
    /// release workflow signed at one of them is accepted from any ref of the repository, such as a snapshot of a feature branch on a test machine.
    /// Empty by default: the host then trusts the workflow on <c>main</c> and on the host's version tags alone.
    /// Design: docs/host-service.md#signed-releases
    /// </summary>
    public IReadOnlyList<string> TrustedReleaseCommits { get; init; } = [];

    /// <summary>
    /// The names the Windows front answers on, each with its certificate from the machine's store (the section <c>front:</c>); empty when the file
    /// names none, as on Linux, where the platform publishes the services' ports on the machine's addresses itself.
    /// Design: docs/host-service.md#the-windows-front
    /// </summary>
    public IReadOnlyList<HostFrontName> Front { get; init; } = [];

    /// <summary>
    /// The keeper's channel the host serves itself when it runs from its own image in the VM keeper's VM (the section <c>channel:</c>); null on any
    /// other machine, and for a host the systemd unit runs, whose channel is a unit of its own.
    /// Design: docs/host-service.md#the-keepers-channel-in-the-hosts-container
    /// </summary>
    public HostChannel? Channel { get; init; }
}

/// <summary>
/// The keeper's channel as the host's container serves it in the VM: on vsock (under QEMU), or on TCP from the keeper's address alone (under
/// Hyper-V). The channel's key is in <see cref="KeeperFolder"/>, which the keeper's Ignition configuration writes.
/// Design: docs/host-service.md#the-keepers-channel-in-the-hosts-container
/// </summary>
/// <param name="From">The keeper's address on its network, the one address a TCP channel takes connections from; null for vsock.</param>
public sealed record HostChannel(System.Net.IPAddress? From)
{
    /// <summary>The folder of the keeper's files in its VM: the channel's key among them. The host's container mounts it read-only.</summary>
    public const string KeeperFolder = "/etc/dbdatakit-vm";

    /// <summary>The word of <c>channel.listen</c> for vsock.</summary>
    public const string Vsock = "vsock";

    /// <summary>The word of <c>channel.listen</c> for TCP, which names <c>channel.from</c>.</summary>
    public const string Tcp = "tcp";

    /// <summary>Whether the channel is on vsock.</summary>
    public bool OnVsock => From is null;
}

/// <summary>
/// A name the Windows front answers on and the certificate it serves for that name, from the machine's certificate store (<c>LocalMachine\My</c>).
/// Design: docs/host-service.md#the-windows-front
/// </summary>
/// <param name="Name">The DNS name clients use, such as <c>suite.example.com</c>.</param>
/// <param name="Certificate">
/// The certificate: its thumbprint (40 hex digits), or its subject (<c>CN=suite.example.com</c>), in which case the newest certificate of that subject
/// that is valid now and has its private key is served, so a certificate the machine renews (AD CS autoenrollment) is picked up.
/// </param>
public sealed record HostFrontName(string Name, string Certificate);

/// <summary>
/// The console on another machine that this machine's services join: the address of its listener for peers, the fingerprint of the suite's root,
/// which the console's certificate there must chain to on every call, and the name or address the console calls this machine's services at.
/// Design: docs/host-service.md#joining-a-console-on-another-machine
/// </summary>
/// <param name="Address">The https address of the console's listener for peers, such as <c>https://console.example.com:7802</c>.</param>
/// <param name="SuiteRoot">The SHA-256 of the suite's root certificate, 64 hex digits in lower case.</param>
/// <param name="Machine">This machine's name or address as the console reaches it, such as <c>runner-1.example.com</c>.</param>
public sealed record HostConsole(Uri Address, string SuiteRoot, string Machine)
{
    /// <summary>
    /// The address the console calls <paramref name="service"/> back at: this machine at the port of the service's management listener, which the
    /// host publishes (<see cref="HostedService.ManagementPort"/>).
    /// </summary>
    public string AddressOf(SuiteService service) =>
        new UriBuilder(Uri.UriSchemeHttps, Machine, HostedService.ManagementPort(service)).Uri.GetLeftPart(UriPartial.Authority);
}

/// <summary>
/// How the host keeps its master key, the setting <c>master_key</c> of the host's settings file.
/// Design: docs/host-service.md#the-master-key-sealed-to-the-tpm
/// </summary>
public enum HostKeyProtection
{
    /// <summary><c>file</c>: a file only root can read, in a folder only root can open (on Windows, under DPAPI for the machine).</summary>
    File,

    /// <summary><c>tpm</c>: sealed to the machine's TPM 2.0 with systemd-creds, so a copy of the disk alone does not open it. Linux only.</summary>
    Tpm,
}

/// <summary>The words of the setting <c>master_key</c>.</summary>
public static class HostKeyProtections
{
    public const string File = "file";
    public const string Tpm = "tpm";

    /// <summary>The protection the word names, or null.</summary>
    public static HostKeyProtection? Find(string word) => word switch { File => HostKeyProtection.File, Tpm => HostKeyProtection.Tpm, _ => null };
}

/// <summary>
/// How the service containers reach the outside, the setting <c>network</c> of the host's settings file.
/// Design: docs/host-service.md#the-gateway-network
/// </summary>
public enum HostNetwork
{
    /// <summary><c>relay</c>: each service's networks reach the outside as any container's do.</summary>
    Relay,

    /// <summary><c>gateway</c>: each service's only way out is the egress sidecar, to the names and ports on its list.</summary>
    Gateway,
}

/// <summary>The words of the setting <c>network</c>.</summary>
public static class HostNetworks
{
    public const string Relay = "relay";
    public const string Gateway = "gateway";

    /// <summary>The setting's word for <paramref name="network"/>.</summary>
    public static string NameOf(HostNetwork network) => network == HostNetwork.Gateway ? Gateway : Relay;

    /// <summary>The network the word names, or null.</summary>
    public static HostNetwork? Find(string word) => word switch { Relay => HostNetwork.Relay, Gateway => HostNetwork.Gateway, _ => null };
}

/// <summary>
/// The state database the host's settings name: the engine and the connection to the server and the database, with no login and no password. Each
/// service asks the host for it through its endpoint at its first start, adds its own login (<c>dbdatakit_&lt;service&gt;[_&lt;group&gt;]</c>) and the
/// reference to its password in its own secret store, and writes its <c>state:</c> section.
/// Design: docs/host-service.md#the-state-database
/// </summary>
/// <param name="Engine"><c>postgres</c> or <c>sqlserver</c>.</param>
/// <param name="Connection">The server and the database, such as <c>Host=db.example.com;Port=5432;Database=dbdatakit</c>.</param>
public sealed record HostStateDatabase(string Engine, string Connection)
{
    /// <summary>
    /// The image of the state database's container when the host starts it itself (<see cref="HostStateServer"/>), pinned like the services'
    /// images; null for an external server, whose logins the administrator makes. With an image the connection is the container's,
    /// <see cref="ContainerConnection"/>.
    /// </summary>
    public string? Image { get; init; }

    /// <summary>The name the services reach the state container at, on the network each of them shares with it.</summary>
    public const string ContainerHost = "state";

    /// <summary>The database the host makes in its state container, where every service keeps its schemas.</summary>
    public const string ContainerDatabase = "dbdatakit";

    /// <summary>The connection to the state container the services are given: its host name on their networks, and the host's database.</summary>
    public const string ContainerConnection = $"Host={ContainerHost};Port=5432;Database={ContainerDatabase}";
}

/// <summary>One service this machine runs, as the settings file names it.</summary>
/// <param name="Service">The service, from the suite's table.</param>
/// <param name="Image">Its image, pinned: <c>&lt;name&gt;@sha256:&lt;digest&gt;</c>, or <c>sha256:&lt;id&gt;</c> for an image built on this machine.</param>
/// <param name="Publish">The ports of the container the machine's addresses publish, each at the same number.</param>
public sealed record HostedService(SuiteService Service, string Image, IReadOnlyList<int> Publish)
{
    /// <summary>
    /// The group of a Runner, its setting <c>group</c> (<see cref="ServerGroup.Default"/> without it), which the host writes into the Runner's
    /// <c>server.yaml</c> before it starts it; null for a service that is not one of a group.
    /// </summary>
    public string? Group { get; init; }

    /// <summary>The service's name in the settings file, its host folder and its container: <c>console</c>, <c>gateway</c>, <c>runner</c>, <c>workspace</c>.</summary>
    public string Name => NameOf(Service);

    /// <summary>The short name of a service of the suite: its program without <c>dbdatakit-</c>.</summary>
    public static string NameOf(SuiteService service) => service.ShortName;

    /// <summary>
    /// The port of the listener the console calls <paramref name="service"/> at, as its image sets it: the Gateway's management API (7822), the
    /// Runner's (7840) and the Workspace's (7860) only listener, the console's own (7800).
    /// </summary>
    public static int ManagementPort(SuiteService service) =>
        service == SuiteServices.Gateway ? SuiteServices.GatewayPorts.Start + 2 : SuiteServices.PortsOf(service).Start;

    /// <summary>The service whose short name is <paramref name="name"/>, or null.</summary>
    public static SuiteService? Find(string name) => SuiteServices.All.FirstOrDefault(s => NameOf(s) == name);
}

/// <summary>
/// The pairs of services that call each other (docs/architecture.md, "Who calls whom"): only these share a container network. The console calls the
/// three others; a Gateway group and a Runner group call each other. The Workspace calls none of our services but the console's join.
/// </summary>
public static class ServicePairs
{
    public static IReadOnlyList<(SuiteService A, SuiteService B)> All { get; } =
    [
        (SuiteServices.Console, SuiteServices.Gateway),
        (SuiteServices.Console, SuiteServices.Runner),
        (SuiteServices.Console, SuiteServices.Workspace),
        (SuiteServices.Gateway, SuiteServices.Runner),
    ];

    /// <summary>
    /// The networks <paramref name="service"/> joins among <paramref name="running"/>: one per pair whose two services both run, named
    /// <c>&lt;prefix&gt;-&lt;a&gt;-&lt;b&gt;</c>. A service with no partner on the machine gets a network of its own, so it still reaches the outside.
    /// </summary>
    public static IReadOnlyList<string> NetworksOf(string prefix, SuiteService service, IReadOnlyCollection<SuiteService> running)
    {
        var networks = All
            .Where(p => (p.A == service || p.B == service) && running.Contains(p.A) && running.Contains(p.B))
            .Select(p => $"{prefix}-{HostedService.NameOf(p.A)}-{HostedService.NameOf(p.B)}")
            .ToList();
        return networks.Count > 0 ? networks : [$"{prefix}-{HostedService.NameOf(service)}"];
    }
}

/// <summary>The <c>signer</c> section of the host's settings.</summary>
/// <param name="BackupDirectory">The absolute folder of the machine the host writes <c>signer-records-&lt;date&gt;.sealed</c> to each day; null when the
/// section names none.</param>
/// <param name="TrustDomain">The suite's trust domain (<c>suite.example.com</c>), which the signer writes into the root it makes at its first start;
/// null for one the signer makes. A signer that holds its keys keeps the trust domain of its root, whatever this says.</param>
public sealed record HostSignerSettings(string? BackupDirectory, string? TrustDomain = null);
