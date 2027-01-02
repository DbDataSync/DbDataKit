using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.State;

namespace DbDataRunner.Server;

/// <summary>Where a DbDataRunner server keeps what is its own, where it listens and how it schedules.</summary>
/// <param name="Directory">
/// The server's directory (<c>--repo</c>): <c>server.yaml</c>, the join request and the startup logs. Its other files are in <see cref="Volume"/>.
/// </param>
/// <param name="Listen">The address of the management API; HTTPS, and a name or address of this machine.</param>
public sealed record RunnerSettings(string Directory, Uri Listen)
{
    public const string Product = "dbdatakit-runner";

    /// <summary>Every address it listens on (<c>listen</c> as a list): <see cref="Listen"/> is the first, the one reported to the console. Empty: <see cref="Listen"/> alone.</summary>
    public IReadOnlyList<Uri> ListenAll { get; init; } = [];

    /// <summary>
    /// The start skipped the folder step's check of the data folder's owner and access list (<c>--skip-folder-permissions-check</c>, or
    /// <c>startup.skip_folder_permissions_check: true</c> in the settings file): <c>/version</c> says so, and the console's posture page marks the server.
    /// </summary>
    public bool SkipFolderPermissionsCheck { get; init; }

    /// <summary>
    /// The server runs with the development flag (<c>server run --development</c>): a management call without a token is the development administrator,
    /// with every server role. The start refuses the flag on a listener that is not loopback, and under a service manager.
    /// </summary>
    public bool Development { get; init; }
    /// <summary>The address a first start listens on when no port is configured: the first port of the Runner's sub-block, or the next free one (<see cref="DbDataKit.Hosting.Startup.ListenPorts"/>).</summary>
    public const string DefaultListen = "https://127.0.0.1:7840";

    /// <summary>The service's name in the suite's folders and variables (<see cref="SuiteEnvironment"/>): <c>runner</c>.</summary>
    public const string ServiceName = "runner";

    /// <summary>The variable that names the server's directory for every command (a container sets it once, so <c>docker exec</c> reaches the same files the server uses): <c>DBDATAKIT_DATA_RUNNER</c>, or the folder <c>runner</c> under <c>DBDATAKIT_DATA</c>.</summary>
    public static string DirectoryVariable => SuiteEnvironment.FolderVariable(ServiceName);

    /// <summary>The state engine (<c>sqlserver</c> or <c>postgres</c>; unset, the <c>state:</c> section of <c>server.yaml</c> names it): <c>DBDATAKIT_STATE_RUNNER_ENGINE</c>, else <c>DBDATAKIT_STATE_ENGINE</c>.</summary>
    public static string StateEngineVariable => SuiteEnvironment.StateEngineVariableOf(ServiceName);

    /// <summary>The connection string of a server engine; a <c>secret:</c> or <c>env:</c> reference in it is resolved when the state is opened: <c>DBDATAKIT_STATE_RUNNER_CONNECTION</c>, else <c>DBDATAKIT_STATE_CONNECTION</c>.</summary>
    public static string StateConnectionVariable => SuiteEnvironment.StateConnectionVariableOf(ServiceName);

    /// <summary>The size cap of one uploaded file, in bytes (<see cref="RunnerPublishing.DefaultMaxArtifactBytes"/> when unset).</summary>
    public const string MaxArtifactBytesVariable = "DBDATAKIT_RUNNER_MAX_ARTIFACT_BYTES";

    /// <summary>The longest an activation waits for the runs in flight of a package, in seconds (default 600: ten minutes); after it the activation is not applied, names the busy tasks and is tried again.</summary>
    public const string ActivationMaxWaitVariable = "DBDATAKIT_RUNNER_ACTIVATION_MAX_WAIT_SECONDS";

