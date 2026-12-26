using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Outbound;

namespace DbDataKit.Host;

/// <summary>
/// The outbound list of each service as the egress sidecar applies it with the gateway network: the list the console gave the host for that service,
/// from the service's own settings in the console's repository (the Runner's <c>runner.yaml</c>, the Workspace's <c>workspace.yaml</c>), through the
/// host API's call <c>outbound</c>. The host keeps the last list of each service in <c>&lt;Folders&gt;/egress-lists.json</c>, which only root reaches,
/// so the sidecar starts with it before the console is up. A service the console gave no list reaches nothing outside the machine's containers, and
/// so does a service whose own list allows every destination: the sidecar forwards only what a list names.
/// <code>
/// {"version": 1, "services": {"runner": ["https://api.example.com", "tcp://host.internal:1433"], "workspace": null}}
/// </code>
/// Design: docs/host-service.md#what-each-service-may-reach
/// </summary>
public sealed class EgressLists
{
    /// <summary>The file's name in the host's folder.</summary>
    public const string FileName = DbDataKit.Hosting.Startup.HostFolderNames.EgressListsFile;

    /// <summary>The version the file names.</summary>
    public const int Version = 1;

    private readonly object _gate = new();
    private readonly Dictionary<string, IReadOnlyList<string>?> _lists;

    private EgressLists(string path, Dictionary<string, IReadOnlyList<string>?> lists)
    {
        FilePath = path;
        _lists = lists;
    }

    /// <summary>The file the lists are kept in.</summary>
    public string FilePath { get; }

    /// <summary>The path of the file for the host's folder <paramref name="folders"/>.</summary>
    public static string PathIn(string folders) => System.IO.Path.Combine(folders, FileName);

    /// <summary>The lists kept in <paramref name="folders"/>; none when there is no file. A file that does not read fails naming it.</summary>
    public static EgressLists Load(string folders)
    {
        var path = PathIn(folders);
        if (!File.Exists(path)) return new EgressLists(path, new Dictionary<string, IReadOnlyList<string>?>(StringComparer.Ordinal));
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException("it is not a JSON object");
            if (root["version"] is not JsonValue v || !v.TryGetValue<int>(out var version) || version != Version)
                throw new InvalidDataException($"it names version {root["version"]?.ToJsonString() ?? "none"}, and this host reads version {Version}");
            var lists = new Dictionary<string, IReadOnlyList<string>?>(StringComparer.Ordinal);
            foreach (var (service, node) in root["services"] as JsonObject ?? [])
                lists[service] = node is null ? null : Checked(service, [.. ((JsonArray)node).Select(e => e!.GetValue<string>())]).Entries;
            return new EgressLists(path, lists);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidCastException or InvalidOperationException or OutboundSettingsException)
        {
            throw new InvalidDataException($"{path} cannot be read: {e.Message}. Remove the file: the console gives each service's list again at its next pass.", e);
        }
    }

    /// <summary>The list the sidecar applies for <paramref name="service"/>: <see cref="OutboundList.Nothing"/> when it has none, or when its list allows every destination.</summary>
    public OutboundList Of(string service)
    {
        lock (_gate)
            return _lists.TryGetValue(service, out var entries) && entries is not null ? OutboundList.Parse(entries, $"the {service}'s outbound list") : OutboundList.Nothing;
    }

    /// <summary>Whether the host holds a list for <paramref name="service"/>, and the entries (null: the service's own list allows every destination).</summary>
    public (bool Given, IReadOnlyList<string>? Entries) Given(string service)
    {
        lock (_gate) return _lists.TryGetValue(service, out var entries) ? (true, entries) : (false, null);
    }

    /// <summary>
    /// Keeps <paramref name="entries"/> as the list of <paramref name="service"/> (null: its own list allows every destination) and writes the file.
    /// Returns whether the list changed. An entry the sidecar cannot apply fails with <see cref="OutboundSettingsException"/> naming it, and nothing is kept.
    /// </summary>
    public bool Set(string service, IReadOnlyList<string>? entries)
    {
        var list = entries is null ? null : Checked(service, entries).Entries;
        lock (_gate)
        {
            if (_lists.TryGetValue(service, out var was) && (was is null ? list is null : list is not null && was.SequenceEqual(list, StringComparer.Ordinal))) return false;
            _lists[service] = list;
            Write();
            return true;
        }
    }

    // the services' own check, and the sidecar's limit: IPv4 only
    private static OutboundList Checked(string service, IReadOnlyList<string> entries)
    {
        var list = OutboundList.Parse(entries, $"the {service}'s outbound list");
        if (list.Items.FirstOrDefault(e => IPAddress.TryParse(e.Host, out var address) && address.AddressFamily != AddressFamily.InterNetwork) is { } six)
            throw new OutboundSettingsException($"The {service}'s outbound list has `{six.Text}`, an IPv6 address; the gateway network carries IPv4 only.");
        return list;
    }

    private void Write()
    {
        var services = new JsonObject();
        foreach (var (service, entries) in _lists.OrderBy(l => l.Key, StringComparer.Ordinal))
            services[service] = entries is null ? null : new JsonArray([.. entries.Select(e => (JsonNode)e)]);
        var text = new JsonObject { ["version"] = Version, ["services"] = services }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        if (OperatingSystem.IsWindows()) File.WriteAllText(temporary, text);
        else
        {
            using var stream = new FileStream(temporary, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
        File.Move(temporary, FilePath, overwrite: true);
    }
}
