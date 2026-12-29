using System.Globalization;
using DbDataKit.Config.Yaml;
using DbDataKit.Hosting.Startup;

namespace DbDataKit.Sandbox;

/// <summary>
/// The launcher's settings file, <c>/etc/dbdatakit-sandbox/sandbox.yaml</c> by default on Linux and
/// <c>%ProgramData%\DbDataKit\sandbox\sandbox.yaml</c> on Windows. Every key is optional and has a default; a key the
/// launcher does not know, or a value of the wrong kind, fails naming the file, the line and the key.
/// <code>
/// root: /var/lib/dbdatakit-sandbox           # runs/ and shared/ under it
/// socket: /var/lib/dbdatakit-sandbox/sandbox.sock  # in the root, so a caller in a container mounts one folder
/// platform: /var/run/docker.sock             # Docker's socket, or rootful Podman's (/run/podman/podman.sock)
/// runtime: runc                              # or runsc (gVisor), registered with the platform
/// runtimes:                                  # what a request's runtime names; images pinned by digest
///   dotnet: mcr.microsoft.com/dotnet/runtime:10.0@sha256:…
/// serve: [dbdatakit-runner, dbdatakit-workspace]     # the accounts (names or uids) the launcher answers
/// socket_group: dbdatakit                    # the group that may open the socket (mode 0660)
/// sandbox_uid: 65534
/// limits:
///   memory_mb: 2048
///   cpus: 2
///   processes: 512                           # the ceiling of a container's limit, gVisor's allowance included
///   gvisor_processes: 256                    # added to a run's process limit under runsc
///   timeout_seconds: 600
///   variables: 64
///   variable_bytes: 65536
///   output_bytes: 1048576
///   request_bytes: 1048576
///   tmp_mb: 64
/// pipe: dbdatakit-sandbox                    # Windows: the named pipe the launcher answers on
/// session:                                   # Windows: the one wslc session every run's container starts in
///   name: dbdatakit-sandbox
///   storage: C:\ProgramData\DbDataKit\sandbox\session
///   memory_mb: 4096                          # the memory of every run in the session together
///   cpus: 2
/// relay:                                     # Windows: the relay that carries a run's connections to its caller
///   program: C:\Program Files\DbDataKit\sandbox\relay   # the relay program's folder; the launcher's own relay folder by default
///   start_seconds: 30                        # how long a run's relay may take to listen
/// </code>
/// On Windows, <c>serve</c> names accounts as Windows does (<c>NT SERVICE\DbDataRunner</c>, <c>MACHINE\name</c>) or by SID, and the keys
/// <c>socket</c>, <c>socket_group</c>, <c>platform</c>, <c>runtime</c> and <c>sandbox_uid</c> are not used: a container runs as its image's account.
/// </summary>
public static class SandboxSettingsFile
{
    /// <summary>The settings file's name, in the launcher's settings folder on every platform.</summary>
    public const string FileName = "sandbox.yaml";

    /// <summary>Where the program reads its settings unless told otherwise.</summary>
    public const string DefaultPath = "/etc/dbdatakit-sandbox/" + FileName;

    /// <summary>The launcher's root unless the file names one.</summary>
    public const string DefaultRoot = "/var/lib/dbdatakit-sandbox";

    /// <summary>The launcher's socket unless the file names one: in the default root, so a caller in a container mounts one folder.</summary>
    public const string DefaultSocket = "/var/lib/dbdatakit-sandbox/sandbox.sock";

    /// <summary>The group that may open the launcher's socket unless the file names another: the group the suite's services run in.</summary>
    public const string DefaultSocketGroup = "dbdatakit";

    /// <summary>The launcher's folder on Windows unless the file names one: <c>%ProgramData%\DbDataKit\sandbox</c>.</summary>
    public static string DefaultWindowsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DbDataKit", "sandbox");

    /// <summary>The relay program's folder on Windows unless the file names one: <c>relay</c> beside the launcher's own program.</summary>
    public static string DefaultRelayProgram => Path.Combine(AppContext.BaseDirectory, "relay");

    /// <summary>Where the program reads its settings on this machine unless told otherwise.</summary>
    public static string DefaultPathHere => OperatingSystem.IsWindows() ? Path.Combine(DefaultWindowsRoot, FileName) : DefaultPath;

