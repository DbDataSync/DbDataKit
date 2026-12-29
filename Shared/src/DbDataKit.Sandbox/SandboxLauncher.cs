using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Sandbox;

/// <summary>
/// The sandbox launcher: it checks a request (<see cref="SandboxRequestCheck"/>), makes the run's folder, and runs the request in a fresh container
/// that it removes afterwards, on its container platform (<see cref="ISandboxContainers"/>), and keeps the run's time limit itself. It alone writes
/// the container's options. On Docker's API (<see cref="DockerContainers"/>): no network, a read-only root and an in-memory <c>/tmp</c>, no
/// capabilities, no new privileges, the platform's default seccomp profile, the sandbox account, a small init, the request's limits, the run's
/// folder at <c>/work</c> and the named shared folders read-only at <c>/input/&lt;path&gt;</c>, and the platform's runtime the administrator set.
/// </summary>
/// <remarks>
/// A run is a handle (<see cref="OpenAsync(string, SandboxCaller, CancellationToken)"/>): the launcher names the run's folder with an id of its own, the caller writes the inputs into it,
/// starts the run once and reads the outputs, and disposing the handle stops the container if it still runs and deletes the folder. On the socket
/// the handle is the caller's connection, so a caller that dies leaves nothing behind.
/// </remarks>
public sealed class SandboxLauncher
{
    private readonly SandboxLauncherSettings settings;
    private readonly ISandboxContainers platform;

    /// <summary>A launcher on Docker's API (Docker or rootful Podman).</summary>
    public SandboxLauncher(SandboxLauncherSettings settings, DockerApi platform, ILogger<SandboxLauncher>? logger = null)
        : this(settings, new DockerContainers(platform, settings), logger)
    {
    }

    /// <summary>A launcher on a container platform of its own, such as wslc on Windows.</summary>
    public SandboxLauncher(SandboxLauncherSettings settings, ISandboxContainers platform, ILogger<SandboxLauncher>? logger = null)
    {
        this.settings = settings;
        this.platform = platform;
        log = logger ?? NullLogger<SandboxLauncher>.Instance;
    }

    /// <summary>The label every container the launcher starts carries, with the run's id as its value.</summary>
    public const string RunLabel = "dbdatakit.sandbox.run";

    /// <summary>The label that carries the caller's name of the run, for logs and the audit.</summary>
    public const string CallerRunLabel = "dbdatakit.sandbox.caller-run";

    /// <summary>
    /// The label that says which launcher started the container, with the launcher's runs folder as its value: several launchers can share one
    /// container platform (a developer's machine, a test run), and a launcher's start removes only its own leftovers, never another's running ones.
    /// </summary>
    public const string LauncherLabel = "dbdatakit.sandbox.launcher";

    private readonly ILogger log;
    private readonly ConcurrentDictionary<string, Lazy<Task>> pulls = new(StringComparer.Ordinal);

    // the runs that are open, by id: a shared folder one of them reads is not removed
    private readonly ConcurrentDictionary<string, SandboxRunHandle> open = new(StringComparer.Ordinal);

    // held while a run is opened and while a shared folder is checked and removed, so no run starts to read a folder being removed
    private readonly Lock shares = new();

    /// <summary>The launcher's settings.</summary>
    public SandboxLauncherSettings Settings => settings;

