using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DbDataKit.Hosting.Systemd;
using DbDataKit.Secrets.Store;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host;

/// <summary>
/// What the install on Linux writes for the host service: its systemd unit, and a first settings file that names the images of the release it was
/// installed from, each by its digest, as the release's <c>images.json</c> (<c>release-images/3</c>) lists them, with the state database the install
/// chose: the PostgreSQL container the host starts from the release's <c>state</c> image, or none.
/// Design: docs/host-service.md#install-it-on-linux
/// </summary>
public static partial class HostInstall
{
    /// <summary>The name of the host service's systemd unit, <c>dbdatakit.service</c>.</summary>
    public const string UnitName = "dbdatakit";

    /// <summary>The schema of a release's image list.</summary>
    public const string ImagesSchema = "release-images/3";

    /// <summary>
    /// How long systemd waits for the host to say it is ready. Its first start pulls the services' images and waits for the console's health check
    /// before it starts the others, which takes far longer than systemd's default of 90 seconds on a new machine.
    /// </summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(15);

    /// <summary>The TPM's resource manager, the one device the host's unit lets it open.</summary>
    public const string TpmDevice = SystemdCredsKeyProtector.DefaultTpmDevice;

    /// <summary>
    /// The host service's unit. The host runs as root, as access to the container platform's socket amounts to, and may write only the folder of
    /// the services' host folders and its master key (<see cref="HostSettings.Folders"/>). It keeps the capabilities that make each host folder for
    /// its service's account and write the service's join request into it.
    /// </summary>
    public static string Unit(string program, string settingsFile, string folders) => SystemdUnitGenerator.Generate(new SystemdUnitOptions
    {
        Name = UnitName,
        Description = "DbDataKit: runs the suite's services in containers",
        ExecStart = $"{program} serve --settings {settingsFile}",
        DynamicUser = false,
        User = "root",
        Capabilities = ["CAP_CHOWN", "CAP_FOWNER", "CAP_DAC_OVERRIDE"],
        ReadWritePaths = [folders],
        // the TPM's resource manager, which `master_key: tpm` seals the master key with (systemd-creds runs as the host's child)
        Devices = [TpmDevice],
        After = ["network-online.target", "docker.service", "podman.socket"],
        Wants = ["network-online.target", "docker.service"],
        TimeoutStartSec = StartTimeout,
    });

    /// <summary>
    /// The state databases the install can choose, by the engine names connections use: <c>postgres</c>, a PostgreSQL container the host starts from
    /// the release's image, and <c>none</c>, a settings file without a <c>state:</c> section, for an administrator's own database server.
    /// </summary>
    public static readonly IReadOnlyList<string> StateDatabases = [StateContainerEngine, NoStateDatabase];

    /// <summary>The engine of the state container the host starts, and the install's default state database.</summary>
    public const string StateContainerEngine = EngineNames.Postgres;

    /// <summary>The install's choice of no state database: the administrator names one in the settings file before the first start.</summary>
    public const string NoStateDatabase = "none";

