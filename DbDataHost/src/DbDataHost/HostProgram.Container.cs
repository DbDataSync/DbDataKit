using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Host;
using DbDataKit.Sandbox;
using DbDataKit.VmKeeper;
using Microsoft.Extensions.Logging;

namespace DbDataHost;

/// <summary>
/// The host in its own image: <c>container install</c> creates the host's container from the settings, <c>container wrapper</c> prints the machine's
/// <c>dbdatakit</c> command, <c>container health</c> is the container's health check, <c>container handover</c> asks the host in its container to hand over to
/// another image, <c>container platform</c> says which container platform the program reaches, and <c>container apparmor</c> prints the AppArmor profile
/// install.sh loads where Podman uses AppArmor. The parts of <c>serve</c> that only a host in its own
/// container runs are here too: its readiness and record, its control socket, the keeper's channel beside it, and the journal read from its log.
/// Design: docs/host-service.md#the-host-in-its-own-image
/// </summary>
public static partial class HostProgram
{
    private const string HostUsage =
        "Usage: dbdatakit container install [--image <image>] [--wait <seconds>] [--settings <file>]   (in a container of the host image: creates and starts the host's container; --wait 0 does not wait)\n" +
        "       dbdatakit container wrapper [--image <image>] [--settings <file>]   (prints the machine's dbdatakit command; with --image it runs that image before the host's first start)\n" +
        "       dbdatakit container handover --image <image> [--wait <seconds>]   (in the host's container: hands the services over to a host of another image)\n" +
        "       dbdatakit container health   (in the host's container: 0 when the host is ready)\n" +
        "       dbdatakit container platform [--settings <file>]   (the container platform this program reaches)\n" +
        "       dbdatakit container apparmor   (prints the AppArmor profile of the containers on Podman, which install.sh writes to " + HostAppArmor.ProfilePath + ")";

    /// <summary>How long <c>container install</c> waits for the host to become ready, unless <c>--wait</c> says otherwise: its first start pulls the images and starts the services.</summary>
    public const int InstallWaitSeconds = 900;

    /// <summary>How long a handover waits for the next host to become ready, unless <c>--wait</c> says otherwise.</summary>
    public const int HandoverWaitSeconds = 600;

