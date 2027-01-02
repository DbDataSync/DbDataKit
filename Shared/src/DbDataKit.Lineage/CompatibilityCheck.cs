using System.Text.Json.Nodes;

namespace DbDataKit.Lineage;

/// <summary>The two ways a change can break a node that reads a column: the column is gone, or its type is another.</summary>
public static class ColumnChanges
{
    public const string Removed = "removed";
    public const string Retyped = "retyped";
}

/// <summary>
/// One column a change removes or retypes while another node reads it: the reader (its id, and the project, kind and name of its key), the table and the column, how the column changes, and its type before and after
/// (after is null for a removed column). <see cref="WholeTable"/> says the reader lists no columns of the table, so the column cannot be ruled out.
/// </summary>
public sealed record CompatibilityFinding(string Reader, string Project, string Kind, string Name, string Table, string Column, string Change, string? TypeBefore, string? TypeAfter, bool WholeTable = false)
{
    /// <summary>The finding in words: "the build-model 'fct_orders' of 'sales-dw' (dbdatakit://...) reads 'amount' of 'staging.orders', which the change removes".</summary>
    public string Text => GatewayNodes.TryDefinitionReference(Table, out var modelKind, out var model)
        ? $"the {Kind} '{Name}' of '{Project}' ({Reader}) {(WholeTable ? "may use any member of" : $"uses '{Column}' of")} the {MemberCompatibility.ModelWords(modelKind)} '{model}'{(WholeTable ? $", and the change {(Change == ColumnChanges.Removed ? "removes" : "retypes")} '{Column}'" : $", which the change {(Change == ColumnChanges.Removed ? "removes" : $"retypes from {TypeBefore} to {TypeAfter}")}")}"
        : $"the {Kind} '{Name}' of '{Project}' ({Reader}) reads {(WholeTable ? "the whole table" : $"'{Column}' of")} '{CompatibilityCheck.ShortName(Table)}'{(WholeTable ? $", and the change {(Change == ColumnChanges.Removed ? "removes" : "retypes")} its column '{Column}'" : $", which the change {(Change == ColumnChanges.Removed ? "removes" : $"retypes from {TypeBefore} to {TypeAfter}")}")}";
}

/// <summary>
/// The compatibility check of the dependency graph: which nodes a change of one definition breaks. It takes the nodes of the definition as they serve now (<c>before</c>) and as they would serve after the move (<c>after</c>),
/// and the nodes that may read their tables (of every kind: Build models, replication mappings, entity models, semantic models, apps, pages; the check reads only their <c>reads</c>), and returns a finding for each column a
/// <c>before</c> node writes that no <c>after</c> node writes with the same type while a reader reads it. A reader that reads the table with no columns listed is a finding for each such column, since the column cannot be ruled out.
/// An entity model's reader names attributes as <c>&lt;entity&gt;.&lt;attribute&gt;</c>, which are the columns of the entity's table. Nodes are matched by id only: two nodes meet where they name one resolved table id.
/// Design: docs/lineage.md#the-compatibility-check
/// </summary>
public static class CompatibilityCheck
{
    private const string EntityModelKind = DbDataKit.State.DefinitionKindNames.EntityModel;

    /// <summary>The findings, ordered by reader, table and column; none when the change breaks no reader.</summary>
    public static IReadOnlyList<CompatibilityFinding> Check(IReadOnlyList<DependencyNode> before, IReadOnlyList<DependencyNode> after, IEnumerable<DependencyNode> readers)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(readers);
        var written = Columns(after);
        // each column a node of the definition writes now, and how the move changes it
        var changed = new Dictionary<string, List<(string Column, string Change, string Before, string? After)>>(StringComparer.Ordinal);
        foreach (var (table, columns) in Columns(before))
            foreach (var (column, type) in columns)
            {
                var now = written.GetValueOrDefault(table);
                string? next = now is not null && now.TryGetValue(column, out var t) ? t : null;
                if (next is not null && string.Equals(Normal(next), Normal(type), StringComparison.Ordinal)) continue;
                if (!changed.TryGetValue(table, out var list)) changed[table] = list = [];
                list.Add((column, next is null ? ColumnChanges.Removed : ColumnChanges.Retyped, type, next));
            }
        if (changed.Count == 0) return [];

        // an entity model's attributes are the columns of its entity tables: <entity>.<attribute>
        var members = new Dictionary<string, List<(string Attribute, string Table, string Column, string Change, string Before, string? After)>>(StringComparer.Ordinal);
        foreach (var node in before.Where(n => n.Node.Key.Kind == EntityModelKind))
            foreach (var write in node.Node.Writes)
                foreach (var c in changed.GetValueOrDefault(write.Table) ?? [])
                {
                    if (!members.TryGetValue(node.Id, out var list)) members[node.Id] = list = [];
                    list.Add(($"{Entity(write.Table)}.{c.Column}", write.Table, c.Column, c.Change, c.Before, c.After));
                }