    private static readonly string[] Keys = ["root", "socket", "platform", "runtime", "runtimes", "serve", "socket_group", "sandbox_uid", "limits", "pipe", "session", "relay"];
    private static readonly string[] RelayKeys = ["program", "start_seconds"];
    private static readonly string[] SessionKeys = ["name", "storage", "memory_mb", "cpus"];
    private static readonly string[] LimitKeys =
        ["memory_mb", "cpus", "processes", "gvisor_processes", "timeout_seconds", "variables", "variable_bytes", "output_bytes", "request_bytes", "tmp_mb"];

    /// <summary>
    /// The settings in the file; <paramref name="accounts"/> turns an account's name into its uid (the machine's <c>/etc/passwd</c> by default). On
    /// Windows the names under <c>serve</c> are turned into SIDs instead (<see cref="WindowsSid"/>).
    /// </summary>
    public static SandboxProgramSettings Load(string path, Func<string, long?>? accounts = null)
    {
        var source = Describe(path);
        if (!File.Exists(path)) throw new SandboxSettingsException($"{source}: the launcher's settings file is not there.");
        var diagnostics = new List<ConfigDiagnostic>();
        var node = StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new SandboxSettingsException($"{source}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        return OperatingSystem.IsWindows() ? Read(node, source, accounts ?? PasswdAccount, WindowsSid) : Read(node, source, accounts ?? PasswdAccount);
    }

    /// <summary>
    /// The settings file at <paramref name="path"/> as a message names it: "`sandbox.yaml` in the settings folder of the sandbox launcher
    /// (`dbdatakit-sandbox`) on `runner-01`", or the path as the person gave it when it is outside the launcher's settings folder.
    /// </summary>
    public static string Describe(string path) =>
        ServicePaths.Describe(path, Path.GetDirectoryName(DefaultPathHere)!, ServiceFolder.Settings, ServicePaths.SandboxLauncher, ServicePaths.ThisMachine);
    }

