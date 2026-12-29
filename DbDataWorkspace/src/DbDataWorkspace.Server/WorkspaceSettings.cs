using DbDataKit.Authoring.Server;

namespace DbDataWorkspace.Server;

/// <summary>Where a DbDataWorkspace server keeps what is its own, and where it listens.</summary>
/// <param name="Directory">The server's directory (<c>--repo</c>): <c>server.yaml</c> (the <c>state:</c> and <c>apps:</c> sections), the join request and the startup logs. Its other files are in <see cref="Volume"/>.</param>
/// <param name="Listen">The address it listens on; HTTPS, and a name or address of this machine.</param>
public sealed record WorkspaceSettings(string Directory, Uri Listen)
{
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
    /// <summary>Where the state database is, when a flag named it (<c>server run --state-engine</c>); null: the environment and the <c>state:</c> section of <c>server.yaml</c> say (<see cref="WorkspaceState.Resolve"/>). It is SQL Server or PostgreSQL.</summary>
    public DbDataKit.State.StateSettings? State { get; init; }

    /// <summary>Where each of those settings came from (a flag, the environment, <c>server.yaml</c>, the default), for <c>GET /api/v1/state</c>; null: the server was not started by <c>server run</c> and the files and the environment say.</summary>
    public DbDataKit.State.StateSources? StateSources { get; init; }

    /// <summary>How apps are built (the <c>apps:</c> section of <c>server.yaml</c>), when something other than the file says (tests); null: the file is read for every build.</summary>
    public WorkspaceAppSettings? Apps { get; init; }

    /// <summary>Where the sandbox launcher is and what author code does without it (the <c>sandbox:</c> section of <c>server.yaml</c>), when something other than the file says (tests); null: the file says.</summary>
    public DbDataKit.Sandbox.SandboxServiceSettings? Sandbox { get; init; }


    /// <summary>Build's engine for the build projects; null: the one this server carries, run in its process. A test gives a stand-in.</summary>
    public DbDataKit.Authoring.Server.IBuildEngine? BuildEngine { get; init; }

    /// <summary>How long one call of Build's engine may run, when something other than the file says (tests); null: <c>build_time_limit_seconds</c> of <c>server.yaml</c>, else 120 seconds (<see cref="InProcessBuildEngine.ReadTimeLimit"/>).</summary>
    public TimeSpan? BuildTimeLimit { get; init; }

    /// <summary>The kind that checks and packages a Sync project, when something other than Sync's own packaging in this process says (tests of what the console does with a package); null: <see cref="DbDataKit.Authoring.Server.SyncProjectKind"/>.</summary>
    internal DbDataKit.Authoring.IProjectKind? SyncKind { get; init; }

    /// <summary>Kinds registered after the standard ones (tests of a kind added by the recipe alone); null: none.</summary>
    internal IReadOnlyList<DbDataKit.Authoring.IProjectKind>? MoreKinds { get; init; }

    /// <summary>
    /// The platform the runners run on (<c>linux-x64</c> or <c>win-x64</c>) when it is not the one of this machine: a Sync project's package is made with the driver libraries restored for it, and an integration with native
    /// libraries is built for it. Null: <see cref="RunnerPlatformKey"/> of <c>server.yaml</c>, else the machine's own (<see cref="DbDataKit.Runner.RuntimePlatforms.Current"/>).
    /// </summary>
    public string? RunnerPlatform { get; init; }

    /// <summary>The line of <c>server.yaml</c> that names the platform the runners run on.</summary>
    public const string RunnerPlatformKey = "runner_platform";

    /// <summary>
    /// The platform <see cref="RunnerPlatformKey"/> in <paramref name="path"/> names; null when the file or the line is absent. A value that is not a platform a Runner runs on fails naming the file, the line and the platforms,
    /// so the start stops on it.
    /// </summary>
    public static string? ReadRunnerPlatform(string path)
    {
        if (!File.Exists(path)) return null;
        var diagnostics = new List<DbDataKit.Config.Yaml.ConfigDiagnostic>();
        var root = DbDataKit.Config.Yaml.StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics) as DbDataKit.Config.Yaml.YamlMapping;
        if (diagnostics.FirstOrDefault(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error) is { } error)
            throw new InvalidOperationException($"{path}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        if (root?.Entries.FirstOrDefault(e => e.Key.Value == RunnerPlatformKey) is not { } entry) return null;
        if (entry.Value is DbDataKit.Config.Yaml.YamlScalar scalar && DbDataKit.Runner.RuntimePlatforms.IsSupported(scalar.Value)) return scalar.Value;
        throw new InvalidOperationException($"{path}: `{RunnerPlatformKey}` (line {entry.Key.Line}) is the platform the Runners run on: {string.Join(" or ", DbDataKit.Runner.RuntimePlatforms.Supported)}, like `{RunnerPlatformKey}: {DbDataKit.Runner.RuntimePlatforms.LinuxX64}`.");
    }

