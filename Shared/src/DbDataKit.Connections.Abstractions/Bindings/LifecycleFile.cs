using System.Text;
using DbDataKit.Config.Yaml;
using DbDataKit.Dialect;

namespace DbDataKit.Connections.Bindings;

/// <summary>
/// The reader and the writer of an install's lifecycle, <c>lifecycles/default.yaml</c> (format <c>lifecycle/1</c>). The console keeps it in its configuration
/// repository and copies it into the configuration folder of every Gateway and Runner (<c>servers/&lt;instance id&gt;/lifecycles/default.yaml</c>), so each
/// of them reads the same channels from its own copy while the console is down.
/// <code>
/// schema: lifecycle/1
/// name: default
/// channels:
///   live-eu: {kind: production}
///   live-us: {kind: production}
///   test-us: {kind: test, may_read: [live-us]}
///   dev: {kind: development, may_read: [live-eu]}
/// </code>
/// The channels are a mapping by name, in the order the screens list them. A channel's keys are <c>kind</c> (required: <c>development</c>, <c>test</c> or
/// <c>production</c>) and <c>may_read</c> (a list of channel names, empty when left out); <see cref="ReleaseChannelList.Create"/> holds the rules between
/// channels. A file that does not read fails naming the file and the line. The channels list that came before, <c>channels.yaml</c>, is refused wherever
/// it is found, naming it and this file.
/// Design: docs/publishing.md#the-lifecycle
/// </summary>
public static class LifecycleFile
{
    /// <summary>The folder of the lifecycle files, in the console's repository and in each server's configuration folder.</summary>
    public const string Folder = "lifecycles";

    /// <summary>The lifecycle file's path relative to the repository or the configuration folder, with <c>/</c> between its parts.</summary>
    public const string FileName = Folder + "/" + ReleaseChannelList.DefaultLifecycle + ".yaml";

    /// <summary>The channels list this file replaces (format <c>channels/1</c>); a folder that holds it is refused, naming it.</summary>
    public const string RetiredFileName = "channels.yaml";

    /// <summary>The format the file names on its <c>schema:</c> line.</summary>
    public const string Format = "lifecycle/1";

    public const string SchemaKey = "schema";
    public const string NameKey = "name";
    public const string ChannelsKey = "channels";
    public const string KindKey = "kind";
    public const string MayReadKey = "may_read";

    /// <summary>The refusal of the retired channels list found at <paramref name="path"/>.</summary>
    public static string RetiredFileProblem(string path) =>
        $"{path} is the channels list of an earlier release (channels/1), which this release does not read: an install's channels are in {FileName} ({Format}), "
        + $"each with `{KindKey}` in place of `production` and `{MayReadKey}` in place of `reads_from`. Delete {RetiredFileName} and set the channels on the console's "
        + $"Settings, Channels page, which writes {FileName}.";

