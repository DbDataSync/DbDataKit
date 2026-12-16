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
public sealed class DockerServiceContainers(DockerApi api) : IServiceContainers, IContainerLogs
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
        await api.EnsureVolumeAsync(spec.Volume, owned, cancel);
        return await api.CreateAsync(Body(spec), cancel, spec.Name);
    }

    public Task StartAsync(string id, CancellationToken cancel) => api.StartAsync(id, cancel);

    public Task<string> TailAsync(string id, int lines, CancellationToken cancel) => api.TailAsync(id, lines, MaxLogBytes, cancel);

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
        var binds = new JsonArray($"{spec.HostFolder}:{ServiceContainerSpec.DataPath}:rw", $"{spec.Volume}:{ServiceContainerSpec.VolumePath}:rw");
        var environment = new JsonArray();
        if (spec.RelayFolder is not null)
        {
            // the host's relay program, which serves the container's endpoint, and the variable that names the endpoint (never a key)
            binds.Add($"{spec.RelayFolder}:{HostEndpoints.RelayMount}:ro");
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
            state?["ExitCode"]?.GetValue<int>() ?? 0);
    }
}
