using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host;

/// <summary>
/// The container platform the host starts the services on. The host decides what runs (which services, their images, folders, volumes and networks)
/// and when (start, restart, adopt); the platform turns a <see cref="ServiceContainerSpec"/> into a container with the host's fixed options. Every
/// call the host makes to start or look at a service container goes through this interface, so another way of starting them (wslc on Windows, or
/// pods through the Kubernetes API) is a second implementation of it. On Linux it is Docker's API (<see cref="DockerServiceContainers"/>, Docker or
/// rootful Podman).
/// Design: docs/host-service.md#the-service-containers
/// </summary>
public interface IServiceContainers
{
    /// <summary>The platform's name in the host's messages, such as its socket.</summary>
    string Name { get; }

    /// <summary>The image as the platform holds it, or null when it is not on the machine.</summary>
    Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel);

    /// <summary>Pulls an image into the platform's storage.</summary>
    Task PullAsync(string image, CancellationToken cancel);

    /// <summary>The containers, running or not, that carry the host's label with the value <paramref name="host"/>.</summary>
    Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel);

    /// <summary>The container named <paramref name="name"/>, whoever started it, or null.</summary>
    Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel);

    /// <summary>
    /// Creates the service's container, not started yet, with the host's fixed options and the networks and volume the spec names (made when missing),
    /// and returns its id.
    /// </summary>
    Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel);

    Task StartAsync(string id, CancellationToken cancel);

    /// <summary>Stops the container, giving its process <paramref name="seconds"/> to end after SIGTERM.</summary>
    Task StopAsync(string id, int seconds, CancellationToken cancel);

    /// <summary>Removes the container, stopping it first if it still runs. Its volume is kept.</summary>
    Task RemoveAsync(string id, CancellationToken cancel);

    /// <summary>
    /// Runs <paramref name="command"/> in the running container as the container's own account, with nothing on its standard input, and returns its
    /// exit code and output. The host runs only the service's own program this way, such as the console's <c>setup invite</c>.
    /// </summary>
    Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel);

    /// <summary>
    /// Runs <paramref name="command"/> in the running container as the container's own account, with <paramref name="input"/> on its standard input,
    /// and returns its exit code and output. The host gives a secret to a command only this way, never in its arguments, a variable or a file: a
    /// service's <c>secret set</c>, which reads a value piped in, or the SQL that sets a login's password in the state container.
    /// </summary>
    Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel);

    /// <summary>
    /// Creates the state database's container, not started yet, with the host's fixed options for it and the networks and volume the spec names (made
    /// when missing), and returns its id.
    /// </summary>
    Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel);

    /// <summary>Creates the vault node's container (<see cref="HostVaultNode"/>), and its volume when it is missing; does not start it.</summary>
    Task<string> CreateAsync(VaultNodeContainerSpec spec, CancellationToken cancel) =>
        throw new NotSupportedException($"The container platform {Name} does not start a vault node.");
}

/// <summary>
/// The output a container platform keeps of each container, which the host gives a service of its own container only (the host API's call
/// <c>logs</c>). A platform that keeps none does not implement it.
/// Design: docs/host-service.md#what-each-container-may-ask
/// </summary>
public interface IContainerLogs
{
    /// <summary>The last <paramref name="lines"/> lines of the container's output, both streams in the order it wrote them; null when the container is gone.</summary>
    Task<string?> TailAsync(string id, int lines, CancellationToken cancel);

    /// <summary>
    /// The container's output line by line, each with the time the platform took it: the lines from <paramref name="since"/> on (all when null),
    /// and with <paramref name="follow"/> each new line as the container writes it, until the container ends or <paramref name="cancel"/>.
    /// </summary>
    IAsyncEnumerable<ContainerLogLine> ReadAsync(string id, DateTimeOffset? since, bool follow, CancellationToken cancel);
}

/// <summary>One line of a container's output: when the platform took it, whether the container wrote it to its standard error, and its text.</summary>
public sealed record ContainerLogLine(DateTimeOffset Time, string Timestamp, bool Error, string Text);

/// <summary>
/// The networks and the egress sidecar of the gateway network (<c>network: gateway</c>), on a platform that can carry them: each service's own
/// network routes to a gateway address no machine interface holds, which the sidecar takes, and every other network of a service has no route out.
/// A platform that cannot carry them does not implement it, and the host then refuses the gateway network.
/// Design: docs/host-service.md#the-gateway-network
/// </summary>
public interface IContainerNetworks
{
    /// <summary>Why this platform cannot carry the gateway network (its kind or its version), or null when it can.</summary>
    Task<string?> GatewayProblemAsync(CancellationToken cancel);

    /// <summary>
    /// Makes the network when it is missing and returns its addresses. A network of that name that is there with another kind is not changed: the
    /// call fails naming it, since containers of another host may be on it.
    /// </summary>
    Task<NetworkAddress> EnsureNetworkAsync(ContainerNetworkSpec spec, CancellationToken cancel);

    /// <summary>Creates the egress sidecar's container, not started yet, on networks <see cref="EnsureNetworkAsync"/> made, and returns its id.</summary>
    Task<string> CreateAsync(EgressContainerSpec spec, CancellationToken cancel);
}