    /// <summary>The lifecycle <paramref name="text"/> holds. Throws <see cref="ReleaseChannelListException"/>, naming <paramref name="source"/> and the line, when it does not read or breaks a rule.</summary>
    public static ReleaseChannelList Parse(string text, string source)
    {
        ArgumentNullException.ThrowIfNull(text);
        var diags = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text.TrimStart('\uFEFF'), source, diags);
        if (diags.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error) throw new ReleaseChannelListException($"{source}, line {error.Line}: {error.Message}");
        if (root is not YamlMapping map) throw new ReleaseChannelListException($"{source} is not a lifecycle: it is a mapping with `{SchemaKey}: {Format}`, `{NameKey}` and `{ChannelsKey}`.");
        foreach (var entry in map.Entries)
            if (entry.Key.Value is not (SchemaKey or NameKey or ChannelsKey))
                throw new ReleaseChannelListException($"{source}, line {entry.Key.Line}: `{entry.Key.Value}` is not a key of a lifecycle, which has `{SchemaKey}`, `{NameKey}` and `{ChannelsKey}`.");
        var schema = map.Get(SchemaKey) as YamlScalar;
        if (schema?.Value != Format)
            throw new ReleaseChannelListException(schema is null
                ? $"{source} names no `{SchemaKey}`: its first line is `{SchemaKey}: {Format}`."
                : $"{source}, line {schema.Line}: the file is `{SchemaKey}: {schema.Value}`, and this release reads `{SchemaKey}: {Format}`.");
        var name = map.Get(NameKey) as YamlScalar;
        if (name?.Value != ReleaseChannelList.DefaultLifecycle)
            throw new ReleaseChannelListException(name is null
                ? $"{source} names no `{NameKey}`: an install has one lifecycle, `{NameKey}: {ReleaseChannelList.DefaultLifecycle}`."
                : $"{source}, line {name.Line}: the lifecycle is named '{name.Value}'; an install has one lifecycle, `{NameKey}: {ReleaseChannelList.DefaultLifecycle}`.");
        if (map.Get(ChannelsKey) is not YamlMapping channels)
            throw new ReleaseChannelListException($"{source}: `{ChannelsKey}` is a mapping of each channel's name to its settings (`{KindKey}`, `{MayReadKey}`).");
        var written = new List<(string, string, IReadOnlyList<string>?)>();
        foreach (var (key, value) in channels.Entries.Select(e => (e.Key, e.Value)))
        {
            if (value is not YamlMapping settings)
                throw new ReleaseChannelListException($"{source}, line {key.Line}: the channel '{key.Value}' is a mapping of its settings, with `{KindKey}` at least.");
            string? kind = null;
            List<string>? mayRead = null;
            foreach (var setting in settings.Entries)
            {
                var at = $"{source}, line {setting.Key.Line}";
                switch (setting.Key.Value)
                {
                    case KindKey when setting.Value is YamlScalar { Value.Length: > 0 } named:
                        kind = named.Value;
                        break;
                    case KindKey:
                        throw new ReleaseChannelListException($"{at}: `{KindKey}` of the channel '{key.Value}' is one of {string.Join(", ", ChannelKinds.All)}.");
                    case MayReadKey when setting.Value is YamlSequence list && list.Items.All(i => i is YamlScalar { Value.Length: > 0 }):
                        mayRead = [.. list.Items.Select(i => ((YamlScalar)i).Value)];
                        break;
                    case MayReadKey when setting.Value is YamlScalar { Value.Length: 0 }:
                        mayRead = [];
                        break;
                    case MayReadKey:
                        throw new ReleaseChannelListException($"{at}: `{MayReadKey}` of the channel '{key.Value}' is a list of channel names, such as `[{ReleaseChannelNames.Production}]`.");
                    default:
                        throw new ReleaseChannelListException($"{at}: `{setting.Key.Value}` is not a setting of a channel, which has `{KindKey}` and `{MayReadKey}`.");
                }
            }
            if (kind is null)
                throw new ReleaseChannelListException($"{source}, line {key.Line}: the channel '{key.Value}' names no `{KindKey}`; give it one of {string.Join(", ", ChannelKinds.All)}.");
            written.Add((key.Value, kind, mayRead));
        }
        return ReleaseChannelList.Create(written, source);
    }

    /// <summary>Why <paramref name="text"/> is not a lifecycle a server can use, naming <paramref name="source"/>; null when it is.</summary>
    public static string? Check(string text, string source)
    {
        try { _ = Parse(text, source); return null; }
        catch (ReleaseChannelListException ex)
        {
            // recovery: the refusal's message is the answer, naming the file and the line
            return ex.Message;
        }
    }

    /// <summary>The text of <c>lifecycles/default.yaml</c> for <paramref name="list"/>: every channel with its <c>kind</c>, and its <c>may_read</c> when it names any.</summary>
    public static string Write(ReleaseChannelList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var text = new StringBuilder();
        text.Append(SchemaKey).Append(": ").Append(Format).Append('\n');
        text.Append(NameKey).Append(": ").Append(list.Lifecycle).Append('\n');
        text.Append(ChannelsKey).Append(":\n");
        foreach (var channel in list.Channels)
        {
            text.Append("  ").Append(channel.Name).Append(":\n");
            text.Append("    ").Append(KindKey).Append(": ").Append(channel.Kind).Append('\n');
            if (channel.MayRead.Count > 0) text.Append("    ").Append(MayReadKey).Append(": [").Append(string.Join(", ", channel.MayRead)).Append("]\n");
        }
        return text.ToString();
    }

    /// <summary>The path of the lifecycle file under <paramref name="folder"/>.</summary>
    public static string PathIn(string folder) => Path.Combine(folder, Folder, ReleaseChannelList.DefaultLifecycle + ".yaml");

    /// <summary>
    /// The lifecycle in <paramref name="folder"/>'s <c>lifecycles/default.yaml</c>, or <see cref="ReleaseChannelList.Default"/> when the folder has none.
    /// Throws <see cref="ReleaseChannelListException"/> naming the file when the folder holds the retired <c>channels.yaml</c>, or another file under
    /// <c>lifecycles/</c>: an install has one lifecycle.
    /// </summary>
    public static ReleaseChannelList Read(string folder)
    {
        RefuseOthers(folder);
        var path = PathIn(folder);
        if (!File.Exists(path)) return ReleaseChannelList.Default;
        string text;
        try { text = File.ReadAllText(path); }
        catch (IOException ex) { throw new ReleaseChannelListException($"{path} could not be read: {ex.Message}", ex); }
        return Parse(text, path);
    }

    /// <summary>Throws, naming the file, when <paramref name="folder"/> holds the retired channels list or a lifecycle other than <c>default</c>.</summary>
    internal static void RefuseOthers(string folder)
    {
        var retired = Path.Combine(folder, RetiredFileName);
        if (File.Exists(retired)) throw new ReleaseChannelListException(RetiredFileProblem(retired));
        var lifecycles = Path.Combine(folder, Folder);
        if (!Directory.Exists(lifecycles)) return;
        var own = PathIn(folder);
        // a file being written beside its target (*.tmp-*) and a hidden file are not a lifecycle
        foreach (var other in Directory.EnumerateFiles(lifecycles)
            .Where(f => Path.GetFileName(f) is var n && (n.EndsWith(".yaml", StringComparison.Ordinal) || n.EndsWith(".yml", StringComparison.Ordinal)) && !n.StartsWith('.') && !n.Contains(".tmp-", StringComparison.Ordinal))
            .Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(own), StringComparison.Ordinal)).Order(StringComparer.Ordinal))
            throw new ReleaseChannelListException($"{other} is not read: an install has one lifecycle, {FileName}. Move its channels into that file and delete this one.");
    }
}

