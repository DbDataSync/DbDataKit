using DbDataKit.Lineage;

namespace DbDataKit.Releases;

/// <summary>A member of a model a release reads, with its type where the build knew it (null when it did not).</summary>
public sealed record DerivedMemberRead(string Name, string? Type);

/// <summary>
/// A model the release reads and does not contain: its kind (<c>semantic-model</c>, <c>entity-model</c>) and name, the project a reader named it in (null when the readers name it by kind and name alone, as what
/// a Gateway serves does), the members its readers use, the readers that may read any member (<c>&lt;project&gt;/&lt;kind&gt;:&lt;name&gt;</c>: a page with semantic SQL, an app with code) and every reader.
/// </summary>
public sealed record ModelNeed(string Kind, string Name, string? Project, IReadOnlyList<DerivedMemberRead> Members, IReadOnlyList<string> AnyMemberReaders, IReadOnlyList<string> Readers);

/// <summary>A table the release reads and does not build, by its package-lineage id: the columns its readers read, the readers that list no columns and so may read any, and every reader.</summary>
public sealed record TableNeed(string Table, IReadOnlyList<string> Columns, IReadOnlyList<string> AnyColumnReaders, IReadOnlyList<string> Readers);

/// <summary>What a release needs from outside it, derived at the cut.</summary>
public sealed record DerivedNeeds(IReadOnlyList<ModelNeed> Models, IReadOnlyList<TableNeed> Tables);

/// <summary>
/// The needs a release derives at the cut, from the nodes of its definitions. Each model the release reads by reference and does not contain is one need, with the union of the members every reader of it uses;
/// a reader that lists no members may read any, and is named in the need beside the members the others use. Each table the release reads and no definition of it writes is one need, with the union of the
/// columns read, in the same way. What people saved for themselves is in no release and adds nothing.
/// Design: DbDataWorkspace/README.md#the-needs-a-release-derives
/// </summary>
public static class ReleaseNeeds
{
    public static DerivedNeeds Derive(IReadOnlyList<PackageNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var contained = nodes.Select(n => n.Key).ToList();
        var written = nodes.SelectMany(n => n.Writes.Select(w => w.Table)).ToHashSet(StringComparer.Ordinal);

        var models = new Dictionary<(string Kind, string Name, string Project), Union>();
        var tables = new SortedDictionary<string, Union>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            var reader = node.Key.Reference;
            foreach (var read in node.EntityModelReads)
            {
                if (Model(read.Model) is not { } model) continue;
                if (contained.Any(k => k.Kind == model.Kind && string.Equals(k.Name, model.Name, StringComparison.OrdinalIgnoreCase) && (model.Project is null || k.Project == model.Project))) continue;
                var key = (model.Kind, model.Name, model.Project ?? "");
                if (!models.TryGetValue(key, out var union)) models[key] = union = new Union();
                union.Add(reader, read.Attributes, read.Types);
            }
            foreach (var read in node.Reads.Where(r => !written.Contains(r.Table)))
            {
                if (!tables.TryGetValue(read.Table, out var union)) tables[read.Table] = union = new Union();
                union.Add(reader, read.Columns, null);
            }
        }
        return new DerivedNeeds(
            [.. models.OrderBy(m => m.Key.Kind, StringComparer.Ordinal).ThenBy(m => m.Key.Name, StringComparer.Ordinal).ThenBy(m => m.Key.Project, StringComparer.Ordinal).Select(m => new ModelNeed(m.Key.Kind, m.Key.Name, m.Key.Project.Length == 0 ? null : m.Key.Project,
                [.. m.Value.Names.Select(n => new DerivedMemberRead(n, m.Value.Types.GetValueOrDefault(n)))], [.. m.Value.Any], [.. m.Value.Readers]))],
            [.. tables.Select(t => new TableNeed(t.Key, [.. t.Value.Names], [.. t.Value.Any], [.. t.Value.Readers]))]);
    }

    // a reference to a model: kind:name as a Gateway's definitions are named, or project/kind:name as a package names a node of a project
    private static (string Kind, string Name, string? Project)? Model(string reference)
    {
        if (GatewayNodes.TryDefinitionReference(reference, out var kind, out var name)) return (kind, name, null);
        if (LineageIdentity.TryPackageReference(reference, out var project, out kind, out name)) return (kind, name, project);
        return null;
    }

    // the members or columns every reader of one model or table uses, the readers that may use any, and the type of each member where a reader's build knew it
    private sealed class Union
    {
        public SortedSet<string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);
        public SortedSet<string> Any { get; } = new(StringComparer.Ordinal);
        public SortedSet<string> Readers { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Types { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string reader, IReadOnlyList<string> names, IReadOnlyDictionary<string, string>? types)
        {
            Readers.Add(reader);
            if (names.Count == 0) Any.Add(reader);
            Names.UnionWith(names);
            foreach (var (member, type) in types ?? new Dictionary<string, string>()) Types.TryAdd(member, type);
        }
    }
}
