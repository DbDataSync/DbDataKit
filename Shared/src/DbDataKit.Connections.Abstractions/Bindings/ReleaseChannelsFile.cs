using System.Text;
using DbDataKit.Config.Yaml;
using DbDataKit.Dialect;

namespace DbDataKit.Connections.Bindings;

/// <summary>
/// The reader and the writer of an install's channels list, <c>channels.yaml</c> (format <c>channels/1</c>). The console keeps the list at the root of its
/// configuration repository and copies it into the configuration folder of every Gateway and Runner (<c>servers/&lt;instance id&gt;/channels.yaml</c>), so
/// each of them reads the same list from its own copy while the console is down.
/// <code>
/// schema: channels/1
/// channels:
///   live-eu:
///     production: true
///   live-us:
///     production: true
///   test-eu:
///     reads_from: live-eu
///   dev:
///     reads_from: live-eu
/// </code>
/// The channels are a mapping by name, in the order the screens list them. A channel's keys are <c>production</c> (<c>true</c> or <c>false</c>, false
/// when left out) and <c>reads_from</c>; <see cref="ReleaseChannelList.Create"/> holds the rules between channels. A file that does not read fails naming
/// the file and the line.
/// Design: docs/publishing.md#the-channels-list
/// </summary>
public static class ReleaseChannelsFile
{
    /// <summary>The file's name, at the root of the console's repository and of each server's configuration folder.</summary>
    public const string FileName = "channels.yaml";

    /// <summary>The format the file names on its <c>schema:</c> line.</summary>
    public const string Format = "channels/1";

    public const string SchemaKey = "schema";
    public const string ChannelsKey = "channels";
    public const string ProductionKey = "production";
    public const string ReadsFromKey = "reads_from";