/// <summary>What a network of the gateway network is for.</summary>
public enum ContainerNetworkKind
{
    /// <summary>Between services, or a service and the state container: no route out, and no address of the machine on it.</summary>
    Internal,

    /// <summary>A service's own network: its default route goes to the network's gateway address, which the sidecar takes and no machine interface holds.</summary>
    Egress,

    /// <summary>The sidecar's way to the machine and beyond, with the machine's address as its gateway; the sidecar's own firewall guards it.</summary>
    Outside,
}

/// <summary>A network the host asks for: its name, its kind and the host's prefix, the value of its label.</summary>
public sealed record ContainerNetworkSpec(string Name, ContainerNetworkKind Kind, string Host)
{
    /// <summary>
    /// The names the containers on the network answer at, in a fixed order: the two services of a network between them, the state container and
    /// its service, the sidecar (<c>egress</c>) and the service of a service's own network. A platform whose networks have no DNS server for
    /// them (Podman) gives each its address by this order and tells the others the name.
    /// Design: docs/host-service.md#the-gateway-network-on-podman
    /// </summary>
    public IReadOnlyList<string> Members { get; init; } = [];
}

/// <summary>A network's addresses: its range (<c>172.25.0.0/16</c>) and its gateway address (<c>172.25.0.1</c>), empty for an internal network.</summary>
public sealed record NetworkAddress(string Subnet, string Gateway)
{
    /// <summary>The gateway address with the range's length, as the sidecar takes it on its interface: <c>172.25.0.1/16</c>.</summary>
    public string GatewayWithBits => $"{Gateway}/{Subnet[(Subnet.IndexOf('/', StringComparison.Ordinal) + 1)..]}";
}

/// <summary>An image on the machine.</summary>
/// <param name="Id">The platform's id of the image.</param>
/// <param name="User">The image's <c>USER</c>, as it wrote it (<c>10103:10103</c>), or empty.</param>
public sealed record ServiceImage(string Id, string User)
{
    /// <summary>The folders the image declares as volumes (<c>VOLUME</c>), such as a database image's data folder.</summary>
    public IReadOnlyList<string> Volumes { get; init; } = [];

    /// <summary>The names by digest the platform knows the image by (<c>ghcr.io/example/dbdatakit-runner@sha256:...</c>); empty for an image built here.</summary>
    public IReadOnlyList<string> RepoDigests { get; init; } = [];

