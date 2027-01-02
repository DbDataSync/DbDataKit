using DbDataKit.Lineage;

namespace DbDataKit.Releases;

/// <summary>How a change raises a release's version: the patch, the minor or the major number. A larger value is a larger effect.</summary>
public enum VersionEffect
{
    Patch = 1,
    Minor = 2,
    Major = 3,
}

/// <summary>
/// One definition of a release as its projects build it: its node of the dependency graph, the type of each member it offers by name when it is a model with members (a semantic model's
/// <c>orders.total</c>: <c>number</c>; null for a kind whose node already shows what it offers), and the hash of its content, which changes with any edit of the definition.
/// </summary>
public sealed record ReleaseDefinition(PackageNode Node, string ContentHash, IReadOnlyDictionary<string, string>? Members = null);

/// <summary>What a release holds, built from its projects at one commit: its definitions and the offers of its release file.</summary>
public sealed record ReleaseContents(IReadOnlyList<ReleaseDefinition> Definitions, IReadOnlyList<ReleaseOffer> Offers);

/// <summary>A release that was cut: its version and what it held.</summary>
public sealed record CutRelease(ReleaseVersion Version, ReleaseContents Contents);

/// <summary>What a line of the list of changes says changed (<see cref="ReleaseChange.What"/>).</summary>
public static class ReleaseChangeKinds
{
    public const string DefinitionAdded = "definition-added";
    public const string DefinitionRemoved = "definition-removed";
    public const string TableAdded = "table-added";
    public const string TableRemoved = "table-removed";
    public const string ColumnAdded = "column-added";
    public const string ColumnRemoved = "column-removed";
    public const string ColumnRetyped = "column-retyped";
    public const string KeyChanged = "key-changed";
    public const string MemberAdded = "member-added";
    public const string MemberRemoved = "member-removed";
    public const string MemberRetyped = "member-retyped";
    public const string ReadsChanged = "reads-changed";
    public const string WritesChanged = "writes-changed";
    public const string ReportsChanged = "reports-changed";
    public const string OfferAdded = "offer-added";
    public const string OfferRemoved = "offer-removed";
    public const string OfferColumnAdded = "offer-column-added";
    public const string OfferColumnRemoved = "offer-column-removed";
    public const string OfferChanged = "offer-changed";

    /// <summary>The definition's content changed and its node did not, so the nodes cannot tell what the change does to a reader.</summary>
    public const string CannotJudge = "cannot-judge";
}

/// <summary>
/// One line of a release's list of changes: what changed (<see cref="ReleaseChangeKinds"/>), where (the project, the kind and the name of the definition or the offer, the table, or the definition an offer now gives, and the column or member), the types
/// before and after a retype, its effect on the version and why.
/// </summary>
public sealed record ReleaseChange(string What, string Project, string Kind, string Name, string? Table, string? Column, VersionEffect Effect, string Why, string? TypeBefore = null, string? TypeAfter = null)
{
    /// <summary>Whether the person should look at the change: the nodes cannot judge it.</summary>
    public bool CannotJudge => What == ReleaseChangeKinds.CannotJudge;

