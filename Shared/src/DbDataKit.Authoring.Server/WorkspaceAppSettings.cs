using DbDataKit.Apps.Bundling;
using DbDataKit.Config.Yaml;
using DbDataKit.Sandbox;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// How a Workspace server builds an app (plan 22a GP35): the <c>apps:</c> section of its <c>server.yaml</c>, the same keys the Gateway reads for <c>apps build</c>. A build always runs from a vendored package store (plan 22a GP33, QG12): the
/// store must exist on this machine, and a server without one refuses to build and says what to set.
/// <code>
/// apps:
///   packageStore: /var/lib/dbdatakit/workspace/package-store   # made by `node Shared/web/app-store/build.mjs --out ...` on a machine with a network
///   allowedPackages: [left-pad]                             # further packages an app may import; they must be in the store
///   packageStoreSha256: 3f2a...                              # optional: the digest `apps store-verify` prints
///   isolation: required                                      # required (default): no network namespace, no build; auto: build anyway and say so
///   buildTimeoutSeconds: 300                                 # over the sandbox launcher's ceiling, the build runs with the ceiling and says so
///   buildMemoryMb: 1024                                      # the limits of a build in the sandbox launcher's container
///   buildCpus: 1
///   buildProcesses: 256
///   allowedBunSha256: [3f2a...]                              # a Bun other than the pinned one that builds may run, by its SHA-256; none by default
/// </code>
/// </summary>
public sealed record WorkspaceAppSettings(string? PackageStore = null, IReadOnlyList<string>? AllowedPackages = null, string? PackageStoreSha256 = null, NetworkIsolation Isolation = NetworkIsolation.Required, int BuildTimeoutSeconds = 300, string? Bun = null)
{
    public static readonly IReadOnlyList<string> Keys = ["packageStore", "allowedPackages", "packageStoreSha256", "isolation", "buildTimeoutSeconds", "bun", "buildMemoryMb", "buildCpus", "buildProcesses", "allowedBunSha256"];

    /// <summary>The memory limit of a build in the sandbox launcher's container, in megabytes, swap included (<c>apps.buildMemoryMb</c>).</summary>
    public int BuildMemoryMb { get; init; } = 1024;

    /// <summary>The CPU limit of a build in the sandbox launcher's container (<c>apps.buildCpus</c>); a fraction is allowed.</summary>
    public double BuildCpus { get; init; } = 1;

    /// <summary>The most processes and threads a build may have at once in the sandbox launcher's container (<c>apps.buildProcesses</c>).</summary>
    public int BuildProcesses { get; init; } = 256;

    public IReadOnlyList<string> Allowed => AllowedPackages ?? [];

    /// <summary>
    /// The SHA-256 of each Bun program other than the pinned one that a build may run (<c>apps.allowedBunSha256</c>); empty by default, so only the
    /// pinned Bun runs. A build with an allowed program says so in its record.
    /// </summary>
    public IReadOnlyList<string> AllowedBunSha256 { get; init; } = [];

    /// <summary>The folder whose <c>bun/</c> holds the Bun the release package carries: the program's own folder; tests name another.</summary>
    public string? ProgramFolder { get; init; }

    /// <summary>Finds the Bun a build runs and holds it against the pin and <see cref="AllowedBunSha256"/>.</summary>
    public BunCheck FindBun() => BunLocator.Check(BunLocator.Locate(Bun, programFolder: ProgramFolder), AllowedBunSha256);

    /// <summary>The settings of <c>server.yaml</c> in <paramref name="directory"/>; the defaults when the file or the section is absent. A key that is not a setting, or a value that is not one, is refused naming the file and the line.</summary>
    public static WorkspaceAppSettings Load(string directory) => LoadFrom(Path.Combine(directory, "server.yaml"));

