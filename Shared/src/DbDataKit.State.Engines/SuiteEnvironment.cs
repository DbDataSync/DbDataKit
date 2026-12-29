using DbDataKit.Hosting.Startup;

namespace DbDataKit.State;

/// <summary>
/// The one reader of the variables that say where a service keeps its data and which database holds its state (plan 33 section 6c), so no product spells its own:
/// <list type="bullet">
/// <item><c>DBDATAKIT_DATA</c>: the data root of the install; each service keeps a folder under it named for it (<c>server</c>, <c>gateway</c>, <c>runner</c>, <c>workspace</c>, <c>identity</c>), and so does each command line that keeps
/// files or a state of its own (<c>sync</c>: the configuration repository <c>dbdatasync</c> works on; <c>build</c>: the state of <c>dbdatabuild</c>'s checks; <c>store</c>: <c>dbdatastore</c>'s folder of models). The Build, Sync and Store
/// servers were deleted (plan 33 SC23); their command lines still read these names.</item>
/// <item><c>DBDATAKIT_DATA_&lt;X&gt;</c>: one service's folder (X is the service in capitals); it wins over the root.</item>
/// <item><c>DBDATAKIT_STATE_ENGINE</c> and <c>DBDATAKIT_STATE_CONNECTION</c>: the state database of the whole install; <c>DBDATAKIT_STATE_&lt;X&gt;_ENGINE</c> and <c>_CONNECTION</c>: one service's, which wins.</item>
/// </list>
/// A folder is, in this order: the service's variable, the root's folder for it, the default the product passes (what it used before: an interactive run keeps its own, a registered service uses <see cref="MachineFolder"/>).
/// The state is the service's variables, then the install's, then what the product's own file and default say. A command-line option still wins over all of it; that is the product's, not this class's.
/// </summary>
public static class SuiteEnvironment
{
    /// <summary>The data root of the install.</summary>
    public const string DataRootVariable = "DBDATAKIT_DATA";

    /// <summary>The state engine of the whole install.</summary>
    public const string StateEngineVariable = "DBDATAKIT_STATE_ENGINE";

    /// <summary>The state connection string of the whole install.</summary>
    public const string StateConnectionVariable = "DBDATAKIT_STATE_CONNECTION";

    /// <summary>The services, modules and command lines that have a folder, as the lowercase names the folders have. The DbDataKit service itself is <c>server</c> (plan 33 D9); <c>sync</c>, <c>build</c> and <c>store</c> are the command lines'.</summary>
    public static IReadOnlyList<string> Services { get; } = ["server", "gateway", "runner", "sync", "build", "store", "workspace"];

    private static string Checked(string service)
    {
        var name = service.Trim().ToLowerInvariant();
        return Services.Contains(name) ? name : throw new ArgumentException($"'{service}' is not a service with a data folder: use one of {string.Join(", ", Services)}.", nameof(service));
    }

    /// <summary>The variable that names one service's folder: <c>DBDATAKIT_DATA_RUNNER</c>.</summary>
    public static string FolderVariable(string service) => $"DBDATAKIT_DATA_{Checked(service).ToUpperInvariant()}";

    /// <summary>The variable that names one service's state engine: <c>DBDATAKIT_STATE_RUNNER_ENGINE</c>.</summary>
    public static string StateEngineVariableOf(string service) => $"DBDATAKIT_STATE_{Checked(service).ToUpperInvariant()}_ENGINE";

    /// <summary>The variable that names one service's state connection string: <c>DBDATAKIT_STATE_RUNNER_CONNECTION</c>.</summary>
    public static string StateConnectionVariableOf(string service) => $"DBDATAKIT_STATE_{Checked(service).ToUpperInvariant()}_CONNECTION";