    /// <summary>The line in words: "column 'discount' removed from 'sales.orders' of the build-model 'orders' of 'models': major, because removing a column can break what reads it".</summary>
    public string Text
    {
        get
        {
            var of = $"the {Kind} '{Name}' of '{Project}'";
            var table = Table is null ? "" : $"'{ReleaseChanges.ShortTable(Table)}' of ";
            var what = What switch
            {
                ReleaseChangeKinds.DefinitionAdded => $"{of} added",
                ReleaseChangeKinds.DefinitionRemoved => $"{of} removed",
                ReleaseChangeKinds.TableAdded => $"table {table}{of} added",
                ReleaseChangeKinds.TableRemoved => $"table {table}{of} removed",
                ReleaseChangeKinds.ColumnAdded => $"column '{Column}' added to {table}{of}",
                ReleaseChangeKinds.ColumnRemoved => $"column '{Column}' removed from {table}{of}",
                ReleaseChangeKinds.ColumnRetyped => $"column '{Column}' of {table}{of} changed from {TypeBefore} to {TypeAfter}",
                ReleaseChangeKinds.KeyChanged => $"the key of {table}{of} changed",
                ReleaseChangeKinds.MemberAdded => $"member '{Column}' added to {of}",
                ReleaseChangeKinds.MemberRemoved => $"member '{Column}' removed from {of}",
                ReleaseChangeKinds.MemberRetyped => $"member '{Column}' of {of} changed from {TypeBefore} to {TypeAfter}",
                ReleaseChangeKinds.ReadsChanged => $"what {of} reads changed",
                ReleaseChangeKinds.WritesChanged => $"the entity models {of} writes changed",
                ReleaseChangeKinds.ReportsChanged => $"what the runs of {of} report changed",
                ReleaseChangeKinds.OfferAdded => $"offer '{Name}' ({Kind} of '{Project}') added",
                ReleaseChangeKinds.OfferRemoved => $"offer '{Name}' ({Kind} of '{Project}') removed",
                ReleaseChangeKinds.OfferColumnAdded => $"column '{Column}' added to the offer '{Name}'",
                ReleaseChangeKinds.OfferColumnRemoved => $"column '{Column}' removed from the offer '{Name}'",
                ReleaseChangeKinds.OfferChanged => $"offer '{Name}' now gives the {Kind} '{Table}' of '{Project}'",
                ReleaseChangeKinds.CannotJudge => $"{of} changed",
                _ => $"{What}: {of}",
            };
            return $"{what}: {Effect.ToString().ToLowerInvariant()}, because {Why}";
        }
    }
}

/// <summary>The list of changes of a release against the last one cut, and the version it suggests: the last version raised by the largest effect, or <c>1.0.0</c> for a first release.</summary>
public sealed record ReleaseChangeList(ReleaseVersion? Last, IReadOnlyList<ReleaseChange> Changes, ReleaseVersion Suggested)
{
    /// <summary>The version a first release suggests.</summary>
    public static readonly ReleaseVersion First = new(1, 0, 0);

    /// <summary>The largest effect of a change; null when nothing changed or there is no last release.</summary>
    public VersionEffect? Largest => Changes.Count == 0 ? null : Changes.Max(c => c.Effect);
}

/// <summary>
/// The list of changes of a release (requirement R4): the definitions of its projects as built now, compared with the definitions of the last cut release, and the version that suggests. Removing a column or a
/// member, changing its type, or removing a definition, a table it writes or an offer raises the major number; adding one raises the minor number; any other change of content raises the patch number, and a change
/// the nodes cannot judge (the content changed and the node did not, such as an edited script or app code) raises the patch number and is marked for the person to look at. A change of type that
/// <see cref="TypeChanges.Compatible"/> lists keeps readers working and raises the minor number.
/// Design: DbDataWorkspace/README.md#the-list-of-changes-and-the-suggested-version
/// </summary>
public static class ReleaseChanges
{
    private const string Removes = "removing it can break what reads it";
    private const string Adds = "adding it breaks nothing that reads the release";
    private const string Retypes = "a reader of the old type may not read the new one";
    private const string KeepsReaders = "the new type keeps every reader working";
    private const string Other = "the change adds and removes nothing a reader uses";
    private const string Look = "the definition changed and its node did not, so the nodes cannot tell what the change does to a reader: look at it";

    /// <summary>The list of changes of <paramref name="now"/> against <paramref name="last"/>, and the suggested version; with no last release, no change and <c>1.0.0</c>.</summary>
    public static ReleaseChangeList Compare(ReleaseContents now, CutRelease? last)
    {
        ArgumentNullException.ThrowIfNull(now);
        if (last is null) return new ReleaseChangeList(null, [], ReleaseChangeList.First);
        var changes = new List<ReleaseChange>();
        var before = ByKey(last.Contents.Definitions);
        var after = ByKey(now.Definitions);
        foreach (var (key, old) in before)
            if (!after.TryGetValue(key, out var current)) changes.Add(Change(ReleaseChangeKinds.DefinitionRemoved, key, VersionEffect.Major, Removes));
            else Definition(key, old, current, changes);
        foreach (var key in after.Keys.Where(k => !before.ContainsKey(k)))
            changes.Add(Change(ReleaseChangeKinds.DefinitionAdded, key, VersionEffect.Minor, Adds));
        Offers(last.Contents.Offers, now.Offers, changes);

        var ordered = changes.OrderBy(c => c.Project, StringComparer.Ordinal).ThenBy(c => c.Kind, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal)
            .ThenBy(c => c.Table ?? "", StringComparer.Ordinal).ThenBy(c => c.Column ?? "", StringComparer.Ordinal).ThenBy(c => c.What, StringComparer.Ordinal).ToList();
        return new ReleaseChangeList(last.Version, ordered, Raise(last.Version, ordered.Count == 0 ? VersionEffect.Patch : ordered.Max(c => c.Effect)));
    }

