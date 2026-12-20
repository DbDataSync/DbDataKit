using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using DbDataKit.Sandbox;
using DbDataKit.Sandbox.Wslc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.WSL.Containers;
using Process = Microsoft.WSL.Containers.Process;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// The spike's wslc session, kept running the way a host service would keep it: started when the service starts, with the images loaded from the
/// package's file when the session lacks them, a container network, a volume per service owned by that service's user, a volume the two services
/// share, and the two service containers. When the session ends (its <c>Terminated</c> event, or a call that finds the VM gone), it records when
/// and why, starts the session again and brings the containers back, and counts each start as a new generation.
/// Every start of the service process is recorded in <c>results\starts.jsonl</c>: when the machine booted, whether anybody was signed in, how
/// long the session took, and what it found of the containers an earlier process left.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class SpikeSession : BackgroundService
{
    public const string NetworkName = "spike-net";
    public const string ServiceA = "spike-svc-a";
    public const string ServiceB = "spike-svc-b";
    public const string VolumeA = "spike-vol-a";
    public const string VolumeB = "spike-vol-b";
    public const string SharedVolume = "spike-shared";

    // HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS), which wslc answers for a network or a volume whose name the session has
    private const int AlreadyExists = unchecked((int)0x800700B7);

    // How long a service container's server may take to answer after the container started: a .NET process start in the session takes about
    // two seconds, longer right after WSL itself started again.
    private static readonly TimeSpan ServeLimit = TimeSpan.FromSeconds(90);

    // How long a session's end (Terminate) or release (Dispose) may take; both return in under a second when wslc answers.
    private static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(60);

    private readonly SpikeSettings settings;
    private readonly ILogger log;
    private readonly object gate = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, Container> containers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StringBuilder> containerOutput = new(StringComparer.Ordinal);
    private readonly List<string> left = [];
    private Running? running;

    /// <summary>One start of the session: the session, and its end, which the watchdog waits for unless the service ended it on purpose.</summary>
    private sealed class Running(Session session)
    {
        public Session Session { get; } = session;

        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public volatile bool OnPurpose;

        /// <summary>Set when its end or release did not return: the session is left as it is and never called again.</summary>
        public volatile bool IsLeft;
    }

    public SpikeSession(SpikeSettings settings, ILogger<SpikeSession> log)
    {
        this.settings = settings;
        this.log = log;
        SessionName = settings.SessionName;
        Storage = settings.Storage;
        // a session left by an earlier process of the service keeps its name and folder for as long as Windows runs: this process goes on
        // with the session that process used last
        if (File.Exists(LeftFile) && JsonSerializer.Deserialize<LeftState>(File.ReadAllText(LeftFile), SpikeSettings.Json) is { } state)
        {
            SessionName = state.Session;
            Storage = state.Storage;
            left.AddRange(state.Left);
        }
    }

    /// <summary>The sessions the service left and the session it uses now, kept in the data folder for the service's next process.</summary>
    private sealed record LeftState(string Session, string Storage, string[] Left);

    private string LeftFile => Path.Combine(settings.Data, "sessions-left.json");

    private void SaveLeft()
    {
        lock (left) File.WriteAllText(LeftFile, JsonSerializer.Serialize(new LeftState(SessionName, Storage, [.. left]), SpikeSettings.Json));
    }

    /// <summary>The session's name; it takes a number (<c>dbdatakit-spike-2</c>) once a session of the name before was left (<see cref="Left"/>).</summary>
    public string SessionName { get; private set; }

    /// <summary>The session's storage folder, numbered like <see cref="SessionName"/>.</summary>
    public string Storage { get; private set; }

    /// <summary>Why the first start of the session has not succeeded yet, while the service keeps trying; null once it started.</summary>
    public string? StartError { get; private set; }

    /// <summary>How many times this process started the session.</summary>
    public int Generation { get; private set; }

    public DateTimeOffset ProcessStarted { get; } = DateTimeOffset.UtcNow;

    public long LastStartMs { get; private set; }

    public DateTimeOffset? LastStarted { get; private set; }

    /// <summary>The last end of the session: when, why, and how it was seen.</summary>
    public string? LastEnd { get; private set; }

    public DateTimeOffset? LastEndAt { get; private set; }

    /// <summary>What the service found of the containers when this process started its first session.</summary>
    public Dictionary<string, string> FoundAtStart { get; } = new(StringComparer.Ordinal);

    public Task Ready => ready.Task;

    public Session Current => running?.Session ?? throw new InvalidOperationException("The wslc session is not running.");

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var start = new Dictionary<string, object?>
        {
            ["processStarted"] = ProcessStarted,
            ["machineBooted"] = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64),
            ["account"] = System.Security.Principal.WindowsIdentity.GetCurrent().Name,
            ["windowsSession"] = System.Diagnostics.Process.GetCurrentProcess().SessionId,
            ["signedInUsers"] = System.Diagnostics.Process.GetProcessesByName("explorer").Length,
            ["pid"] = Environment.ProcessId,
        };
        try
        {
            // A session an earlier process left behind (one that was killed) keeps its name, and a new session of that name is refused as
            // existing. The service keeps trying, says so in its status, and records how long it waited; spike.ps1 measures what frees the name.
            var waited = Stopwatch.StartNew();
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await Task.Run(() => StartSession(first: true), stop);
                    start["startAttempts"] = attempt;
                    start["waitedForTheSessionMs"] = waited.ElapsedMilliseconds;
                    StartError = null;
                    break;
                }
                catch (Exception e) when (IsWslc(e))
                {
                    if (attempt == 1) start["firstStartError"] = $"0x{e.HResult:X8} {e.Message.Trim()}";
                    StartError = $"attempt {attempt}, {waited.ElapsedMilliseconds} ms: 0x{e.HResult:X8} {e.Message.Trim()}";
                    // A restart of WSLService is what frees the name of a session a killed process held, and WSLService does not stop while a
                    // session the service left is still there: with one left, the name stays taken until Windows restarts, so this process
                    // leaves it and takes the next name and folder at once.
                    if (e.HResult == AlreadyExists && Left.Length > 0)
                    {
                        var taken = SessionName;
                        Leave($"{SessionName} in {Storage}: wslc answered that the session exists when this process started it (an earlier process " +
                            "of the service ended without ending it), and WSLService, whose restart frees the name, does not stop while a session is left");
                        TakeTheNextName();
                        start["tookTheNextSession"] = $"{SessionName}, since {taken} was taken";
                        log.LogWarning("The wslc session {Taken} exists and a session left earlier keeps WSLService from stopping; this process takes {Name}.",
                            taken, SessionName);
                        continue;
                    }
                    log.LogWarning(e, "The wslc session {Name} did not start (attempt {Attempt}); trying again.", SessionName, attempt);
                    await Task.Delay(TimeSpan.FromSeconds(5), stop);
                }
            }
            start["sessionStartMs"] = LastStartMs;
            start["sessionStarted"] = LastStarted;
            start["found"] = FoundAtStart;
            ready.TrySetResult();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "The wslc session did not start.");
            start["error"] = e.ToString();
            ready.TrySetException(e);
        }
        finally
        {
            Directory.CreateDirectory(settings.Results);
            await File.AppendAllTextAsync(Path.Combine(settings.Results, "starts.jsonl"), JsonSerializer.Serialize(start) + Environment.NewLine, CancellationToken.None);
        }
        if (!ready.Task.IsCompletedSuccessfully) return;

        // The watchdog: the session's own event, or a call that fails because the VM is gone, starts it again.
        while (!stop.IsCancellationRequested)
        {
            var current = running!;
            await Task.WhenAny(current.Ended.Task, Task.Delay(TimeSpan.FromSeconds(10), stop));
            if (stop.IsCancellationRequested) break;
            // a session the service ended or replaced on purpose is not an end to recover from
            if (current.OnPurpose || !ReferenceEquals(current, running)) continue;
            if (!current.Ended.Task.IsCompleted)
            {
                if (Alive(current)) continue;
                Ended(current, "seen by a call to the session that failed");
            }
            await RestartAsync(stop);
        }
    }

    private async Task RestartAsync(CancellationToken stop)
    {
        for (var attempt = 1; !stop.IsCancellationRequested; attempt++)
        {
            try
            {
                StartSession(first: false);
                log.LogInformation("The wslc session came back after {Attempts} attempts.", attempt);
                return;
            }
            catch (Exception e) when (IsWslc(e))
            {
                log.LogWarning(e, "The wslc session did not start again (attempt {Attempt}).", attempt);
                await Task.Delay(TimeSpan.FromSeconds(3), stop);
            }
        }
    }

    private bool Alive(Running current)
    {
        try
        {
            _ = current.Session.GetImages();
            return true;
        }
        catch (Exception e) when (IsWslc(e))
        {
            log.LogWarning(e, "A call to the wslc session failed.");
            return false;
        }
    }

    // Called on wslc's thread by the Terminated event, so it takes no lock: the thread that ends a session on purpose holds it.
    private void Ended(Running current, string how)
    {
        if (current.OnPurpose || !current.Ended.TrySetResult()) return;
        LastEnd = $"{DateTimeOffset.UtcNow:O} {how}";
        LastEndAt = DateTimeOffset.UtcNow;
        log.LogWarning("The wslc session ended: {How}.", how);
    }

    /// <summary>Starts the session (again), loads the images it lacks, and brings the network, the volumes and the service containers up.</summary>
    public void StartSession(bool first)
    {
        lock (gate)
        {
            // the earlier session object is released first: a session of the same name cannot be made while it is held (a session whose release
            // does not return is left, and this start takes the next name and folder)
            var oldLeft = false;
            if (running is { } old)
            {
                old.OnPurpose = true;
                running = null;
                oldLeft = old.IsLeft || !EndWithin(old, "Dispose", "released before a new start");
            }
            Directory.CreateDirectory(Storage);
            var watch = Stopwatch.StartNew();
            var options = new SessionSettings(SessionName, Storage)
            {
                MemorySizeInMB = (uint)settings.SessionMemoryMb,
                CpuCount = (uint)settings.SessionCpus,
                HostLoopback = settings.HostLoopbackName,
            };
            var started = new Session(options);
            var current = new Running(started);
            started.Terminated += reason => Ended(current, $"the session's Terminated event, reason {reason}");
            started.Start();
            running = current;
            // the container objects of a session that was left are dropped, not released: a call into that session may not return either
            if (!oldLeft) foreach (var container in containers.Values) container.Dispose();
            containers.Clear();
            LoadImages();
            EnsureNetworkAndVolumes();
            foreach (var name in new[] { ServiceA, ServiceB })
            {
                var state = OpenOrCreate(name);
                if (first) FoundAtStart[name] = state;
            }
            // A started container is not yet serving: its server binds its ports a second or two later. spike.ps1 asks one service to call the
            // other as soon as the generation changes, so the generation counts only once both answer.
            foreach (var name in new[] { ServiceA, ServiceB }) WaitUntilServing(name);
            LastStartMs = watch.ElapsedMilliseconds;
            LastStarted = DateTimeOffset.UtcNow;
            // counted once the containers are back, so a caller that waits for a new generation finds them running
            Generation++;
            log.LogInformation("The wslc session started (generation {Generation}) in {Ms} ms.", Generation, LastStartMs);
        }
    }

    /// <summary>
    /// Waits until a service container's server answers <c>/health</c> on its own port, asked from inside the container, trying every half second
    /// for at most <see cref="ServeLimit"/>. Throws, naming the container, what the last try answered and what the server wrote, when the container
    /// ended first or the limit passed.
    /// </summary>
    private void WaitUntilServing(string name)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var exec = ExecAsync(containers[name], ["spike-probe", "call", "--url", "http://localhost:8080/health", "--no-proxy"], TimeSpan.FromSeconds(20))
                .GetAwaiter().GetResult();
            if (exec.ExitCode == 0) return;
            var output = ServiceOutput(name);
            if (output.Contains("[exited", StringComparison.Ordinal))
                throw new InvalidOperationException($"The container {name} ended before its server answered; what it wrote: {Tail(output)}");
            if (watch.Elapsed > ServeLimit)
                throw new InvalidOperationException($"The container {name} was started {watch.Elapsed.TotalSeconds:F0} s ago and its server does not answer " +
                    $"http://localhost:8080/health (state {containers[name].State}); the last try: {Tail(exec.ToString())}; what the server wrote: {Tail(output)}");
            Thread.Sleep(500);
        }
    }

    private static string Tail(string text) => (text.Length <= 1500 ? text : "..." + text[^1500..]).ReplaceLineEndings(" | ");

    /// <summary>
    /// Asks the session for its images, as the watchdog does. A session that does not answer is counted as ended at once, so the watchdog starts it
    /// again without waiting for its next look. Answers whether the session answered.
    /// </summary>
    public bool Answers()
    {
        var current = running;
        if (current is null) return false;
        if (Alive(current)) return true;
        Ended(current, "seen by a call to the session that failed");
        return false;
    }

    /// <summary>
    /// Waits until the session has started again after generation <paramref name="generation"/> (its containers serving); answers false when it
    /// has not within <paramref name="limit"/>.
    /// </summary>
    public async Task<bool> WaitForGenerationAfterAsync(int generation, TimeSpan limit)
    {
        var watch = Stopwatch.StartNew();
        while (Generation <= generation)
        {
            if (watch.Elapsed > limit) return false;
            await Task.Delay(250);
        }
        return true;
    }

    /// <summary>
    /// Ends (<c>Terminate</c>) or releases (<c>Dispose</c>) a session on a thread of its own. On the hosted runner a session's end sometimes does
    /// not return: its virtual machine does not stop, and Windows keeps its name and its disks. When the call has not returned within
    /// <see cref="EndLimit"/>, the session is left as it is and noted in <see cref="Left"/>, and the service's next session takes the next name and
    /// storage folder. An error the call returns is thrown as it is. Answers whether the call returned.
    /// </summary>
    private bool EndWithin(Running current, string call, string why)
    {
        var watch = Stopwatch.StartNew();
        var ending = Task.Run(() =>
        {
            if (call == "Terminate") current.Session.Terminate();
            else current.Session.Dispose();
        });
        if (Task.WhenAny(ending, Task.Delay(EndLimit)).GetAwaiter().GetResult() != ending)
        {
            current.IsLeft = true;
            Leave($"{SessionName} in {Storage}: its {call} did not return within {EndLimit.TotalSeconds:F0} s ({why})");
            log.LogWarning("The wslc session {Name}'s {Call} did not return within {Seconds} s ({Why}); it is left, with its storage folder {Storage}.",
                SessionName, call, EndLimit.TotalSeconds, why, Storage);
            TakeTheNextName();
            return false;
        }
        ending.GetAwaiter().GetResult();
        log.LogInformation("The wslc session's {Call} returned after {Ms} ms ({Why}).", call, watch.ElapsedMilliseconds, why);
        return true;
    }

    /// <summary>Moves the service's next session to the next name and storage folder, numbered by how many sessions were left.</summary>
    private void TakeTheNextName()
    {
        var next = Left.Length + 1;
        SessionName = $"{settings.SessionName}-{next}";
        Storage = $"{settings.Storage}-{next}";
        SaveLeft();
    }

    private int renamed;

    /// <summary>
    /// A lab probe: the service's next start of the session takes another name over the same storage folder (and so the same volumes), as a
    /// recovery from a name a killed process's session keeps. Returns the name.
    /// </summary>
    public string TakeAnotherNameKeepingStorage()
    {
        SessionName = $"{settings.SessionName}-n{++renamed}";
        return SessionName;
    }

    /// <summary>Notes a wslc session the service started and could not end (its end did not return), for <c>status</c> and <c>spike.ps1 remove</c>.</summary>
    public void Leave(string what)
    {
        lock (left) left.Add(what);
        SaveLeft();
    }

    /// <summary>The wslc sessions the service could not end, each with why.</summary>
    public string[] Left
    {
        get
        {
            lock (left) return [.. left];
        }
    }

    /// <summary>Ends the session on purpose and starts it again, as a host service would after a WSL update; returns how long the start took.</summary>
    public long Restart()
    {
        lock (gate)
        {
            var current = running ?? throw new InvalidOperationException("The wslc session is not running.");
            current.OnPurpose = true;
            LastEnd = $"{DateTimeOffset.UtcNow:O} ended on purpose";
            LastEndAt = DateTimeOffset.UtcNow;
            EndWithin(current, "Terminate", "a restart on purpose");
            StartSession(first: false);
            return LastStartMs;
        }
    }

    private void LoadImages()
    {
        var wanted = new[] { settings.Images.Base, settings.Images.ServiceA, settings.Images.ServiceB, settings.Images.Run };
        if (wanted.All(HasImage)) return;
        var file = Path.Combine(settings.Data, "images", settings.Images.File);
        if (!File.Exists(file)) throw new FileNotFoundException($"The session lacks the spike's images and {file} is missing.", file);
        var watch = Stopwatch.StartNew();
        Current.LoadImageAsync(file).AsTask().GetAwaiter().GetResult();
        log.LogInformation("Loaded the images from {File} in {Ms} ms.", file, watch.ElapsedMilliseconds);
        var missing = wanted.Where(i => !HasImage(i)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException($"{file} was loaded but the session still lacks {string.Join(", ", missing)}; it holds {string.Join(", ", Current.GetImages().Select(i => i.Name))}.");
    }

    /// <summary>Whether the session holds an image, by name; a loaded image may carry a registry prefix such as <c>docker.io/library/</c>.</summary>
    public bool HasImage(string name) => Current.GetImages().Any(i => i.Name == name || i.Name.EndsWith("/" + name, StringComparison.Ordinal));

    private void EnsureNetworkAndVolumes()
    {
        if (!Current.GetNetworks().Any(n => n.Name == NetworkName))
            Current.CreateNetwork(new NetworkSettings(NetworkName));
        var images = settings.Images;
        foreach (var (name, uid) in new[] { (VolumeA, images.ServiceAUid), (VolumeB, images.ServiceBUid), (SharedVolume, images.ServiceAUid) })
        {
            try
            {
                CreateVolume(name, uid, images.ServicesGid);
            }
            catch (Exception e) when (IsWslc(e))
            {
                // a container that mounts the volume fails with wslc's own words; the log keeps why the volume was not made
                log.LogWarning(e, "The volume {Volume} was not made.", name);
            }
        }
    }

    /// <summary>Makes a VHD volume owned by a user and group, unless the session already has one of that name; returns the time it took, or -1.</summary>
    public long CreateVolume(string name, int uid, int gid, ulong sizeBytes = 1UL << 30)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            Current.CreateVhdVolume(new VhdOptions(name, sizeBytes, VhdType.Dynamic) { Owner = new VhdOwner { Uid = (uint)uid, Gid = (uint)gid } });
            return watch.ElapsedMilliseconds;
        }
        catch (Exception e) when (IsWslc(e) && (e.HResult == AlreadyExists || e.Message.Contains("exist", StringComparison.OrdinalIgnoreCase)))
        {
            return -1;
        }
    }

    public string OpenOrCreate(string name)
    {
        string found;
        Container? container = null;
        try
        {
            container = Current.OpenContainer(name, ProcessOutputMode.Event);
            found = container.State.ToString();
        }
        catch (Exception e) when (IsWslc(e))
        {
            found = "not found";
        }
        if (container is not null && container.State != ContainerState.Running)
        {
            container.Delete(DeleteContainerOption.Force);
            container.Dispose();
            container = null;
        }
        if (container is null)
        {
            container = Current.CreateContainer(ServiceSettings(name));
            Watch(name, container.InitProcess);
            container.Start();
        }
        containers[name] = container;
        return found;
    }

    /// <summary>
    /// A service container's options: its image (whose USER is the service's user), every capability dropped, the container network under the
    /// service's name, its ports published on the host, its volume at <c>/data</c>, the shared volume at <c>/shared</c>, its configuration folder
    /// on the host at <c>/config</c>, and (the first service) the run folders on the host at <c>/runs</c>.
    /// </summary>
    private ContainerSettings ServiceSettings(string name)
    {
        var a = name == ServiceA;
        var short_ = a ? "svc-a" : "svc-b";
        var ports = settings.Ports;
        var config = Path.Combine(settings.ConfigFolder, short_);
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(settings.RunsFolder);
        var command = new List<string> { "spike-probe", "serve", "--name", short_, "--http", "8080", "--key-file", "/config/front.key" };
        if (a) command.AddRange(["--h2c", "8081", "--socket", "/shared/svc-a.sock"]);
        var volumes = new List<ContainerVolume> { new(config, "/config", false) };
        if (a) volumes.Add(new ContainerVolume(settings.RunsFolder, "/runs", false));
        var mappings = a
            ? new List<ContainerPortMapping>
            {
                new((ushort)ports.ServiceAHttp, 8080, PortProtocol.TCP),
                new((ushort)ports.ServiceAH2c, 8081, PortProtocol.TCP),
                new((ushort)ports.ServiceANegotiate, 8090, PortProtocol.TCP),
            }
            : new List<ContainerPortMapping> { new((ushort)ports.ServiceBHttp, 8080, PortProtocol.TCP) };
        return new ContainerSettings(a ? settings.Images.ServiceA : settings.Images.ServiceB)
        {
            Name = name,
            CapabilityDrops = new List<string> { "ALL" },
            Networks = new List<ContainerNetwork> { new(NetworkName) { Aliases = new List<string> { short_ } } },
            PortMappings = mappings,
            Volumes = volumes,
            NamedVolumes = new List<ContainerNamedVolume> { new(a ? VolumeA : VolumeB, "/data", false), new(SharedVolume, "/shared", false) },
            InitProcess = new ProcessSettings { CommandLine = command, OutputMode = ProcessOutputMode.Event },
        };
    }

    private void Watch(string name, Process process)
    {
        var output = containerOutput[name] = new StringBuilder();
        void Add(byte[] data)
        {
            lock (output)
            {
                if (output.Length < 64_000) output.Append(Encoding.UTF8.GetString(data));
            }
        }
        process.OutputReceived += Add;
        process.ErrorReceived += Add;
        process.Exited += code => { lock (output) output.Append($"[exited {code}]"); };
    }

    public Container Service(string name) => containers.TryGetValue(name, out var c) ? c : throw new InvalidOperationException($"The container {name} is not running.");

    public string ServiceOutput(string name)
    {
        if (!containerOutput.TryGetValue(name, out var output)) return "";
        lock (output) return output.ToString();
    }

    public sealed record Exec(int ExitCode, string Stdout, string Stderr, long Milliseconds, bool TimedOut)
    {
        public JsonDocument? Json()
        {
            try
            {
                return JsonDocument.Parse(Stdout);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public override string ToString() => $"exit {ExitCode} in {Milliseconds} ms{(TimedOut ? " (timed out)" : "")}\n{Stdout}\n{Stderr}".Trim();
    }

    /// <summary>Runs a command in a running container and waits for it; with <paramref name="input"/>, writes it to the command's standard input.</summary>
    public async Task<Exec> ExecAsync(Container container, IList<string> command, TimeSpan timeout, string? input = null, IDictionary<string, string>? environment = null)
    {
        var process = Start(container, command, input is not null, environment, out var stdout, out var stderr, out var exited);
        var watch = Stopwatch.StartNew();
        using (process)
        {
            if (input is not null)
            {
                using var stdin = process.GetInputStream().AsStreamForWrite(0);
                await stdin.WriteAsync(Encoding.UTF8.GetBytes(input));
                await stdin.FlushAsync();
            }
            var timedOut = await Task.WhenAny(exited.Task, Task.Delay(timeout)) != exited.Task;
            if (timedOut)
            {
                try
                {
                    process.Signal(Signal.SIGKILL);
                }
                catch (Exception e) when (IsWslc(e))
                {
                    log.LogInformation(e, "The command had ended before it was stopped.");
                }
                await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            }
            var code = exited.Task.IsCompleted ? exited.Task.Result : int.MinValue;
            lock (stdout) lock (stderr) return new Exec(code, stdout.ToString(), stderr.ToString(), watch.ElapsedMilliseconds, timedOut);
        }
    }

    /// <summary>Starts a command in a running container and leaves it running (a second server beside the container's own); the caller disposes it.</summary>
    public Process StartBackground(Container container, IList<string> command, IDictionary<string, string>? environment = null) =>
        Start(container, command, false, environment, out _, out _, out _);

    private static Process Start(Container container, IList<string> command, bool input, IDictionary<string, string>? environment,
        out StringBuilder stdout, out StringBuilder stderr, out TaskCompletionSource<int> exited)
    {
        var settings = new ProcessSettings { CommandLine = command.ToList(), OutputMode = ProcessOutputMode.Event, EnableStandardInput = input };
        if (environment is not null) settings.EnvironmentVariables = new Dictionary<string, string>(environment);
        var process = container.CreateProcess(settings);
        var output = stdout = new StringBuilder();
        var error = stderr = new StringBuilder();
        var done = exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputReceived += data => { lock (output) output.Append(Encoding.UTF8.GetString(data)); };
        process.ErrorReceived += data => { lock (error) error.Append(Encoding.UTF8.GetString(data)); };
        process.Exited += code => done.TrySetResult(code);
        process.Start();
        return process;
    }

    public sealed record RunResult(int ExitCode, string Output, long Milliseconds, bool TimedOut, string? Id);

    /// <summary>Creates a container, starts it, waits for its first process to end (stopping it at <paramref name="timeout"/>), and removes it.</summary>
    public async Task<RunResult> RunAsync(ContainerSettings options, TimeSpan timeout, Action<Container>? whileRunning = null)
    {
        var watch = Stopwatch.StartNew();
        var output = new StringBuilder();
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        options.InitProcess.OutputMode = ProcessOutputMode.Event;
        using var container = Current.CreateContainer(options);
        container.InitProcess.OutputReceived += data => { lock (output) output.Append(Encoding.UTF8.GetString(data)); };
        container.InitProcess.ErrorReceived += data => { lock (output) output.Append(Encoding.UTF8.GetString(data)); };
        container.InitProcess.Exited += code => exited.TrySetResult(code);
        container.Start();
        whileRunning?.Invoke(container);
        var timedOut = await Task.WhenAny(exited.Task, Task.Delay(timeout)) != exited.Task;
        if (timedOut)
        {
            try
            {
                container.Stop(Signal.SIGKILL, TimeSpan.Zero);
            }
            catch (Exception e) when (IsWslc(e))
            {
                log.LogInformation(e, "The container had ended before it was stopped.");
            }
            await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(30)));
        }
        var id = container.Id;
        try
        {
            container.Delete(DeleteContainerOption.Force);
        }
        catch (Exception e) when (IsWslc(e))
        {
            log.LogWarning(e, "The container {Id} was not removed.", id);
        }
        lock (output) return new RunResult(exited.Task.IsCompleted ? exited.Task.Result : int.MinValue, output.ToString(), watch.ElapsedMilliseconds, timedOut, id);
    }

    /// <summary>Removes the service containers, the volumes and the network, and ends the session: what <c>spike.ps1 remove</c> asks for.</summary>
    public void RemoveEverything()
    {
        lock (gate)
        {
            foreach (var container in containers.Values)
            {
                try
                {
                    container.Delete(DeleteContainerOption.Force);
                }
                catch (Exception e) when (IsWslc(e))
                {
                    log.LogWarning(e, "A container was not removed.");
                }
            }
            containers.Clear();
            foreach (var volume in new[] { VolumeA, VolumeB, SharedVolume })
            {
                try
                {
                    Current.DeleteVhdVolume(volume);
                }
                catch (Exception e) when (IsWslc(e))
                {
                    log.LogWarning(e, "The volume {Volume} was not removed.", volume);
                }
            }
            LastEnd = $"{DateTimeOffset.UtcNow:O} removed on purpose";
            if (running is { } current && !current.IsLeft)
            {
                current.OnPurpose = true;
                EndWithin(current, "Terminate", "spike.ps1 remove");
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancel)
    {
        await base.StopAsync(cancel);
        LogConnections();
        // linear-stop.on: the owner's straight-line stop (WslcLinearStop), no thread and no abandoned call; with drain-front.on too, the front's
        // connections to the published ports are closed first. The time of each step is logged.
        if (File.Exists(Path.Combine(settings.Data, "linear-stop.on")) && running is { IsLeft: false } linear)
        {
            linear.OnPurpose = true;
            if (File.Exists(Path.Combine(settings.Data, "drain-front.on")))
            {
                Front.Drain?.Invoke();
                // on purpose: the lab gives the proxy time to close the connections it dropped before the session ends
                await Task.Delay(TimeSpan.FromSeconds(3), cancel);
                log.LogInformation("The front's connections to the published ports were closed before the session's end.");
            }
            var steps = WslcLinearStop.Run(linear.Session, [.. containers.Select(c => (c.Key, c.Value, (Action?)null))], [], null, log);
            log.LogInformation("The session's linear stop: {Steps}", string.Join("; ", steps));
            running = null;
            return;
        }
        // With the file clean-stop.on in the data folder the session ends in the order the host service uses (SessionStop); without it the
        // session is released, not ended, so that the lab can compare how often each hangs.
        if (File.Exists(Path.Combine(settings.Data, "clean-stop.on")) && running is { IsLeft: false } ending)
        {
            ending.OnPurpose = true;
            var plan = new SessionStopPlan
            {
                CloseStreams = () => { },
                Containers = [.. containers.Select(c => new ContainerEnd(c.Key, () => c.Value.Stop(Signal.SIGTERM, TimeSpan.FromSeconds(5)), () => c.Value.Delete(DeleteContainerOption.Force)))],
                Terminate = () => ending.Session.Terminate(),
                Release = () => ending.Session.Dispose(),
            };
            var result = await SessionStop.RunAsync(plan, log, cancel);
            log.LogInformation("The session's clean stop: {Steps}; left: {Left}.", result.Summary, result.Left);
            running = null;
            return;
        }
        lock (gate)
        {
            foreach (var container in containers.Values) container.Dispose();
            containers.Clear();
            if (running is { } current && !current.IsLeft)
            {
                current.OnPurpose = true;
                EndWithin(current, "Dispose", "the service stopping");
            }
            running = null;
        }
    }

    // how many TCP connections into the session's published ports this machine has open as the stop begins (the proxy's upstream pool, a client's)
    private void LogConnections()
    {
        try
        {
            var ports = new HashSet<int> { settings.Ports.ServiceAHttp, settings.Ports.ServiceAH2c, settings.Ports.ServiceANegotiate, settings.Ports.ServiceBHttp };
            var connections = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                .Where(c => ports.Contains(c.RemoteEndPoint.Port)).GroupBy(c => c.State).Select(g => $"{g.Key}={g.Count()}");
            log.LogInformation("Connections into the session's published ports as the stop begins: {Connections}", string.Join(", ", connections).Length == 0 ? "none" : string.Join(", ", connections));
        }
        catch (Exception e) when (e is System.Net.NetworkInformation.NetworkInformationException or InvalidOperationException)
        {
            log.LogWarning(e, "The connections into the published ports could not be counted.");
        }
    }

    /// <summary>wslc reports a failure as a COM error through the WinRT projection, or as one of these when the projection maps it.</summary>
    public static bool IsWslc(Exception e) => e is COMException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
        or FileNotFoundException or SEHException or ObjectDisposedException;
}
