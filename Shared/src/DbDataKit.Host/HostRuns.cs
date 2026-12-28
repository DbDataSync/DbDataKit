using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DbDataKit.Sandbox;
using DbDataKit.Sandbox.Relay;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The sandboxed runs the host starts for the Runner and the Workspace, asked for through their endpoints (<see cref="HostApi"/>). The host checks
/// each request with the launcher's checks (<see cref="SandboxRequestCheck"/>) and is the broker of the run's files and channel:
/// <list type="bullet">
/// <item>a run gets a fresh volume, mounted at <c>/work</c> in a fresh container of the runtime image, in the same daemon as the services, with no
/// network, the account 65534, a read-only root and only its own volume and the caller's shares, read-only;</item>
/// <item>its first process is the relay; a connection the run makes to it is carried to the caller's container, to
/// <see cref="HostRunProtocol.CallerSocket"/>, behind a line that names the run;</item>
/// <item>the caller sends the run's inputs as a tar archive, which <c>tar -x</c> unpacks in the run's container as the run's account before the
/// command starts, and takes the outputs back as the archive <c>tar -c</c> makes there after it ended;</item>
/// <item>a share is a read-only volume of the caller's service, filled once by a container of its own with <c>tar -x</c> from an archive that
/// holds only folders and regular files (<see cref="HostShareArchive"/>), then sealed: it never changes, and only that service's runs mount it.</item>
/// </list>
/// A run gets no variable but its request's, and no file of the host or of a service: no keytab, ticket cache or <c>KRB5*</c> variable reaches it.
/// Every container the host makes for runs and shares runs on <see cref="ContainerRuntime"/>: gVisor's <c>runsc</c> where the platform has it
/// registered (<see cref="ContainerRuntimeAsync"/>), otherwise <c>runc</c>.
/// Design: docs/host-service.md#sandboxed-runs
/// </summary>
public sealed class HostRuns : IDisposable
{
    /// <summary>The services whose containers may ask for runs and shares.</summary>
    public static IReadOnlySet<string> Callers { get; } = new HashSet<string>(StringComparer.Ordinal) { "runner", "workspace" };

    /// <summary>The label of a run's container and volume; its value is the run's id.</summary>
    public const string RunLabel = "dbdatakit.host.run";

    /// <summary>The label of a share's volume and of the container that fills it; its value is the share's path.</summary>
    public const string ShareLabel = "dbdatakit.host.share";

    /// <summary>The label that names the service a run or a share is for.</summary>
    public const string CallerLabel = "dbdatakit.host.caller";

    /// <summary>The account of every process in a run's container: the relay, the copies of its files and its command.</summary>
    public const string RunAccount = "65534:65534";

    /// <summary>The processes and threads the relay may have in a run's container, beside the run's own limit.</summary>
    public const int RelayProcesses = 64;

    private const string Work = "/work";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly string prefix;
    private readonly string relayFolder;
    private readonly DockerApi docker;
    private readonly DockerContainerProcesses processes;
    private readonly Func<string, CancellationToken, Task<Stream>> openIntoCaller;
    private readonly ILogger log;
    private readonly ConcurrentDictionary<string, bool> sealedShares = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> shareLocks = new(StringComparer.Ordinal);

    // how many runs mount each share's volume now; a share is removed only when none does
    private readonly Dictionary<string, int> mounts = new(StringComparer.Ordinal);
    private readonly Lock mountLock = new();
    private readonly SemaphoreSlim pulling = new(1, 1);
    private bool pulled;

    public void Dispose() => pulling.Dispose();

    /// <param name="prefix">The host's prefix: the start of the names of its run containers and volumes, and the value of its label.</param>
    /// <param name="image">The runtime image of the runs; null when the settings name none, and every run is then answered as unavailable.</param>
    /// <param name="relayFolder">The host's relay folder, mounted read-only in each run's container for its relay.</param>
    /// <param name="docker">The container platform.</param>
    /// <param name="processes">Attaches to a run's relay and starts the copies and the command in its container.</param>
    /// <param name="openIntoCaller">Opens a connection into a service's container, to its <see cref="HostRunProtocol.CallerSocket"/> (<see cref="HostEndpoints.OpenAsync"/>).</param>
    /// <param name="log">Where the runs' starts and failures are written.</param>
    public HostRuns(string prefix, string? image, string relayFolder, DockerApi docker, DockerContainerProcesses processes,
        Func<string, CancellationToken, Task<Stream>> openIntoCaller, ILogger? log = null)
    {
        this.prefix = prefix;
        Image = image;
        this.relayFolder = Path.GetFullPath(relayFolder);
        this.docker = docker;
        this.processes = processes;
        this.openIntoCaller = openIntoCaller;
        this.log = log ?? NullLogger.Instance;
    }