    /// <summary>
    /// <paramref name="version"/> raised by <paramref name="effect"/>: the next major number with the others at 0, the next minor number with the patch at 0, or the next patch number. A release with no change still
    /// suggests the next patch number, since a version is cut once.
    /// </summary>
    public static ReleaseVersion Raise(ReleaseVersion version, VersionEffect effect) => effect switch
    {
        VersionEffect.Major => new ReleaseVersion(version.Major + 1, 0, 0),
        VersionEffect.Minor => new ReleaseVersion(version.Major, version.Minor + 1, 0),
        _ => version with { Patch = version.Patch + 1 },
    };

    /// <summary>The schema and table of a package-lineage table id (<c>staging.orders</c> of <c>postgres://@warehouse/staging.orders</c>).</summary>
    public static string ShortTable(string table) => CompatibilityCheck.ShortName(table);

    private static Dictionary<PackageNodeKey, ReleaseDefinition> ByKey(IReadOnlyList<ReleaseDefinition> definitions)
    {
        var result = new Dictionary<PackageNodeKey, ReleaseDefinition>();
        foreach (var definition in definitions)
            if (!result.TryAdd(definition.Node.Key, definition))
                throw new ArgumentException($"The {definition.Node.Key.Kind} '{definition.Node.Key.Name}' of '{definition.Node.Key.Project}' is listed twice.", nameof(definitions));
        return result;
    }

    private static ReleaseChange Change(string what, PackageNodeKey key, VersionEffect effect, string why, string? table = null, string? column = null, string? before = null, string? after = null) =>
        new(what, key.Project, key.Kind, key.Name, table, column, effect, why, before, after);

    // the changes of one definition that is in both releases; a change of content the node does not show is "cannot judge"
    private static void Definition(PackageNodeKey key, ReleaseDefinition before, ReleaseDefinition after, List<ReleaseChange> changes)
    {
        var count = changes.Count;
        var oldWrites = before.Node.Writes.ToDictionary(w => w.Table, StringComparer.Ordinal);
        var newWrites = after.Node.Writes.ToDictionary(w => w.Table, StringComparer.Ordinal);
        foreach (var (table, old) in oldWrites)
        {
            if (!newWrites.TryGetValue(table, out var current)) { changes.Add(Change(ReleaseChangeKinds.TableRemoved, key, VersionEffect.Major, Removes, table)); continue; }
            Typed(key, table, old.Columns.ToDictionary(c => c.Name, c => c.Type, StringComparer.OrdinalIgnoreCase), current.Columns.ToDictionary(c => c.Name, c => c.Type, StringComparer.OrdinalIgnoreCase),
                ReleaseChangeKinds.ColumnAdded, ReleaseChangeKinds.ColumnRemoved, ReleaseChangeKinds.ColumnRetyped, changes);
            if (!old.Key.SequenceEqual(current.Key, StringComparer.OrdinalIgnoreCase)) changes.Add(Change(ReleaseChangeKinds.KeyChanged, key, VersionEffect.Patch, Other, table));
        }
        foreach (var table in newWrites.Keys.Where(t => !oldWrites.ContainsKey(t)))
            changes.Add(Change(ReleaseChangeKinds.TableAdded, key, VersionEffect.Minor, Adds, table));
        if (before.Members is not null || after.Members is not null)
            Typed(key, null, before.Members ?? new Dictionary<string, string>(), after.Members ?? new Dictionary<string, string>(),
                ReleaseChangeKinds.MemberAdded, ReleaseChangeKinds.MemberRemoved, ReleaseChangeKinds.MemberRetyped, changes);
        if (Reads(before.Node) != Reads(after.Node)) changes.Add(Change(ReleaseChangeKinds.ReadsChanged, key, VersionEffect.Patch, Other));
        if (EntityWrites(before.Node) != EntityWrites(after.Node)) changes.Add(Change(ReleaseChangeKinds.WritesChanged, key, VersionEffect.Patch, Other));
        if (before.Node.Reports != after.Node.Reports) changes.Add(Change(ReleaseChangeKinds.ReportsChanged, key, VersionEffect.Patch, Other));
        if (changes.Count == count && !string.Equals(before.ContentHash, after.ContentHash, StringComparison.Ordinal))
            changes.Add(Change(ReleaseChangeKinds.CannotJudge, key, VersionEffect.Patch, Look));
    }

