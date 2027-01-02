using System.Text.RegularExpressions;
using DbDataKit.Config.Yaml;
using DbDataKit.Lineage;

namespace DbDataKit.Releases;

/// <summary>A release file that is missing or does not read: the message names the file, and the line when there is one.</summary>
public sealed class ReleaseFileException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A service group a deployment must name, by its kind (<see cref="ReleaseKinds.Targets"/>).</summary>
public sealed record ReleaseTarget(string Name, string Kind);

/// <summary>A value a deployment must fill, by its kind (<see cref="ReleaseKinds.Parameters"/>): today only a connection.</summary>
public sealed record ReleaseParameter(string Name, string Kind);

/// <summary>A column or member a need reads, with its data type as the cut found it.</summary>
public sealed record ReleaseNeedRead(string Name, string Type);

/// <summary>
/// A definition or table the release reads and does not contain, written by the cut: its kind, the cut release that offers it and the offer's name when the cut knows
/// them, the columns or members the release reads of it, and the readers of the release that may read any of its members (<c>&lt;project&gt;/&lt;kind&gt;:&lt;name&gt;</c>, such as a
/// dashboard with semantic SQL or an app with code), which a change to any member may break.
/// </summary>
public sealed record ReleaseNeed(string Name, string Kind, ReleaseReference? From, string? Offer, IReadOnlyList<ReleaseNeedRead> Reads, IReadOnlyList<string>? AnyMember = null)
{
    /// <summary>The readers that may read any member; empty when every reader names the members it reads.</summary>
    public IReadOnlyList<string> AnyMemberReaders => AnyMember ?? [];
}

/// <summary>A definition the release lets other releases use, written by hand: its kind, the included project that holds it, its name there and the columns it offers.</summary>
public sealed record ReleaseOffer(string Name, string Kind, string Project, string Model, IReadOnlyList<string> Columns);