    /// <summary>The runtime image of the runs, or null.</summary>
    public string? Image { get; }

    /// <summary>The container platform's runtime of the runs' and the shares' containers: <c>runc</c>, or <c>runsc</c> for gVisor.</summary>
    public string ContainerRuntime { get; init; } = SandboxLauncherSettings.RuncRuntime;

    /// <summary>The AppArmor option of the runs' and the shares' containers (<see cref="HostAppArmor.OptionAsync"/>), or null for none.</summary>
    public string? AppArmor { get; init; }

    /// <summary>
    /// The ceilings of a request and the limits of the runs: the launcher's defaults (<see cref="SandboxLauncherSettings"/>), with the one runtime
    /// <c>dotnet</c> in <see cref="Image"/>, the relay as each run's channel and <see cref="ContainerRuntime"/>, whose allowance for gVisor's own
    /// processes the containers get beside a run's limit.
    /// </summary>
    public SandboxLauncherSettings Limits =>
        new(Work, new Dictionary<string, string> { ["dotnet"] = Image ?? "" }) { RelayProgram = relayFolder, ContainerRuntime = ContainerRuntime };

    /// <summary>
    /// The runtime the host's runs use on <paramref name="docker"/>: <c>runsc</c> when the platform has gVisor registered under that name, otherwise
    /// <c>runc</c>, with one warning that says how to run them on gVisor: in the keeper's VM (<paramref name="keeperVm"/>) by giving the keeper gVisor's
    /// archive, elsewhere with <c>install-gvisor.sh</c>.
    /// Design: docs/host-service.md#gvisor
    /// </summary>
    public static async Task<string> ContainerRuntimeAsync(DockerApi docker, ILogger log, bool keeperVm, CancellationToken cancel) =>
        ContainerRuntimeOf(await docker.RuntimesAsync(cancel), docker.SocketPath, keeperVm, log);

    /// <summary>The runtime the host's runs use on a platform with the runtimes <paramref name="registered"/>: <c>runsc</c> when it is among them, otherwise <c>runc</c>.</summary>
    public static string RuntimeOf(IReadOnlySet<string> registered) =>
        registered.Contains(SandboxLauncherSettings.GvisorRuntime) ? SandboxLauncherSettings.GvisorRuntime : SandboxLauncherSettings.RuncRuntime;

    internal static string ContainerRuntimeOf(IReadOnlySet<string> registered, string platform, bool keeperVm, ILogger log)
    {
        if (RuntimeOf(registered) == SandboxLauncherSettings.GvisorRuntime)
        {
            log.LogInformation("The host runs sandboxed runs on gVisor: the container platform at {Platform} has the runtime {Runtime}.", platform, SandboxLauncherSettings.GvisorRuntime);
            return SandboxLauncherSettings.GvisorRuntime;
        }
        var remedy = keeperVm
            ? "give the keeper gVisor's archive with --gvisor on the next dbdatakit upgrade --release (docs/vm-keeper.md, \"gVisor\")"
            : "install it with install-gvisor.sh, which restarts the platform and the host with it (docs/host-service.md, \"gVisor\")";
        log.LogWarning("The container platform at {Platform} has no runtime {Runtime}, so the host runs sandboxed runs on {Fallback}, without gVisor. To run them on gVisor, {Remedy}.",
            platform, SandboxLauncherSettings.GvisorRuntime, SandboxLauncherSettings.RuncRuntime, remedy);
        return SandboxLauncherSettings.RuncRuntime;
    }