    /// <summary>
    /// Reads settings from a parsed file; <paramref name="source"/> names the file in every refusal. With <paramref name="sids"/>, the file is a
    /// Windows launcher's: <c>serve</c> names accounts that <paramref name="sids"/> turns into SIDs, and the root defaults to
    /// <see cref="DefaultWindowsRoot"/>.
    /// </summary>
    public static SandboxProgramSettings Read(YamlNode? node, string source, Func<string, long?> accounts, Func<string, string?>? sids = null)
    {
        var root = node switch
        {
            null => new YamlMapping([], 1, 1),
            YamlMapping mapping => mapping,
            _ => throw new SandboxSettingsException($"{source}: the file must be a mapping of settings, like `runtime: runc`."),
        };
        Known(root, Keys, source, "");
        var runtimes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.Get("runtimes") is { } runtimesNode)
        {
            if (runtimesNode is not YamlMapping list || list.Entries.Count == 0)
                throw new SandboxSettingsException($"{source}: `runtimes` (line {runtimesNode.Line}) must list each runtime with its image, like `dotnet: <image>@sha256:<digest>`.");
            foreach (var entry in list.Entries)
                runtimes[entry.Key.Value] = Text(entry.Value, source, "runtimes." + entry.Key.Value);
        }
        else
        {
            throw new SandboxSettingsException($"{source}: `runtimes` is missing; list each runtime a request may name with its image, like `dotnet: <image>@sha256:<digest>`.");
        }
        var serve = new HashSet<long>();
        var serveSids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (root.Get("serve") is { } serveNode)
        {
            var items = serveNode is YamlSequence sequence ? sequence.Items : [serveNode];
            foreach (var item in items)
            {
                var name = Text(item, source, "serve");
                if (sids is not null)
                {
                    serveSids.Add(sids(name)
                        ?? throw new SandboxSettingsException($"{source}: `serve` (line {item.Line}) names the account '{name}', which this machine does not have."));
                    continue;
                }
                var uid = long.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : accounts(name)
                    ?? throw new SandboxSettingsException($"{source}: `serve` (line {item.Line}) names the account '{name}', which this machine does not have.");
                serve.Add(uid);
            }
        }
        var limits = root.Get("limits") as YamlMapping;
        if (root.Get("limits") is { } limitsNode && limits is null)
            throw new SandboxSettingsException($"{source}: `limits` (line {limitsNode.Line}) must be a mapping, like `memory_mb: 2048`.");
        limits ??= new YamlMapping([], 1, 1);
        Known(limits, LimitKeys, source, "limits.");
        var relay = root.Get("relay") as YamlMapping;
        if (root.Get("relay") is { } relayNode && relay is null)
            throw new SandboxSettingsException($"{source}: `relay` (line {relayNode.Line}) must be a mapping, like `start_seconds: 30`.");
        relay ??= new YamlMapping([], 1, 1);
        Known(relay, RelayKeys, source, "relay.");
        var defaults = new SandboxLauncherSettings("", runtimes);
        var settings = new SandboxLauncherSettings(Optional(root, "root", source) ?? (sids is null ? DefaultRoot : DefaultWindowsRoot), runtimes)
        {
            ServedAccounts = serve,
            ServedSids = serveSids,
            SandboxUid = Int(root, "sandbox_uid", source, "") ?? defaults.SandboxUid,
            ContainerRuntime = Optional(root, "runtime", source) ?? defaults.ContainerRuntime,
            MaxMemoryMb = Int(limits, "memory_mb", source, "limits.") ?? defaults.MaxMemoryMb,
            MaxCpus = Number(limits, "cpus", source) ?? defaults.MaxCpus,
            MaxProcesses = Int(limits, "processes", source, "limits.") ?? defaults.MaxProcesses,
            GvisorProcessAllowance = Int(limits, "gvisor_processes", source, "limits.") ?? defaults.GvisorProcessAllowance,
            MaxTimeoutSeconds = Int(limits, "timeout_seconds", source, "limits.") ?? defaults.MaxTimeoutSeconds,
            MaxVariables = Int(limits, "variables", source, "limits.") ?? defaults.MaxVariables,
            MaxVariableBytes = Int(limits, "variable_bytes", source, "limits.") ?? defaults.MaxVariableBytes,
            MaxOutputBytes = Int(limits, "output_bytes", source, "limits.") ?? defaults.MaxOutputBytes,
            MaxRequestBytes = Int(limits, "request_bytes", source, "limits.") ?? defaults.MaxRequestBytes,
            TmpMb = Int(limits, "tmp_mb", source, "limits.") ?? defaults.TmpMb,
            // only the Windows launcher carries a run's connections through a relay; on Linux the run reaches its folder's sockets itself
            RelayProgram = sids is null ? null : Optional(relay, "program", source) ?? DefaultRelayProgram,
            RelayStartSeconds = Int(relay, "start_seconds", source, "relay.") ?? defaults.RelayStartSeconds,
        };
        if (settings.RelayProgram is { } relayProgram && !Path.IsPathRooted(relayProgram))
            throw new SandboxSettingsException($"{source}: `relay.program` must be an absolute folder of this machine; leave it out for the relay beside the launcher's own program.");
        if (!Path.IsPathRooted(settings.Root)) throw new SandboxSettingsException($"{source}: `root` must be an absolute folder of this machine; leave it out for the launcher's own data folder.");
        if (serve.Contains(settings.SandboxUid)) throw new SandboxSettingsException($"{source}: `serve` names the sandbox account {settings.SandboxUid}; a run's account never calls the launcher.");
        var session = root.Get("session") as YamlMapping;
        if (root.Get("session") is { } sessionNode && session is null)
            throw new SandboxSettingsException($"{source}: `session` (line {sessionNode.Line}) must be a mapping, like `memory_mb: 4096`.");
        session ??= new YamlMapping([], 1, 1);
        Known(session, SessionKeys, source, "session.");
        var sessionDefaults = SandboxSessionSettings.For(settings.Root);
        var pipe = Optional(root, "pipe", source) ?? SandboxSessionSettings.DefaultPipe;
        if (pipe.Contains('\\') || pipe.Contains('/'))
            throw new SandboxSettingsException($"{source}: `pipe` names the pipe alone, like `{SandboxSessionSettings.DefaultPipe}`, not a path.");
        return new SandboxProgramSettings(settings, Optional(root, "socket", source) ?? DefaultSocket, Optional(root, "platform", source) ?? DockerApi.DockerSocket)
        {
            SocketGroup = Optional(root, "socket_group", source) ?? DefaultSocketGroup,
            Pipe = pipe,
            Session = new SandboxSessionSettings(
                Optional(session, "name", source) ?? sessionDefaults.Name,
                Optional(session, "storage", source) ?? sessionDefaults.Storage,
                Int(session, "memory_mb", source, "session.") ?? sessionDefaults.MemoryMb,
                Int(session, "cpus", source, "session.") ?? sessionDefaults.Cpus),
        };
    }

    /// <summary>
    /// The SID of a Windows account named under <c>serve</c>, or null when the machine has no such account. A virtual service account
    /// (<c>NT SERVICE\DbDataRunner</c>) is known by its name alone, so it can be served before its service is registered.
    /// </summary>
    public static string? WindowsSid(string name)
    {
        if (name.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return name;
        if (name.StartsWith(@"NT SERVICE\", StringComparison.OrdinalIgnoreCase))
            return DbDataKit.Security.Acl.WindowsServiceAccounts.VirtualAccountSid(name[@"NT SERVICE\".Length..]);
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            return DbDataKit.Security.Acl.AclHelper.ResolveIdentity(name).Value;
        }
        catch (System.Security.Principal.IdentityNotMappedException)
        {
            return null;
        }
    }

    private static void Known(YamlMapping mapping, string[] keys, string source, string prefix)
    {
        foreach (var entry in mapping.Entries)
            if (!keys.Contains(entry.Key.Value, StringComparer.Ordinal))
                throw new SandboxSettingsException($"{source}: `{prefix}{entry.Key.Value}` (line {entry.Key.Line}) is not a setting of the launcher; it takes {string.Join(", ", keys.Select(k => prefix + k))}.");
    }

    private static string Text(YamlNode node, string source, string key) =>
        node is YamlScalar { Value.Length: > 0 } scalar ? scalar.Value : throw new SandboxSettingsException($"{source}: `{key}` (line {node.Line}) must be text.");

    private static string? Optional(YamlMapping mapping, string key, string source) => mapping.Get(key) is { } node ? Text(node, source, key) : null;

    private static int? Int(YamlMapping mapping, string key, string source, string prefix)
    {
        if (mapping.Get(key) is not { } node) return null;
        var text = Text(node, source, prefix + key);
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw new SandboxSettingsException($"{source}: `{prefix}{key}` (line {node.Line}) must be a whole number above 0, not '{text}'.");
    }

    private static double? Number(YamlMapping mapping, string key, string source)
    {
        if (mapping.Get(key) is not { } node) return null;
        var text = Text(node, source, "limits." + key);
        return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw new SandboxSettingsException($"{source}: `limits.{key}` (line {node.Line}) must be a number above 0, not '{text}'.");
    }

    // name:password:uid:... in /etc/passwd; an account from a directory service is not found here, so the file names it by its uid
    private static long? PasswdAccount(string name) => IdOf("/etc/passwd", name);

    /// <summary>The id of a group in <c>/etc/group</c>, or null when the machine has no such group.</summary>
    public static long? GroupId(string name) => IdOf("/etc/group", name);

    private static long? IdOf(string file, string name)
    {
        if (!File.Exists(file)) return null;
        foreach (var line in File.ReadLines(file))
        {
            var parts = line.Split(':');
            if (parts.Length > 2 && parts[0] == name && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return id;
        }
        return null;
    }
}

/// <summary>What the program reads from its settings file: the launcher's settings, its own socket and the container platform's.</summary>
public sealed record SandboxProgramSettings(SandboxLauncherSettings Launcher, string Socket, string Platform)
{
    /// <summary>The group the socket file belongs to, with mode 0660; the launcher still serves only the accounts it lists.</summary>
    public string SocketGroup { get; init; } = SandboxSettingsFile.DefaultSocketGroup;

    /// <summary>The named pipe the launcher answers on, on Windows.</summary>
    public string Pipe { get; init; } = SandboxSessionSettings.DefaultPipe;

    /// <summary>The wslc session every run's container starts in, on Windows.</summary>
    public SandboxSessionSettings Session { get; init; } = SandboxSessionSettings.For(SandboxSettingsFile.DefaultWindowsRoot);
}

/// <summary>
/// The one wslc session the launcher keeps running on Windows, a lightweight virtual machine that every run's container starts in. wslc has no
/// memory or CPU limit per container, so the session's memory and CPUs are what all the runs in it share; the administrator sizes it.
/// </summary>
/// <param name="Name">The session's name; it is visible to every account on the machine, so it holds no secret.</param>
/// <param name="Storage">The folder of the session's virtual disk, where its images are kept.</param>
/// <param name="MemoryMb">The session's memory, in megabytes.</param>
/// <param name="Cpus">The session's CPUs.</param>
public sealed record SandboxSessionSettings(string Name, string Storage, int MemoryMb, int Cpus)
{
    /// <summary>The launcher's pipe unless the settings name another.</summary>
    public const string DefaultPipe = "dbdatakit-sandbox";

    /// <summary>The session's settings unless the file names others: its storage in <c>session</c> under the launcher's root.</summary>
    public static SandboxSessionSettings For(string root) => new("dbdatakit-sandbox", Path.Combine(root, "session"), 4096, 2);
}

/// <summary>The launcher's settings file is missing or holds a value the launcher does not take; the message names the file and the key.</summary>
public sealed class SandboxSettingsException(string message) : InvalidOperationException(message);