    /// <summary>
    /// What the launcher does when it starts, before it answers anyone: it makes its folders, removes the run folders and containers a crash left
    /// behind (no run is open at start), and runs a probe container on the configured runtime. A probe that fails stops the start with a
    /// <see cref="SandboxLauncherStartException"/> that names the runtime and the platform's answer, so a runtime that cannot run containers
    /// (a broken <c>runsc</c>, a platform that does not answer) is found before a run needs it.
    /// </summary>
    public async Task PrepareAsync(CancellationToken cancel)
    {
        SandboxFolders.Prepare(settings);
        var leftovers = Directory.EnumerateFileSystemEntries(settings.RunsFolder).Select(Path.GetFileName).OfType<string>().ToList();
        foreach (var leftover in Directory.EnumerateFileSystemEntries(settings.RunsFolder))
        {
            log.LogInformation("Removing the run folder {Folder}, left behind by an earlier launcher.", leftover);
            SandboxFolders.Delete(leftover, log);
        }
        foreach (var leftover in Directory.EnumerateDirectories(settings.SharedFolder, ".sharing-*").Concat(Directory.EnumerateDirectories(settings.SharedFolder, ".removing-*")))
            SandboxFolders.Delete(leftover, log);
        var runtime = settings.Runtimes.First();
        try
        {
            await platform.RemoveLeftoversAsync(leftovers, cancel);
            var probe = await OpenCheckedAsync(
                new SandboxRequest("probe", runtime.Key, settings.ProbeCommand, null, null, settings.ProbeMemoryMb, 1, settings.ProbeProcesses, settings.ProbeTimeoutSeconds),
                SandboxCaller.Self(), cancel);
            SandboxResult result;
            await using (probe) result = await probe.StartAsync(cancel);
            if (result.ExitCode != 0 || result.Failure is not null || result.Unavailable is not null || result.TimedOut)
                throw new SandboxLauncherStartException(
                    $"The sandbox launcher's probe run on the container runtime '{platform.Name}' with the image {runtime.Value} failed " +
                    $"(exit {result.ExitCode}{(result.TimedOut ? ", killed at its time limit" : "")}): " +
                    $"{result.Unavailable ?? result.Failure ?? (result.Stderr + result.Stdout).Trim()}. " +
                    "Check that the runtime is registered with the container platform and works on this machine.");
        }
        catch (ContainerPlatformUnavailableException e)
        {
            throw new SandboxLauncherStartException($"The sandbox launcher has no container platform: {e.Message}", e);
        }
        catch (InvalidOperationException e)
        {
            throw new SandboxLauncherStartException(
                $"The sandbox launcher's probe run on the container runtime '{platform.Name}' with the image {runtime.Value} failed: {e.Message}", e);
        }
    }

    /// <summary>
    /// Checks a request and, when it passes, makes the run's folder, reachable only by the sandbox account and the caller's group
    /// <paramref name="callerGid"/> on Linux. The result holds the open run, or why there is none (a refusal, no container platform, a failure).
    /// </summary>
    public Task<(SandboxRunHandle? Run, SandboxResult? Answer)> OpenAsync(string requestJson, int callerGid, CancellationToken cancel) =>
        OpenAsync(requestJson, new SandboxCaller(-1, callerGid), cancel);

    /// <summary>
    /// Checks a request and, when it passes, makes the run's folder, reachable only by the sandbox account and <paramref name="caller"/> (its group
    /// on Linux, its account on Windows). The result holds the open run, or why there is none.
    /// </summary>
    public async Task<(SandboxRunHandle? Run, SandboxResult? Answer)> OpenAsync(string requestJson, SandboxCaller caller, CancellationToken cancel)
    {
        var (request, refusal) = SandboxRequestCheck.Check(requestJson, settings);
        if (request is null) return (null, SandboxResult.Refuse(refusal!));
        try
        {
            return (await OpenCheckedAsync(request, caller, cancel), null);
        }
        catch (ContainerPlatformUnavailableException e)
        {
            return (null, SandboxResult.NoPlatform(e.Message));
        }
        catch (InvalidOperationException e)
        {
            return (null, SandboxResult.Failed(e.Message));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // recovery: the caller is answered with the failure
            log.LogError(e, "The sandbox launcher could not make a run's folder.");
            return (null, SandboxResult.Failed($"The launcher could not make the run's folder: {e.Message}"));
        }
    }

    /// <summary>Opens a run as this process's group, starts it, waits for its end and closes it: for a run that needs no inputs and no files back.</summary>
    public async Task<SandboxResult> RunAsync(string requestJson, CancellationToken cancel)
    {
        var (run, answer) = await OpenAsync(requestJson, SandboxCaller.Self(), cancel);
        if (run is null) return answer!;
        await using (run) return await run.StartAsync(cancel);
    }

    private async Task<SandboxRunHandle> OpenCheckedAsync(SandboxRequest request, SandboxCaller caller, CancellationToken cancel)
    {
        var image = settings.Runtimes[request.Runtime];
        await EnsureImageAsync(image, cancel);
        var id = RandomNumberGenerator.GetHexString(24, lowercase: true);
        var folder = settings.RunsFolder + "/" + id;
        lock (shares)
        {
            // a folder removed since the request was checked is refused here, as one that is not shared
            foreach (var path in request.ReadOnly ?? [])
                if (!Directory.Exists(settings.SharedFolder + "/" + path)) throw new InvalidOperationException($"The folder '{path}' is not shared.");
            SandboxFolders.CreateRunFolder(folder, caller);
            var run = new SandboxRunHandle(this, request, id, folder, image, caller);
            open[id] = run;
            return run;
        }
    }

