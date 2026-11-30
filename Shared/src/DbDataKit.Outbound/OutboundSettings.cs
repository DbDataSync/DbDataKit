using DbDataKit.Config.Yaml;

namespace DbDataKit.Outbound;

/// <summary>
/// The <c>outbound:</c> setting of a service's settings file (<c>settings.yaml</c> of the console, <c>server.yaml</c> of the others): one list of the destinations the service may connect to.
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
    /// Writes the setting into the settings file at <paramref name="path"/> and returns the list it now holds: <paramref name="entries"/> null removes the line (every destination), an empty list writes <c>outbound: []</c>.
    /// The entries are checked first, so a wrong one fails with <see cref="OutboundSettingsException"/> and the file is not touched. The rest of the file, its comments and its order stay; the setting is written at the end.
    /// A file that is not there is made with the setting alone.
    /// </summary>
    public static OutboundList Write(string path, IReadOnlyList<string>? entries)
    {
        var list = entries is null ? OutboundList.Unrestricted : OutboundList.Parse(entries, path);
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, path, diagnostics) as YamlMapping;
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new OutboundSettingsException($"{path}: the file is not valid YAML ({error.Message}, line {error.Line}); the outbound list was not written.");
        if (root?.Get(Key) is not null)
        {
            var removed = YamlEditor.Remove(text, Key, path);
            if (!removed.Ok) throw new OutboundSettingsException($"{path}: the `{Key}` setting could not be replaced ({removed.Problem?.Message}); change it by hand.");
            text = removed.Text!;
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (entries is not null)
        {
            if (text.Length > 0 && !text.EndsWith('\n')) text += newline;
            text += entries.Count == 0
                ? $"{Key}: []{newline}"
                : $"{Key}:{newline}" + string.Concat(entries.Select(e => $"  - {Quote(e.Trim())}{newline}"));
        }

        Replace(path, text);
        return list;
    }

    // an entry is scheme://host[:port], never a quote or a comment sign, but `*.` must not start a plain scalar
    private static string Quote(string entry) => entry.StartsWith('*') ? $"\"{entry}\"" : entry;

    /// <summary>Writes beside the file and moves over it; a reader holding the file open (Windows refuses the move then) is waited for up to five seconds.</summary>
    private static void Replace(string path, string text)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temporary, text);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && DateTime.UtcNow < until)
            {
                Thread.Sleep(100);
            }
            catch
            {
                try { File.Delete(temporary); } catch (IOException) { }
                throw;
            }
        }
    }
}
