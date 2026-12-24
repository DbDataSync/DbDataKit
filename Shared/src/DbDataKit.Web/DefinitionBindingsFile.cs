using System.Globalization;
using System.Text;
using System.Text.Json;
using DbDataKit.Config.Git;
using DbDataKit.Config.Yaml;
using DbDataKit.State;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The bindings of a server's definitions as a file of its configuration folder in the central repository (<c>bindings.yaml</c>, format <c>definition-bindings/1</c>): by kind,
/// definition and channel, each slot's connection and what an administrator allowed for the channel. The server reads it from its own copy, so its bindings hold
/// while the console is down, and each change is written whole and recorded in the copy in the person's name, for the console to take.
/// Example:
/// <code>
/// schema: definition-bindings/1
/// integration:
///   crm-to-dw:
///     test:
///       slots:
///         source: crm-prod
///         target: dw-test
///       production_confirmed:
///         source:
///           by: ana
///           at: "2026-12-18T10:00:00.0000000+00:00"
///           note: reads only
///       run_without_sandbox:
///         "4":
///           by: ana
///           at: "2026-12-18T10:05:00.0000000+00:00"
/// </code>
/// Design: docs/channel-bindings.md#the-file-bindingsyaml-of-a-servers-configuration-folder
/// </summary>
public sealed class DefinitionBindingsFile : IDefinitionBindings
{
    /// <summary>The format the file names on its <c>schema:</c> line.</summary>
    public const string Format = "definition-bindings/1";

    /// <summary>The file's usual name in a server's part.</summary>
    public const string DefaultFileName = "bindings.yaml";

    private const string SlotsKey = "slots";
    private const string RevisionKey = "revision";
    private const string BoundByKey = "bound_by";
    private const string BoundAtKey = "bound_at";
    private const string ConfirmedKey = "production_confirmed";
    private const string UnsandboxedKey = "run_without_sandbox";
    private static readonly string[] EntryKeys = [SlotsKey, RevisionKey, BoundByKey, BoundAtKey, ConfirmedKey, UnsandboxedKey];

    private readonly LocalConfigCopy _copy;
    private readonly Lock _lock = new();
    private (DateTime Stamp, long Length, IReadOnlyList<ChannelBindings> Entries)? _cached;

    /// <param name="copy">The server's copy, whose folder holds the file.</param>
    /// <param name="fileName">The file's path in the copy; it must be one of the copy's roots.</param>
    public DefinitionBindingsFile(LocalConfigCopy copy, string fileName = DefaultFileName)
    {
        ArgumentNullException.ThrowIfNull(copy);
        if (!copy.Manages(fileName)) throw new ArgumentException($"'{fileName}' is not a file of the copy's roots ({string.Join(", ", copy.Roots)}).", nameof(fileName));
        _copy = copy;
        FileName = fileName;
    }

    /// <summary>The file's path in the copy.</summary>
    public string FileName { get; }

    /// <summary>The file on disk.</summary>
    public string FilePath => Path.Combine(_copy.Folder, FileName);

