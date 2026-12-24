using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.Host;

/// <summary>
/// The host's report of what a machine and each service on it read before anything starts: the host's settings file, the platform, the folders, the
/// master key's place and protection, the network mode, the state database it names and the runtime image of sandboxed runs; and for each service its
/// image, its host folder and volume and where they are mounted, its published ports and its outbound list. It names files, folders and settings,
/// never a key or a password. The host API's call <c>config</c> answers it, which the console's Bootstrap screen shows, and <see cref="Text"/> is the
/// same report for a person at the machine.
/// Design: docs/host-service.md#the-host-api
/// </summary>
public static class HostConfigReport
{
    /// <summary>
    /// The report of the machine and of the services <paramref name="services"/> names (every service when it is null), from the settings read from
    /// <paramref name="settingsPath"/>. <paramref name="masterKeyRotated"/> is when the master key was last rotated, or null when it never was or the
    /// host does not say.
    /// </summary>
    public static JsonObject For(HostSettings settings, string settingsPath, IReadOnlyCollection<string>? services = null, DateTimeOffset? masterKeyRotated = null) => new()
    {
        ["machine"] = new JsonObject
        {
            ["name"] = Environment.MachineName,
            ["host"] = HostName(settings),
            ["settings_file"] = settingsPath,
            ["platform"] = settings.Platform,
            ["folders"] = settings.Folders,
            ["master_key"] = new JsonObject
            {
                ["folder"] = settings.KeyFolder,
                ["protection"] = settings.MasterKey == HostKeyProtection.Tpm ? HostKeyProtections.Tpm : HostKeyProtections.File,
                ["rotated"] = masterKeyRotated?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            },
            ["network"] = HostNetworks.NameOf(settings.Network),
            ["egress"] = settings.Egress,
            ["runtime"] = settings.Runtime,
            ["state"] = settings.State is not { } state ? null : new JsonObject
            {
                ["engine"] = state.Engine,
                ["connection"] = state.Connection,
                ["container"] = state.Image is null ? null : new JsonObject { ["image"] = state.Image, ["volume"] = HostStateServer.VolumeNameOf(settings) },
            },
            ["rollback_folder"] = settings.RollbackFolder,
            ["releases"] = settings.Releases,
            ["trusted_release_commits"] = new JsonArray([.. settings.TrustedReleaseCommits.Select(c => (JsonNode)c)]),
        },
        ["services"] = new JsonArray([.. settings.Services.Where(s => services is null || services.Contains(s.Name)).Select(s => (JsonNode)new JsonObject
        {
            ["service"] = s.Name,
            ["image"] = s.Image,
            ["host_folder"] = ServiceHost.HostFolderOf(settings, s),
            ["data_mount"] = ServiceContainerSpec.DataPath,
            ["volume"] = ServiceHost.VolumeNameOf(settings, s),
            ["volume_mount"] = ServiceContainerSpec.VolumePath,
            ["publish"] = new JsonArray([.. s.Publish.Select(p => (JsonNode)p)]),
            ["outbound"] = Outbound(settings, s.Name),
        })]),
    };

    // the host's suite name, as its suite certificate carries it; null while it holds none
    private static string? HostName(HostSettings settings)
    {
        try
        {
            using var certificate = settings.SuiteTrust().Certificate();
            return certificate is null ? null : DbDataKit.Trust.SuiteCertificates.NameOf(certificate)?.ToString();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            // recovery: a certificate the host cannot read leaves the report without the host's name, as before its first certificate
            return null;
        }
    }

    // the list the console gave the host for the service: absent when it gave none, null when the service's own list allows every destination
    private static JsonNode? Outbound(HostSettings settings, string service)
    {
        try
        {
            var (given, entries) = EgressLists.Load(settings.Folders).Given(service);
            return !given ? new JsonArray() : entries is null ? JsonValue.Create("every destination (the sidecar forwards none)") : new JsonArray([.. entries.Select(e => (JsonNode)e)]);
        }
        catch (InvalidDataException e) { return JsonValue.Create(e.Message); }
    }

    /// <summary>The report as text for a person: the machine, then each service of <paramref name="report"/>.</summary>
    public static string Text(JsonObject report)
    {
        var text = new StringBuilder();
        void Line(string name, JsonNode? value)
        {
            var shown = value switch
            {
                null => "(none)",
                JsonArray array => array.Count == 0 ? "(none)" : string.Join(", ", array.Select(v => v?.ToString())),
                _ => value.ToString(),
            };
            text.Append(CultureInfo.InvariantCulture, $"  {name,-24}{shown}\n");
        }

        if (report["machine"] is JsonObject machine)
        {
            text.Append("machine\n");
            Line("settings file", machine["settings_file"]);
            Line("platform", machine["platform"]);
            Line("folders", machine["folders"]);
            Line("master key", machine["master_key"]?["folder"]);
            Line("master key protection", machine["master_key"]?["protection"]);
            Line("master key rotated", machine["master_key"]?["rotated"]);
            Line("network", machine["network"]);
            Line("egress image", machine["egress"]);
            Line("runtime image", machine["runtime"]);
            Line("state engine", machine["state"]?["engine"]);
            Line("state connection", machine["state"]?["connection"]);
            Line("state container", machine["state"]?["container"]?["image"]);
            Line("way back folder", machine["rollback_folder"]);
            Line("trusted commits", machine["trusted_release_commits"]);
        }
        foreach (var service in (report["services"] as JsonArray ?? []).OfType<JsonObject>())
        {
            text.Append(CultureInfo.InvariantCulture, $"{service["service"]}\n");
            Line("image", service["image"]);
            Line("host folder", service["host_folder"]);
            Line("mounted at", service["data_mount"]);
            Line("volume", service["volume"]);
            Line("volume mounted at", service["volume_mount"]);
            Line("published ports", service["publish"]);
            Line("outbound", service["outbound"]);
        }
        return text.ToString();
    }
}