        var own = before.Concat(after).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var findings = new List<CompatibilityFinding>();
        foreach (var reader in readers.Where(r => !own.Contains(r.Id)).DistinctBy(r => r.Id))
        {
            var key = reader.Node.Key;
            foreach (var read in reader.Node.Reads)
                foreach (var c in changed.GetValueOrDefault(read.Table) ?? [])
                {
                    var whole = read.Columns.Count == 0;
                    if (whole || read.Columns.Contains(c.Column, StringComparer.OrdinalIgnoreCase))
                        findings.Add(new CompatibilityFinding(reader.Id, key.Project, key.Kind, key.Name, read.Table, c.Column, c.Change, c.Before, c.After, whole));
                }
            foreach (var read in reader.Node.EntityModelReads)
                foreach (var m in members.GetValueOrDefault(read.Model) ?? [])
                {
                    var whole = read.Attributes.Count == 0;
                    if (whole || read.Attributes.Contains(m.Attribute, StringComparer.OrdinalIgnoreCase))
                        findings.Add(new CompatibilityFinding(reader.Id, key.Project, key.Kind, key.Name, m.Table, m.Column, m.Change, m.Before, m.After, whole));
                }
        }
        return [.. findings.DistinctBy(f => (f.Reader, f.Table, f.Column)).OrderBy(f => f.Reader, StringComparer.Ordinal).ThenBy(f => f.Table, StringComparer.Ordinal).ThenBy(f => f.Column, StringComparer.Ordinal)];
    }

    /// <summary>The warning for <paramref name="findings"/>: what is held, each reader and column, and how to go on; null when there are none.</summary>
    public static string? Warning(string move, IReadOnlyList<CompatibilityFinding> findings, IReadOnlyList<string>? notChecked = null)
    {
        notChecked ??= [];
        if (findings.Count == 0 && notChecked.Count == 0) return null;
        var parts = new List<string>();
        if (findings.Count > 0) parts.Add($"{move} would break what other definitions read: {string.Join("; ", findings.Select(f => f.Text))}.");
        parts.AddRange(notChecked.Select(n => n.EndsWith('.') ? n : n + "."));
        return string.Join(" ", parts);
    }

    /// <summary>A table's name without its engine and server: the part after the last <c>/</c> of its id (<c>staging.orders</c> of <c>postgres://dw.example/dw.staging.orders</c> keeps <c>dw.staging.orders</c>).</summary>
    public static string ShortName(string table) => table[(table.LastIndexOf('/') + 1)..];

    // an entity table's entity: the last part of its name (sales.territory is territory)
    private static string Entity(string table)
    {
        var name = ShortName(table);
        return name[(name.LastIndexOf('.') + 1)..];
    }

    // a type compared without case and spaces: "numeric(18, 2)" and "NUMERIC(18,2)" are one type
    private static string Normal(string type) => string.Concat(type.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    private static Dictionary<string, Dictionary<string, string>> Columns(IEnumerable<DependencyNode> nodes)
    {
        var tables = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var write in nodes.SelectMany(n => n.Node.Writes))
        {
            if (!tables.TryGetValue(write.Table, out var columns)) tables[write.Table] = columns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in write.Columns) columns.TryAdd(column.Name, column.Type);
        }
        return tables;
    }
}

/// <summary>
/// The findings of <see cref="CompatibilityCheck"/> on the wire, the <c>findings</c> list of a held move's answer:
/// <c>[{"reader", "project", "kind", "name", "table", "column", "change", "type_before", "type_after", "whole_table", "text"}]</c>. Reading is strict: another shape is a <see cref="LineageGraphException"/> saying where.
/// </summary>
public static class CompatibilityJson
{
    public static JsonArray Write(IEnumerable<CompatibilityFinding> findings) =>
        new([.. findings.Select(f => (JsonNode)new JsonObject
        {
            ["reader"] = f.Reader, ["project"] = f.Project, ["kind"] = f.Kind, ["name"] = f.Name, ["table"] = f.Table, ["column"] = f.Column, ["change"] = f.Change,
            ["type_before"] = f.TypeBefore, ["type_after"] = f.TypeAfter, ["whole_table"] = f.WholeTable, ["text"] = f.Text,
        })]);

    public static IReadOnlyList<CompatibilityFinding> Read(JsonNode? list)
    {
        if (list is null) return [];
        if (list is not JsonArray items) throw new LineageGraphException("`findings` is not a list.");
        return [.. items.Select((item, i) =>
        {
            var where = $"findings[{i}]";
            if (item is not JsonObject f) throw new LineageGraphException($"{where} is not an object.");
            string Text(string key) => f[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : throw new LineageGraphException($"{where} has no `{key}`.");
            string? Optional(string key) => f[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            var change = Text("change");
            if (change is not (ColumnChanges.Removed or ColumnChanges.Retyped)) throw new LineageGraphException($"{where}.change is `{change}`, which is not one of: {ColumnChanges.Removed}, {ColumnChanges.Retyped}.");
            return new CompatibilityFinding(Text("reader"), Text("project"), Text("kind"), Text("name"), Text("table"), Text("column"), change, Optional("type_before"), Optional("type_after"),
                f["whole_table"] is JsonValue w && w.TryGetValue<bool>(out var whole) && whole);
        })];
    }
}