    /// <summary>The <c>apps:</c> section of the settings file <paramref name="path"/> (the console's <c>settings.yaml</c> when the console hosts the Workspace); the defaults when the file or the section is absent.</summary>
    public static WorkspaceAppSettings LoadFrom(string path)
    {
        if (!File.Exists(path)) return new();
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error) throw new InvalidOperationException($"{path}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        if (root is not YamlMapping top || top.GetEntry("apps") is not { } entry) return new();
        if (entry.Value is not YamlMapping section) throw new InvalidOperationException($"{path}, line {entry.Key.Line}: apps is a set of settings ({string.Join(", ", Keys)}).");

        string? Scalar(string key) => section.Get(key) is YamlScalar { Value.Length: > 0 } s ? s.Value : null;
        foreach (var e in section.Entries)
            if (!Keys.Contains(e.Key.Value)) throw new InvalidOperationException($"{path}, line {e.Key.Line}: apps.{e.Key.Value} is not a setting; the settings are {string.Join(", ", Keys)}.");
        var allowed = section.Get("allowedPackages") switch
        {
            null => null,
            YamlSequence list => list.Items.Select(i => i is YamlScalar s ? s.Value : throw new InvalidOperationException($"{path}, line {i.Line}: apps.allowedPackages lists package names.")).ToList(),
            YamlScalar { Value.Length: 0 } => null,
            var other => throw new InvalidOperationException($"{path}, line {other.Line}: apps.allowedPackages is a list of package names."),
        };
        var isolation = Scalar("isolation") switch
        {
            null or "required" => NetworkIsolation.Required,
            "auto" => NetworkIsolation.IfAvailable,
            var other => throw new InvalidOperationException($"{path}: apps.isolation is required or auto, not '{other}'."),
        };
        var seconds = 300;
        if (Scalar("buildTimeoutSeconds") is { } text && (!int.TryParse(text, out seconds) || seconds is < 5 or > 3600))
            throw new InvalidOperationException($"{path}: apps.buildTimeoutSeconds is a number of seconds from 5 to 3600, not '{text}'.");
        int Whole(string key, int fallback, int min, int max, string what)
        {
            if (Scalar(key) is not { } value) return fallback;
            return int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= min && n <= max
                ? n : throw new InvalidOperationException($"{path}: apps.{key} is {what} from {min} to {max}, not '{value}'.");
        }
        IReadOnlyList<string> allowedBun = section.GetEntry("allowedBunSha256") switch
        {
            null => [],
            { Value: YamlScalar { Value.Length: 0 } } => [],
            { Value: YamlSequence list } => list.Items.Select(i => i is YamlScalar { Value: var hash } && IsSha256(hash) ? hash.ToLowerInvariant()
                : throw new InvalidOperationException($"{path}, line {i.Line}: apps.allowedBunSha256 lists the SHA-256 of each Bun program a build may run besides the pinned one: 64 hexadecimal characters, as `sha256sum <program>` prints them.")).ToList(),
            var other => throw new InvalidOperationException($"{path}, line {other.Key.Line}: apps.allowedBunSha256 is a list of SHA-256 values, such as [{new string('0', 64)}]."),
        };
        var cpus = 1.0;
        if (Scalar("buildCpus") is { } cpuText && (!double.TryParse(cpuText, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out cpus) || cpus is <= 0 or > 256))
            throw new InvalidOperationException($"{path}: apps.buildCpus is a number of CPUs above 0 and at most 256, such as 1 or 0.5, not '{cpuText}'.");
        return new WorkspaceAppSettings(Scalar("packageStore"), allowed, Scalar("packageStoreSha256"), isolation, seconds, Scalar("bun"))
        {
            BuildMemoryMb = Whole("buildMemoryMb", 1024, 16, 1048576, "a number of megabytes"),
            BuildCpus = cpus,
            BuildProcesses = Whole("buildProcesses", 256, 1, 65536, "a number of processes"),
            AllowedBunSha256 = allowedBun,
        };
    }

    private static bool IsSha256(string text) => text.Length == 64 && text.All(Uri.IsHexDigit);

