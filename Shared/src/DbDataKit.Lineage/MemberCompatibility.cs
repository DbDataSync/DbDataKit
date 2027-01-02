using System.Text.Json.Nodes;
using DbDataKit.State;

namespace DbDataKit.Lineage;

/// <summary>What kind of saved item a person keeps on a Gateway.</summary>
public static class SavedItemTypes
{
    public const string Dashboard = "dashboard";
    public const string Report = "report";
    public const string Query = "query";
}

/// <summary>A dashboard, report or query a person saved for themselves: its type (<see cref="SavedItemTypes"/>), its name and who owns it.</summary>
public sealed record SavedItem(string Type, string Name, string Owner);

/// <summary>One member of a model a saved item uses. <see cref="Member"/> is empty when the item may use any member, such as a widget of semantic SQL.</summary>
public sealed record SavedUse(string Member, SavedItem Item);

/// <summary>The saved items that use one member a change removes or retypes, counted together: <see cref="Items"/> lists each once.</summary>
public sealed record SavedReaders(string ModelKind, string Model, string Member, string Change, string? TypeBefore, string? TypeAfter, IReadOnlyList<SavedItem> Items)
{
    /// <summary>The most items <see cref="Text"/> names; the rest are counted.</summary>
    public const int Named = 20;

    public int Count(string type) => Items.Count(i => i.Type == type);

    /// <summary>
    /// "'revenue' is used by 40 saved user dashboards and 3 saved queries, and the change removes it from the semantic model 'finance': dashboard 'sales' (ana@example.com), ..."; without the owners
    /// when <paramref name="owners"/> is false.
    /// </summary>
    public string Text(bool owners)
    {
        var counts = new List<string>();
        var dashboards = Count(SavedItemTypes.Dashboard);
        var reports = Count(SavedItemTypes.Report);
        var queries = Count(SavedItemTypes.Query);
        if (dashboards > 0) counts.Add($"{dashboards} saved user {(dashboards == 1 ? "dashboard" : "dashboards")}");
        if (reports > 0) counts.Add($"{reports} saved user {(reports == 1 ? "report" : "reports")}");
        if (queries > 0) counts.Add($"{queries} saved {(queries == 1 ? "query" : "queries")}");
        var used = counts.Count > 1 ? $"{string.Join(", ", counts.Take(counts.Count - 1))} and {counts[^1]}" : string.Join("", counts);
        var what = Change == ColumnChanges.Removed ? $"removes it from the {MemberCompatibility.ModelWords(ModelKind)} '{Model}'" : $"retypes it from {TypeBefore} to {TypeAfter} in the {MemberCompatibility.ModelWords(ModelKind)} '{Model}'";
        var names = string.Join(", ", Items.Take(Named).Select(i => $"{i.Type} '{i.Name}'{(owners ? $" ({i.Owner})" : "")}"));
        var more = Items.Count > Named ? $" and {Items.Count - Named} more" : "";
        return $"'{Member}' is used by {used}, and the change {what}: {names}{more}";
    }
}

/// <summary>
/// The compatibility check of a change to a model a Gateway serves (a semantic model or an entity model): which members it removes or retypes, which published definitions use one (a finding each, as for a
/// column), and which dashboards, reports and queries people saved for themselves use one, counted per member.
/// Design: docs/lineage.md#models-a-gateway-serves
/// </summary>
public static class MemberCompatibility
{
    /// <summary>The kind of a model in words.</summary>
    public static string ModelWords(string kind) => kind == DefinitionKindNames.EntityModel ? "entity model" : "semantic model";

    /// <summary>The members the move removes or retypes: those of <paramref name="before"/> (name to type) that <paramref name="after"/> lacks or gives another type.</summary>
    public static IReadOnlyList<(string Member, string Change, string TypeBefore, string? TypeAfter)> Changes(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var changes = new List<(string, string, string, string?)>();
        foreach (var (member, type) in before.OrderBy(m => m.Key, StringComparer.Ordinal))
            if (!after.TryGetValue(member, out var now)) changes.Add((member, ColumnChanges.Removed, type, null));
            else if (!string.Equals(Normal(type), Normal(now), StringComparison.Ordinal)) changes.Add((member, ColumnChanges.Retyped, type, now));
        return changes;
    }

