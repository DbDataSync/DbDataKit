using System.Text;
using DbDataKit.Config.Yaml;
using DbDataKit.Hosting.Systemd;

namespace DbDataKit.Sandbox;

/// <summary>
/// What the install of a service that runs author code does to the launcher's settings file: it adds the service's account to <c>serve</c>,
/// writes the release's runtimes (each image pinned by digest, so each release brings its own) and, when asked, the container runtime. Every
/// other line of the file, an administrator's own runtimes and comments included, is kept.
/// </summary>
public static class SandboxInstall
{
    /// <summary>The settings text after the install of the service whose account is <paramref name="account"/>; a new file when <paramref name="existing"/> is null.</summary>
    public static string Settings(string? existing, string path, string account, IReadOnlyDictionary<string, string> runtimes, string? runtime)
    {
        if (existing is null)
        {
            var text = new StringBuilder()
                .Append("# The sandbox launcher's settings (dbdatakit-sandbox). Every key it takes, with its default, is in the product's documentation.\n")
                .Append("root: ").Append(SandboxSettingsFile.DefaultRoot).Append('\n')
                .Append("runtime: ").Append(runtime ?? "runc").Append('\n')
                .Append("runtimes:\n");
            foreach (var (name, image) in runtimes) text.Append("  ").Append(name).Append(": ").Append(image).Append('\n');
            text.Append("serve: [").Append(account).Append("]\n");
            return text.ToString();
        }
        var current = existing;
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(current, path, diagnostics) as YamlMapping;
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new SandboxSettingsException($"{path}: the file is not valid YAML ({error.Message}, line {error.Line}); the install changed nothing.");
        switch (root?.Get("serve"))
        {
            case null:
                current = Edit(YamlEditor.Set(current, "serve", YamlValue.Raw($"[{account}]"), path), path);
                break;
            case YamlSequence list when list.Items.OfType<YamlScalar>().All(s => s.Value != account):
                current = Edit(YamlEditor.Insert(current, "serve", account, file: path), path);
                break;
            case YamlScalar one when one.Value != account:
                current = Edit(YamlEditor.Set(current, "serve", YamlValue.Raw($"[{one.Value}, {account}]"), path), path);
                break;
        }
        foreach (var (name, image) in runtimes)
            current = Edit(YamlEditor.Set(current, "runtimes." + name, image, path), path);
        if (runtime is not null) current = Edit(YamlEditor.Set(current, "runtime", runtime, path), path);
        return current;
    }

    /// <summary>
    /// The settings text after the Windows install of the service whose account is <paramref name="account"/> (<c>NT SERVICE\DbDataRunner</c>);
    /// a new file when <paramref name="existing"/> is null, with the wslc session's memory and CPUs at their defaults for the administrator to size.
    /// </summary>
    public static string WindowsSettings(string? existing, string path, string account, IReadOnlyDictionary<string, string> runtimes)
    {
        if (existing is not null) return Settings(existing, path, account, runtimes, runtime: null);
        var session = SandboxSessionSettings.For(SandboxSettingsFile.DefaultWindowsRoot);
        var text = new StringBuilder()
            .Append("# The sandbox launcher's settings (dbdatakit-sandbox) on Windows. Every key it takes, with its default, is in the product's documentation.\n");
        if (runtimes.Count == 0)
        {
            text.Append("# No runtime image for wslc came with this release. List one whose USER is an unprivileged account, for example:\n")
                .Append("# runtimes:\n#   dotnet: <registry>/<image>@sha256:<digest>\n");
        }
        else
        {
            text.Append("runtimes:\n");
            foreach (var (name, image) in runtimes) text.Append("  ").Append(name).Append(": ").Append(image).Append('\n');
        }
        text.Append("serve: ['").Append(account.Replace("'", "''", StringComparison.Ordinal)).Append("']\n")
            .Append("session:                # the wslc session all runs share: its memory and CPUs are the limit of every run together\n")
            .Append("  memory_mb: ").Append(session.MemoryMb).Append('\n')
            .Append("  cpus: ").Append(session.Cpus).Append('\n');
        return text.ToString();
    }

    /// <summary>
    /// The registry an image is pulled from, as wslc's policy <c>WSLContainerRegistryAllowlist</c> names it: the first part of the name when it
    /// holds a dot or a colon or is <c>localhost</c>, and <c>docker.io</c> otherwise. Example: <c>mcr.microsoft.com/dotnet/runtime:10.0</c> is
    /// pulled from <c>mcr.microsoft.com</c>.
    /// </summary>
    public static string RegistryOf(string image)
    {
        var slash = image.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0) return "docker.io";
        var first = image[..slash];
        return first.Contains('.') || first.Contains(':') || first == "localhost" ? first : "docker.io";
    }

    /// <summary>The runtimes a release ships (<c>runtimes.yaml</c> beside the program): each name with its image.</summary>
    public static IReadOnlyDictionary<string, string> ShippedRuntimes(string file)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var node = StrictYamlReader.Read(File.ReadAllText(file), file, diagnostics);
        // a file of comments alone ships no runtime: the administrator lists one in the settings file
        if (node is null && diagnostics.All(d => d.Severity != ConfigSeverity.Error)) return new Dictionary<string, string>(StringComparer.Ordinal);
        if (node is not YamlMapping mapping || diagnostics.Any(d => d.Severity == ConfigSeverity.Error))
            throw new SandboxSettingsException($"{file}: the release's runtimes are not a mapping of names to images.");
        return mapping.Entries.ToDictionary(e => e.Key.Value, e => e.Value is YamlScalar { Value.Length: > 0 } s
            ? s.Value : throw new SandboxSettingsException($"{file}: the runtime `{e.Key.Value}` has no image."), StringComparer.Ordinal);
    }

    /// <summary>
    /// The launcher's systemd unit, from the suite's hardened unit generator. The launcher runs as root, as access to the container platform's
    /// socket amounts to, and gives each run's folder to its caller's group, so it keeps the capabilities for that and may write only its own
    /// folder. <c>RestrictSUIDSGID</c> is left out: a run's folder carries the set-group-id bit, so the files made in it keep the caller's group.
    /// </summary>
    public static string Unit(string program, string settingsFile, SandboxProgramSettings settings) => SystemdUnitGenerator.Generate(new SystemdUnitOptions
    {
        Name = "dbdatakit-sandbox",
        Description = "DbDataKit sandbox launcher: runs author code in containers for the Runner and the Workspace",
        ExecStart = $"{program} serve --settings {settingsFile}",
        DynamicUser = false,
        User = "root",
        Capabilities = ["CAP_CHOWN", "CAP_FOWNER", "CAP_DAC_OVERRIDE"],
        ReadWritePaths = [settings.Launcher.Root, .. Path.GetDirectoryName(settings.Socket) is { } socketFolder && !socketFolder.StartsWith(settings.Launcher.Root, StringComparison.Ordinal) ? [socketFolder] : Array.Empty<string>()],
        After = ["network-online.target", "docker.service", "podman.socket"],
        Wants = ["network-online.target", "docker.service"],
        Hardening = SystemdHardening.All & ~SystemdHardening.RestrictSuidSgid,
    });

    private static string Edit(EditResult result, string path) =>
        result.Text ?? throw new SandboxSettingsException($"{path}: the install could not change the file ({result.Problem?.Message}); it changed nothing.");
}