    private static async Task<int> HostAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop, ILoggerFactory? logging)
    {
        var verb = args.Length > 1 ? args[1] : "";
        if (verb is not ("install" or "wrapper" or "health" or "handover" or "platform" or "apparmor"))
        {
            await error.WriteLineAsync($"dbdatakit: container takes install, wrapper, handover, health, platform or apparmor.\n{HostUsage}");
            return 2;
        }
        var path = HostSettingsFile.MachineDefaultPath;
        string? image = null;
        int? wait = null;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length && verb is "install" or "wrapper" or "platform") path = args[++i];
            else if (args[i] == "--image" && i + 1 < args.Length && verb is "install" or "handover" or "wrapper") image = args[++i];
            else if (args[i] == "--wait" && i + 1 < args.Length && verb is "install" or "handover"
                && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is >= 0 and <= 86400 && (seconds > 0 || verb == "install"))
            {
                wait = seconds;
                i++;
            }
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of host {verb}.\n{HostUsage}");
                return 2;
            }
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host runs from its image on Linux.");
            return 2;
        }
        if (verb == "apparmor")
        {
            await output.WriteAsync(HostAppArmor.Profile);
            return 0;
        }
        if (verb == "health")
        {
            if (File.Exists(HostContainerSelf.ReadyFile)) return 0;
            await error.WriteLineAsync("dbdatakit: the host in this container is not ready: it waits for the lock, or its services do not answer yet.");
            return 1;
        }
        if (verb == "handover") return await HandoverAsync(image, wait ?? HandoverWaitSeconds, output, error, stop);

        HostSettings? settings = null;
        try
        {
            if (verb is not ("wrapper" or "platform") || File.Exists(path)) settings = HostSettingsFile.Load(path);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        if (verb == "wrapper")
        {
            // with --image, the script runs that image with the options the settings give the host's container until the host's record is there
            if (image is not null && settings is null)
            {
                await error.WriteLineAsync($"dbdatakit: {HostSettingsFile.Describe(path)} is not there, and container wrapper --image runs the host's container with the options its settings give it; write the settings first (dbdatakit settings init).");
                return 1;
            }
            var installed = image is null ? null
                : new HostContainerRecord(HostContainerSpec.FirstName(settings!.Prefix), image, HostContainerSpec.For(settings, path, HostContainerSpec.FirstName(settings.Prefix), image).RunOptions);
            await output.WriteAsync(HostContainerSpec.Wrapper(settings?.Folders ?? HostSettingsFile.DefaultFolders, installed));
            return 0;
        }
        // with no settings file, `container platform` asks Docker's socket: it checks that a container reaches the platform before anything is installed
        var socket = settings?.Platform ?? DockerApi.DockerSocket;
        using var docker = new DockerApi(socket);
        var platform = new DockerServiceContainers(docker);
        string? problem = null, described = null;
        try
        {
            // the platform's version, read through the socket: a refusal names its cause (SELinux refuses the connection with "Permission denied")
            described = await platform.DescribeAsync(stop);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException or ContainerPlatformUnavailableException
            or InvalidOperationException)
        {
            problem = e.InnerException is { } inner ? $"{e.Message} {inner.Message}" : e.Message;
        }
        if (problem is not null)
        {
            await error.WriteLineAsync($"dbdatakit: the container platform's socket {socket} cannot be used from here ({problem}): mount it at the same path (`--volume {socket}:{socket}`), " +
                $"and on a machine that enforces SELinux run the container with `--security-opt {HostContainerSpec.SelinuxOption}`.");
            return 1;
        }
        if (verb == "platform")
        {
            await output.WriteLineAsync(described);
            return 0;
        }
        return await InstallAsync(settings!, path, platform, image, wait ?? InstallWaitSeconds, output, error, stop);
    }

    /// <summary>
    /// <c>container install</c>, run in a short-lived container of the host image with the platform's socket and the host's folders mounted: creates the
    /// host's container from the settings on this image (or the one <c>--image</c> names) and starts it, then waits until it is ready.
    /// </summary>
    private static async Task<int> InstallAsync(HostSettings settings, string path, DockerServiceContainers platform, string? image, int wait, TextWriter output, TextWriter error, CancellationToken stop)
    {
        var running = await platform.HostsAsync(settings.Prefix, stop);
        if (running.Count > 0)
        {
            await error.WriteLineAsync($"dbdatakit: the host of this machine has its container already ({string.Join(", ", running.Select(r => $"{r.Name}, {r.State.ToString().ToLowerInvariant()}"))}). " +
                $"A host of another image takes over by a handover: dbdatakit container handover --image <image>.");
            return 1;
        }
        if (image is null)
        {
            // the image of the container this command runs in: the machine's command names it, else the platform names the container by its host name
            image = Environment.GetEnvironmentVariable(HostContainerSpec.ImageVariable) is { Length: > 0 } named ? named
                : await platform.FindAsync(Environment.MachineName, stop) is { ImageId: { } own } ? own : null;
            if (image is null)
            {
                await error.WriteLineAsync("dbdatakit: this command does not run in a container of the host image the platform knows, so name the image with --image <image>.");
                return 1;
            }
        }
        else if (await platform.ImageAsync(image, stop) is null)
        {
            await platform.PullAsync(image, stop);
        }
        var spec = HostContainerSpec.For(settings, path, HostContainerSpec.FirstName(settings.Prefix), image);
        var id = await platform.CreateAsync(spec, stop);
        await platform.StartAsync(id, stop);
        await output.WriteLineAsync($"Started the host service in the container {spec.Name} ({image}), from {HostSettingsFile.Describe(path)}; it starts the services and becomes ready, which takes some minutes at its first start.");
        if (wait == 0) return 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var said = TimeSpan.Zero;
        while (clock.Elapsed < TimeSpan.FromSeconds(wait))
        {
            var seen = await platform.FindAsync(id, stop);
            if (seen is { State: ServiceContainerState.Running, Health: "healthy" })
            {
                await output.WriteLineAsync($"The host service is ready after {HostContainerSelf.Seconds(clock.Elapsed)}.");
                return 0;
            }
            if (clock.Elapsed - said >= TimeSpan.FromSeconds(30))
            {
                said = clock.Elapsed;
                await output.WriteLineAsync($"The host in {spec.Name} is {(seen is null ? "gone" : $"{seen.State.ToString().ToLowerInvariant()}, {seen.Health ?? "no health yet"}")} after {HostContainerSelf.Seconds(clock.Elapsed)}.");
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stop);
        }
        await error.WriteLineAsync($"dbdatakit: the host in {spec.Name} is not ready after {wait} s; its log says why: docker logs {spec.Name}. The container stays, and the platform keeps it running.");
        return 1;
    }

    /// <summary><c>container handover</c>: asks <c>serve</c> in this container, through its control socket, for a handover, and prints each step.</summary>
    private static async Task<int> HandoverAsync(string? image, int wait, TextWriter output, TextWriter error, CancellationToken stop)
    {
        if (image is null)
        {
            await error.WriteLineAsync($"dbdatakit: container handover names the next host's image with --image <image>.\n{HostUsage}");
            return 2;
        }
        if (HostContainerSelf.Name is null || !File.Exists(HostContainerSelf.ControlSocket))
        {
            await error.WriteLineAsync("dbdatakit: container handover runs in the host's container, where serve takes it: run it through the machine's dbdatakit command.");
            return 1;
        }
        JsonObject result;
        try
        {
            result = await HostControl.AskAsync(HostContainerSelf.ControlSocket, new JsonObject { ["handover"] = new JsonObject { ["image"] = image, ["wait"] = wait } },
                text => output.WriteLine(text), stop);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or System.Text.Json.JsonException)
        {
            await error.WriteLineAsync($"dbdatakit: the host's control socket did not answer: {e.Message}");
            return 1;
        }
        if (result["error"] is JsonValue problem)
        {
            await error.WriteLineAsync($"dbdatakit: {problem.GetValue<string>()}");
            return 1;
        }
        await output.WriteLineAsync(result["message"]?.GetValue<string>());
        return result["handedOver"]?.GetValue<bool>() == true ? 0 : 1;
    }

    /// <summary>
    /// The parts of <c>serve</c> for a host in its own container: its control socket, which takes the machine's commands that change what the host runs
    /// (a handover, an upgrade, its rollback and finish, reading the settings again), and the keeper's channel when the settings name one. They run until
    /// <paramref name="stop"/>. <paramref name="answered"/> is called once a command whose work handed the host over has read its answer.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    [DbDataKit.Failures.FailureEdge("the container parts' loops")]
    private static Task[] StartContainerParts(HostSettings settings, HostUpgrades upgrades, Action answered, ILoggerFactory loggers, CancellationToken stop)
    {
        var log = loggers.CreateLogger("DbDataKit.Host.HostContainer");
        var control = HostControl.ServeAsync(HostContainerSelf.ControlSocket, async (request, progress, cancel) =>
        {
            JsonObject answer;
            if (request["handover"] is JsonObject asked)
            {
                if (asked["image"] is not JsonValue named || !named.TryGetValue<string>(out var image))
                    return (new JsonObject { ["error"] = "the request names no handover with its image" }, null);
                var limit = TimeSpan.FromSeconds(asked["wait"] is JsonValue w && w.TryGetValue<int>(out var seconds) ? seconds : HandoverWaitSeconds);
                try
                {
                    var result = await upgrades.HandOverAsync(image, limit, progress);
                    answer = new JsonObject
                    {
                        ["handedOver"] = result.HandedOver, ["next"] = result.Next, ["image"] = result.Image,
                        ["seconds"] = Math.Round(result.Took.TotalSeconds, 1), ["message"] = result.Message,
                    };
                }
                catch (Exception e) when (e is HostUpgradeException or IOException or UnauthorizedAccessException or InvalidOperationException or ContainerPlatformUnavailableException)
                {
                    DbDataKit.Failures.FailureLog.Fail(log, e, $"the handover to {image}");
                    return (new JsonObject { ["error"] = $"the handover to {image} could not run: {e.Message}" }, null);
                }
            }
            else
            {
                try
                {
                    answer = await upgrades.AskAsync(request, progress, cancel);
                    // in the keeper's VM, the seed's record of the release the host runs follows a rollback, and a kept upgrade leaves no way back;
                    // it is written here, before a handover's answer lets this container go
                    if (answer["ok"]?.GetValue<bool>() == true && new GuestSeed() is { InVm: true } seed)
                    {
                        if (request["rollback"] is JsonObject) seed.RolledBack();
                        else if (request["finish"] is JsonObject) seed.Finished();
                    }
                }
                catch (Exception e) when (e is HostUpgradeException or HostSettingsException or IOException or UnauthorizedAccessException or InvalidOperationException
                    or ContainerPlatformUnavailableException)
                {
                    DbDataKit.Failures.FailureLog.Fail(log, e, "a request on the host's control socket");
                    return (new JsonObject { ["error"] = e.Message }, null);
                }
            }
            return (answer, answer["handedOver"]?.GetValue<bool>() == true ? () => { answered(); return Task.CompletedTask; } : null);
        }, log, stop);
        if (settings.Channel is not { } channel) return [control];
        var channelLog = new LogWriter(loggers.CreateLogger("DbDataKit.VmKeeper.GuestChannel"));
        return [control, Task.Run(async () =>
        {
            if (!await ServeChannelAsync(channel.From, channelLog, stop, waitForPort: true))
                log.LogError("The host does not serve the keeper's channel; the reason is above.");
        }, CancellationToken.None)];
    }

    // the handover serve runs for its upgrades, with the settings it runs on at that moment
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static Func<HandoverRequest, CancellationToken, Task<HostHandoverResult>> HandoverOf(string self, Func<HostUpgrades> upgrades, string path,
        DockerServiceContainers containers, HostLockHold held, ILoggerFactory loggers) =>
        (asked, ct) => new HostHandover(upgrades().Settings, path, containers, containers, loggers.CreateLogger<HostHandover>())
            .RunAsync(self, asked.Image, asked.Limit ?? TimeSpan.FromSeconds(HandoverWaitSeconds), held, asked.Progress, ct, asked.Work);

    /// <summary>
    /// Removes the container of a host that handed over, once the next host runs the services: removed, not stopped, so the platform's restart policy
    /// does not bring it back. The removal ends this program.
    /// </summary>
    private static async Task RemoveOwnContainerAsync(string self, HostHandoverResult result, DockerServiceContainers platform, ILogger log)
    {
        log.LogInformation("The host removes its own container {Container}: the host in {Next} runs the services.", self, result.Next);
        try
        {
            if (await platform.FindAsync(self, CancellationToken.None) is { } own) await platform.RemoveAsync(own.Id, CancellationToken.None);
        }
        catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException or HttpRequestException)
        {
            // recovery: the host ends all the same, and the line says how to remove the container
            log.LogError(e, "The host could not remove its own container {Container}: {Problem}. Remove it: docker rm -f {Container}", self, e.Message, self);
        }
    }

    /// <summary>
    /// Marks the host in its container ready once each service it started runs and its health check passes (a service with none counts once it runs):
    /// the platform's health check of the container then passes, and the host writes its record (<see cref="HostContainerRecord"/>), which names this
    /// container and its image for the machine's <c>dbdatakit</c> command.
    /// </summary>
    private static async Task MarkReadyAsync(string self, HostSettings settings, string path, ServiceHost host, DockerServiceContainers platform, ILogger log, CancellationToken cancel)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (true)
            {
                var statuses = await host.StatusAsync(cancel);
                if (statuses.All(s => s.State == ServiceContainerState.Running && s.Health is null or "healthy")) break;
                await Task.Delay(TimeSpan.FromSeconds(1), cancel);
            }
            var own = await platform.FindAsync(self, cancel)
                ?? throw new InvalidOperationException($"The platform does not know the container {self}, which this host runs in.");
            var image = own.ImageId ?? throw new InvalidOperationException($"The platform does not say which image the container {self} runs.");
            new HostContainerRecord(self, image, HostContainerSpec.For(settings, path, self, image).RunOptions).Write(settings.Folders);
            log.LogInformation("The host in {Container} is ready after {Seconds}: it holds the lock and its services answer.", self, HostContainerSelf.Seconds(clock.Elapsed));
            Directory.CreateDirectory(Path.GetDirectoryName(HostContainerSelf.ReadyFile)!);
            await File.WriteAllTextAsync(HostContainerSelf.ReadyFile, DateTimeOffset.UtcNow.ToString("O") + "\n", cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ContainerPlatformUnavailableException)
        {
            // recovery: the host serves on; its service manager sees it as not ready
            log.LogError(e, "The host in {Container} could not mark itself ready: {Problem}", self, e.Message);
        }
    }

    /// <summary>
    /// <c>journal</c> in the host's container: the host's entries from the container's log, read through the platform's API, printed as the systemd
    /// journal's JSON lines (<see cref="HostContainerJournal"/>): those after <paramref name="after"/> when given (a cursor of another container gives
    /// all of this one, the host that took over), else from <paramref name="since"/>, else from the machine's start with <paramref name="boot"/>, else
    /// only new ones; then each new entry until the container ends or the command is stopped.
    /// </summary>
    private static async Task<int> ContainerJournalAsync(string self, bool boot, string? after, DateTimeOffset? since, bool follow, TextWriter output, TextWriter error, CancellationToken stop)
    {
        HostSettings settings;
        try
        {
            settings = HostSettingsFile.Load(HostSettingsFile.MachineDefaultPath);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        using var docker = new DockerApi(settings.Platform);
        var platform = new DockerServiceContainers(docker);
        if (await platform.FindAsync(self, stop) is not { } own)
        {
            await error.WriteLineAsync($"dbdatakit: the platform does not know the container {self}, which this host runs in.");
            return 1;
        }
        var cursor = after is null ? null : HostContainerJournal.ParseCursor(after);
        DateTimeOffset? from = cursor is { } c ? (c.Container == own.Id ? c.Time : null)
            : since ?? (boot ? BootTime() : after is null ? DateTimeOffset.UtcNow : null);
        try
        {
            await foreach (var line in platform.ReadAsync(own.Id, from, follow, stop))
            {
                if (cursor is { } at && at.Container == own.Id && !HostContainerJournal.After(line, at)) continue;
                await output.WriteLineAsync(HostContainerJournal.Line(HostContainerJournal.Read(own.Id, line)));
                await output.FlushAsync(stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        return 0;
    }

    // the machine's start, from the kernel's own count (btime in /proc/stat, seconds since 1970); now when it cannot be read
    private static DateTimeOffset BootTime()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/stat"))
                if (line.StartsWith("btime ", StringComparison.Ordinal) && long.TryParse(line[6..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                    return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (IOException)
        {
        }
        return DateTimeOffset.UtcNow;
    }

    /// <summary>A writer whose each line becomes an entry of the host's log, so what the keeper's channel says reaches the host's record.</summary>
    private sealed class LogWriter(ILogger log) : TextWriter
    {
        private readonly StringBuilder line = new();
        private readonly Lock gate = new();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            lock (gate)
            {
                if (value == '\n')
                {
                    log.LogInformation("{Line}", line.ToString().TrimEnd('\r'));
                    line.Clear();
                }
                else line.Append(value);
            }
        }
    }
}