    /// <summary>How long a run's relay may take to listen.</summary>
    public TimeSpan RelayWait { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Asked before the runtime image is pulled, and throws to refuse it (<see cref="HostAttestedImages"/>).</summary>
    public Func<string, CancellationToken, Task>? BeforePull { get; init; }

    /// <summary>The answer to <c>{"call":"limits"}</c>.</summary>
    public JsonObject LimitsAnswer()
    {
        if (Image is null) return Unavailable();
        var limits = Limits;
        return new JsonObject
        {
            ["limits"] = new JsonObject
            {
                ["memoryMb"] = limits.MaxMemoryMb,
                ["cpus"] = limits.MaxCpus,
                ["processes"] = limits.MaxProcesses - limits.ProcessAllowance,
                ["timeoutSeconds"] = limits.MaxTimeoutSeconds,
                ["machine"] = Environment.MachineName,
            },
        };
    }

    /// <summary>
    /// Removes the run containers and the volumes of runs and shares an earlier host left behind: a run does not outlive the host that carried its
    /// channel, and a share whose filling the host did not see end is not trusted. The callers share again what they need.
    /// </summary>
    public async Task CleanAsync(CancellationToken cancel)
    {
        foreach (var label in new[] { RunLabel, ShareLabel })
        {
            foreach (var container in await docker.ListContainersAsync(label, cancel))
                if (container?["Labels"]?[ServiceContainerSpec.HostLabel]?.GetValue<string>() == prefix)
                    await docker.RemoveAsync(container["Id"]!.GetValue<string>(), cancel);
            foreach (var volume in await docker.ListVolumesAsync($"{ServiceContainerSpec.HostLabel}={prefix}", cancel))
                if (volume.StartsWith(prefix + "-run-", StringComparison.Ordinal) || volume.StartsWith(prefix + "-share-", StringComparison.Ordinal))
                    await docker.RemoveVolumeAsync(volume, cancel);
        }
    }

    /// <summary>
    /// Serves a share for <paramref name="service"/> on <paramref name="connection"/>: answers <c>{"shared":true}</c> when the path is shared already;
    /// otherwise <c>{"send":true}</c>, reads the files as a chunked archive, fills the share's volume and seals it, and answers <c>{"shared":true}</c>.
    /// </summary>
    public async Task ServeShareAsync(string service, string? path, Stream connection, CancellationToken cancel)
    {
        if (Image is null)
        {
            await HostRunProtocol.WriteLineAsync(connection, Unavailable(), cancel);
            return;
        }
        if (path is null || SandboxRequestCheck.PathProblem(path) is not null || path.Split('/').Any(p => p.StartsWith('.')))
        {
            await HostRunProtocol.WriteLineAsync(connection, Error(SandboxRequestCheck.PathProblem(path ?? "") ?? $"The folder '{path}' must not hold a part that starts with '.'."), cancel);
            return;
        }
        var volume = ShareVolume(service, path);
        var gate = shareLocks.GetOrAdd(volume, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancel);
        try
        {
            if (sealedShares.ContainsKey(volume))
            {
                await HostRunProtocol.WriteLineAsync(connection, new JsonObject { ["shared"] = true }, cancel);
                return;
            }
            await HostRunProtocol.WriteLineAsync(connection, new JsonObject { ["send"] = true }, cancel);
            var problem = await FillAsync(service, path, volume, connection, cancel);
            if (problem is null)
            {
                sealedShares[volume] = true;
                log.LogInformation("The host shared {Path} for the {Service}'s runs, read-only, in the volume {Volume}.", path, service, volume);
            }
            await HostRunProtocol.WriteLineAsync(connection, problem ?? new JsonObject { ["shared"] = true }, cancel);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Removes the share <paramref name="path"/> of <paramref name="service"/> when no run of the service mounts it: answers <c>{"unshare":"removed"}</c>,
    /// <c>"in_use"</c> while a run mounts it, or <c>"not_shared"</c> when the service has no such share (another service's share of the same path is
    /// another volume, which this call never names).
    /// Design: docs/host-service.md#sandboxed-runs
    /// </summary>
    public async Task<JsonObject> UnshareAsync(string service, string? path, CancellationToken cancel)
    {
        if (Image is null) return Unavailable();
        if (path is null || SandboxRequestCheck.PathProblem(path) is not null) return Error(SandboxRequestCheck.PathProblem(path ?? "") ?? "The call `unshare` names the folder as `path`.");
        var volume = ShareVolume(service, path);
        var gate = shareLocks.GetOrAdd(volume, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancel);
        try
        {
            lock (mountLock)
            {
                if (!sealedShares.ContainsKey(volume)) return new SandboxUnshareAnswer(SandboxUnshare.NotShared, $"The folder '{path}' is not shared for the {service}'s runs.").ToJson();
                if (mounts.GetValueOrDefault(volume) > 0)
                    return new SandboxUnshareAnswer(SandboxUnshare.InUse, $"A run of the {service} reads the folder '{path}'; it is removed once no run reads it, so ask again after the run ends.").ToJson();
                sealedShares.TryRemove(volume, out _);
            }
            await docker.RemoveVolumeAsync(volume, cancel);
            log.LogInformation("The host removed the share {Path} of the {Service} (the volume {Volume}).", path, service, volume);
            return new SandboxUnshareAnswer(SandboxUnshare.Removed, $"The folder '{path}' is no longer shared for the {service}'s runs.").ToJson();
        }
        catch (ContainerPlatformUnavailableException e)
        {
            // recovery: the service is told no platform answers; the volume, no longer a share, is removed with the host's leftovers at its next start
            return Unavailable(e.Message);
        }
        finally
        {
            gate.Release();
        }
    }

    // counts a run's shares as mounted, or says which one is no longer shared
    private string? Mount(string service, IReadOnlyList<string> paths)
    {
        lock (mountLock)
        {
            foreach (var path in paths)
                if (!sealedShares.ContainsKey(ShareVolume(service, path))) return $"The folder '{path}' is not shared for the {service}'s runs; share it first.";
            foreach (var path in paths)
                mounts[ShareVolume(service, path)] = mounts.GetValueOrDefault(ShareVolume(service, path)) + 1;
            return null;
        }
    }

    private void Unmount(string service, IReadOnlyList<string> paths)
    {
        lock (mountLock)
            foreach (var path in paths)
            {
                var volume = ShareVolume(service, path);
                if (mounts.GetValueOrDefault(volume) <= 1) mounts.Remove(volume);
                else mounts[volume]--;
            }
    }

    // fills a share's volume from the archive on the connection, with tar run in a container of its own as the runs' account; null when it is filled
    private async Task<JsonObject?> FillAsync(string service, string path, string volume, Stream connection, CancellationToken cancel)
    {
        var archive = new HostRunProtocol.ChunkReader(connection);
        string? container = null;
        try
        {
            await EnsureImageAsync(cancel);
            var labels = new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = prefix, [ShareLabel] = path, [CallerLabel] = service };
            // a volume left by a fill that failed holds files no check passed; a share is filled from one archive only
            await docker.RemoveVolumeAsync(volume, cancel);
            await docker.EnsureVolumeAsync(volume, labels, cancel);
            container = await docker.CreateAsync(Body(["tar", "-x", "-p", "-f", "-", "-C", Work], labels, [$"{volume}:{Work}:rw"], 256, 1, 64, firstProcessInput: true), cancel);
            await using var tar = await processes.AttachAsync(container, cancel);
            await docker.StartAsync(container, cancel);
            var output = tar.Output.CopyToAsync(Stream.Null, cancel);
            var refused = await HostShareArchive.CopyAsync(archive, tar.Input, cancel);
            await DrainAsync(archive);
            await tar.Input.DisposeAsync();
            await output;
            var code = await docker.WaitAsync(container, cancel);
            if (code == 0 && refused is null) return null;
            // the volume goes with its container, which holds it until then
            await RemoveQuietlyAsync(container, volume);
            container = null;
            if (refused is not null)
            {
                log.LogWarning("The host refused the share {Path} of the {Service}: {Refusal}", path, service, refused);
                return Error(refused);
            }
            return Error($"The host could not fill the share {path} (tar exited with {code}): {tar.Errors.Trim()}");
        }
        catch (ContainerPlatformUnavailableException e)
        {
            await DrainAsync(archive);
            return Unavailable(e.Message);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.Net.Sockets.SocketException or InvalidDataException or FormatException)
        {
            // recovery: the run's answer names the failure
            log.LogError(e, "The host could not fill the share {Path} of the {Service}.", path, service);
            await DrainAsync(archive);
            await RemoveQuietlyAsync(container, volume);
            container = null;
            return Error($"The host could not fill the share {path}: {e.Message}");
        }
        finally
        {
            if (container is not null) await RemoveQuietlyAsync(container, null);
        }
    }

    /// <summary>
    /// Serves one run for <paramref name="service"/> on <paramref name="connection"/>, the request being the call's <c>request</c>: a request that fails
    /// a check is answered with <c>{"error":...}</c>; otherwise <c>{"run":"&lt;id&gt;"}</c>, then, after the caller's <c>{"start":true}</c> and its
    /// inputs, the run's result as one line, then on <c>{"outputs":true}</c> the run's folder as a chunked archive. The run ends when the caller
    /// closes the connection: the host then stops its container if it still runs and removes the container and its volume.
    /// </summary>
    public async Task ServeRunAsync(string service, JsonNode? asked, Stream connection, CancellationToken cancel)
    {
        if (Image is null)
        {
            await HostRunProtocol.WriteLineAsync(connection, Unavailable(), cancel);
            return;
        }
        var (request, refusal) = asked is JsonObject
            ? SandboxRequestCheck.Check(asked.ToJsonString(), Limits, path => sealedShares.ContainsKey(ShareVolume(service, path)) ? null
                : $"The folder '{path}' is not shared for the {service}'s runs; share it first.")
            : (null, "The call `run` names its request as the object `request`.");
        if (request is null)
        {
            log.LogWarning("The host refused a run of the {Service}: {Refusal}", service, refusal);
            await HostRunProtocol.WriteLineAsync(connection, Error(refusal!), cancel);
            return;
        }
        var shares = request.ReadOnly ?? [];
        if (Mount(service, shares) is { } gone)
        {
            await HostRunProtocol.WriteLineAsync(connection, Error(gone), cancel);
            return;
        }
        try
        {
            await ServeCheckedRunAsync(service, request, connection, cancel);
        }
        finally
        {
            Unmount(service, shares);
        }
    }

    private async Task ServeCheckedRunAsync(string service, SandboxRequest request, Stream connection, CancellationToken cancel)
    {
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        await HostRunProtocol.WriteLineAsync(connection, new JsonObject { ["run"] = id }, cancel);
        var start = await HostRunProtocol.ReadLineAsync(connection, DbDataKit.Secrets.Store.HostApiProtocol.MaxLine, cancel);
        if (start is null) return;
        if ((JsonNode.Parse(start) as JsonObject)?["start"] is null)
        {
            await HostRunProtocol.WriteLineAsync(connection, Error("A run starts with {\"start\":true} and its files."), cancel);
            return;
        }
        var volume = $"{prefix}-run-{id}";
        var name = $"{prefix}-run-{id}";
        string? container = null;
        DockerContainerProcesses.ContainerProcess? relay = null;
        RelayChannel? channel = null;
        var inputs = new HostRunProtocol.ChunkReader(connection);
        try
        {
            SandboxResult result;
            Task<string?>? callerRead = null;
            try
            {
                (container, relay, channel) = await StartContainerAsync(service, id, request, name, volume, cancel);
                result = await CopyInAsync(container, inputs, cancel) ?? await RunCommandAsync(service, id, container, request, connection, r => callerRead = r, cancel);
            }
            catch (ContainerPlatformUnavailableException e)
            {
                result = new SandboxResult(-1, "", "", false) { Unavailable = e.Message };
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or System.Net.Sockets.SocketException or TimeoutException)
            {
                // recovery: the run's answer names the failure
                log.LogError(e, "The host could not run the {Service}'s run {Run} ({Name}).", service, id, request.Run);
                result = new SandboxResult(-1, "", "", false) { Failure = e.Message };
            }
            if (result is { Failure: not null } or { Unavailable: not null }) await DrainAsync(inputs);
            if (result.Refused == Gone) return;
            await connection.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(result, Json) + "\n"), cancel);
            await connection.FlushAsync(cancel);
            var next = await (callerRead ?? HostRunProtocol.ReadLineAsync(connection, DbDataKit.Secrets.Store.HostApiProtocol.MaxLine, cancel));
            if (next is not null && (JsonNode.Parse(next) as JsonObject)?["outputs"] is not null && container is not null)
            {
                await CopyOutAsync(container, connection, cancel);
                // the caller closes the connection once it has the files
                await HostRunProtocol.ReadLineAsync(connection, DbDataKit.Secrets.Store.HostApiProtocol.MaxLine, cancel);
            }
        }
        finally
        {
            if (channel is not null) await channel.DisposeAsync();
            if (relay is not null) await relay.DisposeAsync();
            await RemoveQuietlyAsync(container, volume);
        }
    }

