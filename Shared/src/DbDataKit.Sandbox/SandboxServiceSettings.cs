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
public sealed record SandboxServiceSettings(SandboxMissing Missing, string Socket, string Root)
{
    /// <summary>The section's name in <c>server.yaml</c>.</summary>
    public const string Section = "sandbox";

    /// <summary>
    /// The settings of a file with no section: refuse, and the launcher's default socket and folder; on Windows its default pipe
    /// (<c>\\.\pipe\dbdatakit-sandbox</c>) and folder (<c>%ProgramData%\DbDataKit\sandbox</c>).
    /// </summary>
    public static SandboxServiceSettings Default { get; } = OperatingSystem.IsWindows()
        ? new(SandboxMissing.Refuse, SandboxClient.PipePrefix + SandboxSessionSettings.DefaultPipe, SandboxSettingsFile.DefaultWindowsRoot)
        : new(SandboxMissing.Refuse, SandboxSettingsFile.DefaultSocket, SandboxSettingsFile.DefaultRoot);

    /// <summary>The section of <paramref name="serverYaml"/>; <see cref="Default"/> when the file or the section is absent. A value it does not take fails naming the file.</summary>
    public static SandboxServiceSettings Load(string serverYaml)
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

    /// <summary>The client of the launcher these settings name.</summary>
    public SandboxClient Client() => new(Socket, Root);
}
