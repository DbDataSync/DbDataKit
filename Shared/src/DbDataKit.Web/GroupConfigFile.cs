using System.Text.Json;
using DbDataKit.Config.Git;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Web.Trust;

/// <summary>What a setting of a <see cref="GroupConfigFile"/> holds.</summary>
public enum GroupConfigKind
{
    /// <summary><c>true</c> or <c>false</c>; false when the line is absent.</summary>
    Flag,

    /// <summary>A list of text entries; null when the line is absent, so "no list" and "an empty list" stay apart.</summary>
    List,
}

/// <summary>A settings file of a group that does not read: names the file and the line.</summary>
public sealed class GroupConfigException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>
/// The settings of a server's group that a person chooses, kept in one YAML file of the server's local copy of its part of the console's configuration
/// (<see cref="LocalConfigCopy"/>): the Runner's <c>runner.yaml</c>. The console's configuration repository is their source; the server reads them from its
/// copy, so it applies them while the console is down, and every instance of a group reads the same file, which the console sends to each.
/// <para>
/// A change the server makes itself (its settings screen, its command line) is written into the file, keeping its comments, and recorded in the copy with
/// the person who made it (<see cref="LocalConfigCopy.CommitChanges"/>), so the console takes it into the repository in that person's name. A file that is
/// absent holds every default. A file that does not read, a key the file's format does not have and a value of the wrong kind fail, naming the file and the
/// line; a file the console sends is checked the same way before the server takes it (<see cref="Check"/>).
/// </para>
/// Design: DbDataKit/README.md#the-servers-configuration
/// </summary>
public sealed class GroupConfigFile
{
    /// <summary>The line that names the file's format.</summary>
    public const string SchemaKey = "schema";

    private readonly LocalConfigCopy _copy;
    private readonly IReadOnlyDictionary<string, GroupConfigKind> _keys;
    private readonly Lock _lock = new();