    // columns of a written table, or members of a model: removed, retyped and added
    private static void Typed(PackageNodeKey key, string? table, IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after, string added, string removed, string retyped, List<ReleaseChange> changes)
    {
        foreach (var (name, type) in before)
            if (!after.TryGetValue(name, out var now)) changes.Add(Change(removed, key, VersionEffect.Major, Removes, table, name, type));
            else if (!TypeChanges.Same(type, now))
                changes.Add(TypeChanges.KeepsReaders(type, now)
                    ? Change(retyped, key, VersionEffect.Minor, KeepsReaders, table, name, type, now)
                    : Change(retyped, key, VersionEffect.Major, Retypes, table, name, type, now));
        foreach (var (name, type) in after)
            if (!before.ContainsKey(name)) changes.Add(Change(added, key, VersionEffect.Minor, Adds, table, name, null, type));
    }

    // what a node reads, written out so that two descriptions compare by value: each table with its columns and each model with its members, sorted
    private static string Reads(PackageNode node) =>
        string.Join("\n", node.Reads.Select(r => $"{r.Table} {string.Join(",", r.Columns.Select(c => c.ToLowerInvariant()).Order(StringComparer.Ordinal))}")
            .Concat(node.EntityModelReads.Select(r => $"{r.Model} {string.Join(",", r.Attributes.Select(a => a.ToLowerInvariant()).Order(StringComparer.Ordinal))}"))
            .Order(StringComparer.Ordinal));

    private static string EntityWrites(PackageNode node) => string.Join("\n", node.EntityModelWrites.Select(w => w.Model).Order(StringComparer.Ordinal));

    private static void Offers(IReadOnlyList<ReleaseOffer> before, IReadOnlyList<ReleaseOffer> after, List<ReleaseChange> changes)
    {
        var now = after.ToDictionary(o => o.Name, StringComparer.Ordinal);
        foreach (var old in before)
        {
            if (!now.TryGetValue(old.Name, out var current))
            {
                changes.Add(new ReleaseChange(ReleaseChangeKinds.OfferRemoved, old.Project, old.Kind, old.Name, null, null, VersionEffect.Major, Removes));
                continue;
            }
            foreach (var column in old.Columns.Where(c => !current.Columns.Contains(c, StringComparer.OrdinalIgnoreCase)))
                changes.Add(new ReleaseChange(ReleaseChangeKinds.OfferColumnRemoved, current.Project, current.Kind, current.Name, null, column, VersionEffect.Major, Removes));
            foreach (var column in current.Columns.Where(c => !old.Columns.Contains(c, StringComparer.OrdinalIgnoreCase)))
                changes.Add(new ReleaseChange(ReleaseChangeKinds.OfferColumnAdded, current.Project, current.Kind, current.Name, null, column, VersionEffect.Minor, Adds));
            if (old.Kind != current.Kind || old.Project != current.Project || old.Model != current.Model)
                changes.Add(new ReleaseChange(ReleaseChangeKinds.OfferChanged, current.Project, current.Kind, current.Name, current.Model, null, VersionEffect.Patch, Other));
        }
        foreach (var offer in after.Where(o => !before.Any(b => b.Name == o.Name)))
            changes.Add(new ReleaseChange(ReleaseChangeKinds.OfferAdded, offer.Project, offer.Kind, offer.Name, null, null, VersionEffect.Minor, Adds));
    }
}
