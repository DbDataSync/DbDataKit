using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The lock the host holds while it manages the containers (<see cref="HostLock"/>), as one the host can let go of and take again: a handover lets it
/// go for the next host and takes it back when the next host is refused. In its own container the host waits for the lock at its start, since the
/// host it takes over from holds it until the handover.
/// </summary>
public sealed class HostLockHold(string folders) : IDisposable
{
    private IDisposable? held;

    /// <summary>Whether the lock is held.</summary>
    public bool Held => held is not null;

    /// <summary>Takes the lock now, or fails as <see cref="HostLock.Acquire"/> does.</summary>
    public void Take() => held ??= HostLock.Acquire(folders);

    /// <summary>
    /// Takes the lock, trying again every second while another host holds it, until <paramref name="limit"/> (forever when null) or
    /// <paramref name="cancel"/>; <paramref name="waiting"/> is told once, and then every minute, that the host waits.
    /// </summary>
    public async Task WaitAsync(TimeSpan? limit, Action<TimeSpan> waiting, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        var told = TimeSpan.MinValue;
        while (true)
        {
            try
            {
                Take();
                return;
            }
            catch (HostUpgradeException) when (limit is null || clock.Elapsed < limit)
            {
                if (clock.Elapsed - told >= TimeSpan.FromMinutes(1) || told == TimeSpan.MinValue)
                {
                    told = clock.Elapsed;
                    waiting(clock.Elapsed);
                }
                await Task.Delay(TimeSpan.FromSeconds(1), cancel);
            }
        }
    }

    /// <summary>Lets the lock go.</summary>
    public void Release()
    {
        held?.Dispose();
        held = null;
    }

    public void Dispose() => Release();
}

/// <summary>How a handover ended, for the command that asked for it.</summary>
/// <param name="HandedOver">True when the next host became ready and took the services over; false when it was refused and this host runs on.</param>
/// <param name="Next">The next host's container.</param>
/// <param name="Image">The image the next host ran.</param>
/// <param name="Took">From the start of the handover to its end.</param>
/// <param name="Message">What happened, in words.</param>
public sealed record HostHandoverResult(bool HandedOver, string Next, string Image, TimeSpan Took, string Message);

/// <summary>A handover <c>serve</c> runs: to <paramref name="Image"/>, telling <paramref name="Progress"/> each step, with the work it carries.</summary>
public sealed record HandoverRequest(string Image, Action<string> Progress, HandoverWork? Work)
{
    /// <summary>How long the next host may take to become ready; the host's default when null.</summary>
    public TimeSpan? Limit { get; init; }
}

/// <summary>
/// What a handover does with the services stopped, before the next host starts, and how it is undone when the next host is refused: an upgrade to a
/// release keeps its way back and writes the release's images into the settings (<see cref="HostUpgrade.UpgradeAsync"/>), and a refused next host
/// has the upgrade rolled back; a rollback puts the way back in place and leaves it there. Each step is told what to say.
/// </summary>
/// <param name="Prepare">Runs with every service's lock held and every service stopped.</param>
/// <param name="Undo">Runs when the next host is refused, with the locks held again; null puts the handover's own copies back.</param>
public sealed record HandoverWork(Func<Action<string>, CancellationToken, Task> Prepare, Func<Action<string>, CancellationToken, Task>? Undo);