    public IReadOnlyList<ChannelBindings> Read()
    {
        lock (_lock)
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists) return [];
            if (_cached is { } cached && cached.Stamp == info.LastWriteTimeUtc && cached.Length == info.Length) return cached.Entries;
            string text;
            try { text = File.ReadAllText(FilePath); }
            catch (IOException ex) { throw new InvalidDataException($"{FilePath} could not be read: {ex.Message}", ex); }
            var (entries, problem) = Parse(text, FilePath);
            if (problem is not null) throw new InvalidDataException(problem);
            _cached = (info.LastWriteTimeUtc, info.Length, entries);
            return entries;
        }
    }

    public ChannelBindings Change(string kind, string name, string channel, Func<ChannelBindings, ChannelBindings> change, BindingChange why)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(why);
        lock (_lock)
        {
            var all = Read().ToList();
            var at = all.FindIndex(e => e.Kind == kind && e.Name == name && e.Channel == channel);
            var current = at >= 0 ? all[at] : ChannelBindings.Empty(kind, name, channel);
            var next = change(current);
            if (ReferenceEquals(next, current)) return current;
            if (at >= 0) all.RemoveAt(at);
            if (!next.IsEmpty) all.Add(next);
            var text = Write(all);
            if (Parse(text, FilePath).Problem is { } problem) throw new InvalidDataException(problem);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temporary, text);
            File.Move(temporary, FilePath, overwrite: true);
            _cached = null;
            _copy.CommitChanges([FilePath], why.Message, AuthorOf(why));
            return next;
        }
    }

    /// <summary>The name and address a change is recorded under in the copy.</summary>
    public static GitAuthor AuthorOf(BindingChange why)
    {
        ArgumentNullException.ThrowIfNull(why);
        var (name, email) = why.Local ? ManagementIdentity.LocalAuthor(why.Display ?? why.ActorId) : ManagementIdentity.ActorAuthor(why.ActorId, why.Display ?? why.ActorId, why.Via);
        return new GitAuthor(name, email);
    }

    /// <summary>Why <paramref name="text"/> is not a file of <see cref="Format"/>, naming <paramref name="source"/> and the line; null when it is.</summary>
    public static string? Check(string text, string source) => Parse(text, source).Problem;

    /// <summary>The bindings <paramref name="text"/> holds, and why it does not read (naming <paramref name="source"/> and the line), or null.</summary>
    public static (IReadOnlyList<ChannelBindings> Entries, string? Problem) Parse(string text, string source)
    {
        var entries = new List<ChannelBindings>();
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, source, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error) return (entries, $"{source}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        if (root is null) return (entries, $"{source} is empty: it starts with `{GroupConfigFile.SchemaKey}: {Format}`.");
        if (root is not YamlMapping mapping) return (entries, $"{source}: the file is a mapping of kinds, starting with `{GroupConfigFile.SchemaKey}: {Format}`.");
        if (mapping.GetEntry(GroupConfigFile.SchemaKey) is not { Value: YamlScalar schema } || schema.Value != Format)
            return (entries, $"{source}: the file starts with `{GroupConfigFile.SchemaKey}: {Format}`" + (mapping.GetEntry(GroupConfigFile.SchemaKey) is { } named ? $", and line {named.Key.Line} names '{(named.Value as YamlScalar)?.Value}'." : "."));
        try
        {
            foreach (var kindEntry in mapping.Entries.Where(e => e.Key.Value != GroupConfigFile.SchemaKey))
                foreach (var nameEntry in Map(kindEntry, source).Entries)
                    foreach (var channelEntry in Map(nameEntry, source).Entries)
                        entries.Add(Entry(kindEntry.Key.Value, nameEntry.Key.Value, channelEntry, source));
        }
        catch (InvalidDataException ex) { return ([], ex.Message); }

        return (entries, null);
    }

    private static ChannelBindings Entry(string kind, string name, YamlEntry channelEntry, string source)
    {
        var channel = channelEntry.Key.Value;
        var map = Map(channelEntry, source);
        if (map.Entries.FirstOrDefault(e => !EntryKeys.Contains(e.Key.Value)) is { } unknown)
            throw new InvalidDataException($"{source}: line {unknown.Key.Line} names '{unknown.Key.Value}', which a channel's bindings do not have. They have {string.Join(", ", EntryKeys)}.");
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        if (map.GetEntry(SlotsKey) is { } slotsEntry)
            foreach (var slot in Map(slotsEntry, source).Entries)
                slots[slot.Key.Value] = slot.Value is YamlScalar { Value.Length: > 0 } to
                    ? to.Value
                    : throw new InvalidDataException($"{source}: the slot '{slot.Key.Value}' (line {slot.Key.Line}) names the connection it is bound to.");
        var revision = 0;
        if (map.GetEntry(RevisionKey) is { } rev && (rev.Value is not YamlScalar r || !int.TryParse(r.Value, NumberStyles.None, CultureInfo.InvariantCulture, out revision)))
            throw new InvalidDataException($"{source}: '{RevisionKey}' (line {rev.Key.Line}) is a whole number.");
        var boundBy = Text(map, BoundByKey, source) ?? "";
        var boundAt = Time(map, BoundAtKey, source) ?? DateTimeOffset.MinValue;
        var confirmed = Grants(map, ConfirmedKey, source);
        if (confirmed.Keys.FirstOrDefault(s => !slots.ContainsKey(s)) is { } stray)
            throw new InvalidDataException($"{source}: '{ConfirmedKey}' of {kind} '{name}' in '{channel}' names the slot '{stray}', which is not bound there.");
        var unsandboxed = Grants(map, UnsandboxedKey, source);
        return new ChannelBindings(kind, name, channel, slots, revision, boundBy, boundAt, confirmed, unsandboxed);
    }

    private static Dictionary<string, BindingGrant> Grants(YamlMapping map, string key, string source)
    {
        var grants = new Dictionary<string, BindingGrant>(StringComparer.Ordinal);
        if (map.GetEntry(key) is not { } entry) return grants;
        foreach (var grant in Map(entry, source).Entries)
        {
            var fields = Map(grant, source);
            if (fields.Entries.FirstOrDefault(e => e.Key.Value is not ("by" or "at" or "note")) is { } unknown)
                throw new InvalidDataException($"{source}: line {unknown.Key.Line} names '{unknown.Key.Value}'; what was allowed has by, at and note.");
            grants[grant.Key.Value] = new BindingGrant(
                Text(fields, "by", source) ?? throw new InvalidDataException($"{source}: '{key}' '{grant.Key.Value}' (line {grant.Key.Line}) names who allowed it (by)."),
                Time(fields, "at", source) ?? throw new InvalidDataException($"{source}: '{key}' '{grant.Key.Value}' (line {grant.Key.Line}) says when it was allowed (at)."),
                Text(fields, "note", source));
        }

        return grants;
    }

    private static YamlMapping Map(YamlEntry entry, string source) =>
        entry.Value as YamlMapping ?? throw new InvalidDataException($"{source}: '{entry.Key.Value}' (line {entry.Key.Line}) is a mapping.");

    private static string? Text(YamlMapping map, string key, string source) =>
        map.GetEntry(key) is not { } entry ? null
        : entry.Value is YamlScalar { Quoted: false, Value: "null" } ? null
        : entry.Value is YamlScalar scalar ? scalar.Value
        : throw new InvalidDataException($"{source}: '{key}' (line {entry.Key.Line}) is text.");

    private static DateTimeOffset? Time(YamlMapping map, string key, string source) =>
        Text(map, key, source) is not { } text ? null
        : DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at
        : throw new InvalidDataException($"{source}: '{key}' (line {map.GetEntry(key)!.Key.Line}) is a time, like \"2026-12-18T10:00:00Z\".");

    /// <summary>The file's text for <paramref name="entries"/>: by kind, definition and channel in order, every text quoted.</summary>
    public static string Write(IEnumerable<ChannelBindings> entries)
    {
        var text = new StringBuilder($"{GroupConfigFile.SchemaKey}: {Format}\n");
        foreach (var kind in entries.GroupBy(e => e.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append(Q(kind.Key)).Append(":\n");
            foreach (var name in kind.GroupBy(e => e.Name).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                text.Append("  ").Append(Q(name.Key)).Append(":\n");
                foreach (var e in name.OrderBy(e => e.Channel, StringComparer.Ordinal))
                {
                    text.Append("    ").Append(Q(e.Channel)).Append(":\n");
                    if (e.Revision != 0) text.Append("      ").Append(RevisionKey).Append(": ").Append(e.Revision.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    if (e.BoundBy.Length > 0) text.Append("      ").Append(BoundByKey).Append(": ").Append(Q(e.BoundBy)).Append('\n');
                    if (e.BoundAt != DateTimeOffset.MinValue) text.Append("      ").Append(BoundAtKey).Append(": ").Append(Q(e.BoundAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))).Append('\n');
                    if (e.Slots.Count > 0)
                    {
                        text.Append("      ").Append(SlotsKey).Append(":\n");
                        foreach (var (slot, to) in e.Slots.OrderBy(s => s.Key, StringComparer.Ordinal)) text.Append("        ").Append(Q(slot)).Append(": ").Append(Q(to)).Append('\n');
                    }

                    WriteGrants(text, ConfirmedKey, e.ProductionConfirmed);
                    WriteGrants(text, UnsandboxedKey, e.RunWithoutSandbox);
                }
            }
        }

        return text.ToString();
    }

    private static void WriteGrants(StringBuilder text, string key, IReadOnlyDictionary<string, BindingGrant> grants)
    {
        if (grants.Count == 0) return;
        text.Append("      ").Append(key).Append(":\n");
        foreach (var (what, grant) in grants.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append("        ").Append(Q(what)).Append(":\n");
            text.Append("          by: ").Append(Q(grant.By)).Append('\n');
            text.Append("          at: ").Append(Q(grant.At.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))).Append('\n');
            if (grant.Note is { } note) text.Append("          note: ").Append(Q(note)).Append('\n');
        }
    }

    // a JSON string is a double-quoted YAML scalar
    private static string Q(string value) => JsonSerializer.Serialize(value);
}