    /// <summary>The list <paramref name="text"/> holds. Throws <see cref="ReleaseChannelListException"/>, naming <paramref name="source"/> and the line, when it does not read or breaks a rule.</summary>
    public static ReleaseChannelList Parse(string text, string source)
    {
        ArgumentNullException.ThrowIfNull(text);
        var diags = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text.TrimStart('\uFEFF'), source, diags);
        if (diags.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error) throw new ReleaseChannelListException($"{source}, line {error.Line}: {error.Message}");
        if (root is not YamlMapping map) throw new ReleaseChannelListException($"{source} is not a channels list: it is a mapping with `{SchemaKey}: {Format}` and `{ChannelsKey}`.");
        foreach (var entry in map.Entries)
            if (entry.Key.Value is not (SchemaKey or ChannelsKey))
                throw new ReleaseChannelListException($"{source}, line {entry.Key.Line}: `{entry.Key.Value}` is not a key of a channels list, which has `{SchemaKey}` and `{ChannelsKey}`.");
        var schema = map.Get(SchemaKey) as YamlScalar;
        if (schema?.Value != Format)
            throw new ReleaseChannelListException(schema is null
                ? $"{source} names no `{SchemaKey}`: its first line is `{SchemaKey}: {Format}`."
                : $"{source}, line {schema.Line}: the file is `{SchemaKey}: {schema.Value}`, and this release reads `{SchemaKey}: {Format}`.");
        if (map.Get(ChannelsKey) is not YamlMapping channels)
            throw new ReleaseChannelListException($"{source}: `{ChannelsKey}` is a mapping of each channel's name to its settings (`{ProductionKey}`, `{ReadsFromKey}`).");
        var written = new List<(string, bool, string?)>();
        foreach (var (key, value) in channels.Entries.Select(e => (e.Key, e.Value)))
        {
            var production = false;
            string? readsFrom = null;
            if (value is YamlMapping settings)
            {
                foreach (var setting in settings.Entries)
                {
                    var at = $"{source}, line {setting.Key.Line}";
                    switch (setting.Key.Value)
                    {
                        case ProductionKey when setting.Value is YamlScalar { Value: "true" or "false" } flag:
                            production = flag.Value == "true";
                            break;
                        case ProductionKey:
                            throw new ReleaseChannelListException($"{at}: `{ProductionKey}` of the channel '{key.Value}' is `true` or `false`.");
                        case ReadsFromKey when setting.Value is YamlScalar { Value.Length: > 0 } from:
                            readsFrom = from.Value;
                            break;
                        case ReadsFromKey:
                            throw new ReleaseChannelListException($"{at}: `{ReadsFromKey}` of the channel '{key.Value}' is the name of a production channel.");
                        default:
                            throw new ReleaseChannelListException($"{at}: `{setting.Key.Value}` is not a setting of a channel, which has `{ProductionKey}` and `{ReadsFromKey}`.");
                    }
                }
            }
            else if (value is not YamlScalar { Value.Length: 0 })
                throw new ReleaseChannelListException($"{source}, line {key.Line}: the channel '{key.Value}' is a mapping of its settings (`{ProductionKey}`, `{ReadsFromKey}`), or `{{}}` for none.");
            written.Add((key.Value, production, readsFrom));
        }
        return ReleaseChannelList.Create(written, source);
    }

    /// <summary>Why <paramref name="text"/> is not a channels list a server can use, naming <paramref name="source"/>; null when it is.</summary>
    public static string? Check(string text, string source)
    {
        try { _ = Parse(text, source); return null; }
        catch (ReleaseChannelListException ex)
        {
            // recovery: the refusal's message is the answer, naming the file and the line
            return ex.Message;
        }
    }

    /// <summary>The text of <c>channels.yaml</c> for <paramref name="list"/>: every channel with its <c>production</c> or its <c>reads_from</c> written out.</summary>
    public static string Write(ReleaseChannelList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var text = new StringBuilder();
        text.Append(SchemaKey).Append(": ").Append(Format).Append('\n');
        text.Append(ChannelsKey).Append(":\n");
        foreach (var channel in list.Channels)
        {
            text.Append("  ").Append(channel.Name).Append(":\n");
            if (channel.Production) text.Append("    ").Append(ProductionKey).Append(": true\n");
            else text.Append("    ").Append(ReadsFromKey).Append(": ").Append(channel.ReadsFrom).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>The list in <c>channels.yaml</c> of <paramref name="folder"/>, or <see cref="ReleaseChannelList.Default"/> when the folder has none.</summary>
    public static ReleaseChannelList Read(string folder)
    {
        var path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return ReleaseChannelList.Default;
        string text;
        try { text = File.ReadAllText(path); }
        catch (IOException ex) { throw new ReleaseChannelListException($"{path} could not be read: {ex.Message}", ex); }
        return Parse(text, path);
    }
}

/// <summary>
/// A server's channels list as it is now: <c>channels.yaml</c> of its configuration folder, read again when the file changes, and
/// <see cref="ReleaseChannelList.Default"/> while the folder has none. A file that does not read makes <see cref="Current"/> throw, naming the file and
/// the line, so no rule runs on a list the server could not read.
/// </summary>
public sealed class ReleaseChannelsSource
{
    private readonly string? _folder;
    private readonly Lock _lock = new();
    private (DateTime Written, long Length, ReleaseChannelList List)? _held;

    /// <summary>The list in <paramref name="folder"/>'s <c>channels.yaml</c>.</summary>
    public ReleaseChannelsSource(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        _folder = folder;
    }

    private ReleaseChannelsSource(ReleaseChannelList fixedList) => _held = (DateTime.MinValue, -1, fixedList);

    /// <summary>A source that always answers <paramref name="list"/>: for a program that reads no folder, and for tests.</summary>
    public static ReleaseChannelsSource Fixed(ReleaseChannelList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new ReleaseChannelsSource(list);
    }

    /// <summary>The source of a server that holds no channels list: <see cref="ReleaseChannelList.Default"/>.</summary>
    public static ReleaseChannelsSource Default { get; } = Fixed(ReleaseChannelList.Default);

    /// <summary>The list now.</summary>
    public ReleaseChannelList Current
    {
        get
        {
            if (_folder is null) return _held!.Value.List;
            var path = Path.Combine(_folder, ReleaseChannelsFile.FileName);
            var info = new FileInfo(path);
            lock (_lock)
            {
                if (!info.Exists) return ReleaseChannelList.Default;
                if (_held is { } held && held.Written == info.LastWriteTimeUtc && held.Length == info.Length) return held.List;
                var list = ReleaseChannelsFile.Read(_folder);
                _held = (info.LastWriteTimeUtc, info.Length, list);
                return list;
            }
        }
    }
}