    // a marker the command's watch returns when the caller closed the connection before the run ended: nothing is answered
    private const string Gone = "\0gone";

    private async Task<(string Container, DockerContainerProcesses.ContainerProcess Relay, RelayChannel Channel)> StartContainerAsync(
        string service, string id, SandboxRequest request, string name, string volume, CancellationToken cancel)
    {
        await EnsureImageAsync(cancel);
        var labels = new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = prefix, [RunLabel] = id, [CallerLabel] = service };
        await docker.EnsureVolumeAsync(volume, labels, cancel);
        var binds = new List<string> { $"{volume}:{Work}:rw", HostEndpoints.RelayBind(relayFolder) };
        foreach (var path in request.ReadOnly ?? []) binds.Add($"{ShareVolume(service, path)}:/input/{path}:ro");
        // the relay listens in the container's own /tmp; a run that names no socket gets a relay that carries nothing
        var socket = SandboxRelay.InsidePath(request.Relay ?? "relay.sock");
        var body = Body(["dotnet", $"{HostEndpoints.RelayMount}/{HostEndpoints.RelayProgram}", socket], labels, binds, request.MemoryMb, request.Cpus,
            request.Processes + RelayProcesses, firstProcessInput: true);
        var container = await docker.CreateAsync(body, cancel, name);
        var relay = await processes.AttachAsync(container, cancel);
        RelayChannel? channel = null;
        try
        {
            channel = new RelayChannel(relay.Output, relay.Input, RelayEnd.Starter, request.Relay is null ? null : c => OpenToCallerAsync(service, id, c));
            await docker.StartAsync(container, cancel);
            _ = channel.Start();
            try
            {
                await channel.Ready.WaitAsync(RelayWait, cancel);
            }
            catch (Exception e) when (e is TimeoutException or IOException)
            {
                throw new InvalidOperationException($"The relay in the run's container did not listen within {RelayWait.TotalSeconds:0} seconds ({e.Message}), so the run's command did not start. " +
                    $"The runtime image {Image} needs dotnet to run the relay; the relay wrote: {relay.Errors.Trim()}", e);
            }
            log.LogInformation("The host started the {Service}'s run {Run} ({Name}) in the container {Container}.", service, id, request.Run, name);
            return (container, relay, channel);
        }
        catch
        {
            if (channel is not null) await channel.DisposeAsync();
            await relay.DisposeAsync();
            await RemoveQuietlyAsync(container, null);
            throw;
        }
    }

    private async Task<Stream> OpenToCallerAsync(string service, string id, CancellationToken cancel)
    {
        var stream = await openIntoCaller(service, cancel);
        try
        {
            await HostRunProtocol.WriteLineAsync(stream, new JsonObject { ["run"] = id }, cancel);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    // unpacks the caller's inputs into the run's volume as the run's account; a result when that failed, null when the files are in
    private async Task<SandboxResult?> CopyInAsync(string container, Stream inputs, CancellationToken cancel)
    {
        await using var tar = await processes.ExecAsync(container, ["tar", "-x", "-p", "-f", "-", "-C", Work], new ExecOptions(RunAccount, null, Work), cancel);
        var output = tar.Output.CopyToAsync(Stream.Null, cancel);
        await inputs.CopyToAsync(tar.Input, cancel);
        await tar.Input.DisposeAsync();
        await output;
        var code = await tar.ExitCodeAsync(cancel);
        if (code == 0) return null;
        // a new volume takes the owner of the image's folder it is mounted on; a runtime image without /work gives it to root
        var owner = tar.Errors.Contains("Permission denied", StringComparison.Ordinal)
            ? $" The runtime image {Image} must have a folder {Work} that the account {RunAccount} owns." : "";
        return new SandboxResult(-1, "", "", false)
        {
            Failure = $"The host could not copy the run's files into its volume (tar exited with {code?.ToString(CultureInfo.InvariantCulture) ?? "no code"}): {tar.Errors.Trim()}{owner}",
        };
    }

    // runs the request's command until it ends, its time limit passes or the caller closes the connection
    // the read of the caller's next line, started while the command runs, is handed to the caller of this method, which reads that line next
    private async Task<SandboxResult> RunCommandAsync(string service, string id, string container, SandboxRequest request, Stream connection,
        Action<Task<string?>> callerRead, CancellationToken cancel)
    {
        var limits = Limits;
        var variables = (request.Variables ?? new Dictionary<string, string>()).Select(v => $"{v.Key}={v.Value}").ToList();
        await using var command = await processes.ExecAsync(container, request.Command, new ExecOptions(RunAccount, variables, Work, limits.MaxOutputBytes), cancel);
        await command.Input.DisposeAsync();
        var stdout = new MemoryStream();
        var truncated = false;
        var reading = Task.Run(async () =>
        {
            var buffer = new byte[81920];
            int n;
            while ((n = await command.Output.ReadAsync(buffer, cancel)) > 0)
            {
                var keep = (int)Math.Min(n, Math.Max(0, limits.MaxOutputBytes - stdout.Length));
                stdout.Write(buffer, 0, keep);
                if (keep < n) truncated = true;
            }
        }, cancel);
        // the caller says nothing while the command runs; a read that ends means it closed the connection
        var caller = HostRunProtocol.ReadLineAsync(connection, DbDataKit.Secrets.Store.HostApiProtocol.MaxLine, cancel);
        callerRead(caller);
        var limit = Task.Delay(TimeSpan.FromSeconds(request.TimeoutSeconds), cancel);
        var done = await Task.WhenAny(reading, caller, limit);
        var timedOut = done == limit;
        if (done != reading)
        {
            await docker.KillAsync(container, cancel);
            try
            {
                await reading;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // the container ended under the read
            }
            if (!timedOut)
            {
                log.LogWarning("The {Service} closed its run {Run} before it ended; the host stopped its container.", service, id);
                return new SandboxResult(-1, "", "", false) { Refused = Gone };
            }
        }
        await reading;
        int? exitCode = null;
        try
        {
            exitCode = await command.ExitCodeAsync(cancel);
        }
        catch (InvalidOperationException) when (timedOut)
        {
            // the container was killed at the time limit, and its process's record with it
        }
        return new SandboxResult(exitCode ?? -1, Encoding.UTF8.GetString(stdout.GetBuffer(), 0, (int)stdout.Length), command.Errors, timedOut)
        {
            OutputTruncated = truncated || command.ErrorsTruncated,
        };
    }

    // the run's folder as the archive tar makes in the run's container as the run's account, sent in chunks
    private async Task CopyOutAsync(string container, Stream connection, CancellationToken cancel)
    {
        await using var tar = await processes.ExecAsync(container, ["tar", "-c", "-f", "-", "-C", Work, "."], new ExecOptions(RunAccount, null, Work), cancel);
        await tar.Input.DisposeAsync();
        await using var chunks = new HostRunProtocol.ChunkWriter(connection);
        await tar.Output.CopyToAsync(chunks, HostRunProtocol.MaxChunk, cancel);
        await chunks.EndAsync(cancel);
    }

    /// <summary>
    /// The body of <c>POST /containers/create</c> for a run's or a share's container: every option is the host's own. No network, the runs' account,
    /// a read-only root with an in-memory <c>/tmp</c>, every capability dropped, <c>no-new-privileges</c>, a small init, the limits, and the mounts
    /// named and no other; the first process's standard input is open for the host. It runs on <see cref="ContainerRuntime"/> under <see cref="AppArmor"/>, and its process
    /// limit is <paramref name="pids"/> with the allowance for gVisor's own processes under <c>runsc</c>.
    /// </summary>
    internal JsonObject Body(IReadOnlyList<string> command, IReadOnlyDictionary<string, string> labels, IReadOnlyList<string> binds, int memoryMb, double cpus, int pids,
        bool firstProcessInput)
    {
        var limits = Limits;
        var memory = memoryMb * 1024L * 1024L;
        var security = new JsonArray([.. limits.SecurityOptions.Select(o => (JsonNode)o)]);
        if (AppArmor is not null) security.Add(AppArmor);
        return new JsonObject
        {
            ["Image"] = Image,
            ["Cmd"] = new JsonArray([.. command.Select(c => (JsonNode)c)]),
            ["User"] = RunAccount,
            ["WorkingDir"] = Work,
            ["Env"] = new JsonArray(),
            ["NetworkDisabled"] = true,
            ["Labels"] = new JsonObject(labels.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)l.Value))),
            ["OpenStdin"] = firstProcessInput,
            ["StdinOnce"] = firstProcessInput,
            ["AttachStdin"] = firstProcessInput,
            ["AttachStdout"] = firstProcessInput,
            ["AttachStderr"] = firstProcessInput,
            ["Tty"] = false,
            ["HostConfig"] = new JsonObject
            {
                ["NetworkMode"] = "none",
                ["ReadonlyRootfs"] = true,
                ["Privileged"] = false,
                ["CapDrop"] = new JsonArray("ALL"),
                ["SecurityOpt"] = security,
                ["IpcMode"] = "private",
                ["Init"] = true,
                ["Memory"] = memory,
                ["MemorySwap"] = memory,
                ["NanoCpus"] = (long)(cpus * 1_000_000_000),
                ["PidsLimit"] = pids + limits.ProcessAllowance,
                ["Tmpfs"] = new JsonObject { ["/tmp"] = $"rw,nosuid,nodev,size={limits.TmpMb}m,mode=1777" },
                ["Binds"] = new JsonArray([.. binds.Select(b => (JsonNode)b)]),
                ["RestartPolicy"] = new JsonObject { ["Name"] = "no" },
                ["Runtime"] = ContainerRuntime,
            },
        };
    }

    /// <summary>The volume of a share: one per service and path, so one service's runs never read another's shares.</summary>
    internal string ShareVolume(string service, string path) =>
        $"{prefix}-share-{service}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32]}";

    private async Task EnsureImageAsync(CancellationToken cancel)
    {
        if (pulled) return;
        await pulling.WaitAsync(cancel);
        try
        {
            if (!await docker.ImageExistsAsync(Image!, cancel))
            {
                log.LogInformation("The host pulls the runtime image {Image} of sandboxed runs.", Image);
                if (BeforePull is not null) await BeforePull(Image!, cancel);
                await docker.PullAsync(Image!, cancel);
            }
            pulled = true;
        }
        finally
        {
            pulling.Release();
        }
    }

    private async Task RemoveQuietlyAsync(string? container, string? volume)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            if (container is not null) await docker.RemoveAsync(container, timeout.Token);
            if (volume is not null) await docker.RemoveVolumeAsync(volume, timeout.Token);
        }
        catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException or OperationCanceledException or IOException)
        {
            // recovery: the next start of the host removes what is left (CleanAsync)
            log.LogWarning(e, "The host could not remove the run's container {Container} or volume {Volume}; its next start removes them.", container, volume);
        }
    }

    // reads what is left of an archive the host did not use, so the caller, which writes all of it before it reads, gets its answer
    private static async Task DrainAsync(Stream archive)
    {
        try
        {
            await archive.CopyToAsync(Stream.Null);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException)
        {
            // the connection is gone or broken; nothing is answered on it
        }
    }

    private JsonObject Unavailable(string? why = null) => new()
    {
        ["unavailable"] = why ?? "The host service has no runtime image for sandboxed runs: its settings file names none (`runtime`, the image `runtime` of the release's images.json).",
    };

    private static JsonObject Error(string why) => new() { ["error"] = why };
}