    /// <summary>
    /// What a build needs and whether this machine has it, in words a person can act on: the store, Bun, and how isolated a build is. With the
    /// server's <paramref name="sandbox"/> section, a build runs in the sandbox launcher's container; a machine whose launcher's socket is not there
    /// is refused at <c>sandbox.missing: refuse</c>, and at <c>allow</c> needs a network namespace as a build without the sandbox does.
    /// </summary>
    public WorkspaceBuildReadiness Check(SandboxServiceSettings? sandbox = null)
    {
        var problems = new List<string>();
        VendoredPackageStore? store = null;
        if (PackageStore is not { Length: > 0 })
            problems.Add("No package store is set. A Workspace server builds an app only from a vendored package store (it installs nothing and reaches no network): make one on a machine with a network with `node Shared/web/app-store/build.mjs --out <folder>`, copy it to this machine and set apps.packageStore in server.yaml to its folder.");
        else
        {
            var folder = Path.GetFullPath(PackageStore);
            if (!Directory.Exists(folder)) problems.Add($"The package store {folder} (apps.packageStore in server.yaml) does not exist on this machine. Make it with `node Shared/web/app-store/build.mjs --out <folder>` and copy it here.");
            else
            {
                try { store = VendoredPackageStore.Load(folder, PackageStoreSha256); }
                catch (VendoredStoreException ex) { problems.Add(ex.Message); }
            }
        }
        var bun = FindBun();
        if (!bun.Usable) problems.Add(bun.Problem!);
        // the launcher's socket, or the host's endpoint in this container, is the first thing a build asks for; whether a container platform
        // answers behind it, only a build finds out
        var launcher = sandbox is not null && File.Exists(sandbox.Address);
        if (sandbox is { Missing: SandboxMissing.Refuse } && !launcher)
            problems.Add(SandboxMissingSetting.RefusalMessage(WorkspaceBuilds.WorkspaceService,
                sandbox.HostEndpoint is null ? $"No sandbox launcher answers on {sandbox.Socket}: the socket is not there." : $"The host service's endpoint {sandbox.Address} is not there."));
        else if (!launcher && Isolation == NetworkIsolation.Required && !NetworkIsolator.IsAvailable)
            problems.Add($"Builds are set to run with no network (apps.isolation: required), and {NetworkIsolator.WhyNot}. Allow user namespaces, or set apps.isolation to auto in server.yaml to build anyway (the build then says it was not isolated).");
        return new WorkspaceBuildReadiness(problems, store, bun.Usable ? bun.Location.Path : null, bun.Location.Source, Isolation == NetworkIsolation.Required ? "required" : "auto", NetworkIsolator.IsAvailable)
        {
            Bun = bun,
            Sandbox = sandbox is null ? null : new WorkspaceBuildSandbox(sandbox.Missing == SandboxMissing.Allow ? "allow" : "refuse", sandbox.Address, launcher),
        };
    }
}

/// <summary>Whether a Workspace server can build: <paramref name="Problems"/> is empty when it can.</summary>
public sealed record WorkspaceBuildReadiness(IReadOnlyList<string> Problems, VendoredPackageStore? Store, string? BunPath, string? BunSource, string Isolation, bool CanIsolate)
{
    public bool Ready => Problems.Count == 0;

    /// <summary>The Bun that was found and whether a build may run it (pinned, allowed by a setting, or refused).</summary>
    public BunCheck? Bun { get; init; }

    /// <summary>The server's sandbox for builds; null when builds run without one.</summary>
    public WorkspaceBuildSandbox? Sandbox { get; init; }
}

/// <summary>The sandbox a build runs in: the setting <c>sandbox.missing</c> (<c>refuse</c> or <c>allow</c>), the launcher's socket, and whether that socket is there.</summary>
public sealed record WorkspaceBuildSandbox(string Missing, string Socket, bool Launcher);
