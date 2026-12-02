using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
            session = new Session(options);
            session.Start();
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
        var options = new ContainerSettings(container.Image)
        {
            Name = ContainerPrefix + container.RunId,
            NetworkingMode = ContainerNetworkingMode.None,
            CapabilityDrops = new List<string> { "ALL" },
            Volumes = volumes,
            InitProcess = new ProcessSettings
            {
                CommandLine = request.Command.ToList(),
                EnvironmentVariables = environment,
                WorkingDirectory = "/work",
                OutputMode = ProcessOutputMode.Event,
            },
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
        var run = new Run(created, launcher.MaxOutputBytes);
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

    public Task StartAsync(string id, CancellationToken cancel)
    {
        try
        {
            runs[id].Container.Start();
        }
        catch (Exception e) when (IsWslc(e))
        {
            throw new InvalidOperationException($"wslc could not start the container {id} (0x{e.HResult:X8}): {e.Message}", e);
        }
        return Task.CompletedTask;
    }

    public Task<int> WaitAsync(string id, CancellationToken cancel) => runs[id].Exited.Task.WaitAsync(cancel);

    public Task KillAsync(string id, CancellationToken cancel)
    {
        try
        {
            runs[id].Container.Stop(Signal.SIGKILL, TimeSpan.Zero);
        }
        catch (Exception e) when (IsWslc(e))
        {
            // a container that ended just before its time limit cannot be stopped; its exit is already on its way
            log.LogInformation(e, "wslc did not stop the container {Id}; it may have ended already.", id);
        }
        return Task.CompletedTask;
    }

    public Task<(string Stdout, string Stderr, bool Truncated)> LogsAsync(string id, int maxBytes, CancellationToken cancel) => Task.FromResult(runs[id].Output());

    public Task RemoveAsync(string id, CancellationToken cancel)
    {
        if (runs.TryRemove(id, out var run)) run.Delete(log);
        return Task.CompletedTask;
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

    /// <summary>Removes the runs' containers and ends the session.</summary>
    public void Dispose()
    {
        foreach (var id in runs.Keys)
            if (runs.TryRemove(id, out var run)) run.Delete(log);
        if (session is null) return;
        try
        {
            session.Terminate();
        }
        catch (Exception e) when (IsWslc(e))
        {
            log.LogWarning(e, "The wslc session '{Name}' did not end cleanly.", settings.Name);
        }
        session.Dispose();
        session = null;
    }

    // wslc reports a failure as a COM error (an HResult) through the WinRT projection
    private static bool IsWslc(Exception e) => e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentException
        or InvalidOperationException or FileNotFoundException or System.Runtime.InteropServices.SEHException;

    /// <summary>One run's container, its output as it arrives (each stream cut at the launcher's limit) and its exit.</summary>
    private sealed class Run
    {
        private readonly MemoryStream stdout = new();
        private readonly MemoryStream stderr = new();
        private readonly int maxBytes;
        private bool truncated;

        public Run(Container container, int maxBytes)
        {
            Container = container;
            this.maxBytes = maxBytes;
            container.InitProcess.OutputReceived += data => Append(stdout, data);
            container.InitProcess.ErrorReceived += data => Append(stderr, data);
            container.InitProcess.Exited += code => Exited.TrySetResult(code);
        }

        public Container Container { get; }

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
            Container.Dispose();
        }
    }
}
