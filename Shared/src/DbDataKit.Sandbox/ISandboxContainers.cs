using System.Text.Json.Nodes;

namespace DbDataKit.Sandbox;

/// <summary>
/// The container platform the launcher starts runs on. The launcher checks the request, makes the run's folder and keeps the time limit; the
/// platform turns a <see cref="SandboxContainer"/> into a container with the launcher's options. On Linux it is Docker's API
/// (<see cref="DockerContainers"/>, Docker or rootful Podman); on Windows it is wslc's own API (<c>DbDataKit.Sandbox.Wslc</c>).
/// </summary>
public interface ISandboxContainers
{
    /// <summary>The platform's name in the launcher's messages, such as the runtime <c>runc</c> or <c>wslc</c>.</summary>
    string Name { get; }

    /// <summary>True when the image is in the platform's storage.</summary>
    Task<bool> ImageExistsAsync(string image, CancellationToken cancel);

    /// <summary>Pulls an image into the platform's storage.</summary>
    Task PullAsync(string image, CancellationToken cancel);

    /// <summary>Creates the run's container, not started yet, and returns its id.</summary>
    Task<string> CreateAsync(SandboxContainer container, CancellationToken cancel);

    Task StartAsync(string id, CancellationToken cancel);

    /// <summary>Waits for the container's end and returns its exit code.</summary>
    Task<int> WaitAsync(string id, CancellationToken cancel);

    /// <summary>Stops the container at once (SIGKILL).</summary>
    Task KillAsync(string id, CancellationToken cancel);

    /// <summary>What the container wrote to standard output and standard error, each cut at <paramref name="maxBytes"/>.</summary>
    Task<(string Stdout, string Stderr, bool Truncated)> LogsAsync(string id, int maxBytes, CancellationToken cancel);

    /// <summary>Removes the container, stopping it first if it still runs.</summary>
    Task RemoveAsync(string id, CancellationToken cancel);

    /// <summary>
    /// Removes the containers an earlier launcher on the same folders left behind. <paramref name="runIds"/> are the ids of the run folders it left;
    /// a platform that can list containers by label removes every one that carries this launcher's <see cref="SandboxLauncher.LauncherLabel"/>.
    /// </summary>
    Task RemoveLeftoversAsync(IReadOnlyCollection<string> runIds, CancellationToken cancel);
}

/// <summary>One run's container as the launcher asks for it: the checked request, the image its runtime names, and the run's folder and caller.</summary>
/// <param name="Request">The checked request.</param>
/// <param name="Image">The image the request's runtime names in the launcher's settings.</param>
/// <param name="Folder">The run's folder on the launcher's machine, bound at <c>/work</c>.</param>
/// <param name="RunId">The launcher's id of the run.</param>
/// <param name="Caller">The account that opened the run.</param>
public sealed record SandboxContainer(SandboxRequest Request, string Image, string Folder, string RunId, SandboxCaller Caller);

/// <summary>
/// The account that called the launcher, read from the connection, never from what the caller sends: on Linux the peer credentials of the Unix
/// socket (uid and gid), on Windows the token of the named pipe's client (its SID).
/// </summary>
/// <param name="Uid">The caller's uid on Linux; -1 on Windows.</param>
/// <param name="Gid">The caller's group on Linux, which the run's folder is given to; -1 on Windows.</param>
/// <param name="Sid">The caller's SID on Windows, which the run's folder is given to; null on Linux.</param>
public sealed record SandboxCaller(long Uid, int Gid, string? Sid = null)
{
    /// <summary>The launcher's own process as the caller, for a run it starts itself (its probe).</summary>
    public static SandboxCaller Self() => OperatingSystem.IsWindows()
        ? new SandboxCaller(-1, -1, System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value)
        : new SandboxCaller(-1, SandboxFolders.OwnGid());

    /// <summary>The caller as the launcher's messages name it.</summary>
    public override string ToString() => Sid ?? Uid.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>True when the launcher serves this account: its uid in <see cref="SandboxLauncherSettings.ServedAccounts"/>, or its SID in <see cref="SandboxLauncherSettings.ServedSids"/>.</summary>
    public bool IsServed(SandboxLauncherSettings settings) =>
        Sid is { } sid ? settings.ServedSids.Contains(sid) : settings.ServedAccounts.Contains(Uid);
}