    /// <summary>Where an integration finds NuGet packages: v3 index addresses or folders in the global-packages layout (an offline feed); null: nuget.org.</summary>
    public IReadOnlyList<string>? IntegrationSources { get; init; }

    /// <summary>Where the packages of integrations are kept; null: <c>integration-cache</c> in the server's directory.</summary>
    public string? IntegrationCache { get; init; }

    /// <summary>The test host (<c>dbdatakit-testhost.dll</c>) an integration's tests run in; null: <c>testhost/</c> beside this program.</summary>
    public string? TestHost { get; init; }

    /// <summary>How often the server reads its outbound list in its state again, when something other than the file says (tests); null: <c>outbound_refresh_seconds</c> of <c>server.yaml</c> (<see cref="DbDataKit.Outbound.OutboundSettings.ReadRefresh"/>).</summary>
    public TimeSpan? OutboundRefresh { get; init; }

    /// <summary>
    /// Where the server reads its environment variables (the host's endpoint among them); null: the process's environment. <c>server run</c> passes the
    /// environment its command line was given.
    /// </summary>
    public Func<string, string?>? Variables { get; init; }

    /// <summary>
    /// Reads the login of a project's git remote from its <c>vault:</c> reference, when something other than the server's own vaults answers (tests); null: the vault connections in
    /// <c>vaults/</c> of the volume, signed in to with the server's suite certificate (<see cref="DbDataKit.Secrets.Vault.VaultChains"/>).
    /// </summary>
    public DbDataKit.Secrets.ISecretResolver? GitSecrets { get; init; }

    public const string Product = "dbdatakit-workspace";
    /// <summary>The address a first start listens on when no port is configured: the first port of the Workspace's sub-block, or the next free one (<see cref="DbDataKit.Hosting.Startup.ListenPorts"/>).</summary>
    public const string DefaultListen = "https://127.0.0.1:7860";

    /// <summary>The service's name in the suite's folders and variables (<see cref="DbDataKit.State.SuiteEnvironment"/>): <c>workspace</c>.</summary>
    public const string ServiceName = "workspace";

    /// <summary>The variable that names the server's directory for every command (a container sets it once, so <c>docker exec</c> reaches the same files the server uses): <c>DBDATAKIT_DATA_WORKSPACE</c>, or the folder <c>workspace</c> under <c>DBDATAKIT_DATA</c>.</summary>
    public static string DirectoryVariable => DbDataKit.State.SuiteEnvironment.FolderVariable(ServiceName);

    public string ServerYaml => Path.Combine(Directory, "server.yaml");

    /// <summary>
    /// The folder of the server's working files: the secret store, its certificate, the state file, the projects it made (<c>projects/&lt;id&gt;</c>),
    /// the workspaces (<c>workspaces/&lt;project&gt;/&lt;id&gt;</c>), the builds and the caches. Default: <see cref="VolumeOf"/> of <see cref="Directory"/>.
    /// Design: docs/install.md#the-data-folder-and-the-volume
    /// </summary>
    public string Volume
    {
        get => _volume ?? VolumeOf(Directory);
        init => _volume = value;
    }

    private readonly string? _volume;

    /// <summary>The volume folder of a server directory: <c>DBDATAKIT_VOLUME_WORKSPACE</c>, else the directory itself.</summary>
    public static string VolumeOf(string directory, Func<string, string?>? environment = null) => DbDataKit.State.SuiteEnvironment.VolumeFolder(ServiceName, directory, environment);

    /// <summary>The folder the server made for a project that has none of its own.</summary>
    public string ProjectFolder(string id) => Path.Combine(Volume, DbDataKit.Recovery.RecoveryFiles.WorkspaceProjectsFolder, id);

    /// <summary>What <c>--repo</c> defaults to: <see cref="DirectoryVariable"/> or the folder under <c>DBDATAKIT_DATA</c>, else a folder under the user's local application data.</summary>
    public static string DefaultDirectory(Func<string, string?>? environment = null) =>
        DbDataKit.State.SuiteEnvironment.ResolveDataFolder(ServiceName, environment, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dbdatakit-workspace", "server"));
}
