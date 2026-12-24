using System.Globalization;
using System.Text.Json.Nodes;
using DbDataKit.Sandbox;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Host;

/// <summary>
/// Docker's API (Docker or rootful Podman) as the platform of the service containers. Every option of a container is the host's own: the spec gives
/// the image, the account, the host folder, the volume, the networks and the ports, and this class adds the options that are the same for every service.
/// Design: docs/host-service.md#the-service-containers
/// </summary>
public sealed class DockerServiceContainers(DockerApi api) : IServiceContainers, IContainerLogs, IContainerNetworks, IHostContainers
{
    /// <summary>The most bytes of a container's output <see cref="TailAsync"/> keeps, from its end.</summary>
    public const int MaxLogBytes = 256 * 1024;

    /// <summary>The size of the in-memory <c>/tmp</c> each service container gets, in megabytes; the rest of its root cannot be written.</summary>
    public const int TmpMb = 256;

    /// <summary>The Docker API client.</summary>
    public DockerApi Api => api;

    public string Name => api.SocketPath;

    public async Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel)
    {
        var found = await api.InspectImageAsync(image, cancel);
        if (found is null) return null;
        return new ServiceImage(found["Id"]!.GetValue<string>(), found["Config"]?["User"]?.GetValue<string>() ?? "")
        {
            Volumes = found["Config"]?["Volumes"] is JsonObject volumes ? [.. volumes.Select(v => v.Key)] : [],
            RepoDigests = found["RepoDigests"] is JsonArray digests ? [.. digests.Select(d => d!.GetValue<string>())] : [],
            Env = found["Config"]?["Env"] is JsonArray env
                ? env.Select(e => e!.GetValue<string>().Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last()[1], StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal),
        };
    }

    /// <summary>Asked before each pull, and throws to refuse it: the host service checks that a release it holds attests the image
    /// (<see cref="HostAttestedImages"/>).</summary>
    public Func<string, CancellationToken, Task>? BeforePull { get; init; }

    public async Task PullAsync(string image, CancellationToken cancel)
    {
        if (BeforePull is not null) await BeforePull(image, cancel);
        await api.PullAsync(image, cancel);
    }

    public async Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel)
    {
        var list = await api.ListContainersAsync($"{ServiceContainerSpec.HostLabel}={host}", cancel);
        var containers = new List<ServiceContainer>();
        // the list's states can lag; each container is read on its own for its state and health
        foreach (var item in list)
            if (await FindAsync(item!["Id"]!.GetValue<string>(), cancel) is { } container) containers.Add(container);
        return containers;
    }

    public async Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) =>
        await api.TryInspectAsync(name, cancel) is { } inspected ? Read(inspected) : null;

    public async Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel)
    {
        var owned = new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = spec.Host };
        foreach (var network in spec.Networks) await api.EnsureNetworkAsync(network, owned, cancel);
        if (spec.Volume is { } volume) await api.EnsureVolumeAsync(volume, owned, cancel);
        return await api.CreateAsync(Body(spec), cancel, spec.Name);
    }

    public Task StartAsync(string id, CancellationToken cancel) => api.StartAsync(id, cancel);

    public Task<string?> TailAsync(string id, int lines, CancellationToken cancel) => api.TailAsync(id, lines, MaxLogBytes, cancel);

    public async IAsyncEnumerable<ContainerLogLine> ReadAsync(string id, DateTimeOffset? since, bool follow, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
    {
        await foreach (var (error, line) in api.LogLinesAsync(id, since, follow, cancel))
        {
            // with timestamps each line starts with the time the platform took it, in RFC 3339 with nanoseconds, and a space
            var space = line.IndexOf(' ', StringComparison.Ordinal);
            var stamp = space > 0 ? line[..space] : line;
            if (!DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)) continue;
            yield return new ContainerLogLine(time, stamp, error, space > 0 ? line[(space + 1)..] : "");
        }
    }

    public async Task<string> CreateAsync(HostContainerSpec spec, CancellationToken cancel) =>
        await api.CreateAsync(spec.Body(await IsPodmanAsync(cancel) ? HostContainerSpec.PodmanRestartPolicy : HostContainerSpec.DockerRestartPolicy), cancel, spec.Name);

    public async Task<IReadOnlyList<ServiceContainer>> HostsAsync(string prefix, CancellationToken cancel)
    {
        var containers = new List<ServiceContainer>();
        foreach (var item in await api.ListContainersAsync($"{HostContainerSpec.SelfLabel}={prefix}", cancel))
            if (await FindAsync(item!["Id"]!.GetValue<string>(), cancel) is { } container) containers.Add(container);
        return containers;
    }

    public async Task<string> DescribeAsync(CancellationToken cancel)
    {
        var version = await api.VersionAsync(cancel);
        var podman = version["Components"] is JsonArray components && components.Any(c => c?["Name"]?.GetValue<string>() == "Podman Engine");
        return $"{(podman ? "Podman" : "Docker")} {version["Version"]?.GetValue<string>() ?? "of an unknown version"} (API {version["ApiVersion"]?.GetValue<string>() ?? "?"}) on {api.SocketPath}";
    }

    private bool? podman;

    // whether the platform is Podman, read once from its version: its restart policies differ from Docker's at the machine's start
    private async Task<bool> IsPodmanAsync(CancellationToken cancel)
    {
        if (podman is { } known) return known;
        var version = await api.VersionAsync(cancel);
        podman = version["Components"] is JsonArray components && components.Any(c => c?["Name"]?.GetValue<string>() == "Podman Engine");
        return podman.Value;
    }

    public Task StopAsync(string id, int seconds, CancellationToken cancel) => api.StopAsync(id, seconds, cancel);

    public Task RemoveAsync(string id, CancellationToken cancel) => api.RemoveAsync(id, cancel);

    public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) =>
        api.ExecAsync(id, [.. command], cancel);

    public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel) =>
        api.ExecAsync(id, [.. command], input, null, cancel);

    public async Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel)
    {
        var owned = new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = spec.Host };
        foreach (var network in spec.Networks) await api.EnsureNetworkAsync(network, owned, cancel);
        await api.EnsureVolumeAsync(spec.Volume, owned, cancel);
        return await api.CreateAsync(StateBody(spec), cancel, spec.Name);
    }

    public async Task<string> CreateAsync(VaultNodeContainerSpec spec, CancellationToken cancel)
    {
        await api.EnsureVolumeAsync(spec.Volume, new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = spec.Host }, cancel);
        return await api.CreateAsync(VaultBody(spec), cancel, spec.Name);
    }

    /// <summary>
    /// The oldest Docker Engine API that carries the gateway network: Docker 28 added the interface name of a container on a network
    /// (<c>com.docker.network.endpoint.ifname</c>) and the gateway mode of a bridge network (<c>com.docker.network.bridge.gateway_mode_ipv4</c>).
    /// </summary>
    public static readonly Version GatewayApiVersion = new(1, 48);

    // the options of Docker's bridge driver that make each kind of network of the gateway network (docs/host-service.md, "The gateway network")
    private const string InhibitOption = "com.docker.network.bridge.inhibit_ipv4";
    private const string GatewayModeOption = "com.docker.network.bridge.gateway_mode_ipv4";
    private const string Unprotected = "nat-unprotected";
    private const string InterfaceOption = "com.docker.network.endpoint.ifname";

    public async Task<string?> GatewayProblemAsync(CancellationToken cancel)
    {
        var version = await api.VersionAsync(cancel);
        if (version["Components"] is JsonArray components && components.Any(c => c?["Name"]?.GetValue<string>() == "Podman Engine"))
            return $"the container platform on {api.SocketPath} is Podman, and the gateway network is built on options of Docker's bridge networks that Podman does not have";
        var said = version["ApiVersion"]?.GetValue<string>() ?? "";
        if (!System.Version.TryParse(said, out var apiVersion) || apiVersion < GatewayApiVersion)
            return $"the gateway network needs Docker 28 or later, and the Docker on {api.SocketPath} is {version["Version"]?.GetValue<string>() ?? "of an unknown version"} (API {said})";
        return null;
    }

    public async Task<NetworkAddress> EnsureNetworkAsync(ContainerNetworkSpec spec, CancellationToken cancel)
    {
        var found = await api.InspectNetworkAsync(spec.Name, cancel);
        if (found is null)
        {
            var options = new JsonObject();
            if (spec.Kind == ContainerNetworkKind.Egress) options[InhibitOption] = "true";
            if (spec.Kind == ContainerNetworkKind.Outside) options[GatewayModeOption] = Unprotected;
            await api.CreateNetworkAsync(new JsonObject
            {
                ["Name"] = spec.Name,
                ["Driver"] = "bridge",
                ["Internal"] = spec.Kind == ContainerNetworkKind.Internal,
                ["Options"] = options,
                ["Labels"] = new JsonObject { [ServiceContainerSpec.HostLabel] = spec.Host },
            }, cancel);
            found = await api.InspectNetworkAsync(spec.Name, cancel)
                ?? throw new InvalidOperationException($"The network {spec.Name} is not on {api.SocketPath} after the host made it.");
        }
        // a network made as another kind would route where this one must not: the host never takes it, and says which setting differs
        var option = found["Options"]?.AsObject();
        var isInternal = found["Internal"]?.GetValue<bool>() == true;
        var wrong = spec.Kind switch
        {
            ContainerNetworkKind.Internal when !isInternal => "it routes out",
            ContainerNetworkKind.Egress when isInternal || option?[InhibitOption]?.GetValue<string>() != "true" => $"it is not a bridge with {InhibitOption}=true",
            ContainerNetworkKind.Outside when isInternal || option?[GatewayModeOption]?.GetValue<string>() != Unprotected => $"it is not a bridge with {GatewayModeOption}={Unprotected}",
            _ => null,
        };
        if (wrong is not null)
            throw new InvalidOperationException($"The network {spec.Name} on {api.SocketPath} is not the {spec.Kind.ToString().ToLowerInvariant()} network the host makes: {wrong}. " +
                $"Remove it (docker network rm {spec.Name}) once no container is on it, and start the host service again.");
        var ipam = found["IPAM"]?["Config"] is JsonArray config ? config.FirstOrDefault() : null;
        return new NetworkAddress(ipam?["Subnet"]?.GetValue<string>() ?? "", ipam?["Gateway"]?.GetValue<string>() ?? "");
    }

    public Task<string> CreateAsync(EgressContainerSpec spec, CancellationToken cancel) => api.CreateAsync(EgressBody(spec), cancel, spec.Name);

    /// <summary>
    /// The body of <c>POST /containers/create</c> for the egress sidecar: the image as root with NET_ADMIN as its one capability, which it needs for
    /// its routes, its addresses and its firewall; forwarding on and ports below 1024 open to it in its own network namespace (port 53 for its DNS
    /// servers), which the platform sets, since the sidecar's root file system and <c>/proc/sys</c> are read-only; a small init that ends its DNS
    /// servers with it; the outside network and each service's own network under fixed interface names, each service's with a fixed hardware
    /// address; and the ports the services publish.
    /// </summary>
    internal static JsonObject EgressBody(EgressContainerSpec spec)
    {
        var exposed = new JsonObject();
        var bindings = new JsonObject();
        foreach (var port in spec.Publish)
        {
            var key = port.ToString(CultureInfo.InvariantCulture) + "/tcp";
            exposed[key] = new JsonObject();
            bindings[key] = new JsonArray(new JsonObject { ["HostIp"] = "", ["HostPort"] = port.ToString(CultureInfo.InvariantCulture) });
        }
        var endpoints = new JsonObject
        {
            [spec.Outside] = new JsonObject { ["DriverOpts"] = new JsonObject { [InterfaceOption] = GatewayNetwork.OutsideInterface } },
        };
        foreach (var attachment in spec.Services)
            endpoints[attachment.Network] = new JsonObject
            {
                ["DriverOpts"] = new JsonObject { [InterfaceOption] = attachment.Interface },
                ["MacAddress"] = attachment.MacAddress,
            };
        return new JsonObject
        {
            ["Image"] = spec.Image,
            ["User"] = "0:0",
            ["Labels"] = new JsonObject(spec.Labels.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)l.Value))),
            ["Env"] = new JsonArray(),
            ["ExposedPorts"] = exposed,
            ["HostConfig"] = new JsonObject
            {
                ["ReadonlyRootfs"] = true,
                ["Tmpfs"] = new JsonObject
                {
                    ["/tmp"] = "rw,nosuid,nodev,size=16m,mode=1777",
                    ["/run"] = "rw,nosuid,nodev,size=16m,mode=0755",
                },
                ["Privileged"] = false,
                ["CapDrop"] = new JsonArray("ALL"),
                ["CapAdd"] = new JsonArray("NET_ADMIN"),
                ["SecurityOpt"] = new JsonArray("no-new-privileges"),
                ["IpcMode"] = "private",
                ["Init"] = true,
                ["Sysctls"] = new JsonObject
                {
                    ["net.ipv4.ip_forward"] = "1",
                    ["net.ipv4.ip_unprivileged_port_start"] = "0",
                },
                ["PortBindings"] = bindings,
                ["NetworkMode"] = spec.Outside,
                ["RestartPolicy"] = new JsonObject { ["Name"] = "no" },
            },
            ["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = endpoints },
        };
    }

    /// <summary>
    /// The body of <c>POST /containers/create</c> for the state database: the image's own entrypoint running <see cref="StateContainerSpec.InitScript"/>,
    /// as the image's account, with the same fixed options as a service container and no port published. The server writes its socket into an
    /// in-memory folder, and its files only into its volume.
    /// </summary>
    internal static JsonObject StateBody(StateContainerSpec spec)
    {
        var endpoints = new JsonObject();
        foreach (var network in spec.Networks)
            endpoints[network] = new JsonObject { ["Aliases"] = new JsonArray(HostStateDatabase.ContainerHost) };
        return new JsonObject
        {
            ["Image"] = spec.Image,
            ["User"] = StateContainerSpec.User,
            ["Hostname"] = HostStateDatabase.ContainerHost,
            ["Cmd"] = new JsonArray("sh", "-c", StateContainerSpec.InitScript),
            ["Labels"] = new JsonObject(spec.Labels.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)l.Value))),
            ["Env"] = new JsonArray(),
            ["ExposedPorts"] = new JsonObject(),
            ["HostConfig"] = new JsonObject
            {
                ["Binds"] = new JsonArray($"{spec.Volume}:{spec.DataPath}:rw"),
                ["ReadonlyRootfs"] = true,
                ["Tmpfs"] = new JsonObject
                {
                    ["/tmp"] = $"rw,nosuid,nodev,size={TmpMb}m,mode=1777",
                    ["/var/run/postgresql"] = "rw,nosuid,nodev,size=16m,mode=1777",
                },
                ["Privileged"] = false,
                ["CapDrop"] = new JsonArray("ALL"),
                ["SecurityOpt"] = new JsonArray("no-new-privileges"),
                ["IpcMode"] = "private",
                ["PortBindings"] = new JsonObject(),
                ["NetworkMode"] = spec.Networks[0],
                ["RestartPolicy"] = new JsonObject { ["Name"] = "no" },
            },
            ["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = endpoints },
        };
    }

    /// <summary>
    /// The body of <c>POST /containers/create</c> for a vault node: the image's account running <see cref="VaultNodeContainerSpec.Command"/>, its Raft
    /// files in its volume, an in-memory folder for what the host gives it, its two ports published, and the options every service container has.
    /// </summary>
    internal static JsonObject VaultBody(VaultNodeContainerSpec spec)
    {
        var exposed = new JsonObject();
        var bindings = new JsonObject();
        foreach (var port in spec.Publish)
        {
            var key = port.ToString(CultureInfo.InvariantCulture) + "/tcp";
            exposed[key] = new JsonObject();
            bindings[key] = new JsonArray(new JsonObject { ["HostIp"] = "", ["HostPort"] = port.ToString(CultureInfo.InvariantCulture) });
        }
        return new JsonObject
        {
            ["Image"] = spec.Image,
            ["User"] = VaultNodeContainerSpec.User,
            ["Cmd"] = new JsonArray([.. VaultNodeContainerSpec.Command.Select(c => (JsonNode)c)]),
            ["Labels"] = new JsonObject(spec.Labels.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)l.Value))),
            ["Env"] = new JsonArray(),
            ["ExposedPorts"] = exposed,
            ["HostConfig"] = new JsonObject
            {
                ["Binds"] = new JsonArray($"{spec.Volume}:{VaultNodeContainerSpec.DataPath}:rw"),
                ["ReadonlyRootfs"] = true,
                ["Tmpfs"] = new JsonObject
                {
                    ["/tmp"] = $"rw,nosuid,nodev,size={TmpMb}m,mode=1777",
                    [VaultNodeContainerSpec.RunPath] = "rw,nosuid,nodev,noexec,size=1m,mode=1777",
                },
                ["Privileged"] = false,
                ["CapDrop"] = new JsonArray("ALL"),
                ["SecurityOpt"] = new JsonArray("no-new-privileges"),
                ["IpcMode"] = "private",
                ["PortBindings"] = bindings,
                ["RestartPolicy"] = new JsonObject { ["Name"] = "no" },
            },
        };
    }

    /// <summary>
    /// The body of <c>POST /containers/create</c> for a service: the spec's image, account, mounts, networks and ports, and the options every service
    /// container has. Nothing else reaches the container: no platform socket, no other folder of the machine but the host's relay folder (read-only), no capability, and
    /// no variable from the host but the one that names its endpoint.
    /// </summary>
    internal static JsonObject Body(ServiceContainerSpec spec)
    {
        var exposed = new JsonObject();
        var bindings = new JsonObject();
        foreach (var port in spec.Publish)
        {
            var key = port.ToString(CultureInfo.InvariantCulture) + "/tcp";
            exposed[key] = new JsonObject();
            bindings[key] = new JsonArray(new JsonObject { ["HostIp"] = "", ["HostPort"] = port.ToString(CultureInfo.InvariantCulture) });
        }
        var binds = new JsonArray(ServiceContainerSpec.HostFolderBind(spec.HostFolder));
        if (spec.Volume is { } volume) binds.Add($"{volume}:{ServiceContainerSpec.VolumePath}:rw");
        var environment = new JsonArray();
        if (spec.RelayFolder is not null)
        {
            // the host's relay program, which serves the container's endpoint, and the variable that names the endpoint (never a key)
            binds.Add(HostEndpoints.RelayBind(spec.RelayFolder));
            environment.Add($"{HostApiProtocol.VariableName}={HostEndpoints.Endpoint}");
        }
        var endpoints = new JsonObject();
        foreach (var network in spec.Networks)
            endpoints[network] = new JsonObject { ["Aliases"] = new JsonArray(spec.Service) };
        var body = new JsonObject
        {
            ["Image"] = spec.Image,
            ["User"] = spec.User,
            // the console calls a service back at its host name, and the other services of its networks reach it by the same name
            ["Hostname"] = spec.Service,
            ["Labels"] = new JsonObject(spec.Labels.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)l.Value))),
            ["Env"] = environment,
            ["ExposedPorts"] = exposed,
            ["HostConfig"] = new JsonObject
            {
                ["Binds"] = binds,
                ["ReadonlyRootfs"] = true,
                ["Tmpfs"] = new JsonObject { ["/tmp"] = $"rw,nosuid,nodev,size={TmpMb}m,mode=1777" },
                ["Privileged"] = false,
                ["CapDrop"] = new JsonArray("ALL"),
                ["SecurityOpt"] = new JsonArray("no-new-privileges"),
                ["IpcMode"] = "private",
                ["PortBindings"] = bindings,
                // a container that joins no network has none at all, not the platform's default one
                ["NetworkMode"] = spec.Networks.Count == 0 ? "none" : spec.Networks[0],
                // the host itself starts a container that stops, so the platform's restart policy stays off
                ["RestartPolicy"] = new JsonObject { ["Name"] = "no" },
            },
            ["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = endpoints },
        };
        if (spec.Dns is { } dns) ((JsonObject)body["HostConfig"]!)["Dns"] = new JsonArray([.. dns.Select(server => (JsonNode?)server)]);
        if (spec.Entrypoint is { } entrypoint)
        {
            body["Entrypoint"] = new JsonArray([.. entrypoint.Select(word => (JsonNode?)word)]);
            body["Cmd"] = new JsonArray();
        }
        return body;
    }

    private static ServiceContainer Read(JsonObject inspected)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (inspected["Config"]?["Labels"] is JsonObject found)
            foreach (var (key, value) in found)
                if (value is not null) labels[key] = value.GetValue<string>();
        var state = inspected["State"];
        var status = state?["Status"]?.GetValue<string>();
        return new ServiceContainer(
            inspected["Id"]!.GetValue<string>(),
            inspected["Name"]?.GetValue<string>().TrimStart('/') ?? "",
            labels,
            status switch { "created" => ServiceContainerState.Created, "running" => ServiceContainerState.Running, "exited" or "dead" => ServiceContainerState.Exited, _ => ServiceContainerState.Other },
            state?["Health"]?["Status"]?.GetValue<string>(),
            state?["ExitCode"]?.GetValue<int>() ?? 0)
        {
            ImageId = inspected["Image"]?.GetValue<string>(),
            RestartCount = inspected["RestartCount"]?.GetValue<int>() ?? 0,
        };
    }
}
