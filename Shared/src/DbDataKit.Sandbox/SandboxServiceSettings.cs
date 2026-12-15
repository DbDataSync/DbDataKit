using DbDataKit.Config.Yaml;

namespace DbDataKit.Sandbox;

/// <summary>
/// The <c>sandbox:</c> section of a service's <c>server.yaml</c> (the Runner's, the Workspace's): where the service reaches the sandbox launcher,
/// and what it does with author code when the launcher or its container platform does not answer.
/// <code>
/// sandbox:
///   missing: refuse                              # or allow; a file without the line is refuse
///   socket: /var/lib/dbdatakit-sandbox/sandbox.sock  # on Windows the launcher's pipe, \\.\pipe\dbdatakit-sandbox
///   root: /var/lib/dbdatakit-sandbox             # the launcher's folder as this service sees it (where it is mounted, in a container)
/// </code>
/// </summary>
/// <param name="Missing">What the service does with author code when no sandbox answers.</param>
/// <param name="Socket">The launcher's socket as the service sees it.</param>
/// <param name="Root">The launcher's folder as the service sees it.</param>
/// <remarks>
/// A service in a container the host service started asks the host for its runs, through the endpoint the host names in
/// <c>DBDATAKIT_HOST_ENDPOINT</c> (<see cref="HostEndpoint"/>); <see cref="Socket"/> and <see cref="Root"/> are then not used.
/// </remarks>
public sealed record SandboxServiceSettings(SandboxMissing Missing, string Socket, string Root)
{
    /// <summary>
    /// The host service's endpoint in this service's container (<c>unix:/tmp/dbdatakit-host/host.sock</c>), from <c>DBDATAKIT_HOST_ENDPOINT</c>; null
    /// for a service the host did not start, which asks the sandbox launcher.
    /// </summary>
    public string? HostEndpoint { get; init; }

    /// <summary>Where the service asks for its runs: the host's endpoint socket, or the launcher's socket or pipe.</summary>
    public string Address => HostEndpoint is { } endpoint ? DbDataKit.Secrets.Store.HostApiProtocol.SocketPath(endpoint) : Socket;

    /// <summary>The section's name in <c>server.yaml</c>.</summary>
    public const string Section = "sandbox";

    /// <summary>
    /// The settings of a file with no section: refuse, and the launcher's default socket and folder; on Windows its default pipe
    /// (<c>\\.\pipe\dbdatakit-sandbox</c>) and folder (<c>%ProgramData%\DbDataKit\sandbox</c>).
    /// </summary>
    public static SandboxServiceSettings Default { get; } = OperatingSystem.IsWindows()
        ? new(SandboxMissing.Refuse, SandboxClient.PipePrefix + SandboxSessionSettings.DefaultPipe, SandboxSettingsFile.DefaultWindowsRoot)
        : new(SandboxMissing.Refuse, SandboxSettingsFile.DefaultSocket, SandboxSettingsFile.DefaultRoot);

    /// <summary>
    /// The section of <paramref name="serverYaml"/>; <see cref="Default"/> when the file or the section is absent. A value it does not take fails naming
    /// the file. <paramref name="environment"/> reads <c>DBDATAKIT_HOST_ENDPOINT</c> (the process's variables by default) for <see cref="HostEndpoint"/>.
    /// </summary>
    public static SandboxServiceSettings Load(string serverYaml, Func<string, string?>? environment = null)
    {
        var endpoint = (environment ?? Environment.GetEnvironmentVariable)(DbDataKit.Secrets.Store.HostApiProtocol.VariableName) is { Length: > 0 } e ? e : null;
        return LoadFile(serverYaml) with { HostEndpoint = endpoint };
    }

    private static SandboxServiceSettings LoadFile(string serverYaml)
    {
        if (!File.Exists(serverYaml)) return Default;
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(serverYaml), serverYaml, diagnostics) as YamlMapping;
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new SandboxSettingsException($"{serverYaml}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        return Read(root?.Get(Section), serverYaml);
    }

    /// <summary>Reads the section's value; <paramref name="source"/> names the file in every refusal.</summary>
    public static SandboxServiceSettings Read(YamlNode? node, string source)
    {
        if (node is null) return Default;
        if (node is not YamlMapping section)
            throw new SandboxSettingsException($"{source}: `{Section}` (line {node.Line}) must be a mapping, like `missing: refuse`.");
        foreach (var entry in section.Entries)
            if (entry.Key.Value is not ("missing" or "socket" or "root"))
                throw new SandboxSettingsException($"{source}: `{Section}.{entry.Key.Value}` (line {entry.Key.Line}) is not a setting; the section takes missing, socket and root.");
        string? Text(string key) => section.Get(key) switch
        {
            null => null,
            YamlScalar { Value.Length: > 0 } scalar => scalar.Value,
            var other => throw new SandboxSettingsException($"{source}: `{Section}.{key}` (line {other.Line}) must be text."),
        };
        var missing = SandboxMissingSetting.Parse(Text("missing"), source);
        var socket = Text("socket") ?? Default.Socket;
        var folder = Text("root") ?? Default.Root;
        var pipe = socket.StartsWith(SandboxClient.PipePrefix, StringComparison.OrdinalIgnoreCase);
        if ((!pipe && !Path.IsPathRooted(socket)) || !Path.IsPathRooted(folder))
            throw new SandboxSettingsException($"{source}: `{Section}.socket` and `{Section}.root` must be absolute paths (or, for `socket` on Windows, a pipe like {SandboxClient.PipePrefix}{SandboxSessionSettings.DefaultPipe}).");
        return new SandboxServiceSettings(missing, socket, folder);
    }

    /// <summary>
    /// The client these settings name: the host's (<see cref="HostSandboxClient"/>) when the host service started this service's container, whose
    /// runs' folders on this side are under the service's temporary folder; otherwise the launcher's.
    /// </summary>
    public ISandboxClient Client() => HostEndpoint is { } endpoint
        ? new HostSandboxClient(endpoint, Path.Combine(Path.GetTempPath(), "dbdatakit-runs"))
        : new SandboxClient(Socket, Root);
}