/// <summary>Docker's API (Docker or rootful Podman) as the launcher's container platform: every option of the container is the launcher's own.</summary>
public sealed class DockerContainers(DockerApi api, SandboxLauncherSettings settings) : ISandboxContainers
{
    /// <summary>The Docker API client.</summary>
    public DockerApi Api => api;

    public string Name => settings.ContainerRuntime;

    public Task<bool> ImageExistsAsync(string image, CancellationToken cancel) => api.ImageExistsAsync(image, cancel);

    public Task PullAsync(string image, CancellationToken cancel) => api.PullAsync(image, cancel);

    public Task<string> CreateAsync(SandboxContainer container, CancellationToken cancel) => api.CreateAsync(Body(settings, container), cancel);

    public Task StartAsync(string id, CancellationToken cancel) => api.StartAsync(id, cancel);

    public Task<int> WaitAsync(string id, CancellationToken cancel) => api.WaitAsync(id, cancel);

    public Task KillAsync(string id, CancellationToken cancel) => api.KillAsync(id, cancel);

    public Task<(string Stdout, string Stderr, bool Truncated)> LogsAsync(string id, int maxBytes, CancellationToken cancel) => api.LogsAsync(id, maxBytes, cancel);

    public Task RemoveAsync(string id, CancellationToken cancel) => api.RemoveAsync(id, cancel);

    public async Task RemoveLeftoversAsync(IReadOnlyCollection<string> runIds, CancellationToken cancel)
    {
        foreach (var id in await api.ListAsync($"{SandboxLauncher.LauncherLabel}={settings.RunsFolder}", cancel))
            await api.RemoveAsync(id, cancel);
    }

    /// <summary>The process limit the container gets: the run's own, plus the allowance for gVisor's own processes under <c>runsc</c>.</summary>
    internal static int ContainerProcesses(SandboxLauncherSettings settings, int processes) => processes + (settings.ContainerRuntime == "runsc" ? settings.GvisorProcessAllowance : 0);

    /// <summary>The body of <c>POST /containers/create</c> for a checked request: every option is the launcher's own.</summary>
    internal static JsonObject Body(SandboxLauncherSettings settings, SandboxContainer container)
    {
        var request = container.Request;
        var binds = new JsonArray { $"{container.Folder}:/work:rw" };
        foreach (var path in request.ReadOnly ?? [])
            binds.Add($"{settings.SharedFolder}/{path}:/input/{path}:ro");
        var memory = request.MemoryMb * 1024L * 1024L;
        return new JsonObject
        {
            ["Image"] = container.Image,
            ["Cmd"] = new JsonArray([.. request.Command.Select(c => (JsonNode)c)]),
            // the sandbox account, with the caller's group as its group, so it reaches the run's folder and the caller reads what it wrote
            ["User"] = $"{settings.SandboxUid}:{container.Caller.Gid}",
            ["WorkingDir"] = "/work",
            ["Env"] = new JsonArray([.. (request.Variables ?? new Dictionary<string, string>()).Select(v => (JsonNode)$"{v.Key}={v.Value}")]),
            ["NetworkDisabled"] = true,
            ["Labels"] = new JsonObject { [SandboxLauncher.RunLabel] = container.RunId, [SandboxLauncher.CallerRunLabel] = request.Run, [SandboxLauncher.LauncherLabel] = settings.RunsFolder },
            ["HostConfig"] = new JsonObject
            {
                ["NetworkMode"] = "none",
                ["ReadonlyRootfs"] = true,
                ["Privileged"] = false,
                ["CapDrop"] = new JsonArray("ALL"),
                ["SecurityOpt"] = new JsonArray("no-new-privileges"),
                ["IpcMode"] = "private",
                // a small init as the container's first process, so a process the command leaves behind is reaped, not kept as a zombie
                ["Init"] = true,
                ["Memory"] = memory,
                ["MemorySwap"] = memory,
                ["NanoCpus"] = (long)(request.Cpus * 1_000_000_000),
                ["PidsLimit"] = ContainerProcesses(settings, request.Processes),
                ["Tmpfs"] = new JsonObject { ["/tmp"] = $"rw,nosuid,nodev,size={settings.TmpMb}m,mode=1777" },
                ["Binds"] = binds,
                ["Runtime"] = settings.ContainerRuntime,
            },
        };
    }
}