/// <summary>
/// A release file of a workspace (format <c>release/1</c>), listed under <c>releases:</c> of the workspace file.
/// <code>
/// schema: release/1
/// name: sales
/// version: 2.3.0                  # written by the cut
/// includes: [models, masterdata]
/// targets:
///   jobs: {kind: runner}
/// parameters:
///   warehouse: {kind: connection}
/// needs:                          # written by the cut
///   customers: {kind: build-model, from: reference-data@2.2.0, offer: customers, reads: {id: BIGINT, name: VARCHAR}}
///   finance: {kind: semantic-model, reads: {revenue: number}, any_member: ["reports/page:board"]}
/// offers:
///   orders: {kind: build-model, project: models, model: sales.orders, columns: [id, customer_id, total]}
/// </code>
/// The reader is strict: an unknown key, a repeated key or entry, a name that is not valid, a project in <c>includes</c> that the workspace file does not list, an
/// offer of a project the release does not include, and a kind outside <see cref="ReleaseKinds"/> fail, naming the file and the line.
/// Design: DbDataWorkspace/README.md#releases
/// </summary>
public sealed partial record ReleaseFile(
    string Name,
    ReleaseVersion? Version,
    IReadOnlyList<string> Includes,
    IReadOnlyList<ReleaseTarget> Targets,
    IReadOnlyList<ReleaseParameter> Parameters,
    IReadOnlyList<ReleaseNeed> Needs,
    IReadOnlyList<ReleaseOffer> Offers)
{
    /// <summary>The format the file names on its <c>schema:</c> line.</summary>
    public const string Format = "release/1";

    private static readonly string[] TopKeys = ["schema", "name", "version", "includes", "targets", "parameters", "needs", "offers"];

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,31}$")]
    private static partial Regex WorkspaceNamePattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")]
    private static partial Regex EntryNamePattern();

    /// <summary>Whether <paramref name="name"/> can name a release: lower-case letters, digits and <c>-</c>, starting with a letter or a digit, at most 40.</summary>
    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    /// <summary>Whether <paramref name="name"/> can name a workspace: lower-case letters, digits, <c>-</c> and <c>_</c>, starting with a letter or a digit, at most 32.</summary>
    public static bool IsValidWorkspaceName(string name) => WorkspaceNamePattern().IsMatch(name);

    /// <summary>Whether <paramref name="name"/> can name a target, a parameter, a need or an offer: lower-case letters, digits, <c>-</c> and <c>_</c>, starting with a letter or a digit, at most 64.</summary>
    public static bool IsValidEntryName(string name) => EntryNamePattern().IsMatch(name);

    /// <summary>Reads the release file at <paramref name="path"/>; <paramref name="shownAs"/> is how the messages name it (its path in the repository).</summary>
    public static ReleaseFile Read(string path, string shownAs, IReadOnlyCollection<string> workspaceProjects)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ReleaseFileException($"{shownAs} could not be read: {ex.Message}", ex); }
        return Parse(text, shownAs, workspaceProjects);
    }

    /// <summary>
    /// Reads the text of a release file named <paramref name="file"/> in its messages. <paramref name="workspaceProjects"/> are the names of the projects the workspace
    /// file lists; <c>includes</c> names only those.
    /// </summary>
    public static ReleaseFile Parse(string text, string file, IReadOnlyCollection<string> workspaceProjects) =>
        new Reader(file, workspaceProjects).Read(text);

    private sealed class Reader(string file, IReadOnlyCollection<string> workspaceProjects)
    {
        public ReleaseFile Read(string text)
        {
            var diagnostics = new List<ConfigDiagnostic>();
            var root = StrictYamlReader.Read(text, file, diagnostics);
            if (diagnostics.Count > 0) throw new ReleaseFileException(string.Join(" ", diagnostics.Select(d => $"{file}:{d.Line}: {d.Message}")));
            if (root is not YamlMapping top) throw new ReleaseFileException($"{file} is not a mapping that starts with 'schema: {Format}'.");
            foreach (var entry in top.Entries)
                if (!TopKeys.Contains(entry.Key.Value)) throw Problem(entry.Key, $"'{entry.Key.Value}' is not a key of {Format} (it has {string.Join(", ", TopKeys)}).");
            if (top.Get("schema") is not YamlScalar schema) throw new ReleaseFileException($"{file} has no 'schema: {Format}' line.");
            if (schema.Value != Format) throw Problem(schema, $"the file says 'schema: {schema.Value}'; this reader reads '{Format}'.");

            if (top.Get("name") is not YamlScalar { Value.Length: > 0 } name) throw Problem(top, "the release has no name ('name:').");
            if (!IsValidName(name.Value)) throw Problem(name, $"'{name.Value}' is not a release name: lower-case letters, digits and '-', starting with a letter or digit, at most 40.");

            ReleaseVersion? version = null;
            if (Scalar(top.Get("version"), "version") is { } versionNode)
                version = ReleaseVersion.TryParse(versionNode.Value) ?? throw Problem(versionNode, $"'{versionNode.Value}' is not a release version: three numbers with dots between them, such as 2.3.0.");

            var includes = Includes(top.GetEntry("includes"));
            var targets = Section(top, "targets", ["kind"], (entry, fields) => new ReleaseTarget(entry.Key.Value, Kind(fields, entry, "target", ReleaseKinds.Targets)));
            var parameters = Section(top, "parameters", ["kind"], (entry, fields) => new ReleaseParameter(entry.Key.Value, Kind(fields, entry, "parameter", ReleaseKinds.Parameters)));
            var needs = Section(top, "needs", ["kind", "from", "offer", "reads", "any_member"], Need);
            var offers = Section(top, "offers", ["kind", "project", "model", "columns"], (entry, fields) => Offer(entry, fields, includes));
            return new ReleaseFile(name.Value, version, includes, targets, parameters, needs, offers);
        }

        private List<string> Includes(YamlEntry? entry)
        {
            if (entry is null) throw new ReleaseFileException($"{file} has no 'includes:': list the projects of the workspace the release includes.");
            var names = NameList(entry.Value, "includes", "a list of the names of the workspace's projects the release includes");
            if (names.Count == 0) throw Problem(entry.Key, "'includes' lists no project; a release includes at least one project of the workspace.");
            foreach (var project in names)
                if (!workspaceProjects.Contains(project.Value))
                    throw Problem(project, $"'{project.Value}' is not a project of the workspace file; it lists {(workspaceProjects.Count == 0 ? "none" : string.Join(", ", workspaceProjects.Order(StringComparer.Ordinal)))}.");
            return [.. names.Select(n => n.Value)];
        }

        private ReleaseNeed Need(YamlEntry entry, YamlMapping fields)
        {
            var kind = Kind(fields, entry, "need", ReleaseKinds.Nodes);
            ReleaseReference? from = null;
            if (Scalar(fields.Get("from"), "from") is { } fromNode)
                from = ReleaseReference.TryParse(fromNode.Value) ?? throw Problem(fromNode, $"'{fromNode.Value}' does not name a cut release: write release@version, or workspace/release@version for a release of another workspace.");
            var offer = Scalar(fields.Get("offer"), "offer");
            if (offer is not null && from is null) throw Problem(offer, $"the need '{entry.Key.Value}' names an offer but no release it comes from ('from:').");
            if (offer is not null && !IsValidEntryName(offer.Value)) throw Problem(offer, $"'{offer.Value}' is not the name of an offer.");
            var anyMember = fields.GetEntry("any_member") is { } listed ? NameList(listed.Value, "any_member", "a list of the readers that may read any member, as <project>/<kind>:<name>") : [];
            foreach (var reader in anyMember)
                if (!IsReader(reader.Value)) throw Problem(reader, $"'{reader.Value}' under 'any_member' of the need '{entry.Key.Value}' is not a reader of the release: write <project>/<kind>:<name>, such as reports/page:board.");
            var reads = new List<ReleaseNeedRead>();
            switch (fields.Get("reads"))
            {
                case null when anyMember.Count > 0:
                    break;
                case null:
                    throw Problem(fields, $"the need '{entry.Key.Value}' has no 'reads:', the columns or members the release reads with their types.");
                case YamlMapping columns:
                    foreach (var column in columns.Entries)
                    {
                        if (column.Key.Value.Length == 0) throw Problem(column.Key, "a column read has no name.");
                        if (column.Value is not YamlScalar { Value.Length: > 0 } type) throw Problem(column.Value, $"the column '{column.Key.Value}' read by the need '{entry.Key.Value}' has no type.");
                        reads.Add(new ReleaseNeedRead(column.Key.Value, type.Value));
                    }
                    break;
                case var other:
                    throw Problem(other, $"'reads' of the need '{entry.Key.Value}' is a mapping of each column or member read to its type, such as {{id: BIGINT}}.");
            }
            if (reads.Count == 0 && anyMember.Count == 0) throw Problem(fields, $"the need '{entry.Key.Value}' reads nothing; a need lists the columns or members it reads, or the readers that may read any ('any_member').");
            return new ReleaseNeed(entry.Key.Value, kind, from, offer?.Value, reads, [.. anyMember.Select(r => r.Value)]);
        }

        // a reader as a package names a node: <project>/<kind>:<name>
        private static bool IsReader(string text) => LineageIdentity.TryPackageReference(text, out _, out _, out _);

        private ReleaseOffer Offer(YamlEntry entry, YamlMapping fields, IReadOnlyList<string> includes)
        {
            var kind = Kind(fields, entry, "offer", ReleaseKinds.Nodes);
            if (Scalar(fields.Get("project"), "project") is not { Value.Length: > 0 } project) throw Problem(fields, $"the offer '{entry.Key.Value}' has no project ('project:'), the included project that holds it.");
            if (!includes.Contains(project.Value)) throw Problem(project, $"the offer '{entry.Key.Value}' is in the project '{project.Value}', which the release does not include.");
            if (Scalar(fields.Get("model"), "model") is not { Value.Length: > 0 } model) throw Problem(fields, $"the offer '{entry.Key.Value}' has no model ('model:'), the definition's name in its project.");
            var columns = fields.GetEntry("columns") is { } listed ? NameList(listed.Value, "columns", "a list of the column names the offer gives") : [];
            return new ReleaseOffer(entry.Key.Value, kind, project.Value, model.Value, [.. columns.Select(c => c.Value)]);
        }

        private List<T> Section<T>(YamlMapping top, string key, string[] fieldKeys, Func<YamlEntry, YamlMapping, T> read)
        {
            var result = new List<T>();
            switch (top.Get(key))
            {
                case null:
                case YamlScalar { Value: "" or "null" or "~", Quoted: false }:
                    return result;
                case YamlMapping section:
                    foreach (var entry in section.Entries)
                    {
                        if (!IsValidEntryName(entry.Key.Value))
                            throw Problem(entry.Key, $"'{entry.Key.Value}' is not a name under '{key}': lower-case letters, digits, '-' and '_', starting with a letter or digit, at most 64.");
                        if (entry.Value is not YamlMapping fields) throw Problem(entry.Value, $"'{entry.Key.Value}' under '{key}' is a mapping with {string.Join(", ", fieldKeys)}.");
                        foreach (var field in fields.Entries)
                            if (!fieldKeys.Contains(field.Key.Value)) throw Problem(field.Key, $"'{field.Key.Value}' is not a key of an entry under '{key}' (it has {string.Join(", ", fieldKeys)}).");
                        result.Add(read(entry, fields));
                    }
                    return result;
                case var other:
                    throw Problem(other, $"'{key}' is a mapping of each name to its {string.Join(", ", fieldKeys)}.");
            }
        }

        private string Kind(YamlMapping fields, YamlEntry entry, string what, IReadOnlyList<string> kinds)
        {
            if (Scalar(fields.Get("kind"), "kind") is not { Value.Length: > 0 } kind) throw Problem(fields, $"the {what} '{entry.Key.Value}' has no kind ('kind:'): one of {string.Join(", ", kinds)}.");
            if (!kinds.Contains(kind.Value)) throw Problem(kind, $"'{kind.Value}' is not a kind of {what}: one of {string.Join(", ", kinds)}.");
            return kind.Value;
        }

        private YamlScalar? Scalar(YamlNode? node, string key) => node switch
        {
            null => null,
            YamlScalar { Value: "" or "null" or "~", Quoted: false } => null,
            YamlScalar scalar => scalar,
            _ => throw Problem(node, $"'{key}' is a single value."),
        };

        private List<YamlScalar> NameList(YamlNode node, string key, string shape)
        {
            if (node is YamlScalar { Value: "" or "null" or "~", Quoted: false }) return [];
            if (node is not YamlSequence items) throw Problem(node, $"'{key}' is {shape}.");
            var names = new List<YamlScalar>();
            foreach (var item in items.Items)
            {
                if (item is not YamlScalar { Value.Length: > 0 } name) throw Problem(item, $"each entry of '{key}' is a name.");
                if (names.Any(n => n.Value == name.Value)) throw Problem(name, $"'{name.Value}' is listed twice under '{key}'.");
                names.Add(name);
            }
            return names;
        }

        private ReleaseFileException Problem(YamlNode at, string message) => new($"{file}:{at.Line}: {message}");
    }
}