    /// <summary>
    /// Names of variables of the runner's own environment that task processes also see, separated by commas (test grade: how the logins of a Build refresh reach it before the runner resolves connection slots, plan 28c E02).
    /// They are visible to every task of the runner; never in a package, argv or a file.
    /// </summary>
    public const string TaskEnvironmentVariable = "DBDATAKIT_RUNNER_TASK_ENVIRONMENT";

    /// <summary>The channels a runner serves when the group's <c>runner.yaml</c> names none and the install has the default channels list.</summary>
    public static IReadOnlyList<string> DefaultChannels => DbDataKit.Dialect.ReleaseChannelList.Default.Names;

    /// <summary>The state database's engine and connection: SQL Server or PostgreSQL. Nothing named is refused when the state is opened.</summary>
    public StateSettings State { get; init; } = new();

    /// <summary>Where each state setting came from, for <c>GET /api/v1/state</c>; null: worked out from the directory when asked.</summary>
    public StateSources? StateSources { get; init; }

    /// <summary>The size cap of one file uploaded through the publish API.</summary>
    public long MaxArtifactBytes { get; init; } = RunnerPublishing.DefaultMaxArtifactBytes;

    /// <summary>Whether this runner prepares staged versions and activates them when every live runner is ready (plan 28a R17). On; a test of the manual publish API or a diagnosis turns it off.</summary>
    public bool Staging { get; init; } = true;

    /// <summary>What staging says of the contracts a package was built against (null: <see cref="RunnerContracts.Check"/>). Lets this instance judge them as an older runner of a mixed group would, which a test uses.</summary>
    public Func<DbDataKit.Runner.PackageManifest, string?>? StagingContracts { get; init; }

    /// <summary>The platform this runner is, as a runtime identifier (null: the process's own, <see cref="DbDataKit.Runner.RuntimePlatforms.Current"/>). It picks the runtime package a definition runs on; a test gives the other platform than the one it runs on.</summary>
    public string? Platform { get; init; }

