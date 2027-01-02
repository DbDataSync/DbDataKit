using DbDataKit.Runner;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Execution;
using DbDataKit.Runner.Limits;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Runner.Staging;
using DbDataKit.Secrets;
using DbDataKit.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Runner;

/// <summary>
/// The runner engine inside a host process (plan 28a R10, R20): <c>dbdatakit-runner</c> wraps it as a hosted service, the console hosts a copy of it. At start it finds the task host, listens on the socket tasks talk to (in <c>run/</c> in the server's directory, mode 0700), registers this instance in the
/// <c>runner</c> module with what the machine can enforce (<see cref="LimitCapabilities"/>), marks the runs a dead process left as interrupted, and starts the scheduler loop on the materialization cache under <c>cache/</c>. It
/// renews the registration every <see cref="RunnerHostSettings.InstanceHeartbeat"/> (and registers again if the group marked it gone). At stop it ends the loop with its grace period (running tasks are cancelled, their items go back to
/// the queue), marks the instance gone and closes the socket, so a stop leaves no instance live and no run running.
/// </summary>
public class RunnerHost(RunnerHostSettings settings, StateDatabase state, ILogger? logger = null) : IAsyncDisposable
{
    private readonly ILogger _log = logger ?? NullLogger.Instance;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _gate = new();
    private RunnerProtocolHost? _host;
    private Task? _loop;
    private Task? _beat;
    private Task? _staging;
    private Guid? _instance;
    private RunnerControl? _control;
    private RunnerScheduler? _scheduler;
    private volatile bool _silent;
    private volatile bool _draining;
    private IReadOnlyDictionary<string, string> _capabilities = new Dictionary<string, string>();
    private readonly string _workerId = $"{Environment.MachineName}-{Environment.ProcessId}-{Guid.NewGuid():N}";

    /// <summary>The answers this process's runs handed over (<c>Answer</c>), held in memory for the console that started each run; null until the engine has started.</summary>
    public DbDataKit.Runner.Protocol.Server.RunAnswers? Answers => _host?.Answers;

    /// <summary>What the secret references of this runner's connections and channels are resolved with; null until the engine has started.</summary>
    public ISecretResolver? SecretResolver { get; private set; }

    /// <summary>The control over the tasks; null until the engine has started.</summary>
    public RunnerControl? Control => _control;

    /// <summary>This process's row in the group's instances; null until the engine has started and after it has stopped.</summary>
    public Guid? InstanceId => _instance;

    /// <summary>What this machine reports about itself (memory and CPU limits, the operating system, the network).</summary>
    public IReadOnlyDictionary<string, string> Capabilities => _capabilities;

    /// <summary>How long an instance may be silent before it is not live to the group.</summary>
    public TimeSpan Lease => settings.InstanceLease;

    /// <summary>The release channels the group is configured with, as they are now.</summary>
    public Func<DbDataKit.Dialect.ReleaseChannelList> ReleaseChannels => settings.ReleaseChannels;

    /// <summary>
    /// For a test or a diagnosis: while true this process renews neither its instance row nor the leases of its work items, as a process that was stopped or cut off from the database would. Its tasks keep running; the group takes the items
    /// once the lease runs out, and a process that is let go again finds out it lost them.
    /// </summary>
    public bool SuspendHeartbeats
    {
        get => _silent;
        set
        {
            _silent = value;
            if (_scheduler is not null) _scheduler.SuspendHeartbeats = value;
        }
    }

    /// <summary>While true this instance takes no new work (maintenance of the state, plan 29b C05); what is running finishes.</summary>
    public bool Draining
    {
        get => _draining;
        set
        {
            _draining = value;
            if (_scheduler is not null) _scheduler.Draining = value;
        }
    }

    /// <summary>The runs this instance has going now.</summary>
    public int RunningCount => _scheduler?.RunningCount ?? 0;

    private StagingFollower? _follower;

    /// <summary>How many ticks the scheduler's loop has ended since the start (<see cref="RunnerScheduler.Ticks"/>); 0 before the start.</summary>
    public long SchedulerTicks => _scheduler?.Ticks ?? 0;

    /// <summary>How many passes the staging follower has ended since the start (<see cref="StagingFollower.Passes"/>); 0 before the start or when staging is off.</summary>
    public long StagingPasses => _follower?.Passes ?? 0;