/// <summary>
/// A handover from the running host to a host of another image: this host stops the services, keeps the way back, lets the lock go and starts the
/// next host under the other of its two names; the next host takes the lock, starts the services and becomes ready, which the platform's health check
/// reports. A next host that is not ready within the limit is removed, and this host takes the lock back, puts the way back in place and starts the
/// services again. Run inside <c>serve</c> with its watch stopped (<see cref="HostUpgrades.HandOverAsync"/>); once the next host is ready, <c>serve</c>
/// removes its own container, so the platform's restart policy does not bring it back.
/// The way back of a handover is the host image of before and a copy of the settings file and of each service's host folder in
/// <c>&lt;folders&gt;/host-container/way-back/</c>; a handover with a release keeps the upgrade's way back as well (<see cref="HandoverWork"/>,
/// <see cref="HostUpgrade"/>), and a refused next host has the upgrade rolled back.
/// Design: docs/host-service.md#a-handover
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class HostHandover(HostSettings settings, string settingsPath, IServiceContainers platform, IHostContainers hosts, ILogger? log = null)
{
    private readonly ILogger log = log ?? NullLogger.Instance;

    /// <summary>How often the host looks at the next host's health while it waits.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The folder of the way back in the host's folders.</summary>
    public static string WayBackIn(string folders) => Path.Combine(HostContainerRecord.FolderIn(folders), "way-back");

    /// <summary>
    /// Hands the services over from the host in the container <paramref name="self"/> to a host of <paramref name="image"/>, waiting
    /// <paramref name="limit"/> for it to become ready. <paramref name="held"/> is the lock this host holds; it is held again when the handover is
    /// refused. <paramref name="progress"/> hears each step.
    /// </summary>
    public async Task<HostHandoverResult> RunAsync(string self, string image, TimeSpan limit, HostLockHold held, Action<string> progress, CancellationToken cancel,
        HandoverWork? work = null)
    {
        var clock = Stopwatch.StartNew();
        void Say(string text)
        {
            log.LogInformation("{Step}", text);
            progress(text);
        }

        // the image is on the machine, or pulled now, before anything stops
        if (await platform.ImageAsync(image, cancel) is null)
        {
            Say($"The host pulls the image {image}.");
            await platform.PullAsync(image, cancel);
            if (await platform.ImageAsync(image, cancel) is null) throw new HostUpgradeException($"The image {image} is not on {platform.Name} after the pull, so the host hands nothing over.");
        }
        var next = HostContainerSpec.OtherName(settings.Prefix, self);
        if (await platform.FindAsync(next, cancel) is { } left)
        {
            if (left.Labels.GetValueOrDefault(HostContainerSpec.SelfLabel) != settings.Prefix)
                throw new HostUpgradeException($"A container named {next} is on {platform.Name}, and it is not a host container of this machine, so the host hands nothing over. Remove or rename it.");
            Say($"The host removes the container {next}, which an earlier handover left.");
            await platform.RemoveAsync(left.Id, cancel);
        }

        // every service's lock, before anything stops: a command that works on a service (key rotate, the state commands) ends first, and none
        // starts while the services stop and their folders are copied; the next host takes them again at its start
        var wayBack = WayBackIn(settings.Folders);
        using (await TakeServiceLocksAsync(Say, cancel))
        {
            await StopServicesAsync(Say, cancel);
            KeepWayBack(wayBack);
            Say($"The host keeps the way back: the host image it runs, and copies of {settingsPath} and of the services' host folders in {wayBack}.");
            if (work is not null)
            {
                try
                {
                    await work.Prepare(Say, cancel);
                }
                catch (Exception e) when (e is HostUpgradeException or HostSettingsException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    // nothing was handed over: the settings and the host folders are put back, and serve starts the services again
                    RestoreWayBack(wayBack);
                    throw new HostUpgradeException($"{e.Message} The host hands nothing over: {settingsPath} and the services' host folders are as they were.", e);
                }
            }
        }

        held.Release();
        var spec = HostContainerSpec.For(settings, settingsPath, next, image);
        var id = await hosts.CreateAsync(spec, cancel);
        await platform.StartAsync(id, cancel);
        Say($"The host started the next host in the container {next} ({image}); it waits up to {HostContainerSelf.Seconds(limit)} for it to become ready.");

        var waited = Stopwatch.StartNew();
        var lastSaid = TimeSpan.Zero;
        ServiceContainer? seen = null;
        while (waited.Elapsed < limit)
        {
            seen = await platform.FindAsync(id, cancel);
            if (seen is { State: ServiceContainerState.Running, Health: "healthy" })
            {
                var took = clock.Elapsed;
                Say($"The next host in {next} is ready after {HostContainerSelf.Seconds(waited.Elapsed)}: it holds the lock and the services answer. The handover took {HostContainerSelf.Seconds(took)}.");
                return new HostHandoverResult(true, next, image, took, $"The host in {next} ({image}) runs the services now; the host in {self} removes its own container.");
            }
            if (waited.Elapsed - lastSaid >= TimeSpan.FromSeconds(15))
            {
                lastSaid = waited.Elapsed;
                Say($"The next host in {next} is {Describe(seen)} after {HostContainerSelf.Seconds(waited.Elapsed)}.");
            }
            await Task.Delay(Poll, cancel);
        }

        // refused: the next host goes, this host takes the lock back and puts the way back in place, then serve starts the services again
        var why = $"the next host in {next} was not ready within {HostContainerSelf.Seconds(limit)} ({Describe(seen)})";
        log.LogWarning("The handover to {Image} is refused: {Why}. The host removes {Next} and goes back.", image, why, next);
        progress($"The handover is refused: {why}. The host removes {next} and goes back.");
        await platform.RemoveAsync(id, cancel);
        await held.WaitAsync(TimeSpan.FromMinutes(1), _ => progress("The host waits for the lock the next host held."), cancel);
        using (await TakeServiceLocksAsync(Say, cancel))
        {
            await StopServicesAsync(Say, cancel);
            if (work?.Undo is { } undo)
            {
                try
                {
                    await undo(Say, cancel);
                }
                catch (Exception e) when (e is HostUpgradeException or HostSettingsException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    // recovery: the host puts its own copies back
                    log.LogError(e, "Undoing the handover's work failed: {Problem}. The host puts its own copies of the settings and the host folders back.", e.Message);
                    progress($"Undoing the handover's work failed: {e.Message} The host puts its own copies of {settingsPath} and the services' host folders back.");
                    RestoreWayBack(wayBack);
                }
            }
            else RestoreWayBack(wayBack);
        }
        Say($"The host put the way back in place, and it starts the services again.");
        return new HostHandoverResult(false, next, image, clock.Elapsed, $"The handover to {image} is refused: {why}. The host in {self} runs the services again on its own image.");
    }

    // each service's lock (ServiceLock), waiting up to its limit for a command that holds one; refuses the handover when one is still held then
    private async Task<IDisposable> TakeServiceLocksAsync(Action<string> say, CancellationToken cancel)
    {
        var locks = new Locks();
        try
        {
            foreach (var service in settings.Services)
            {
                if (ServiceLock.TryTake(settings.Folders, service.Name) is not { } taken)
                {
                    say($"The host waits for the {service.Name}'s lock {ServiceLock.PathOf(settings.Folders, service.Name)}, which a dbdatakit command holds.");
                    taken = await ServiceLock.TakeAsync(settings.Folders, service.Name, ServiceLock.Wait, cancel)
                        ?? throw new HostUpgradeException($"A dbdatakit command kept the {service.Name}'s lock {ServiceLock.PathOf(settings.Folders, service.Name)} for {ServiceLock.Wait.TotalMinutes:0} minutes, so the host hands nothing over; run the handover again once it ends.");
                }
                locks.Add(taken);
            }
            return locks;
        }
        catch
        {
            locks.Dispose();
            throw;
        }
    }

    private sealed class Locks : List<IDisposable>, IDisposable
    {
        public void Dispose()
        {
            foreach (var held in this) held.Dispose();
            Clear();
        }
    }

    private static string Describe(ServiceContainer? seen) => seen switch
    {
        null => "gone",
        { State: ServiceContainerState.Running } => $"running, {seen.Health ?? "with no health check"}" + (seen.RestartCount > 0 ? $", started again {seen.RestartCount} times" : ""),
        _ => $"{seen.State.ToString().ToLowerInvariant()} (exit code {seen.ExitCode}" + (seen.RestartCount > 0 ? $", started again {seen.RestartCount} times)" : ")"),
    };

    // every service, the console last as an upgrade stops them; the state container and the egress sidecar keep running, since the next host adopts them
    private async Task StopServicesAsync(Action<string> say, CancellationToken cancel)
    {
        foreach (var service in settings.Services.Reverse())
        {
            var found = await platform.FindAsync($"{settings.Prefix}-{service.Name}", cancel);
            if (found is not { State: ServiceContainerState.Running } || found.Host != settings.Prefix) continue;
            say($"The host stops the {service.Name}'s container {found.Name}.");
            await platform.StopAsync(found.Id, ServiceHost.StopSeconds, cancel);
        }
    }

    private void KeepWayBack(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.Copy(settingsPath, Path.Combine(folder, DbDataKit.Hosting.Startup.HostFolderNames.SettingsFile));
        foreach (var service in settings.Services)
            HostFolderCopy.Copy(Path.Combine(settings.Folders, service.Name), Path.Combine(folder, "folders", service.Name));
    }

    private void RestoreWayBack(string folder)
    {
        var copy = Path.Combine(folder, DbDataKit.Hosting.Startup.HostFolderNames.SettingsFile);
        var temporary = settingsPath + ".new";
        File.Copy(copy, temporary, overwrite: true);
        File.SetUnixFileMode(temporary, File.GetUnixFileMode(settingsPath));
        File.Move(temporary, settingsPath, overwrite: true);
        foreach (var service in settings.Services)
        {
            var folders = Path.Combine(folder, "folders", service.Name);
            if (Directory.Exists(folders)) HostFolderCopy.Replace(folders, Path.Combine(settings.Folders, service.Name));
        }
    }
}

