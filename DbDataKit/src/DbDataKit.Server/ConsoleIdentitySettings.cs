using System.Text;
using DbDataKit.Config.Yaml;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The <c>identity:</c> section of the console's <c>settings.yaml</c>: <c>home</c> names the Gateway group whose identity home the console signs people in through, by the group's name, or by
/// the server's id or name (a Gateway with no group has only those). The console writes it when it chooses a home itself, and when a person chooses one on the Users screen or with
/// <c>setup identity-home</c>; the rest of the file, comments and all, is kept.
/// <code>
/// identity:
///   home: main
/// </code>
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
public static class ConsoleIdentitySettings
{
    public const string Section = "identity";
    public const string Key = "home";

    /// <summary>The Gateway the file names, or null when it names none.</summary>
    /// <exception cref="InvalidOperationException">The file or the section does not read; the message names the file.</exception>
    public static string? Load(string path)
    {
        if (!File.Exists(path)) return null;
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new InvalidOperationException($"{path}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        if (root is not YamlMapping mapping || mapping.GetEntry(Section) is not { } entry) return null;
        if (entry.Value is YamlScalar { Value.Length: 0 }) return null;
        if (entry.Value is not YamlMapping section) throw new InvalidOperationException($"{path}: {Section} is a set of settings ({Key}).");
        string? home = null;
        foreach (var item in section.Entries)
        {
            if (item.Key.Value != Key) throw new InvalidOperationException($"{path}, line {item.Key.Line}: '{item.Key.Value}' is not an {Section} setting ({Key}).");
            home = item.Value is YamlScalar scalar ? scalar.Value.Trim()
                : throw new InvalidOperationException($"{path}: {Section}.{Key} is the group, id or name of a Gateway.");
        }
        return string.IsNullOrEmpty(home) ? null : home;
    }

    /// <summary>Writes <paramref name="home"/> as <c>identity.home</c> of the file at <paramref name="path"/>, or takes the section out when it is null. The file is replaced whole, by a rename.</summary>
    /// <exception cref="InvalidOperationException">The file cannot be edited safely; it is left as it is.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    public static void Write(string path, string? home)
    {
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        if (home is null && Load(path) is null) return;
        var edit = home is null ? YamlEditor.Remove(text, Section, path) : YamlEditor.Set(text, $"{Section}.{Key}", home, path);
        if (edit.Text is not { } changed) throw new InvalidOperationException($"{path}: {edit.Problem?.Message} Nothing was changed.");
        if (changed == text) return;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, changed, new UTF8Encoding(false));
            if (File.Exists(path) && !OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// The Gateway among <paramref name="servers"/> that <paramref name="value"/> names: by id, then by group, then by name. Otherwise why it names none, in words that end a sentence.
    /// </summary>
    public static (RegisteredInstance? Gateway, string? Problem) Resolve(string value, IEnumerable<RegisteredInstance> servers)
    {
        var gateways = servers.Where(IsGateway).ToList();
        if (gateways.FirstOrDefault(g => g.InstanceId == value) is { } byId) return (byId, null);
        var matches = gateways.Where(g => string.Equals(g.Group, value, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0) matches = gateways.Where(g => string.Equals(g.Name, value, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches switch
        {
            [var one] => (one, null),
            [] => (null, $"no Gateway the console manages has the group, id or name '{value}'"),
            _ => (null, $"'{value}' names {matches.Count} Gateways ({string.Join(", ", matches.Select(g => g.InstanceId))}): name one by its id"),
        };
    }

    public static bool IsGateway(RegisteredInstance server) => server.Kind == DbDataKit.Trust.SuiteKinds.Gateway;

    /// <summary>What the setting writes for <paramref name="gateway"/>: its group when the group names it alone, else its id.</summary>
    public static string NameFor(RegisteredInstance gateway, IEnumerable<RegisteredInstance> servers) =>
        gateway.Group is { Length: > 0 } group && Resolve(group, servers).Gateway?.InstanceId == gateway.InstanceId ? group : gateway.InstanceId;
}