/// <summary>
/// A server's lifecycle as it is now: <c>lifecycles/default.yaml</c> of its configuration folder, read again when the file changes, and
/// <see cref="ReleaseChannelList.Default"/> while the folder has none. A file that does not read, and the retired <c>channels.yaml</c> in the folder,
/// make <see cref="Current"/> throw, naming the file, so no rule runs on channels the server could not read.
/// </summary>
public sealed class LifecycleSource
{
    private readonly string? _folder;
    private readonly Lock _lock = new();
    private (DateTime Written, long Length, ReleaseChannelList List)? _held;

    /// <summary>The lifecycle in <paramref name="folder"/>'s <c>lifecycles/default.yaml</c>.</summary>
    public LifecycleSource(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        _folder = folder;
    }

    private LifecycleSource(ReleaseChannelList fixedList) => _held = (DateTime.MinValue, -1, fixedList);

    /// <summary>A source that always answers <paramref name="list"/>: for a program that reads no folder, and for tests.</summary>
    public static LifecycleSource Fixed(ReleaseChannelList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new LifecycleSource(list);
    }

    /// <summary>The source of a server that holds no lifecycle: <see cref="ReleaseChannelList.Default"/>.</summary>
    public static LifecycleSource Default { get; } = Fixed(ReleaseChannelList.Default);

    /// <summary>The lifecycle now.</summary>
    public ReleaseChannelList Current
    {
        get
        {
            if (_folder is null) return _held!.Value.List;
            LifecycleFile.RefuseOthers(_folder);
            var info = new FileInfo(LifecycleFile.PathIn(_folder));
            lock (_lock)
            {
                if (!info.Exists) return ReleaseChannelList.Default;
                if (_held is { } held && held.Written == info.LastWriteTimeUtc && held.Length == info.Length) return held.List;
                var list = LifecycleFile.Read(_folder);
                _held = (info.LastWriteTimeUtc, info.Length, list);
                return list;
            }
        }
    }
}
