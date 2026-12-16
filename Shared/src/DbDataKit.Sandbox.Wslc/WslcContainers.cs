using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using DbDataKit.Sandbox.Relay;
using Microsoft.WSL.Containers;

namespace DbDataKit.Sandbox.Wslc;

/// <summary>
/// wslc (WSL's containers) as the sandbox launcher's container platform on Windows. A wslc session is a lightweight virtual machine and takes
/// seconds to start, so the launcher keeps one session running (<see cref="StartSession"/>) and starts a fresh container in it for each run.
/// Every option of the container is the launcher's own:
/// <list type="bullet">
/// <item>no network (networking <c>None</c>: the container has only a loopback);</item>
/// <item>every capability dropped, and never <c>Privileged</c> or an added capability;</item>
/// <item>the run's folder at <c>/work</c> and each <c>readOnly</c> folder read-only at <c>/input/&lt;path&gt;</c>, and no other Windows folder;</item>
/// <item>the request's command and variables, with <c>/work</c> as the working folder.</item>
/// </list>
/// A request that names a relay (<see cref="SandboxRequest.Relay"/>) gets the relay program as its container's first process, with the launcher's
/// relay folder read-only at <see cref="SandboxRelay.ProgramInside"/> and no variable of the request; once the relay listens, the request's command
/// starts as a second process in the same container, and its exit is the run's. The relay's standard input and output carry the run's connections,
/// which the launcher connects to the socket the caller listens on in the run's folder (<see cref="RelayChannel"/>), so the container keeps no network.
/// wslc's API has no account, read-only root, or memory, CPU or process limit per container. A container runs as its image's <c>USER</c>, so the
/// launcher refuses an image that runs as root or that sets an entry point of its own (the request's command would only be its arguments); the
/// session's memory and CPUs (<see cref="SandboxSessionSettings"/>) are what all the runs share; the launcher keeps each run's time limit itself.
/// Design: docs/sandbox.md#windows-wslc
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class WslcContainers : ISandboxContainers, IDisposable
{
    /// <summary>The prefix of every container the launcher names: the run's id follows it, so a container a crash left behind is found by its run folder.</summary>
    public const string ContainerPrefix = "dbdatakit-run-";

    // wslc gives a container the proxy settings of Windows unless its environment sets them; the launcher sets them empty, so a run, which has no
    // network, does not learn the machine's proxy either
    private static readonly string[] ProxyVariables = ["HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY"];

    private readonly SandboxSessionSettings settings;
    private readonly SandboxLauncherSettings launcher;
    private readonly ILogger log;
    private readonly ConcurrentDictionary<string, Run> runs = new(StringComparer.Ordinal);
    private Session? session;

    /// <param name="settings">The session the launcher keeps.</param>
    /// <param name="launcher">The launcher's settings: its <c>shared</c> folder and the most output it keeps of a run.</param>
    /// <param name="logger">Where the platform logs what it removes.</param>
    public WslcContainers(SandboxSessionSettings settings, SandboxLauncherSettings launcher, ILogger? logger = null)
    {
        this.settings = settings;
        this.launcher = launcher;
        log = logger ?? NullLogger.Instance;
    }

    public string Name => "wslc";

    /// <summary>The running session; <see cref="StartSession"/> starts it.</summary>
    public Session Session => session ?? throw new ContainerPlatformUnavailableException("The wslc session is not started.", new InvalidOperationException("StartSession was not called."));

    /// <summary>
    /// Starts the session the runs' containers start in, with the memory and CPUs the administrator gave it. Throws
    /// <see cref="ContainerPlatformUnavailableException"/> when WSL or its Virtual Machine Platform is missing, naming what is missing.
    /// </summary>
    public void StartSession()
    {
        try
        {
            var missing = WslcService.GetMissingComponents();
            if (missing.Count > 0)
                throw new ContainerPlatformUnavailableException(
                    $"wslc cannot start: this machine is missing {string.Join(", ", missing)}. Install WSL with `wsl --install --no-distribution` and restart.",
                    new InvalidOperationException(string.Join(", ", missing)));
            Directory.CreateDirectory(settings.Storage);
            var options = new SessionSettings(settings.Name, settings.Storage)
            {
                MemorySizeInMB = (uint)settings.MemoryMb,
                CpuCount = (uint)settings.Cpus,
            };
            var starting = new Session(options);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                starting.Start();
            }
            catch (Exception e)
            {
                log.LogError(e, "The wslc session '{Name}' did not start after {Milliseconds} ms (0x{HResult:X8}): {Message}", settings.Name, timer.ElapsedMilliseconds, e.HResult, e.Message);
                starting.Dispose();
                throw;
            }
            log.LogInformation("The wslc session '{Name}' started in {Milliseconds} ms.", settings.Name, timer.ElapsedMilliseconds);
            session = starting;
        }
        catch (Exception e) when (e is not ContainerPlatformUnavailableException && IsWslc(e))
        {
            throw new ContainerPlatformUnavailableException($"The wslc session '{settings.Name}' could not start (0x{e.HResult:X8}): {e.Message}", e);
        }
    }

    /// <summary>Loads an image saved as a file (<c>docker save</c>, <c>wslc save</c>) into the session, for a machine that does not pull from a registry.</summary>
    public async Task LoadImageAsync(string file, CancellationToken cancel) => await Session.LoadImageAsync(file).AsTask(cancel);

    /// <summary>
    /// Loads the image of each runtime that the session does not hold from <c>&lt;folder&gt;\&lt;runtime&gt;.tar</c> when that file exists, so a
    /// machine that does not pull the image from a registry can be given it as a file. A runtime with no file is pulled on its first run.
    /// </summary>
    public async Task LoadMissingImagesAsync(IReadOnlyDictionary<string, string> runtimes, string folder, CancellationToken cancel)
    {
        foreach (var (name, image) in runtimes)
        {
            var file = Path.Combine(folder, name + ".tar");
            if (!File.Exists(file) || await ImageExistsAsync(image, cancel)) continue;
            log.LogInformation("Loading the image of the runtime {Runtime} from {File}.", name, file);
            try
            {
                await LoadImageAsync(file, cancel);
            }
            catch (Exception e) when (IsWslc(e))
            {
                throw new InvalidOperationException($"wslc could not load the image of the runtime '{name}' from {file} (0x{e.HResult:X8}): {e.Message}", e);
            }
            if (!await ImageExistsAsync(image, cancel))
                throw new InvalidOperationException($"{file} does not hold the image {image} that the runtime '{name}' names.");
        }
    }

    public Task<bool> ImageExistsAsync(string image, CancellationToken cancel) =>
        Task.FromResult(Session.GetImages().Any(i => string.Equals(i.Name, image, StringComparison.Ordinal)));

    public async Task PullAsync(string image, CancellationToken cancel)
    {
        try
        {
            await Session.PullImageAsync(new PullImageOptions(image)).AsTask(cancel);
        }
        catch (Exception e) when (IsWslc(e))
        {
            throw new InvalidOperationException($"wslc could not pull the image {image} (0x{e.HResult:X8}): {e.Message}", e);
        }
    }

    public Task<string> CreateAsync(SandboxContainer container, CancellationToken cancel)
    {
        var request = container.Request;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in ProxyVariables) environment[name] = "";
        foreach (var (name, value) in request.Variables ?? new Dictionary<string, string>()) environment[name] = value;
        var volumes = new List<ContainerVolume> { new(Path.GetFullPath(container.Folder), "/work", false) };
        foreach (var path in request.ReadOnly ?? [])
            volumes.Add(new ContainerVolume(Path.GetFullPath(Path.Combine(launcher.SharedFolder, path)), "/input/" + path, true));
        var command = new ProcessSettings
        {
            CommandLine = request.Command.ToList(),
            EnvironmentVariables = environment,
            WorkingDirectory = "/work",
            OutputMode = ProcessOutputMode.Event,
        };
        string? relaySocket = null;
        var init = command;
        if (request.Relay is { } relay)
        {
            var program = launcher.RelayProgram ?? throw new InvalidOperationException("The launcher has no relay program on this machine.");
            if (!File.Exists(Path.Combine(program, SandboxRelay.ProgramFile)))
                throw new InvalidOperationException($"The relay program {SandboxRelay.ProgramFile} is not in the launcher's relay folder ({program}); set `relay.program` in the launcher's settings file to the folder that holds it.");
            volumes.Add(new ContainerVolume(Path.GetFullPath(program), SandboxRelay.ProgramInside, true));
            relaySocket = Path.Combine(Path.GetFullPath(container.Folder), relay);
            // the relay gets none of the request's variables: they belong to the command, which starts once the relay listens
            init = new ProcessSettings
            {
                CommandLine = ["dotnet", SandboxRelay.ProgramInside + "/" + SandboxRelay.ProgramFile, SandboxRelay.InsidePath(relay)],
                EnvironmentVariables = ProxyVariables.ToDictionary(v => v, _ => "", StringComparer.Ordinal),
                WorkingDirectory = "/tmp",
                OutputMode = ProcessOutputMode.Stream,
                EnableStandardInput = true,
            };
        }
        var options = new ContainerSettings(container.Image)
        {
            Name = ContainerPrefix + container.RunId,
            NetworkingMode = ContainerNetworkingMode.None,
            CapabilityDrops = new List<string> { "ALL" },
            Volumes = volumes,
            InitProcess = init,
        };
        Container created;
        try
        {
            created = Session.CreateContainer(options);
        }
        catch (Exception e) when (IsWslc(e))
        {
            throw new InvalidOperationException($"wslc could not create the container of the run {container.RunId} (0x{e.HResult:X8}): {e.Message}", e);
        }
        var run = relaySocket is null ? new Run(created, launcher.MaxOutputBytes) : new Run(created, launcher.MaxOutputBytes, command, relaySocket, container.Image);
        try
        {
            if (Refusal(created.Inspect(), container.Image) is { } refusal) throw new InvalidOperationException(refusal);
        }
        catch
        {
            run.Delete(log);
            throw;
        }
        runs[created.Id] = run;
        return Task.FromResult(created.Id);
    }

    /// <summary>
    /// Why the launcher does not start a container wslc made from <paramref name="image"/>, or null: the image runs as root (it sets no
    /// unprivileged <c>USER</c>), or it sets an entry point, so the request's command would not be the program that runs.
    /// </summary>
    internal static string? Refusal(string inspect, string image)
    {
        using var document = JsonDocument.Parse(inspect);
        var config = document.RootElement.TryGetProperty("Config", out var c) ? c : default;
        var user = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("User", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        var account = (user ?? "").Split(':')[0];
        if (account is "" or "0" or "root")
            return $"The image {image} runs as root (its USER is '{user ?? ""}'). On wslc a run has its image's account, so the launcher runs only an image " +
                "whose USER is an unprivileged account; name an image that sets one in the launcher's runtimes.";
        if (config.ValueKind == JsonValueKind.Object && config.TryGetProperty("Entrypoint", out var entry) && entry.ValueKind == JsonValueKind.Array && entry.GetArrayLength() > 0)
            return $"The image {image} sets the entry point {entry.GetRawText()}. On wslc the launcher cannot replace it, so a request's command would be " +
                "only its arguments; name an image without an entry point in the launcher's runtimes.";
        return null;
    }

    public async Task StartAsync(string id, CancellationToken cancel)
    {
        var run = runs[id];
        try
        {
            run.Container.Start();
        }
        catch (Exception e) when (IsWslc(e))
        {
            throw new InvalidOperationException($"wslc could not start the container {id} (0x{e.HResult:X8}): {e.Message}", e);
        }
        if (run.Relayed) await run.StartCommandAsync(TimeSpan.FromSeconds(launcher.RelayStartSeconds), log, cancel);
    }

    public Task<int> WaitAsync(string id, CancellationToken cancel) => runs[id].Exited.Task.WaitAsync(cancel);

    public Task KillAsync(string id, CancellationToken cancel)
    {
        var run = runs[id];
        try
        {
            run.Container.Stop(Signal.SIGKILL, TimeSpan.Zero);
        }
        catch (Exception e) when (IsWslc(e))
        {
            // a container that ended just before its time limit cannot be stopped; its exit is already on its way
            log.LogInformation(e, "wslc did not stop the container {Id}; it may have ended already.", id);
        }
        // a command started beside the relay ends with its container, whether or not wslc tells of its exit
        if (run.Relayed) run.Exited.TrySetResult(137);
        return Task.CompletedTask;
    }

    public Task<(string Stdout, string Stderr, bool Truncated)> LogsAsync(string id, int maxBytes, CancellationToken cancel) => Task.FromResult(runs[id].Output());

    public async Task RemoveAsync(string id, CancellationToken cancel)
    {
        if (!runs.TryRemove(id, out var run)) return;
        try
        {
            await run.CloseRelayAsync();
        }
        catch (Exception e)
        {
            // the container is removed all the same, and with it the relay
            log.LogError(e, "The relay of the container {Id} did not close cleanly.", id);
        }
        run.Delete(log);
    }

    public Task RemoveLeftoversAsync(IReadOnlyCollection<string> runIds, CancellationToken cancel)
    {
        foreach (var id in runIds)
        {
            try
            {
                using var leftover = Session.OpenContainer(ContainerPrefix + id, ProcessOutputMode.Event);
                leftover.Delete(DeleteContainerOption.Force);
                log.LogInformation("Removed the container {Name}, left behind by an earlier launcher.", ContainerPrefix + id);
            }
            catch (Exception e) when (IsWslc(e))
            {
                // most run folders an earlier launcher left had no container any more
                log.LogDebug(e, "No container {Name} to remove.", ContainerPrefix + id);
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Ends the runs' containers and the session, straight through on the calling thread and in a fixed order: the event handlers removed, the relay
    /// streams closed, each container stopped with SIGTERM, deleted and released, then the session ended and released. No call is given up on; each
    /// step's time and error are logged, since a slow call's error says why it was slow. Nothing here throws.
    /// Design: docs/host-service.md#the-order-of-a-clean-stop
    /// </summary>
    public void Dispose()
    {
        var current = session;
        session = null;
        var ending = runs.Keys.ToArray().Select(id => (id, run: runs.TryRemove(id, out var removed) ? removed : null)).Where(r => r.run is not null).Select(r => (r.id, run: r.run!)).ToArray();
        void Step(string name, Action action)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                action();
                log.LogInformation("The session's end: {Step} in {Milliseconds} ms.", name, timer.ElapsedMilliseconds);
            }
            catch (Exception e)
            {
                log.LogWarning(e, "The session's end: {Step} failed after {Milliseconds} ms (0x{HResult:X8}): {Message}", name, timer.ElapsedMilliseconds, e.HResult, e.Message);
            }
        }
        foreach (var (id, run) in ending) Step($"remove the handlers of {id}", run.Detach);
        foreach (var (id, run) in ending) Step($"close the relay of {id}", () => run.CloseRelayAsync().GetAwaiter().GetResult());
        if (current is not null) foreach (var (id, run) in ending) Step($"stop {id}", run.Stop);
        foreach (var (id, run) in ending) Step($"delete {id}", () => run.Delete(log));
        if (current is null) return;
        Step("terminate the session", current.Terminate);
        Step("release the session", current.Dispose);
    }

    // wslc reports a failure as a COM error (an HResult) through the WinRT projection
    private static bool IsWslc(Exception e) => e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentException
        or InvalidOperationException or FileNotFoundException or System.Runtime.InteropServices.SEHException;

    /// <summary>
    /// One run's container, its output as it arrives (each stream cut at the launcher's limit) and its exit. With a relay, the container's first
    /// process is the relay and the run's command is a second process started by <see cref="StartCommandAsync"/>; the output and the exit are the
    /// command's.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The memory streams hold no unmanaged resources and are read after the run ended (Output); the relay's streams and channel close in CloseRelayAsync, the container in Delete.")]
    private sealed class Run
    {
        private readonly MemoryStream stdout = new();
        private readonly MemoryStream stderr = new();
        private readonly MemoryStream relayErrors = new();
        private readonly List<Action> detach = [];
        private readonly int maxBytes;
        private readonly ProcessSettings? command;
        private readonly string? relaySocket;
        private readonly string? image;
        private RelayChannel? channel;
        private Stream? relayInput;
        private Stream? relayOutput;
        private Process? started;
        private bool truncated;

        public Run(Container container, int maxBytes)
        {
            Container = container;
            this.maxBytes = maxBytes;
            Watch(container.InitProcess);
        }

        public Run(Container container, int maxBytes, ProcessSettings command, string relaySocket, string image)
        {
            Container = container;
            this.maxBytes = maxBytes;
            this.command = command;
            this.relaySocket = relaySocket;
            this.image = image;
        }

        public Container Container { get; }

        /// <summary>True when the run's connections go through a relay in its container.</summary>
        public bool Relayed => relaySocket is not null;

        private void Watch(Process process)
        {
            ProcessOutputHandler output = data => Append(stdout, data);
            ProcessOutputHandler error = data => Append(stderr, data);
            ProcessExitHandler exited = code => Exited.TrySetResult(code);
            process.OutputReceived += output;
            process.ErrorReceived += error;
            process.Exited += exited;
            lock (detach)
                detach.Add(() =>
                {
                    process.OutputReceived -= output;
                    process.ErrorReceived -= error;
                    process.Exited -= exited;
                });
        }

        /// <summary>Removes the event handlers on the container's processes, so no event of wslc reaches a run that is ending.</summary>
        public void Detach()
        {
            lock (detach)
            {
                foreach (var remove in detach)
                {
                    try
                    {
                        remove();
                    }
                    catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ObjectDisposedException)
                    {
                        // the process is already gone, and its handlers with it
                    }
                }
                detach.Clear();
            }
        }

        /// <summary>
        /// Connects the relay's standard input and output to the caller's socket, waits for the relay to listen, then starts the run's command
        /// beside it. A relay that does not listen in <paramref name="wait"/> fails the run, with what it wrote to its standard error.
        /// </summary>
        public async Task StartCommandAsync(TimeSpan wait, ILogger log, CancellationToken cancel)
        {
            var relay = Container.InitProcess;
            try
            {
                // the frames are read at their exact sizes, at most a frame's payload at a time; the error text a byte at a time
                var output = relayOutput = new WslcReadStream(relay.GetOutputStream(ProcessOutputHandle.StandardOutput), RelayChannel.MaxPayload);
                var input = relayInput = relay.GetInputStream().AsStreamForWrite(0);
                _ = CopyErrorsAsync(new WslcReadStream(relay.GetOutputStream(ProcessOutputHandle.StandardError), 1));
                channel = new RelayChannel(output, input, RelayEnd.Starter, ConnectAsync);
                _ = channel.Start();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // any failure here (a COM error of the projection, a cast the projection refuses) fails the run with its text, not the caller's session
                throw new InvalidOperationException(
                    $"wslc did not give the relay's standard input and output in the container {Container.Id} ({e.GetType().Name}, 0x{e.HResult:X8}): {e.Message}", e);
            }
            try
            {
                await channel.Ready.WaitAsync(wait, cancel);
            }
            catch (Exception e) when (e is TimeoutException or IOException)
            {
                string said;
                lock (this) said = Encoding.UTF8.GetString(relayErrors.ToArray()).Trim();
                var why = channel.Broken is { } broken
                    ? $"{broken.TrimEnd('.')}, so the run's command did not start"
                    : $"The relay in the container of the image {image} did not listen within {wait.TotalSeconds:0} seconds ({e.Message}), so the run's command did not start. The image needs dotnet to run the relay";
                throw new InvalidOperationException(why + (said.Length > 0 ? "; the relay wrote: " + said : "."), e);
            }
            try
            {
                started = Container.CreateProcess(command!);
                Watch(started);
                started.Start();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new InvalidOperationException($"wslc could not start the run's command beside its relay in the container {Container.Id} ({e.GetType().Name}, 0x{e.HResult:X8}): {e.Message}", e);
            }
            log.LogDebug("The run's command started beside its relay in the container {Id}.", Container.Id);
        }

        // what the relay writes to its standard error, kept to name why it did not start
        private async Task CopyErrorsAsync(Stream errors)
        {
            var buffer = new byte[4096];
            try
            {
                int n;
                while ((n = await errors.ReadAsync(buffer)) > 0) Append(relayErrors, buffer.AsSpan(0, n).ToArray());
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
            {
                // the relay ended with its container
            }
        }

        // one connection of the run, to the socket its caller listens on in the run's folder; a link put there in its place is not followed
        private async Task<Stream> ConnectAsync(CancellationToken cancel)
        {
            var path = relaySocket!;
            if (File.ResolveLinkTarget(path, returnFinalTarget: false) is not null)
                throw new IOException($"The relay's socket {Path.GetFileName(path)} in the run's folder is a link; the launcher does not follow it.");
            var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(path), cancel);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>Ends the relay's channel and every connection on it.</summary>
        public async Task CloseRelayAsync()
        {
            // closing the relay's standard input ends it, if the container still runs; the streams close first, because a read of a Windows
            // stream may not end when it is cancelled, and the channel waits for its read
            foreach (var stream in new[] { relayInput, relayOutput }.OfType<Stream>())
            {
                try
                {
                    await stream.DisposeAsync();
                }
                catch (Exception e) when (e is IOException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
                {
                    // the relay ended with its container already
                }
            }
            if (channel is { } open) await open.DisposeAsync();
        }

        public TaskCompletionSource<int> Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private void Append(MemoryStream stream, byte[] data)
        {
            lock (this)
            {
                var room = maxBytes - (int)stream.Length;
                if (data.Length > room) truncated = true;
                if (room > 0) stream.Write(data, 0, Math.Min(room, data.Length));
            }
        }

        public (string Stdout, string Stderr, bool Truncated) Output()
        {
            lock (this) return (Encoding.UTF8.GetString(stdout.ToArray()), Encoding.UTF8.GetString(stderr.ToArray()), truncated);
        }

        /// <summary>Stops the container with SIGTERM and five seconds to end, so the run's program can finish what it writes.</summary>
        public void Stop() => Container.Stop(Signal.SIGTERM, TimeSpan.FromSeconds(5));

        public void Delete(ILogger log)
        {
            try
            {
                Container.Delete(DeleteContainerOption.Force);
            }
            catch (Exception e) when (IsWslc(e))
            {
                // a container left behind is named after its run, and the launcher's next start removes it with the run's folder
                log.LogError(e, "wslc could not remove the container {Id}.", Container.Id);
            }
            Exited.TrySetResult(137);
            started?.Dispose();
            Container.Dispose();
        }
    }
}