    /// <summary>The longest an activation waits for the runs of a package in flight (plan 28a R18): ten minutes by default.</summary>
    public TimeSpan ActivationMaxWait { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Checks the signature of a published version (plan 30 section 6.2); null: the default, which finds every version unsigned.</summary>
    public IVersionSignatureVerifier? SignatureVerifier { get; init; }

    /// <summary>Where the secrets a manifest names are looked up (a webhook trigger's <c>secret</c>); null: the environment (<c>DBDATAKIT_SECRET_&lt;NAME&gt;</c>).</summary>
    public DbDataKit.Secrets.ISecretResolver? Secrets { get; init; }

    /// <summary>The runner's own encrypted store as a provider of the chain connection slots resolve against (plan 28c E20d); null: none. <see cref="RunnerServer"/> sets it to the store in the server's directory.</summary>
    public DbDataKit.Secrets.ISecretProvider? SecretStore { get; init; }

    /// <summary>The runner's Kerberos accounts, as a task's ticket is made from them (the group's store when the server starts; a test names its own).</summary>
    public DbDataKit.Kerberos.KerberosProcessAccount.Source? Kerberos { get; init; }

    /// <summary>Gets a task's ticket from a keytab (MIT's kinit when null).</summary>
    public DbDataKit.Kerberos.KerberosSignInStep? KerberosSignIn { get; init; }

    /// <summary>Variables of the runner's environment a task process sees in addition to the executor's default list (<see cref="TaskEnvironmentVariable"/>).</summary>
    public IReadOnlyList<string> TaskEnvironment { get; init; } = [];

    /// <summary>The install's channels list as it is now; null: <c>lifecycles/default.yaml</c> of the runner's copy of its configuration folder in <see cref="Volume"/>.</summary>
    public Func<DbDataKit.Dialect.ReleaseChannelList>? ReleaseChannels { get; init; }

    private DbDataKit.Connections.Bindings.LifecycleSource? _channelsSource;

    /// <summary>The channels list this runner reads: <see cref="ReleaseChannels"/>, or the one in its copy.</summary>
    public Func<DbDataKit.Dialect.ReleaseChannelList> ReleaseChannelsNow => ReleaseChannels ?? (() => (_channelsSource ??= RunnerConfigCopyApi.ChannelsOf(Volume)).Current);

    /// <summary>The channels whose tasks this runner schedules.</summary>
    public IReadOnlyList<string> Channels { get; init; } = DefaultChannels;

    /// <summary>Why each channel <c>runner.yaml</c> names and the channels list does not hold is not served (<see cref="StrayChannelsOf"/>); empty when there is none.</summary>
    public IReadOnlyList<string> StrayChannels { get; init; } = [];

    /// <summary>How often the scheduler looks for due tasks.</summary>
    public TimeSpan Tick { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a task has to stop when the runner stops or the task is cancelled, before its process is killed.</summary>
    public TimeSpan CancellationGrace { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often this instance renews its registration and the leases of the items it runs (plan 28a QR3: 30 seconds).</summary>
    public TimeSpan InstanceHeartbeat { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>A lease other than three heartbeats (QR3: 90 seconds with the default heartbeat); must be longer than the heartbeat.</summary>
    public TimeSpan? InstanceLeaseOverride { get; init; }

    /// <summary>An instance that has not renewed its registration for this long is not live to the others, and the work items it holds are taken by another runner.</summary>
    public TimeSpan InstanceLease => InstanceLeaseOverride ?? InstanceHeartbeat * 3;

    /// <summary>The task host to start for an assembly package; null: the one published beside this program (<see cref="RunnerTaskHost"/>).</summary>
    public string? TaskHostPath { get; init; }

    /// <summary>The folder of the built-in packages' files (<c>builtin/</c>); null: the one published beside this program.</summary>
    public string? BuiltinDirectory { get; init; }

    /// <summary>A name for the instance's group; instances that share a database and a group name share their queue, instances and settings.</summary>
    public string Group { get; init; } = RunnerState.DefaultGroup;

    /// <summary>Tells the Gateway groups this server's group is linked with what a task's run wrote (plan 24a UC13); null: nothing is sent (a test, a tool).</summary>
    public RunnerDataChanges? DataChanges { get; init; }

    /// <summary>Makes the connector runtime that serves hosted connections (<see cref="RunnerHostedConnections"/>); null until the server is built, which sets it over its outbound gate and audit.</summary>
    public Func<DbDataKit.Runner.Connections.IConnectionCatalog, DbDataKit.Secrets.ISecretResolver, DbDataKit.Runner.Protocol.Server.ISlotResolver, DbDataKit.Runner.Protocol.Server.IConnectorRuntime>? Connectors { get; init; }

    /// <summary>Where the sandbox launcher is and what author code does when it does not answer; null until the server is built, which reads the <c>sandbox:</c> section of <c>server.yaml</c>.</summary>
    public DbDataKit.Sandbox.SandboxServiceSettings? Sandbox { get; init; }

    /// <summary>What allows a version of author code to run unsandboxed (<see cref="DbDataKit.Runner.RunnerHostSettings.UnsandboxedAllowance"/>); null: the allowances written into the channels' bindings. Code only, for tests.</summary>
    public Func<string, string, string, BindingGrant?>? UnsandboxedAllowance { get; init; }

    /// <summary>The <c>connections.allow_any_host</c> of <c>server.yaml</c>, set when the server is built: written in the record of an open HTTP connection given to an unsandboxed task (<see cref="DbDataKit.Runner.RunnerHostSettings.AllowAnyHost"/>).</summary>
    public bool AllowAnyHost { get; init; }

    /// <summary>How often the server reads its outbound list in its state again, when something other than the file says (tests); null: <c>outbound_refresh_seconds</c> of <c>server.yaml</c> (<see cref="DbDataKit.Outbound.OutboundSettings.ReadRefresh"/>).</summary>
    public TimeSpan? OutboundRefresh { get; init; }

    /// <summary>What the engine of <c>DbDataKit.Runner</c> is configured with: this server's directory, group, channels and timing.</summary>
    /// <summary>
    /// The folder of the server's working files: the certificate, the secret store, the state file, <c>cache/</c> (the materialized package versions),
    /// <c>scratch/</c> (a directory per run, removed after it), <c>run/</c> (the socket the task processes talk to, mode 0700) and <c>connections/</c>.
    /// Default: <see cref="VolumeOf"/> of <see cref="Directory"/>.
    /// Design: docs/install.md#the-data-folder-and-the-volume
    /// </summary>
    public string Volume
    {
        get => _volume ?? VolumeOf(Directory);
        init => _volume = value;
    }

    private readonly string? _volume;

    /// <summary>The volume folder of a server directory: <c>DBDATAKIT_VOLUME_RUNNER</c>, else the directory itself.</summary>
    public static string VolumeOf(string directory, Func<string, string?>? environment = null) => SuiteEnvironment.VolumeFolder(ServiceName, directory, environment);

    public DbDataKit.Runner.RunnerHostSettings ToHostSettings() => new(Volume)
    {
        Channels = Channels,
        StrayChannels = StrayChannels,
        ReleaseChannels = ReleaseChannelsNow,
        Group = Group,
        Version = typeof(RunnerSettings).Assembly.GetName().Version?.ToString(),
        Generation = DbDataKit.Web.Trust.SuiteCompatibility.Generation,
        Tick = Tick,
        CancellationGrace = CancellationGrace,
        InstanceHeartbeat = InstanceHeartbeat,
        InstanceLeaseOverride = InstanceLeaseOverride,
        TaskHostPath = TaskHostPath,
        Staging = Staging,
        StagingContracts = StagingContracts,
        Platform = Platform,
        TaskEnvironment = TaskEnvironment,
        SecretStore = SecretStore,
        Kerberos = Kerberos,
        KerberosSignIn = KerberosSignIn,
        Providers = RunnerOutbound.Providers,
        ActivationMaxWait = ActivationMaxWait,
        WrapRunner = DataChanges is { } changes ? runner => new DataChangeRunner(runner, changes) : null,
        Connectors = Connectors,
        Sandbox = Sandbox,
        UnsandboxedAllowance = UnsandboxedAllowance,
        AllowAnyHost = AllowAnyHost,
        Retention = State.Retention,
    };

    public string ServerYaml => Path.Combine(Directory, "server.yaml");

    public string CacheDirectory => Path.Combine(Volume, DbDataKit.Recovery.RecoveryFiles.RunnerCacheFolder);

    public string ScratchDirectory => Path.Combine(Volume, DbDataKit.Recovery.RecoveryFiles.RunnerScratchFolder);

    /// <summary>The socket's directory. Short, because a Unix socket path has a small limit.</summary>
    public string SocketDirectory => Path.Combine(Volume, DbDataKit.Hosting.Local.LocalOperationChannel.RunFolderName);

    /// <summary>What <c>--repo</c> defaults to: <see cref="DirectoryVariable"/> or the runner's folder under <c>DBDATAKIT_DATA</c>, else a folder under the user's local application data (an interactive run; the registered service names its folder, <see cref="SuiteEnvironment.ResolveServiceFolder"/>).</summary>
    public static string DefaultDirectory(Func<string, string?>? environment = null) =>
        SuiteEnvironment.ResolveDataFolder(ServiceName, environment, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dbdatakit-runner", "server"));

    /// <summary>The state settings the environment names; empty when it names none, which opening the state refuses.</summary>
    public static StateSettings StateFrom(Func<string, string?>? environment, string? engineFlag = null) =>
        SuiteEnvironment.ResolveState(ServiceName, environment, engineFlag) ?? new StateSettings();

    /// <summary>The state settings of the directory's runner (plan 29b C07): <see cref="RunnerState.Resolve"/>, as the server and the local verbs read them.</summary>
    public static StateSettings StateFrom(string directory, Func<string, string?>? environment, string? engineFlag = null) =>
        RunnerState.Resolve(directory, environment, engineFlag).Settings;

    public static TimeSpan ActivationMaxWaitFrom(Func<string, string?>? environment)
    {
        var text = (environment ?? Environment.GetEnvironmentVariable)(ActivationMaxWaitVariable);
        if (string.IsNullOrWhiteSpace(text)) return TimeSpan.FromMinutes(10);
        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : throw new ArgumentException($"{ActivationMaxWaitVariable} is a number of seconds, such as 600.");
    }

    public static IReadOnlyList<string> TaskEnvironmentFrom(Func<string, string?>? environment)
    {
        var text = (environment ?? Environment.GetEnvironmentVariable)(TaskEnvironmentVariable);
        return string.IsNullOrWhiteSpace(text) ? [] : text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();
    }

    public static long MaxArtifactBytesFrom(Func<string, string?>? environment)
    {
        var text = (environment ?? Environment.GetEnvironmentVariable)(MaxArtifactBytesVariable);
        if (string.IsNullOrWhiteSpace(text)) return RunnerPublishing.DefaultMaxArtifactBytes;
        return long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bytes) && bytes > 0
            ? bytes
            : throw new ArgumentException($"{MaxArtifactBytesVariable} is a whole number of bytes, such as 536870912.");
    }

    /// <summary>
    /// The group the <c>group:</c> line of <c>server.yaml</c> in <paramref name="directory"/> names (<see cref="DbDataKit.Hosting.Startup.ServerGroup"/>),
    /// <c>main</c> without the line.
    /// </summary>
    /// <exception cref="ArgumentException">The line names no group.</exception>
    public static string GroupOf(string directory)
    {
        var file = RunnerState.SettingsFile(directory);
        try
        {
            return DbDataKit.Hosting.Startup.ServerGroup.Read(file) ?? RunnerState.DefaultGroup;
        }
        catch (InvalidOperationException e)
        {
            throw new ArgumentException(e.Message, e);
        }
    }

    /// <summary>
    /// The channels the group serves: those the group's <c>runner.yaml</c> names, in this runner's copy of the console's configuration under <paramref name="volume"/>
    /// (<see cref="RunnerGroupConfig.Channels"/>), that are on the install's channels list in the copy. A channel off the list is left out and named by
    /// <see cref="StrayChannelsOf"/>: one stale name does not stop the Runner, which keeps serving the other channels and takes the corrected copy the console sends.
    /// Design: docs/publishing.md#what-is-left-under-a-channel-off-the-list
    /// </summary>
    public static IReadOnlyList<string> ChannelsOf(string volume)
    {
        var list = DbDataKit.Connections.Bindings.LifecycleFile.Read(volume);
        return [.. RunnerGroupConfig.Channels(RunnerGroupConfig.Open(RunnerConfigCopyApi.Open(volume)), list).Where(list.Contains)];
    }

    /// <summary>
    /// Why each channel <c>runner.yaml</c> names under <paramref name="volume"/> and the install's channels list does not hold is not served, naming <c>runner.yaml</c>, the channel and the list;
    /// empty when every channel it names is on the list. The Runner logs each at start and its status lists each as a problem.
    /// </summary>
    public static IReadOnlyList<string> StrayChannelsOf(string volume)
    {
        var list = DbDataKit.Connections.Bindings.LifecycleFile.Read(volume);
        return [.. RunnerGroupConfig.Channels(RunnerGroupConfig.Open(RunnerConfigCopyApi.Open(volume)), list)
            .Select(c => list.NotOnList(c, $"{RunnerGroupConfig.FileName}: `{RunnerGroupConfig.ChannelsKey}`"))
            .OfType<string>().Select(p => p + " The Runner does not serve it; the console's Channels page lists it under what is left under a channel off the list, to move or remove.")];
    }
}
