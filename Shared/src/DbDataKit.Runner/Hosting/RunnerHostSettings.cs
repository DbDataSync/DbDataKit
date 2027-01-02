using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Execution;
using DbDataKit.Secrets;
using DbDataKit.Runner.Staging;

namespace DbDataKit.Runner;

/// <summary>
/// What a host of the runner engine (<see cref="RunnerHost"/>) is configured with: where it keeps what is its own, which group it belongs to, the channels it serves, how many tasks it runs at once and the timing of its loops.
/// <c>dbdatakit-runner</c> builds it from its settings; the console's embedded runner builds it from the <c>runner:</c> section of its <c>settings.yaml</c>.
/// </summary>
/// <param name="Directory">
/// The host's directory for the runner's files: <c>cache/</c> (the materialized package versions), <c>scratch/</c> (a directory per run, removed after it) and <c>run/</c> (the socket the task processes talk to, mode 0700).
/// </param>
public sealed record RunnerHostSettings(string Directory)
{
    /// <summary>The channels whose tasks this runner schedules. A host may pass a collection that changes while it runs (the console's embedded runner starts serving production the moment an administrator chooses it); the scheduler reads it at every tick.</summary>
    public required IReadOnlyCollection<string> Channels { get; init; }

    /// <summary>Why each channel the group's settings name and the install's channels list does not hold is not served: logged at start and listed as a problem in the status. Empty when there is none.</summary>
    public IReadOnlyList<string> StrayChannels { get; init; } = [];

    /// <summary>
    /// The install's channels list as it is now: which channels are production (a recorded run's warning, the production-connection check of a run) and
    /// which production channel each other channel reads from. <c>dbdatakit-runner</c> reads it from <c>lifecycles/default.yaml</c> of its configuration folder.
    /// </summary>
    public Func<DbDataKit.Dialect.ReleaseChannelList> ReleaseChannels { get; init; } = () => DbDataKit.Dialect.ReleaseChannelList.Default;

    /// <summary>The runner group this instance belongs to; instances that share a database and a group name share their queue and instances.</summary>
    public string Group { get; init; } = RunnerNames.DefaultGroup;

    /// <summary>The service the instance registers under and the audit names (<c>dbdatakit-runner</c>; the console's embedded runner is <c>dbdatakit</c>).</summary>
    public string ServiceId { get; init; } = RunnerNames.ServiceId;

    /// <summary>The version the instance reports; null: the library's.</summary>
    public string? Version { get; init; }

    /// <summary>The compatibility generation of this program (24a UC05, <c>SuiteCompatibility.Generation</c> in <c>DbDataKit.Web</c>); recorded in the instance row. Null records none.</summary>
    public int? Generation { get; init; }

    /// <summary>How many tasks this runner runs at once (the cap that keeps a heavy run from starving the host).</summary>
    public int MaxConcurrentRuns { get; init; } = 4;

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

    /// <summary>
    /// Where the sandbox launcher is and what author code does when it does not answer (the <c>sandbox:</c> section of the server's settings). Set: a task of author code written for hosted connections runs in the
    /// sandbox, and any other runs only when an administrator allowed its version (Design: docs/integrations.md#how-a-package-runs). Null: every task runs in a process of its own, as before the sandbox.
    /// </summary>
    public DbDataKit.Sandbox.SandboxServiceSettings? Sandbox { get; init; }

    /// <summary>
    /// What allows a version of author code to run unsandboxed, called with the package, the channel and the version; null: the allowance written into the channel's binding of the
    /// package, which an administrator records. Code only, never a setting: a test of something else gives every version an allowance so that its sample packages run as they did before the sandbox.
    /// </summary>
    public Func<string, string, string, DbDataKit.State.BindingGrant?>? UnsandboxedAllowance { get; init; }

    /// <summary>The Runner's <c>connections.allow_any_host</c>: written in the record of an open HTTP connection given to an unsandboxed task, which opens it in its own process whatever the setting says.</summary>
    public bool AllowAnyHost { get; init; }

    /// <summary>The task host to start for an assembly package; null: the one published beside the program (<see cref="RunnerTaskHost"/>).</summary>
    public string? TaskHostPath { get; init; }