    /// <summary>
    /// Removes the shared folder <paramref name="path"/> for <paramref name="caller"/>: the answer, or the refusal when the path is not one a share may have
    /// or another account shared it. Only the account that shared the folder removes it, and not while an open run reads it (a run that names it, or a
    /// folder under it, in <see cref="SandboxRequest.ReadOnly"/>).
    /// Design: docs/sandbox.md#sharing-files-with-runs
    /// </summary>
    public (SandboxUnshareAnswer? Answer, string? Refusal) Unshare(string path, SandboxCaller caller)
    {
        if (SandboxRequestCheck.CheckSharedPath(settings.Root, path) is { } why) return (null, why);
        lock (shares)
        {
            var folder = settings.SharedFolder + "/" + path;
            if (!Directory.Exists(folder)) return (new SandboxUnshareAnswer(SandboxUnshare.NotShared, $"The folder '{path}' is not shared."), null);
            var owner = SandboxShare.Owner(settings, path);
            if (owner is null)
                return (null, $"The launcher has no record of the account that shared the folder '{path}', so no account removes it; the launcher's administrator deletes {DbDataKit.Hosting.Startup.ServicePaths.Describe(folder, settings.Root, DbDataKit.Hosting.Startup.ServiceFolder.Data, DbDataKit.Hosting.Startup.ServicePaths.SandboxLauncher, DbDataKit.Hosting.Startup.ServicePaths.ThisMachine)}.");
            if (owner != caller.ToString()) return (null, $"The folder '{path}' was shared by another account; only that account removes it.");
            if (open.Values.FirstOrDefault(r => (r.Request.ReadOnly ?? []).Any(p => p == path || p.StartsWith(path + "/", StringComparison.Ordinal))) is { } reading)
                return (new SandboxUnshareAnswer(SandboxUnshare.InUse, $"The run {reading.Request.Run} reads the folder '{path}'; it is removed once no run reads it, so ask again after the run ends."), null);
            var removing = settings.SharedFolder + "/.removing-" + RandomNumberGenerator.GetHexString(12, lowercase: true);
            Directory.Move(folder, removing);
            SandboxShare.Forget(settings, path);
            SandboxFolders.Delete(removing, log);
        }
        log.LogInformation("Removed the shared folder {Path} for the account {Account}.", path, caller);
        return (new SandboxUnshareAnswer(SandboxUnshare.Removed, $"The folder '{path}' is no longer shared."), null);
    }

    internal async Task<SandboxResult> ExecuteAsync(SandboxRunHandle run, Action<string> created, CancellationToken cancel)
    {
        string id;
        try
        {
            id = await platform.CreateAsync(new SandboxContainer(run.Request, run.Image, run.Folder, run.Id, run.Caller), cancel);
        }
        catch (ContainerPlatformUnavailableException e)
        {
            return SandboxResult.NoPlatform(e.Message);
        }
        catch (InvalidOperationException e)
        {
            return SandboxResult.Failed(e.Message);
        }
        created(id);
        try
        {
            await platform.StartAsync(id, cancel);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(run.Request.TimeoutSeconds));
            int exitCode;
            var timedOut = false;
            try
            {
                exitCode = await platform.WaitAsync(id, limit.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                timedOut = true;
                await platform.KillAsync(id, cancel);
                exitCode = await platform.WaitAsync(id, cancel);
            }
            var (stdout, stderr, truncated) = await platform.LogsAsync(id, settings.MaxOutputBytes, cancel);
            return new SandboxResult(exitCode, stdout, stderr, timedOut) { OutputTruncated = truncated };
        }
        catch (ContainerPlatformUnavailableException e)
        {
            return SandboxResult.NoPlatform(e.Message);
        }
        catch (InvalidOperationException e)
        {
            return SandboxResult.Failed(e.Message);
        }
        finally
        {
            await RemoveContainerAsync(id, run);
        }
    }