/// <summary>
/// The control socket of a host in its own container (<see cref="HostContainerSelf.ControlSocket"/>), inside that container only: <c>dbdatakit host
/// handover</c>, run in the container through the machine's <c>dbdatakit</c> command, sends one request as a line of JSON, and <c>serve</c> answers
/// with lines of JSON, each <c>{"progress": "..."}</c> while it works and <c>{"result": {...}}</c> last.
/// Design: docs/host-service.md#a-handover
/// </summary>
public static class HostControl
{
    /// <summary>Sends <paramref name="request"/> to the host's control socket and returns the result, handing each progress line to <paramref name="progress"/>.</summary>
    public static async Task<JsonObject> AskAsync(string socket, JsonObject request, Action<string> progress, CancellationToken cancel)
    {
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await client.ConnectAsync(new UnixDomainSocketEndPoint(socket), cancel);
        await using var stream = new NetworkStream(client, ownsSocket: false);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(request.ToJsonString() + "\n"), cancel);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync(cancel) is { } line)
        {
            if (JsonNode.Parse(line) is not JsonObject answer) continue;
            if (answer["progress"] is JsonValue said && said.TryGetValue<string>(out var text)) progress(text);
            else if (answer["result"] is JsonObject result) return result;
        }
        throw new IOException($"The host closed its control socket {socket} before it gave the result.");
    }

    /// <summary>
    /// Serves the control socket until <paramref name="stop"/>: each connection's request goes to <paramref name="answer"/>, which may say how it goes
    /// through the writer it is given before it returns the result, and what to do once the command has read it (or 5 seconds later): a host that
    /// handed over removes its own container then, which ends the command's connection with it.
    /// </summary>
    public static async Task ServeAsync(string socket, Func<JsonObject, Action<string>, CancellationToken, Task<(JsonObject Result, Func<Task>? After)>> answer, ILogger log, CancellationToken stop)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(socket)!);
        if (File.Exists(socket)) File.Delete(socket);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socket));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(socket, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        listener.Listen(4);
        while (!stop.IsCancellationRequested)
        {
            Socket accepted;
            try
            {
                accepted = await listener.AcceptAsync(stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            _ = Task.Run(async () =>
            {
                using var connection = accepted;
                await using var stream = new NetworkStream(connection, ownsSocket: false);
                var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                var gate = new Lock();
                void Write(JsonObject line)
                {
                    lock (gate)
                    {
                        try
                        {
                            writer.WriteLine(line.ToJsonString());
                        }
                        catch (IOException)
                        {
                            // the command went away; the work goes on and its outcome is in the host's log
                        }
                    }
                }
                Func<Task>? after = null;
                try
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var line = await reader.ReadLineAsync(stop);
                    var request = line is null ? null : JsonNode.Parse(line) as JsonObject;
                    var (result, then) = request is null
                        ? (new JsonObject { ["error"] = "the request is not one line of JSON" }, null)
                        : await answer(request, text => Write(new JsonObject { ["progress"] = text }), stop);
                    after = then;
                    Write(new JsonObject { ["result"] = result });
                    // the command reads the result and closes its end; what comes after the answer waits for that, or for 5 seconds
                    await reader.ReadLineAsync(stop).AsTask().WaitAsync(TimeSpan.FromSeconds(5), stop);
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException or TimeoutException or OperationCanceledException or SocketException)
                {
                    // recovery: that request ended early
                    log.LogDebug(e, "A request on the host's control socket ended early: {Problem}", e.Message);
                }
                if (after is not null) await after();
            }, CancellationToken.None);
        }
    }
}