    /// <summary>The environment the image sets (<c>ENV</c>), by name: a PostgreSQL image's <c>PG_MAJOR</c> among them.</summary>
    public IReadOnlyDictionary<string, string> Env { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>What the platform says of one container.</summary>
/// <param name="Id">The platform's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Labels">Its labels: the host's mark that it started it, the service and the fingerprint of the spec.</param>
/// <param name="State">Whether it runs.</param>
/// <param name="Health">The result of the image's health check: <c>healthy</c>, <c>unhealthy</c>, <c>starting</c>; null when the image has none.</param>
/// <param name="ExitCode">Its process's exit code when it has stopped.</param>
public sealed record ServiceContainer(string Id, string Name, IReadOnlyDictionary<string, string> Labels, ServiceContainerState State, string? Health, int ExitCode)
{
    /// <summary>The platform's id of the image it was made from, when the platform says.</summary>
    public string? ImageId { get; init; }

    /// <summary>How many times the platform's restart policy started it again.</summary>
    public int RestartCount { get; init; }

    /// <summary>The service the host started it for, or null when the host did not start it.</summary>
    public string? Service => Labels.GetValueOrDefault(ServiceContainerSpec.ServiceLabel);

    /// <summary>The fingerprint of the spec it was created from.</summary>
    public string? Fingerprint => Labels.GetValueOrDefault(ServiceContainerSpec.FingerprintLabel);

    /// <summary>The host it belongs to (its prefix), or null.</summary>
    public string? Host => Labels.GetValueOrDefault(ServiceContainerSpec.HostLabel);
}

/// <summary>Whether a container runs.</summary>
public enum ServiceContainerState
{
    /// <summary>Made and never started.</summary>
    Created,
    Running,
    /// <summary>Its process ended, or it was stopped.</summary>
    Exited,
    /// <summary>Paused, restarting, being removed, or a state the host does not know.</summary>
    Other,
}

/// <summary>
/// One service's container as the host asks for it. The options that are not here are fixed by the platform's implementation and the same for every
/// service: every capability dropped, a read-only root with an in-memory <c>/tmp</c>, <c>no-new-privileges</c>, no platform socket, no other mount.
/// </summary>
/// <param name="Service">The service's short name (<c>runner</c>).</param>
/// <param name="Name">The container's name (<c>dbdatakit-runner</c>).</param>
/// <param name="Image">The pinned image.</param>
/// <param name="User">The account the container runs as, the image's own <c>USER</c> (<c>10103:10103</c>).</param>
/// <param name="HostFolder">The service's host folder, mounted read-write at <c>/data</c>.</param>
/// <param name="Volume">The service's own volume, mounted at <c>/volume</c>; null for a container with no volume (the signer, which keeps everything in its host folder).</param>
/// <param name="Networks">The networks it joins; on each, the other services reach it by its short name.</param>
/// <param name="Publish">The ports of the container published on the machine's addresses at the same number.</param>
/// <param name="Host">The host's prefix, the value of its label.</param>
public sealed record ServiceContainerSpec(
    string Service, string Name, string Image, string User, string HostFolder, string? Volume, IReadOnlyList<string> Networks, IReadOnlyList<int> Publish, string Host)
{
    /// <summary>The label that marks a container, volume or network the host made; its value is the host's prefix.</summary>
    public const string HostLabel = "dbdatakit.host";

    /// <summary>The label that names the service a container runs.</summary>
    public const string ServiceLabel = "dbdatakit.host.service";

    /// <summary>The label that holds the fingerprint of the spec a container was made from.</summary>
    public const string FingerprintLabel = "dbdatakit.host.spec";

    /// <summary>Where the host folder is mounted in the container.</summary>
    public const string DataPath = "/data";

    /// <summary>
    /// The bind of a service's host folder at <see cref="DataPath"/>: read-write, and with <c>Z</c>, which on a machine that enforces SELinux labels the
    /// folder for that one container, so the service can write it and no other container can; the platform ignores it where SELinux is off.
    /// Design: docs/host-service.md#selinux
    /// </summary>
    public static string HostFolderBind(string hostFolder) => $"{hostFolder}:{DataPath}:rw,Z";

    /// <summary>Where the service's volume is mounted in the container.</summary>
    public const string VolumePath = "/volume";

    /// <summary>
    /// The host's relay folder, mounted read-only at <see cref="HostEndpoints.RelayMount"/>, when the host serves the container an endpoint
    /// (<see cref="HostEndpoints"/>); the container is then told the endpoint in <c>DBDATAKIT_HOST_ENDPOINT</c>. Null for a container with no endpoint.
    /// </summary>
    public string? RelayFolder { get; init; }

    /// <summary>
    /// The program the container runs in place of its image's own, or null for the image's. The host gives one to a short-lived container that runs
    /// nothing of the service and in which the host runs one of the service's commands, and to the signer, which runs the host's own image.
    /// </summary>
    public IReadOnlyList<string>? Entrypoint { get; init; }

    /// <summary>
    /// The DNS servers the container asks for names that are not containers of its networks, or null for the platform's. With the gateway network
    /// it is the egress sidecar's address on the service's own network, so the service resolves only the names on its list.
    /// </summary>
    public IReadOnlyList<string>? Dns { get; init; }

    /// <summary>
    /// The service's part of the suite's backup set on the machine (<c>&lt;folders&gt;/backups/&lt;service&gt;</c>), mounted read-write at
    /// <see cref="DbDataKit.Hosting.Startup.BackupSetNames.ContainerFolder"/>; the container is told it in
    /// <see cref="DbDataKit.Hosting.Startup.BackupSetNames.FolderVariable"/>. Null for a container that writes no snapshot.
    /// Design: docs/backup-and-recovery.md#the-backup-set
    /// </summary>
    public string? BackupFolder { get; init; }

    /// <summary>The bind of <see cref="BackupFolder"/>, labelled for this one container like the host folder.</summary>
    public static string BackupFolderBind(string folder) => $"{folder}:{DbDataKit.Hosting.Startup.BackupSetNames.ContainerFolder}:rw,Z";

    /// <summary>
    /// The name of the machine the container runs on, which it is told in <see cref="ServicePaths.MachineVariable"/>: the host's own
    /// (<see cref="ServicePaths.ThisMachine"/>), since the host's container has the machine's host name.
    /// </summary>
    public string Machine { get; init; } = ServicePaths.ThisMachine;

    /// <summary>
    /// A hash of everything the spec asks for. A running container whose label holds the same fingerprint is what the settings ask for, and the host
    /// adopts it; another fingerprint (a new image digest, another port) makes the host replace the container.
    /// </summary>
    public string Fingerprint
    {
        get
        {
            // the binds with their options, so a container made with other mount options is replaced
            object[] parts = RelayFolder is null
                ? [Service, Name, Image, User, HostFolderBind(HostFolder), Volume ?? "", Networks, Publish, Host]
                : [Service, Name, Image, User, HostFolderBind(HostFolder), Volume ?? "", Networks, Publish, Host, HostEndpoints.RelayBind(RelayFolder)];
            parts = [.. parts, "machine", Machine];
            if (Entrypoint is not null) parts = [.. parts, Entrypoint];
            if (Dns is not null) parts = [.. parts, "dns", Dns];
            if (BackupFolder is not null) parts = [.. parts, "backup", BackupFolderBind(BackupFolder)];
            var text = JsonSerializer.Serialize(parts);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
        }
    }

    /// <summary>The labels the container carries.</summary>
    public IReadOnlyDictionary<string, string> Labels => new Dictionary<string, string>
    {
        [HostLabel] = Host,
        [ServiceLabel] = Service,
        [FingerprintLabel] = Fingerprint,
    };
}