    /// <summary>Whether this runner prepares staged versions and activates them when every live runner is ready (plan 28a R17).</summary>
    public bool Staging { get; init; } = true;

    /// <summary>
    /// The group's instance id (<c>runner-&lt;guid&gt;</c>) its lineage ids start with. Set, a staged version that would activate by itself is first checked against the nodes the group serves, and one that breaks a reader
    /// is held for a person's confirmation; null: an automatic activation is not checked.
    /// </summary>
    public Func<string>? GroupInstance { get; init; }

    /// <summary>What staging says of the contracts a package was built against (null: <see cref="RunnerContracts.Check(PackageManifest)"/>).</summary>
    public Func<PackageManifest, string?>? StagingContracts { get; init; }

    /// <summary>The Runner's <c>state.retention</c> (its <c>server.yaml</c>): the age a recorded run's warning says the recording is kept. Null: the suite's default ages.</summary>
    public DbDataKit.State.RetentionSettings? Retention { get; init; }

    /// <summary>The group's limits, read at the start of each run (<see cref="Execution.TaskExecutorOptions.GroupLimits"/>); null: a task gets what its manifest asks. A Runner reads them from its <c>runner.yaml</c>.</summary>
    public Func<Execution.GroupLimits>? GroupLimits { get; init; }

    /// <summary>
    /// The labels an administrator gives the runners of a machine, by machine name, read at the start and at each heartbeat and copied onto this instance; null: the instance's administrator labels are left as
    /// they are. A Runner reads them from the <c>labels</c> section of its <c>runner.yaml</c>.
    /// </summary>
    public Func<string, IReadOnlyList<string>>? AdminLabels { get; init; }

    /// <summary>What staging checks of a version before it prepares it (plan 30 PB03: the signature against the group's trust store); null: nothing. A host with a trust store sets it (<c>RunnerVersionGate</c>).</summary>
    public Func<DbDataKit.State.DefinitionVersion, string?>? VersionGate { get; init; }

    /// <summary>The platform this runner is (null: <see cref="RuntimePlatforms.Current"/>); see <see cref="DbDataKit.Runner.Scheduler.RunnerSchedulerOptions.Platform"/>.</summary>
    public string? Platform { get; init; }

    /// <summary>Variables of the runner's environment a task process sees in addition to the executor's default list (test grade: how the logins of a Build refresh reach it before the runner resolves connection slots, plan 28c E02).</summary>
    public IReadOnlyList<string> TaskEnvironment { get; init; } = [];