    /// <summary>The runner group this instance belongs to.</summary>
    public string Group => settings.Group;

    /// <summary>How this host turns a connection slot into a login, once it has started (null before): what a run uses, and what the binding test of the API tries (UI08).</summary>
    public DbDataKit.Runner.Protocol.Server.ISlotResolver? Slots { get; private set; }

    /// <summary>The runner's own directory of <c>connection/1</c> files; a file there answers to a name before a copy the console sent.</summary>
    public string ConnectionsDirectory => settings.ConnectionsDirectory;

    /// <summary>The same resolver as <see cref="Slots"/>, as what it is: the connection copies API asks it which references of a copy resolve here (plan 27a IX23).</summary>
    public DbDataKit.Runner.Connections.RunnerSlotResolver? Resolver { get; private set; }

    /// <summary>The name this runner's scheduler claims work items under; the group view counts an instance's running items by it.</summary>
    public string WorkerId => _workerId;

    /// <summary>The capability rows that are about the process, not the machine: the group view does not show them as capabilities.</summary>
    public static readonly IReadOnlySet<string> InternalCapabilities = new HashSet<string>(StringComparer.Ordinal) { "process_id", "worker_id" };

    public string TaskHostPath { get; private set; } = "";

    /// <summary>The channels this runner serves.</summary>
    public IReadOnlyCollection<string> Channels => settings.Channels;

    /// <summary>Why each channel the group's settings name and the channels list does not hold is not served (<see cref="RunnerHostSettings.StrayChannels"/>).</summary>
    public IReadOnlyList<string> StrayChannels => settings.StrayChannels;