    /// <param name="copy">The server's copy, whose folder holds the file.</param>
    /// <param name="fileName">The file's path in the copy (<c>runner.yaml</c>); it must be one of the copy's roots.</param>
    /// <param name="format">The format the file names on its <c>schema:</c> line (<c>runner/1</c>).</param>
    /// <param name="keys">Every setting the format has, with what it holds.</param>
    public GroupConfigFile(LocalConfigCopy copy, string fileName, string format, IReadOnlyDictionary<string, GroupConfigKind> keys)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(keys);
        if (!copy.Manages(fileName)) throw new ArgumentException($"'{fileName}' is not a file of the copy's roots ({string.Join(", ", copy.Roots)}).", nameof(fileName));
        _copy = copy;
        FileName = fileName;
        Format = format;
        _keys = keys;
    }

    /// <summary>The file's path in the copy.</summary>
    public string FileName { get; }

    /// <summary>The format the file names.</summary>
    public string Format { get; }

    /// <summary>The file on disk.</summary>
    public string FilePath => Path.Combine(_copy.Folder, FileName);

    /// <summary>The value of a flag: false when the file or the line is absent.</summary>
    public bool Flag(string key) => Read().TryGetValue(Known(key, GroupConfigKind.Flag), out var value) && (bool)value!;

    /// <summary>The value of a list: null when the file or the line is absent.</summary>
    public IReadOnlyList<string>? List(string key) => Read().TryGetValue(Known(key, GroupConfigKind.List), out var value) ? (IReadOnlyList<string>)value! : null;

    /// <summary>Every setting the file holds now, by key: a <see cref="bool"/> for a flag, a list of text for a list. Throws <see cref="GroupConfigException"/> when the file does not read.</summary>
    public IReadOnlyDictionary<string, object?> Read()
    {
        lock (_lock)
        {
            if (!File.Exists(FilePath)) return new Dictionary<string, object?>();
            string text;
            try { text = File.ReadAllText(FilePath); }
            catch (IOException ex) { throw new GroupConfigException($"{FilePath} could not be read: {ex.Message}", ex); }
            var (values, problem) = Parse(text, FilePath, Format, _keys);
            return problem is null ? values : throw new GroupConfigException(problem);
        }
    }

    /// <summary>Why <paramref name="text"/> is not a file of <paramref name="format"/> with <paramref name="keys"/>, naming <paramref name="source"/> and the line; null when it is.</summary>
    public static string? Check(string text, string source, string format, IReadOnlyDictionary<string, GroupConfigKind> keys) => Parse(text, source, format, keys).Problem;

    /// <summary>Sets a flag in the file and records the change in <paramref name="author"/>'s name; nothing is written when it holds that value already.</summary>
    public void SetFlag(string key, bool value, string message, GitAuthor author) =>
        Set(Known(key, GroupConfigKind.Flag), value, YamlValue.Raw(value ? "true" : "false"), message, author);

    /// <summary>Sets a list in the file (null removes the line), and records the change in <paramref name="author"/>'s name; nothing is written when it holds that list already.</summary>
    public void SetList(string key, IReadOnlyList<string>? value, string message, GitAuthor author) =>
        Set(Known(key, GroupConfigKind.List), value, value is null ? (YamlValue?)null : YamlValue.Raw("[" + string.Join(", ", value.Select(e => JsonSerializer.Serialize(e.Trim()))) + "]"), message, author);

    private void Set(string key, object? value, YamlValue? yaml, string message, GitAuthor author)
    {
        ArgumentNullException.ThrowIfNull(author);
        lock (_lock)
        {
            var current = Read();
            // an absent flag is false, so setting false where the line is absent changes nothing
            var held = current.GetValueOrDefault(key);
            if (value is bool flag ? (held as bool? ?? false) == flag : Same(held, value)) return;
            var text = File.Exists(FilePath) ? File.ReadAllText(FilePath) : $"{SchemaKey}: {Format}\n";
            // a list is written whole: the old value, a block or a flow list, goes first
            if (current.ContainsKey(key) && yaml is not null && value is not bool)
                text = YamlEditor.Remove(text, key, FilePath).Text ?? throw new GroupConfigException($"{FilePath}: '{key}' could not be replaced.");
            var edit = yaml is { } set ? YamlEditor.Set(text, key, set, FilePath) : YamlEditor.Remove(text, key, FilePath);
            if (edit.Text is not { } written)
                throw new GroupConfigException($"{FilePath}: '{key}' could not be written ({edit.Problem?.Message ?? "no reason given"}).");
            if (Parse(written, FilePath, Format, _keys).Problem is { } problem) throw new GroupConfigException(problem);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temporary, written);
            File.Move(temporary, FilePath, overwrite: true);
            _copy.CommitChanges([FilePath], message, author);
        }
    }

    private static bool Same(object? a, object? b) => (a, b) switch
    {
        (bool x, bool y) => x == y,
        (IReadOnlyList<string> x, IReadOnlyList<string> y) => x.Select(e => e.Trim()).SequenceEqual(y.Select(e => e.Trim()), StringComparer.Ordinal),
        (null, null) => true,
        _ => false,
    };

    private string Known(string key, GroupConfigKind kind) =>
        _keys.TryGetValue(key, out var held) && held == kind ? key : throw new ArgumentException($"'{key}' is not a {kind.ToString().ToLowerInvariant()} of {Format}.", nameof(key));

    /// <summary>The settings <paramref name="text"/> holds, by key, and why it does not read (naming <paramref name="source"/> and the line), or null.</summary>
    public static (IReadOnlyDictionary<string, object?> Values, string? Problem) Parse(string text, string source, string format, IReadOnlyDictionary<string, GroupConfigKind> keys)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, source, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error) return (values, $"{source}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        if (root is null) return (values, $"{source} is empty: it starts with `{SchemaKey}: {format}`.");
        if (root is not YamlMapping mapping) return (values, $"{source}: the file is a mapping of settings, starting with `{SchemaKey}: {format}`.");
        if (mapping.GetEntry(SchemaKey) is not { Value: YamlScalar schema } || schema.Value != format)
            return (values, $"{source}: the file starts with `{SchemaKey}: {format}`" + (mapping.GetEntry(SchemaKey) is { } named ? $", and line {named.Key.Line} names '{(named.Value as YamlScalar)?.Value}'." : "."));
        foreach (var entry in mapping.Entries)
        {
            if (entry.Key.Value == SchemaKey) continue;
            if (!keys.TryGetValue(entry.Key.Value, out var kind))
                return (values, $"{source}: line {entry.Key.Line} names '{entry.Key.Value}', which {format} does not have. Its settings are {string.Join(", ", keys.Keys.Order(StringComparer.Ordinal))}.");
            switch (kind)
            {
                case GroupConfigKind.Flag when entry.Value is YamlScalar { Quoted: false, Value: "true" or "false" } flag:
                    values[entry.Key.Value] = flag.Value == "true";
                    break;
                case GroupConfigKind.Flag:
                    return (values, $"{source}: '{entry.Key.Value}' (line {entry.Key.Line}) is true or false.");
                case GroupConfigKind.List when entry.Value is YamlSequence sequence:
                    var items = new List<string>();
                    foreach (var item in sequence.Items)
                    {
                        if (item is not YamlScalar { Value.Length: > 0 } scalar) return (values, $"{source}: '{entry.Key.Value}' (line {item.Line}) holds an entry that is not text.");
                        items.Add(scalar.Value);
                    }
                    values[entry.Key.Value] = items;
                    break;
                case GroupConfigKind.List:
                    return (values, $"{source}: '{entry.Key.Value}' (line {entry.Key.Line}) is a list, one entry per line like `- value`, or `[]` for none; remove the line for no list at all.");
            }
        }
        return (values, null);
    }
}