    /// <summary>A finding for each changed member a published node of <paramref name="readers"/> uses; a read that lists no members may use any.</summary>
    public static IReadOnlyList<CompatibilityFinding> Published(string modelKind, string model, IReadOnlyList<(string Member, string Change, string TypeBefore, string? TypeAfter)> changes, IEnumerable<(string Id, PackageNode Node)> readers)
    {
        var reference = GatewayNodes.DefinitionReference(modelKind, model);
        var findings = new List<CompatibilityFinding>();
        foreach (var (id, node) in readers)
            foreach (var read in node.EntityModelReads.Where(r => string.Equals(r.Model, reference, StringComparison.OrdinalIgnoreCase)))
                foreach (var c in changes)
                {
                    var whole = read.Attributes.Count == 0;
                    if (whole || read.Attributes.Contains(c.Member, StringComparer.OrdinalIgnoreCase))
                        findings.Add(new CompatibilityFinding(id, node.Key.Project, node.Key.Kind, node.Key.Name, reference, c.Member, c.Change, c.TypeBefore, c.TypeAfter, whole));
                }
        return [.. findings.DistinctBy(f => (f.Reader, f.Column)).OrderBy(f => f.Reader, StringComparer.Ordinal).ThenBy(f => f.Column, StringComparer.Ordinal)];
    }

    /// <summary>The saved items that use each changed member, an item once per member; a member nobody saved uses is left out.</summary>
    public static IReadOnlyList<SavedReaders> Saved(string modelKind, string model, IReadOnlyList<(string Member, string Change, string TypeBefore, string? TypeAfter)> changes, IReadOnlyList<SavedUse> uses)
    {
        ArgumentNullException.ThrowIfNull(uses);
        var readers = new List<SavedReaders>();
        foreach (var c in changes)
        {
            var items = uses.Where(u => u.Member.Length == 0 || string.Equals(u.Member, c.Member, StringComparison.OrdinalIgnoreCase)).Select(u => u.Item).Distinct()
                .OrderBy(i => i.Type, StringComparer.Ordinal).ThenBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Owner, StringComparer.Ordinal).ToList();
            if (items.Count > 0) readers.Add(new SavedReaders(modelKind, model, c.Member, c.Change, c.TypeBefore, c.TypeAfter, items));
        }
        return readers;
    }

    /// <summary>The warning of the move, or null when it breaks nobody.</summary>
    public static string? Warning(string move, IReadOnlyList<CompatibilityFinding> findings, IReadOnlyList<SavedReaders> saved, bool owners)
    {
        var parts = new List<string>();
        if (findings.Count > 0) parts.Add($"{move} would break what other definitions read: {string.Join("; ", findings.Select(f => f.Text))}.");
        else if (saved.Count > 0) parts.Add($"{move} would break what people saved.");
        parts.AddRange(saved.Select(s => s.Text(owners) + "."));
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    /// <summary>The <c>saved_readers</c> list of a held move's answer: <c>[{"model_kind", "model", "member", "change", "dashboards", "reports", "queries", "items": [{"type", "name", "owner"}], "text"}]</c>.</summary>
    public static JsonArray Write(IReadOnlyList<SavedReaders> saved, bool owners) =>
        new([.. saved.Select(s => (JsonNode)new JsonObject
        {
            ["model_kind"] = s.ModelKind, ["model"] = s.Model, ["member"] = s.Member, ["change"] = s.Change,
            ["dashboards"] = s.Count(SavedItemTypes.Dashboard), ["reports"] = s.Count(SavedItemTypes.Report), ["queries"] = s.Count(SavedItemTypes.Query),
            ["items"] = new JsonArray([.. s.Items.Select(i => (JsonNode)new JsonObject { ["type"] = i.Type, ["name"] = i.Name, ["owner"] = owners ? i.Owner : null })]),
            ["text"] = s.Text(owners),
        })]);

    private static string Normal(string type) => string.Concat(type.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
}