    internal async Task RemoveContainerAsync(string id, SandboxRunHandle run)
    {
        try
        {
            await platform.RemoveAsync(id, CancellationToken.None);
        }
        catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException or HttpRequestException)
        {
            // recovery: a container left behind carries the run's label, and the launcher's next start removes it
            log.LogError(e, "The sandbox launcher could not remove the container {Id} of the run {Run} ({CallerRun}).", id, run.Id, run.Request.Run);
        }
    }

    internal void DeleteFolder(SandboxRunHandle run)
    {
        open.TryRemove(run.Id, out _);
        SandboxFolders.Delete(run.Folder, log);
    }

    /// <summary>The process limit the container gets on Docker's API: the run's own, plus the allowance for gVisor's own processes under <c>runsc</c>.</summary>
    internal int ContainerProcesses(int processes) => DockerContainers.ContainerProcesses(settings, processes);

    /// <summary>The body of <c>POST /containers/create</c> on Docker's API for a checked request: every option is the launcher's own.</summary>
    internal JsonObject ContainerBody(SandboxRequest request, string image, string work, string id, int callerGid) =>
        DockerContainers.Body(settings, new SandboxContainer(request, image, work, id, new SandboxCaller(-1, callerGid)));

    // An image the administrator listed is pulled once, on its first run; a run waits for a pull already under way.
    private async Task EnsureImageAsync(string image, CancellationToken cancel)
    {
        if (await platform.ImageExistsAsync(image, cancel)) return;
        var pull = pulls.GetOrAdd(image, i => new Lazy<Task>(() => platform.PullAsync(i, CancellationToken.None)));
        try
        {
            await pull.Value.WaitAsync(cancel);
        }
        finally
        {
            if (pull.Value.IsCompleted) pulls.TryRemove(image, out _);
        }
    }

    /// <summary>
    /// Answers callers on a Unix socket until <paramref name="cancel"/> fires; each connection is one run (<see cref="SandboxProtocol"/>). Only a
    /// caller whose account is in <see cref="SandboxLauncherSettings.ServedAccounts"/> is served, read from the socket's peer credentials, so the
    /// socket file's mode is not the only gate.
    /// </summary>
    public async Task ServeAsync(Socket listener, CancellationToken cancel)
    {
        var sessions = new List<Task>();
        while (!cancel.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync(cancel);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            sessions.RemoveAll(s => s.IsCompleted);
            sessions.Add(Task.Run(() => SandboxProtocol.ServeAsync(this, client, log, cancel), CancellationToken.None));
        }
        // the open runs close with the launcher: their containers are removed and their folders deleted
        await Task.WhenAll(sessions);
    }
}

/// <summary>The launcher cannot start: no container platform answers, or its probe run failed.</summary>
public sealed class SandboxLauncherStartException : Exception
{
    public SandboxLauncherStartException(string message) : base(message) { }

    public SandboxLauncherStartException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// One open run on the launcher: its folder, named with the launcher's own id, which the caller fills before <see cref="StartAsync"/> and reads
/// after it. Disposing it stops the container if it still runs and deletes the folder.
/// </summary>
public sealed class SandboxRunHandle : IAsyncDisposable
{
    private readonly SandboxLauncher launcher;
    private readonly CancellationTokenSource closing = new();
    private Task<SandboxResult>? execution;
    private string? containerId;
    private int started;
    private int disposed;

    internal SandboxRunHandle(SandboxLauncher launcher, SandboxRequest request, string id, string folder, string image, SandboxCaller caller)
    {
        this.launcher = launcher;
        Request = request;
        Id = id;
        Folder = folder;
        Image = image;
        Caller = caller;
    }

    /// <summary>The launcher's id of the run, which names its folder under <c>runs</c>.</summary>
    public string Id { get; }

    /// <summary>The run's folder on the launcher's machine, bound at <c>/work</c>.</summary>
    public string Folder { get; }

    /// <summary>The checked request.</summary>
    public SandboxRequest Request { get; }

    internal string Image { get; }

    internal SandboxCaller Caller { get; }

    /// <summary>Runs the request in its container, to its end or its time limit; a run starts once.</summary>
    public Task<SandboxResult> StartAsync(CancellationToken cancel)
    {
        if (Interlocked.Exchange(ref started, 1) == 1)
            return Task.FromResult(SandboxResult.Refuse($"The run {Id} was started already; a run starts once."));
        if (Volatile.Read(ref disposed) == 1)
            return Task.FromResult(SandboxResult.Refuse($"The run {Id} is closed."));
        execution = ExecuteAsync(cancel);
        return execution;
    }

    private async Task<SandboxResult> ExecuteAsync(CancellationToken cancel)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, closing.Token);
        try
        {
            return await launcher.ExecuteAsync(this, id => containerId = id, linked.Token);
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested)
        {
            return SandboxResult.Failed($"The run {Id} was closed before it ended.");
        }
    }

    /// <summary>Stops the container if it still runs, then deletes the run's folder.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1) return;
        await closing.CancelAsync();
        if (execution is { } running) await running;
        if (containerId is { } id) await launcher.RemoveContainerAsync(id, this);
        launcher.DeleteFolder(this);
        closing.Dispose();
    }
}