    /// <summary>How this runner runs author code: through the sandbox launcher the <c>sandbox:</c> section names, and unsandboxed only for a version an administrator allowed.</summary>
    private AuthorCodePolicy AuthorCodeOf(DbDataKit.Sandbox.SandboxServiceSettings sandbox)
    {
        var publisher = new DefinitionPublisher(state, settings.Kinds ?? RunnerPackages.Kinds(), null, "runner");
        return new AuthorCodePolicy
        {
            Launcher = sandbox.Client(),
            Missing = sandbox.Missing,
            Allowance = settings.UnsandboxedAllowance ?? ((package, channel, version) => publisher.ChannelBindingsOf(channel, PackageActivator.Kind, package).RunWithoutSandbox.GetValueOrDefault(version)),
            AuditService = settings.ServiceId,
            AllowAnyHost = settings.AllowAnyHost,
        };
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // a program that cannot start a task is not started: the missing file is named now, not at the first run
        TaskHostPath = RunnerTaskHost.Require(settings.TaskHostPath);
        Directory.CreateDirectory(settings.CacheDirectory);
        Directory.CreateDirectory(settings.ScratchDirectory);

        var instances = new RunnerInstances(state);

        _host = await RunnerProtocolHost.StartAsync(new RunnerProtocolHostOptions { Directory = settings.SocketDirectory, Loggers = settings.Loggers }, cancellationToken).ConfigureAwait(false);
        var payloads = new PayloadStore(state);
        var publisher = new DefinitionPublisher(state, settings.Kinds ?? RunnerPackages.Kinds(), payloads, "runner") { ReleaseChannels = settings.ReleaseChannels };

        // connection slots (plan 28c E02): the bindings are the publisher's, the connections a directory of connection/1 files, the secrets the runner's own providers; every secret the resolver reveals is registered with the process's redactor, which the run log uses
        var redactor = Redactor.Process;
        var catalog = settings.Connections ?? new LayeredConnectionCatalog(new DirectoryConnectionCatalog(settings.ConnectionsDirectory), new StoredConnectionCatalog(new ConnectionCopies(state)));
        var secrets = settings.Secrets ?? RunnerHostSettings.DefaultSecrets(settings.SecretStore, RunnerHostSettings.VaultConnections(settings.VaultsDirectory, new ConnectionCopies(state)), settings.Vault);
        SecretResolver = secrets;
        var slots = new RunnerSlotResolver(publisher, catalog, secrets, redactor, settings.Kerberos, settings.KerberosSignIn, settings.Providers) { ReleaseChannels = settings.ReleaseChannels };
        Slots = slots;
        Resolver = slots;
        var authorCode = settings.Sandbox is { } sandbox ? AuthorCodeOf(sandbox) : null;
        var executor = new TaskExecutor(state, _host, new TaskExecutorOptions
        {
            DataDirectory = settings.Directory,
            TaskHostPath = TaskHostPath,
            Service = RunnerNames.EngineService,
            Redactor = redactor,
            Slots = slots,
            Connectors = settings.Connectors?.Invoke(catalog, secrets, slots),
            Logger = _log,
            InheritedVariables = [.. new TaskExecutorOptions { DataDirectory = settings.Directory }.InheritedVariables, .. settings.TaskEnvironment],
            AuthorCode = authorCode,
            GroupLimits = settings.GroupLimits,
        });

        // the runs a process that died left behind: only marked when no instance of the group is live (another one may be running them)
        if (instances.ListLive(settings.InstanceLease).Count == 0)
        {
            var interrupted = executor.InterruptStaleRuns(state.Time.GetUtcNow());
            if (interrupted > 0) _log.LogWarning("{Count} run(s) of an earlier process were still marked running and are now marked interrupted.", interrupted);
        }

        _capabilities = LimitCapabilities.Detect();
        Register(instances);

        var cache = new ArtifactCache(settings.CacheDirectory, new PayloadArtifactSource(payloads));
        var scheduler = new RunnerScheduler(state, settings.WrapRunner?.Invoke(executor) ?? executor, cache,
            new DefinitionVersionSource(new DefinitionStore(state), publisher),
            new RunnerSchedulerOptions
            {
                Channels = settings.Channels,
                Service = RunnerNames.EngineService,
                Tick = settings.Tick,
                MaxConcurrentRuns = settings.MaxConcurrentRuns,
                CancellationGrace = settings.CancellationGrace,
                Heartbeat = settings.InstanceHeartbeat,
                Lease = settings.InstanceLease,
                WorkerId = _workerId,
                Instance = () => _instance,
                Logger = _log,
                Slots = slots,
                Platform = settings.Platform,
            });
        _scheduler = scheduler;
        scheduler.SuspendHeartbeats = _silent;
        scheduler.Draining = _draining;
        _control = new RunnerControl(state, scheduler, settings.ServiceId, settings.Retention, settings.ReleaseChannels);
        // the loops stop on _stopping, not on the token that started the host
        _loop = Task.Run(() => scheduler.RunAsync(_stopping.Token), CancellationToken.None);
        _beat = Task.Run(() => HeartbeatAsync(instances, _stopping.Token), CancellationToken.None);

        // staging (plan 28a R17): every staged version of a package is prepared here and reported; whichever instance sees every live one ready activates it (R18: after the runs in flight, with the progress migration)
        var activator = new PackageActivator(state, publisher, new ActivationOptions
        {
            MaxWait = settings.ActivationMaxWait, Service = RunnerNames.EngineService, Logger = _log,
            CompatibilityWarning = settings.GroupInstance is not { } group ? null : (name, channel, version) => DbDataKit.Lineage.CompatibilityCheck.Warning($"Serving version {version} of '{name}' in '{channel}'",
                Deployments.RunnerCompatibility.CheckVersion(state, publisher, group(), name, channel, version, catalog.Find).Findings),
        });
        var follower = new StagingFollower(state, publisher, cache, activator, new StagingOptions { Instance = () => _instance, Lease = settings.InstanceLease, Poll = settings.Tick, Contracts = settings.StagingContracts ?? RunnerContracts.Check, Gate = settings.VersionGate, Platform = settings.Platform, Logger = _log, Shares = authorCode?.Launcher, AuditService = settings.ServiceId });
        _follower = follower;
        if (settings.Staging) _staging = Task.Run(() => follower.RunAsync(_stopping.Token), CancellationToken.None);
        _log.LogInformation("Runner {Instance} serving the channels {Channels} (task host {TaskHost}).", _instance, string.Join(", ", settings.Channels), TaskHostPath);
        foreach (var stray in settings.StrayChannels) _log.LogWarning("{Problem}", stray);
    }