    /// <summary>The longest an activation waits for the runs of a package in flight (plan 28a R18): ten minutes by default.</summary>
    public TimeSpan ActivationMaxWait { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The registry of definition kinds the runner accepts; null: <see cref="RunnerPackages.Kinds"/>.</summary>
    public DbDataKit.State.DefinitionKinds? Kinds { get; init; }

    /// <summary>Wraps the executor the scheduler runs tasks through (the console runs its own system tasks in its process and hands every other task on); null: tasks run in processes of their own through the executor.</summary>
    public Func<ITaskRunner, ITaskRunner>? WrapRunner { get; init; }

    /// <summary>The connections a channel's slot binding may name (plan 28c E02); null: the <c>connection/1</c> files in <see cref="ConnectionsDirectory"/>.</summary>
    public IConnectionCatalog? Connections { get; init; }

    /// <summary>The runner's secrets, which the connections' references resolve against; null: <see cref="DefaultSecrets"/> (the runner's environment and the credentials directory).</summary>
    public ISecretResolver? Secrets { get; init; }

    /// <summary>
    /// The environment and the credentials directory (<c>CREDENTIALS_DIRECTORY</c>, systemd and container secret mounts), the providers of the shared secret library that need no key,
    /// then the store, then the vaults (<c>vault:</c> references, over <paramref name="vaults"/>; none: no vault connection), signed in to as <paramref name="vault"/> says
    /// (the runner's suite certificate and its link health; in Azure its managed identity).
    /// </summary>
    public static ISecretResolver DefaultSecrets(ISecretProvider? store = null, DbDataKit.Secrets.Vault.IVaultConnections? vaults = null, DbDataKit.Secrets.Vault.VaultProviderOptions? vault = null)
    {
        var credentials = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
        List<ISecretProvider> providers = [new EnvSecretProvider(), new FileSecretProvider(new FileSecretOptions { SecretsDirectory = string.IsNullOrWhiteSpace(credentials) ? null : credentials })];
        if (store is not null) providers.Add(store);   // what an operator put in the environment or the credentials directory wins over what a product sent (plan 28c E20d)
        if (vaults is not null) providers = DbDataKit.Secrets.Vault.VaultChains.With(providers, vaults, DbDataKit.Secrets.Vault.VaultChains.LastReadIn(store, vault));
        return new SecretResolverChain(providers);
    }

    /// <summary>The vault connections <c>vault:</c> references read: the files in the runner's <paramref name="folder"/> (<c>vaults/</c>), then the copies the console handed over.</summary>
    public static DbDataKit.Secrets.Vault.IVaultConnections VaultConnections(string folder, DbDataKit.State.ConnectionCopies copies) =>
        new DbDataKit.Secrets.Vault.LayeredVaultConnections(new DbDataKit.Secrets.Vault.VaultConnectionFolder(folder),
            new DbDataKit.Secrets.Vault.VaultConnectionLookup(name => copies.Get(name) is { } copy ? new DbDataKit.Secrets.Vault.VaultConnectionText(copy.Definition, $"the copy of the connection '{name}' (sent by {copy.SentBy})") : null));

    /// <summary>
    /// Makes the connector runtime that serves a slot as a hosted connection, from the connections, the secrets and the slot resolver the host uses; null: the runner hosts no connections (a task asks for its login with
    /// <c>ResolveConnection</c>).
    /// </summary>
    public Func<IConnectionCatalog, ISecretResolver, DbDataKit.Runner.Protocol.Server.ISlotResolver, DbDataKit.Runner.Protocol.Server.IConnectorRuntime>? Connectors { get; init; }

    /// <summary>How the runner signs in to its vaults and records their links' health (its suite certificate, its <c>LinkBook</c>); null: no suite certificate, so no OpenBao or HashiCorp Vault connection is reached.</summary>
    public DbDataKit.Secrets.Vault.VaultProviderOptions? Vault { get; init; }

    /// <summary>The logger factory of the program that hosts the runner: the listener task processes talk to writes its entries there, at the program's levels. Null: that listener writes nothing.</summary>
    public Microsoft.Extensions.Logging.ILoggerFactory? Loggers { get; init; }

    /// <summary>The runner's own encrypted store (what a product sends with <c>PUT /api/v1/secrets/{name}</c>), the last link of the default chain; null: the environment and the credentials directory only. Ignored when <see cref="Secrets"/> is set.</summary>
    public ISecretProvider? SecretStore { get; init; }

    /// <summary>The runner's Kerberos accounts: a task whose connections name one gets its ticket cache; null: such a task is refused.</summary>
    public DbDataKit.Kerberos.KerberosProcessAccount.Source? Kerberos { get; init; }

    /// <summary>Gets a ticket from a keytab for a task (MIT's kinit when null; a test gives another).</summary>
    public DbDataKit.Kerberos.KerberosSignInStep? KerberosSignIn { get; init; }

    /// <summary>The database engines whose connection strings the runner writes: a <c>build-login</c> slot bound to a connection whose login is a user and a password gets the string the engine's composer writes. Null: such a slot is refused, naming the engine.</summary>
    public DbDataKit.Connections.ProviderRegistry? Providers { get; init; }

    public string ConnectionsDirectory => Path.Combine(Directory, "connections");

    /// <summary>The runner's own vault connections (<c>vaults/</c>): a file here wins over a copy of the same name the console handed over.</summary>
    public string VaultsDirectory => DbDataKit.Secrets.Vault.VaultChains.FolderIn(Directory);

    public string CacheDirectory => Path.Combine(Directory, "cache");

    public string ScratchDirectory => Path.Combine(Directory, "scratch");

    /// <summary>The socket's directory. Short, because a Unix socket path has a small limit.</summary>
    public string SocketDirectory => Path.Combine(Directory, "run");
}