    /// <summary>
    /// Where a registered service keeps its folder when nothing says otherwise: <c>%ProgramData%\DbDataKit\&lt;service&gt;</c> on Windows, <c>/var/lib/dbdatakit/&lt;service&gt;</c> on Linux (and the platform's own
    /// place on macOS and FreeBSD, which Sync has always used).
    /// </summary>
    public static string MachineFolder(string service)
    {
        var name = Checked(service);
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolderOption.Create), "DbDataKit", name);
        if (OperatingSystem.IsMacOS()) return $"/Library/Application Support/DbDataKit/{name}";
        if (OperatingSystem.IsFreeBSD()) return $"/var/db/dbdatakit/{name}";
        return $"{SuiteServices.LinuxDataRoot}/{name}";
    }

    /// <summary>The folder from the environment alone (the service's variable, else the root's folder for it), or null when it names none.</summary>
    public static string? NamedFolder(string service, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        if (environment(FolderVariable(service)) is { Length: > 0 } own && !string.IsNullOrWhiteSpace(own)) return own;
        if (environment(DataRootVariable) is { Length: > 0 } root && !string.IsNullOrWhiteSpace(root)) return Path.Combine(root, Checked(service));
        return null;
    }

    /// <summary>The variable that names one service's volume folder: <c>DBDATAKIT_VOLUME_RUNNER</c>.</summary>
    public static string VolumeVariable(string service) => $"DBDATAKIT_VOLUME_{Checked(service).ToUpperInvariant()}";

    /// <summary>
    /// The folder that holds a service's working files: its secret store and key ring, its certificate, its state file, caches, packages and git
    /// workspaces. It is <c>DBDATAKIT_VOLUME_&lt;X&gt;</c> when that is set, else the data folder itself, so a service run as a process keeps one folder.
    /// The data folder keeps the files a person reads or edits: the settings file, the join request, the setup link's file and the startup logs.
    /// Design: docs/install.md#the-data-folder-and-the-volume
    /// </summary>
    public static string VolumeFolder(string service, string dataFolder, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        return environment(VolumeVariable(service)) is { } named && !string.IsNullOrWhiteSpace(named) ? Path.GetFullPath(named) : dataFolder;
    }

    /// <summary>
    /// The folder a service uses when no option names one: <c>DBDATAKIT_DATA_&lt;X&gt;</c>, else <c>&lt;DBDATAKIT_DATA&gt;/&lt;service&gt;</c>, else <paramref name="fallback"/> (the product's own default).
    /// </summary>
    public static string ResolveDataFolder(string service, Func<string, string?>? environment, string fallback) => NamedFolder(service, environment) ?? fallback;

    /// <summary>
    /// The folder <c>service install</c> registers and a registered service runs in: the environment's (as <see cref="ResolveDataFolder"/>), else <see cref="MachineFolder"/>. A service never uses a
    /// folder under a person's profile.
    /// </summary>
    public static string ResolveServiceFolder(string service, Func<string, string?>? environment = null) => NamedFolder(service, environment) ?? MachineFolder(service);

    /// <summary>
    /// The state settings the environment names for a service: its variables, else the install's; an option's value (<paramref name="engineFlag"/>, <paramref name="connectionFlag"/>) wins. Null when nothing names any,
    /// which is the product's default (SQLite in its folder, or what its settings file says).
    /// </summary>
    public static StateSettings? ResolveState(string service, Func<string, string?>? environment = null, string? engineFlag = null, string? connectionFlag = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var engine = !string.IsNullOrWhiteSpace(engineFlag) ? engineFlag : First(environment, StateEngineVariableOf(service), StateEngineVariable);
        var connection = !string.IsNullOrWhiteSpace(connectionFlag) ? connectionFlag : First(environment, StateConnectionVariableOf(service), StateConnectionVariable);
        return string.IsNullOrWhiteSpace(engine) && string.IsNullOrWhiteSpace(connection) ? null : new StateSettings(engine, connection);
    }

    /// <summary>The inputs of <see cref="StateSettingsResolver"/> for a service: its variables first, then the install's, so the origin shown names the variable that gave each setting.</summary>
    public static StateSettingsInputs StateInputs(string service, string? settingsFile, string? engineFlag, string engineFlagName, string? connectionFlag, string connectionFlagName, Func<string, string?>? environment) =>
        new(settingsFile, engineFlag, engineFlagName, connectionFlag, connectionFlagName,
            StateEngineVariableOf(service), StateConnectionVariableOf(service), environment ?? Environment.GetEnvironmentVariable)
        {
            FallbackEngineVariable = StateEngineVariable,
            FallbackConnectionVariable = StateConnectionVariable,
        };

    private static string? First(Func<string, string?> environment, params string[] names)
    {
        foreach (var name in names)
            if (environment(name) is { } value && !string.IsNullOrWhiteSpace(value)) return value;
        return null;
    }
}