    private static bool ProcessRuns(LiveInstance instance)
    {
        if (!instance.Capabilities.TryGetValue("process_id", out var text) || !int.TryParse(text, out var pid)) return true;
        try { using var process = System.Diagnostics.Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>
    /// One row per process: registers this process, reports what the machine can enforce (also as read-only labels: <c>network:outside</c>, <c>os:linux</c>, <c>memory_limit:watched</c>), copies the labels the group's settings give
    /// this machine, and clears what an earlier process of this machine left (rows that are gone, lapsed or whose process is dead).
    /// </summary>
    private void Register(RunnerInstances instances)
    {
        var id = instances.Register(settings.ServiceId, Environment.MachineName, settings.Version ?? typeof(RunnerHost).Assembly.GetName().Version?.ToString() ?? "0.0.0",
            definitionFormats: (settings.Kinds ?? RunnerPackages.Kinds()).FormatText, generation: settings.Generation);
        var all = new Dictionary<string, string>(_capabilities, StringComparer.Ordinal)
        {
            ["process_id"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["worker_id"] = _workerId,
        };
        instances.ReplaceCapabilities(id, all);
        instances.ReplaceReportedLabels(id, RunnerLabels.FromCapabilities(_capabilities));
        foreach (var dead in instances.LiveInstances(settings.InstanceLease).Where(i => i.Instance.Id != id && i.Instance.Host == Environment.MachineName && !ProcessRuns(i)))
            instances.Remove(dead.Instance.Id);

        instances.RemoveLapsed(settings.ServiceId, Environment.MachineName, id, settings.InstanceLease);
        CopyAdminLabels(instances, id);
        lock (_gate) _instance = id;
    }

    // the labels the group's settings give this machine, onto this instance; a settings file that does not read leaves the labels as they are and says why
    private string? _labelsProblem;

    private void CopyAdminLabels(RunnerInstances instances, Guid id)
    {
        if (settings.AdminLabels is not { } read) return;
        IReadOnlyList<string> labels;
        try { labels = read(Environment.MachineName); }
        catch (InvalidOperationException ex)
        {
            // recovery: the runner keeps the labels it had
            if (_labelsProblem != ex.Message) _log.LogError(ex, "The labels of this machine could not be read from the group's settings; the runner keeps the labels it had: {Message}", ex.Message);
            _labelsProblem = ex.Message;
            return;
        }

        _labelsProblem = null;
        instances.ReplaceAdminLabels(id, labels);
    }

    [DbDataKit.Failures.FailureEdge("each heartbeat")]
    private async Task HeartbeatAsync(RunnerInstances instances, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(settings.InstanceHeartbeat);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_silent) continue;
                try
                {
                    if (_instance is { } id)
                    {
                        var before = instances.Get(id);
                        var silent = before is null ? TimeSpan.Zero : state.Time.GetUtcNow() - before.HeartbeatAt;
                        if (silent > settings.InstanceLease)
                            _log.LogWarning("This runner was silent for {Silent} (the lease is {Lease}): the group may have taken its work items; any item it lost is cancelled here and its result is not recorded.", silent, settings.InstanceLease);
                        if (before is null || !instances.Heartbeat(id))
                        {
                            _log.LogWarning("The instance {Instance} was removed or marked gone by the group; registering again.", id);
                            Register(instances);
                        }
                        else CopyAdminLabels(instances, id);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    DbDataKit.Failures.FailureLog.Fail(_log, ex, "renewing the instance registration", level: Microsoft.Extensions.Logging.LogLevel.Warning);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        try
        {
            // the loop's own end: running tasks are cancelled and given the grace period, their items go back to the queue, the leases are released
            if (_loop is not null) await _loop.ConfigureAwait(false);
            if (_beat is not null) await _beat.ConfigureAwait(false);
            if (_staging is not null) await _staging.ConfigureAwait(false);
        }
        finally
        {
            if (_instance is { } id)
            {
                try { new RunnerInstances(state).MarkGone(id); }
                // recovery: the instance's row lapses on its own
                catch (Exception ex) { _log.LogWarning(ex, "Marking the instance gone failed: {Message}", ex.Message); }
                lock (_gate) _instance = null;
            }

            if (_host is not null) await _host.DisposeAsync().ConfigureAwait(false);
            _host = null;
        }
    }

    /// <summary>
    /// Stops the loops first when the host was started and not stopped: a loop left running would keep reading a state database that its owner may
    /// already have dropped, and nothing could cancel it once the token's source is gone.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_loop is not null && !_stopping.IsCancellationRequested) await StopAsync(CancellationToken.None).ConfigureAwait(false);
        if (_host is not null) await _host.DisposeAsync().ConfigureAwait(false);
        _host = null;
        _scheduler?.Dispose();
        _stopping.Dispose();
    }
}
