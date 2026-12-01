using DbDataKit.Config.Yaml;

namespace DbDataKit.Outbound;

/// <summary>
/// The text form of an outbound list and its reader. A service keeps its list in its group's state; <see cref="RefuseInFile"/> refuses an <c>outbound:</c> line left in its settings file, and <see cref="Load"/>
/// and <see cref="Read"/> read the same form from a file for a service that keeps it there.
/// <code>
/// outbound:
///   - https://api.nuget.org
///   - https://*.githubusercontent.com
///   - ssh://github.com
/// </code>
/// Without the setting the service connects anywhere; <c>outbound: []</c> allows nothing. The line with no value is refused, so a list that was emptied by mistake does not open or close everything silently.
/// </summary>
public static class OutboundSettings
{
    public const string Key = "outbound";

    /// <summary>The setting of a settings file; <see cref="OutboundList.Unrestricted"/> when the file or the line is absent. A file that is not YAML, a value that is not a list of text entries and an entry that is not valid fail naming the file.</summary>
    public static OutboundList Load(string path)
    {
        if (!File.Exists(path)) return OutboundList.Unrestricted;
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics) as YamlMapping;
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new OutboundSettingsException($"{path}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        return Read(root?.Get(Key), path);
    }

    /// <summary>Reads the value of the key; <paramref name="source"/> is the file it came from, named in every refusal. Null is <see cref="OutboundList.Unrestricted"/>.</summary>
    public static OutboundList Read(YamlNode? node, string source)
    {
        if (node is null) return OutboundList.Unrestricted;
        if (node is YamlScalar { Value.Length: 0, Quoted: false })
            throw new OutboundSettingsException($"{source}: `{Key}` has no value. Write a list of destinations, `{Key}: []` for none, or remove the line to allow every destination.");
        if (node is not YamlSequence sequence)
            throw new OutboundSettingsException($"{source}: `{Key}` (line {node.Line}) must be a list of destinations, one per line, like `- https://api.nuget.org`.");
        var items = new List<string>();
        foreach (var item in sequence.Items)
            items.Add(item is YamlScalar { Value.Length: > 0 } scalar ? scalar.Value : throw new OutboundSettingsException($"{source}: `{Key}` (line {item.Line}) holds an entry that is not text."));
        return OutboundList.Parse(items, source);
    }

    /// <summary>
    /// Fails when the settings file at <paramref name="path"/> still has an <c>outbound:</c> line: a service whose list is kept in its group's state does not read the file, and a line left there would look
    /// like the list. <paramref name="whereNow"/> says where the list is edited now. A file that is absent or not YAML passes; another check reads it.
    /// </summary>
    public static void RefuseInFile(string path, string whereNow)
    {
        if (!File.Exists(path)) return;
        var diagnostics = new List<ConfigDiagnostic>();
        if (StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics) is YamlMapping root && root.Entries.FirstOrDefault(e => e.Key.Value == Key) is { } entry)
            throw new OutboundSettingsException($"{path}: the `{Key}:` line (line {entry.Key.Line}) is not read from this file: the outbound list is kept in the group's state, so every instance of the group uses one list. " +
                $"Edit it {whereNow}, then remove the line.");
    }

    /// <summary>The setting of a service's settings file that says how often an instance reads its group's outbound list again: whole seconds, 1 to 3600.</summary>
    public const string RefreshKey = "outbound_refresh_seconds";

    /// <summary>How often an instance reads its group's list again when the settings file does not say.</summary>
    public static readonly TimeSpan DefaultRefresh = TimeSpan.FromSeconds(10);

    /// <summary>
    /// <see cref="RefreshKey"/> of the settings file at <paramref name="path"/>; <see cref="DefaultRefresh"/> when the file or the line is absent. A value that is not a whole number of seconds from 1 to 3600
    /// fails with <see cref="OutboundSettingsException"/> naming the file and the line.
    /// </summary>
    public static TimeSpan ReadRefresh(string path)
    {
        if (!File.Exists(path)) return DefaultRefresh;
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics) as YamlMapping;
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new OutboundSettingsException($"{path}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        if (root?.Entries.FirstOrDefault(e => e.Key.Value == RefreshKey) is not { } entry) return DefaultRefresh;
        if (entry.Value is YamlScalar { Quoted: false } scalar && int.TryParse(scalar.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds is >= 1 and <= 3600)
            return TimeSpan.FromSeconds(seconds);
        throw new OutboundSettingsException($"{path}: `{RefreshKey}` (line {entry.Key.Line}) is a whole number of seconds from 1 to 3600, like `{RefreshKey}: 10`.");
    }
}