    /// <summary>
    /// The images a release's <c>images.json</c> lists: each service's, by the names the settings file uses, the runtime image of sandboxed runs, the
    /// image of the state container and the egress sidecar's image. A file of another schema, or one that lacks one of them or names one by anything but its digest, fails
    /// naming the file and what is wrong.
    /// </summary>
    public static ReleaseImages ReadImages(string path)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            root = document.RootElement.Clone();
        }
        catch (JsonException e)
        {
            throw new HostSettingsException($"{path}: the release's image list is not valid JSON ({e.Message}).", e);
        }
        if (root.ValueKind != JsonValueKind.Object)
            throw new HostSettingsException($"{path}: the release's image list is not a JSON object.");
        var schema = root.TryGetProperty("schema", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        if (schema != ImagesSchema)
            throw new HostSettingsException($"{path}: `schema` is '{schema}', and this host reads {ImagesSchema}.");
        var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        if (!ReleaseVersion().IsMatch(version))
            throw new HostSettingsException($"{path}: `version` is '{version}', which is not a release version (YYYY.M.D.HHmm, with -beta or -snapshot.g<sha>).");
        var commit = root.TryGetProperty("commit", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
        if (!ReleaseAttestation.IsCommit(commit))
            throw new HostSettingsException($"{path}: `commit` is '{commit}', which is not a full commit id (40 hex digits).");
        if (!root.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Object)
            throw new HostSettingsException($"{path}: `images` is not an object of services and images.");
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var service in Hosting.Startup.SuiteServices.All)
        {
            var name = HostedService.NameOf(service);
            if (!images.TryGetProperty(name, out var image) || image.ValueKind != JsonValueKind.String || image.GetString() is not { } text)
                throw new HostSettingsException($"{path}: `images.{name}` is missing; the release lists the image of every service.");
            if (!Digested().IsMatch(text))
                throw new HostSettingsException($"{path}: `images.{name}` is '{text}', which is not an image named by its digest, like `<image>@sha256:<digest>`.");
            found[name] = text;
        }
        return new ReleaseImages(version, commit.ToLowerInvariant(), found, Image("runtime", "the runtime image of sandboxed runs"),
            Image("state", "the PostgreSQL image of the state container the host starts"), Image("egress", "the image of the egress sidecar"));

        string Image(string name, string what)
        {
            if (!images.TryGetProperty(name, out var image) || image.ValueKind != JsonValueKind.String || image.GetString() is not { } text)
                throw new HostSettingsException($"{path}: `images.{name}` is missing; the release lists {what}.");
            if (!Digested().IsMatch(text))
                throw new HostSettingsException($"{path}: `images.{name}` is '{text}', which is not an image named by its digest, like `<image>@sha256:<digest>`.");
            return text;
        }
    }

    /// <summary>
    /// A first settings file for the release's images: every service of the suite on this machine, each with the release's image and the ports it
    /// publishes by default, the runtime image sandboxed runs start from, and the egress sidecar's image, which the setting <c>network: gateway</c>
    /// starts (the file keeps <c>network: relay</c>, the default, so naming the image starts nothing). With the state database <c>postgres</c> it also names the state
    /// container the host starts from the release's image, so the host makes every service's login and nobody handles a password; with <c>none</c>
    /// it has no <c>state:</c> section.
    /// </summary>
    public static string SettingsText(ReleaseImages release, string stateDatabase, IReadOnlyList<string>? trustedCommits = null)
    {
        CheckStateDatabase(stateDatabase);
        var text = new StringBuilder()
            .Append("# The host service's settings (docs/host-service.md, \"The settings file\"), first written by the install from the images of release ")
            .Append(release.Version).Append(".\n")
            .Append("schema: ").Append(HostSettingsFile.Schema).Append('\n')
            .Append("runtime: ").Append(release.Runtime).Append('\n')
            .Append("egress: ").Append(release.Egress).Append('\n')
            .Append("services:\n");
        foreach (var service in Hosting.Startup.SuiteServices.All)
        {
            var name = HostedService.NameOf(service);
            text.Append("  ").Append(name).Append(":\n    image: ").Append(release.Images[name]).Append('\n');
        }
        if (trustedCommits is { Count: > 0 })
        {
            text.Append("# releases built at these commits are trusted from any ref of the repository (docs/host-service.md, \"Signed releases\")\n")
                .Append("trusted_release_commits:\n");
            foreach (var commit in trustedCommits) text.Append("  - ").Append(commit).Append('\n');
        }
        if (stateDatabase == StateContainerEngine)
            text.Append("state:\n  engine: ").Append(StateContainerEngine).Append("\n  image: ").Append(release.State).Append('\n');
        return text.ToString();
    }

    /// <summary>Refuses a state database the install cannot set up, naming the ones it can.</summary>
    public static void CheckStateDatabase(string stateDatabase)
    {
        if (StateDatabases.Contains(stateDatabase)) return;
        throw new HostSettingsException(stateDatabase == EngineNames.SqlServer
            ? "The state database 'sqlserver' is not one the host starts yet: choose postgres, or none and name your SQL Server in host.yaml's state: section."
            : $"The state database is one of {string.Join(" or ", StateDatabases)}, not '{stateDatabase}'.");
    }

    /// <summary>
    /// Writes the settings file for the release's images and the chosen state database (<see cref="SettingsText"/>) when there is none: its folder is
    /// made, owned by root, readable by every account and writable by root alone, as the host requires of the folder that holds the services' host
    /// folders. A file that is there already is the administrator's, and it is kept as it is.
    /// </summary>
    /// <returns>True when the file was written, false when it was kept.</returns>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public static bool WriteSettings(string path, ReleaseImages release, string stateDatabase, IReadOnlyList<string>? trustedCommits = null)
    {
        CheckStateDatabase(stateDatabase);
        if (File.Exists(path)) return false;
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!Directory.Exists(folder))
        {
            // set after the folder is made, so the machine's umask does not narrow or widen it
            Directory.CreateDirectory(folder);
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead
                | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        var temporary = path + ".new";
        File.WriteAllText(temporary, SettingsText(release, stateDatabase, trustedCommits));
        File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        // the file is read back before it takes its place, so a file the host would refuse is never left behind
        try
        {
            HostSettingsFile.Load(temporary);
        }
        catch (HostSettingsException)
        {
            File.Delete(temporary);
            throw;
        }
        File.Move(temporary, path);
        return true;
    }

    /// <summary>
    /// Adds the commits <paramref name="commits"/> (full commit ids) to <c>trusted_release_commits</c> of the settings file <paramref name="path"/>,
    /// which keeps every other line as it is; a commit the file lists already is not added again. The file is read back before it takes its place.
    /// </summary>
    /// <returns>The commits that were added.</returns>
    public static IReadOnlyList<string> AddTrustedCommits(string path, IEnumerable<string> commits)
    {
        var wanted = new List<string>();
        foreach (var commit in commits)
        {
            if (!ReleaseAttestation.IsCommit(commit)) throw new HostSettingsException($"'{commit}' is not a full commit id (40 hex digits).");
            if (!wanted.Contains(commit.ToLowerInvariant())) wanted.Add(commit.ToLowerInvariant());
        }
        var have = HostSettingsFile.Load(path).TrustedReleaseCommits;
        var added = wanted.Where(c => !have.Contains(c)).ToList();
        if (added.Count == 0) return added;
        var lines = File.ReadAllLines(path).ToList();
        var key = lines.FindIndex(l => l.TrimEnd().Equals("trusted_release_commits:", StringComparison.Ordinal));
        if (key >= 0) lines.InsertRange(key + 1, added.Select(c => "  - " + c));
        else
        {
            lines.Add("trusted_release_commits:");
            lines.AddRange(added.Select(c => "  - " + c));
        }
        var temporary = path + ".new";
        File.WriteAllLines(temporary, lines);
        try
        {
            HostSettingsFile.Load(temporary);
        }
        catch (HostSettingsException)
        {
            File.Delete(temporary);
            throw;
        }
        File.Move(temporary, path, overwrite: true);
        return added;
    }

    // the suite's CalVer, with -beta or -snapshot.g<sha> (docs/releases.md)
    /// <summary>Whether <paramref name="version"/> is written as a release's version: YYYY.M.D.HHmm, with -beta or -snapshot.g&lt;sha&gt;.</summary>
    public static bool IsReleaseVersion(string? version) => version is { Length: > 0 and <= 64 } && ReleaseVersion().IsMatch(version);

    [GeneratedRegex(@"^\d{4}\.\d+\.\d+\.\d+(-beta|-snapshot\.g[0-9a-f]+)?$")]
    private static partial Regex ReleaseVersion();

    // <name>@sha256:<64 hex>: an image a registry serves, named by its digest
    [GeneratedRegex("^[a-z0-9][a-z0-9._/:-]*@sha256:[0-9a-f]{64}$")]
    private static partial Regex Digested();
}

/// <summary>
/// The images of one release: its version, the commit it was built from, each service's image by the names the settings file uses, the runtime image of sandboxed runs, the
/// PostgreSQL image of the state container the host starts and the image of the egress sidecar. <see cref="Attested"/> holds the digests the
/// release's attestation names (<see cref="HostRelease.Read"/> fills it), and an upgrade pulls and runs only an image whose digest is among them.
/// </summary>
public sealed record ReleaseImages(string Version, string Commit, IReadOnlyDictionary<string, string> Images, string Runtime, string State, string Egress)
{
    /// <summary>The digests (<c>sha256:&lt;hex&gt;</c>) of the subjects of the release's attestation; empty for a release read without one.</summary>
    public IReadOnlySet<string> Attested { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Whether the host trusts the release only because <c>trusted_release_commits</c> lists its commit, on a ref it does not trust by itself.</summary>
    public bool ByListedCommit { get; init; }
}
