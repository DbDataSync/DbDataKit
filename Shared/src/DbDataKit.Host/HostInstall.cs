using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DbDataKit.Hosting.Systemd;

namespace DbDataKit.Host;

/// <summary>
/// What the install on Linux writes for the host service: its systemd unit, and a first settings file that names the images of the release it was
/// installed from, each by its digest, as the release's <c>images.json</c> (<c>release-images/1</c>) lists them.
/// Design: docs/host-service.md#install-it-on-linux
/// </summary>
public static partial class HostInstall
{
    /// <summary>The name of the host service's systemd unit, <c>dbdatakit.service</c>.</summary>
    public const string UnitName = "dbdatakit";

    /// <summary>The schema of a release's image list.</summary>
    public const string ImagesSchema = "release-images/1";

    /// <summary>
    /// How long systemd waits for the host to say it is ready. Its first start pulls the services' images and waits for the console's health check
    /// before it starts the others, which takes far longer than systemd's default of 90 seconds on a new machine.
    /// </summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(15);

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
        After = ["network-online.target", "docker.service", "podman.socket"],
        Wants = ["network-online.target", "docker.service"],
        TimeoutStartSec = StartTimeout,
    });

    /// <summary>
    /// The services' images a release's <c>images.json</c> lists, by the names the settings file uses. A file of another schema, or one that lacks a
    /// service or names one by anything but its digest, fails naming the file and what is wrong.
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
        if (!images.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.String || runtime.GetString() is not { } runtimeImage)
            throw new HostSettingsException($"{path}: `images.runtime` is missing; the release lists the runtime image of sandboxed runs.");
        if (!Digested().IsMatch(runtimeImage))
            throw new HostSettingsException($"{path}: `images.runtime` is '{runtimeImage}', which is not an image named by its digest, like `<image>@sha256:<digest>`.");
        return new ReleaseImages(version, found, runtimeImage);
    }

    /// <summary>
    /// A first settings file for the release's images: every service of the suite on this machine, each with the release's image and the ports it
    /// publishes by default, and the runtime image sandboxed runs start from.
    /// </summary>
    public static string SettingsText(ReleaseImages release)
    {
        var text = new StringBuilder()
            .Append("# The host service's settings (docs/host-service.md, \"The settings file\"), first written by the install from the images of release ")
            .Append(release.Version).Append(".\n")
            .Append("schema: ").Append(HostSettingsFile.Schema).Append('\n')
            .Append("runtime: ").Append(release.Runtime).Append('\n')
            .Append("services:\n");
        foreach (var service in Hosting.Startup.SuiteServices.All)
        {
            var name = HostedService.NameOf(service);
            text.Append("  ").Append(name).Append(":\n    image: ").Append(release.Images[name]).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>
    /// Writes the settings file for the release's images when there is none: its folder is made, owned by root, readable by every account and
    /// writable by root alone, as the host requires of the folder that holds the services' host folders. A file that is there already is the
    /// administrator's, and it is kept as it is.
    /// </summary>
    /// <returns>True when the file was written, false when it was kept.</returns>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public static bool WriteSettings(string path, ReleaseImages release)
    {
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
        File.WriteAllText(temporary, SettingsText(release));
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

    // the suite's CalVer, with -beta or -snapshot.g<sha> (docs/releases.md)
    [GeneratedRegex(@"^\d{4}\.\d+\.\d+\.\d+(-beta|-snapshot\.g[0-9a-f]+)?$")]
    private static partial Regex ReleaseVersion();

    // <name>@sha256:<64 hex>: an image a registry serves, named by its digest
    [GeneratedRegex("^[a-z0-9][a-z0-9._/:-]*@sha256:[0-9a-f]{64}$")]
    private static partial Regex Digested();
}

/// <summary>The images of one release: its version, each service's image by the names the settings file uses, and the runtime image of sandboxed runs.</summary>
public sealed record ReleaseImages(string Version, IReadOnlyDictionary<string, string> Images, string Runtime);
