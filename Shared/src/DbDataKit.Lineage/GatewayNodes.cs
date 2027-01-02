using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.State;

namespace DbDataKit.Lineage;

/// <summary>A table of a semantic catalog (<c>tables</c>): its name in the catalog, the catalog source it is read through (<c>x_source</c>), its physical name (<c>source</c>) and, for each catalog column, the physical column its expression names (null when it has no expression).</summary>
public sealed record CatalogTable(string Name, string SourceId, string Physical, IReadOnlyDictionary<string, string?> Columns);

/// <summary>A member of a semantic catalog that is bound to a column: <c>measure</c> or <c>attribute</c>, its name (<c>orders.net_revenue</c>, <c>customers.region</c>), the catalog table and column it reads, and the aggregation of a measure.</summary>
public sealed record CatalogMember(string Name, string Kind, string Table, string Column, string? Aggregation);

/// <summary>
/// A definition of the Gateway a node published to it reads: its kind (<c>semantic-model</c>, <c>entity-model</c>) and name, the members it uses (a semantic model's <c>orders.total</c>, a Store model's <c>territory.name</c>), or
/// null when the build cannot tell which, and the type of each member the build knows it for.
/// </summary>
public sealed record DefinitionRead(string Kind, string Name, IReadOnlyList<string>? Members, IReadOnlyDictionary<string, string>? Types = null);

/// <summary>
/// The nodes of the kinds a Workspace build publishes to a Gateway group (semantic models, apps, and pages, which are dashboards and reports): each is described as a node of the dependency graph in the <c>nodes</c> section of
/// <c>package-lineage/1</c> (<see cref="PackageNodeJson"/>), which the published version carries as <see cref="PackageLineage.Path"/>.
/// <para>A node published to a Gateway names what it reads of the same Gateway by the definition's kind and name (<see cref="DefinitionReference"/>), as the Gateway's registry names a dependency. A page, an app or a semantic model reads the definitions of its own channel, where a
/// semantic model's name is unique, so the Gateway names each such read exactly: by the node of that kind and name in the reader's channel.</para>
/// Design: docs/lineage.md#nodes-of-what-a-gateway-serves
/// </summary>
public static partial class GatewayNodes
{
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainName();

    /// <summary>How a node names a definition of the Gateway it is published to: <c>&lt;kind&gt;:&lt;name&gt;</c>, such as <c>semantic-model:sales</c>.</summary>
    public static string DefinitionReference(string kind, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return $"{kind}:{name}";
    }

    /// <summary>The kind and name of a <see cref="DefinitionReference"/>; false for a table id, a package reference (<c>&lt;project&gt;/&lt;kind&gt;:&lt;name&gt;</c>) or anything else.</summary>
    public static bool TryDefinitionReference(string id, out string kind, out string name)
    {
        kind = name = "";
        if (id.Contains("://", StringComparison.Ordinal) || id.Contains('/', StringComparison.Ordinal)) return false;
        var colon = id.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon == id.Length - 1) return false;
        (kind, name) = (id[..colon], id[(colon + 1)..]);
        return true;
    }

    /// <summary>The tables of a compiled catalog that name a source and a physical table, in the catalog's order.</summary>
    public static IReadOnlyList<CatalogTable> Tables(JsonObject catalog)
    {
        var tables = new List<CatalogTable>();
        foreach (var table in catalog["tables"] is JsonArray list ? list.OfType<JsonObject>() : [])
        {
            if (Text(table["name"]) is not { } name || Text(table["x_source"]) is not { } source || Text(table["source"]) is not { } physical) continue;
            var columns = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var column in table["columns"] is JsonArray cols ? cols.OfType<JsonObject>() : [])
                if (Text(column["name"]) is { } columnName)
                    columns[columnName] = Expression(column);
            tables.Add(new CatalogTable(name, source, physical, columns));
        }
        return tables;
    }

    /// <summary>The attributes (each binding of each) and the measures of a compiled catalog that read a column; a derived measure reads other measures and is not one of them.</summary>
    public static IReadOnlyList<CatalogMember> Members(JsonObject catalog)
    {
        var members = new List<CatalogMember>();
        if (catalog["dimensions"] is JsonObject dimensions)
            foreach (var (dimension, node) in dimensions)
                if (node?["attributes"] is JsonObject attributes)
                    foreach (var (attribute, a) in attributes)
                        if (a?["bindings"] is JsonObject bindings)
                            foreach (var (_, b) in bindings)
                                if (b is JsonObject binding && Text(binding["table"]) is { } table && Text(binding["column"]) is { } column)
                                    members.Add(new CatalogMember($"{dimension}.{attribute}", "attribute", table, column, null));
        if (catalog["measures"] is JsonObject measures)
            foreach (var (name, m) in measures)
                if (m is JsonObject measure && measure["of"] is JsonObject of && Text(of["table"]) is { } table && Text(of["column"]) is { } column)
                    members.Add(new CatalogMember(name, "measure", table, column, Text(measure["agg"])));
        return members;
    }

    /// <summary>
    /// The type of each measure and each attribute a compiled catalog declares, by the member's name (<c>orders.total</c>: <c>number</c>, <c>customers.region</c>: <c>string</c>), as the catalog's <c>type</c> gives it.
    /// </summary>
    public static IReadOnlyDictionary<string, string> MemberTypes(JsonObject catalog)
    {
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        if (catalog["dimensions"] is JsonObject dimensions)
            foreach (var (dimension, node) in dimensions)
                if (node?["attributes"] is JsonObject attributes)
                    foreach (var (attribute, a) in attributes)
                        if (Text(a?["type"]) is { } type) types[$"{dimension}.{attribute}"] = type;
        if (catalog["measures"] is JsonObject measures)
            foreach (var (name, m) in measures)
                if (Text(m?["type"]) is { } type) types[name] = type;
        return types;
    }

    /// <summary>The catalog source a source id belongs to (<c>sqlserver_sales.fact_returns</c> is of <c>sqlserver_sales</c>).</summary>
    public static string BaseSource(string sourceId) => sourceId.Contains('.', StringComparison.Ordinal) ? sourceId[..sourceId.IndexOf('.', StringComparison.Ordinal)] : sourceId;

    /// <summary>A physical table as a catalog writes it (<c>marts.fct_sales</c>, <c>[dbo].[orders]</c>, <c>"S"."T"</c>) as its schema and table.</summary>
    public static (string? Schema, string Table) SplitPhysical(string physical)
    {
        var parts = physical.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Trim('[', ']', '"', '`')).ToArray();
        return parts.Length switch { 0 => (null, physical), 1 => (null, parts[0]), _ => (parts[^2], parts[^1]) };
    }

    /// <summary>
    /// The node of a semantic model: <c>semantic-model:&lt;name&gt;</c> in <paramref name="project"/>. It reads each table of the catalog that a data source of the Gateway serves, by the slot that data source is (<c>engine://@&lt;data source&gt;/schema.table</c>,
    /// <see cref="PackageLineage.SlotDataset"/>), with the physical columns its members and its relationships use; a table none of them uses is read with the columns the catalog declares for it. A table with a member bound through an expression that
    /// is not a plain column name is read with no columns listed, since the expression may read any of them. It writes nothing and reports nothing: it is served, not run.
    /// </summary>
    /// <param name="project">The project that publishes the model.</param>
    /// <param name="name">The model's definition name.</param>
    /// <param name="catalog">The compiled catalog.</param>
    /// <param name="sources">The data source each catalog source is served from (the published version's <c>sources</c>); a source it does not name is served from the data source of its own name.</param>
    /// <param name="engineOf">The engine of a data source (<c>sqlserver</c>, <c>postgres</c>, ...), or null when the model is not published over it (an Analysis Services source): its tables are left out.</param>
    /// <param name="notes">Where a table left out is said.</param>
    public static PackageNode SemanticModel(string project, string name, JsonObject catalog, IReadOnlyDictionary<string, string> sources, Func<string, string?> engineOf, List<string>? notes = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var tables = Tables(catalog).ToDictionary(t => t.Name, StringComparer.Ordinal);
        var used = tables.Keys.ToDictionary(t => t, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        var unknown = new HashSet<string>(StringComparer.Ordinal);

        void Use(string table, string column)
        {
            if (!tables.TryGetValue(table, out var t)) return;
            var physical = t.Columns.TryGetValue(column, out var expression) ? expression ?? column : column;
            if (PlainName().IsMatch(physical)) used[table].Add(physical);
            else unknown.Add(table);
        }

        foreach (var member in Members(catalog)) Use(member.Table, member.Column);
        foreach (var relationship in catalog["relationships"] is JsonArray list ? list.OfType<JsonObject>() : [])
            foreach (var (side, columns) in new[] { ("from", "from_columns"), ("to", "to_columns") })
                if (Text(relationship[side]) is { } table && relationship[columns] is JsonArray keys)
                    foreach (var key in keys.Select(Text).OfType<string>()) Use(table, key);

        var reads = new List<TableRead>();
        foreach (var table in tables.Values)
        {
            var source = BaseSource(table.SourceId);
            var dataSource = sources.TryGetValue(source, out var served) ? served : source;
            if (engineOf(dataSource) is not { } engine)
            {
                notes?.Add($"The model `{name}` reads `{table.Name}` through `{source}`, which is not a data source it is published over, so the node does not list it.");
                continue;
            }
            var (schema, physical) = SplitPhysical(table.Physical);
            var id = PackageLineage.SlotDataset(PackageLineage.SlotConnection(dataSource, engine), null, schema, physical).ToString();
            IReadOnlyList<string> columns = unknown.Contains(table.Name) ? []
                : used[table.Name].Count > 0 ? [.. used[table.Name]]
                : [.. table.Columns.Select(c => c.Value ?? c.Key).Where(c => PlainName().IsMatch(c)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            // two catalog tables of one physical table are one read, with the columns of both (or none listed when either's are unknown)
            var known = reads.FindIndex(r => r.Table == id);
            if (known < 0) reads.Add(new TableRead(id, columns));
            else reads[known] = reads[known].Columns.Count == 0 || columns.Count == 0 ? reads[known] with { Columns = [] }
                : reads[known] with { Columns = [.. reads[known].Columns.Union(columns, StringComparer.Ordinal).Order(StringComparer.Ordinal)] };
        }
        return new PackageNode(new PackageNodeKey(project, DefinitionKindNames.SemanticModel, name), reads, [], NodeReports.None);
    }

    /// <summary>
    /// The node of a page (a dashboard or a report): <c>page:&lt;name&gt;</c> in <paramref name="project"/>, reading each semantic model its widgets query and each Store model a <c>store</c> query reads, with the members they use.
    /// It writes nothing and reports nothing.
    /// </summary>
    public static PackageNode Page(string project, string name, IEnumerable<DefinitionRead> reads) =>
        new(new PackageNodeKey(project, DefinitionKindNames.Page, name), [], [], NodeReports.None, ReadsEntityModels: Reads(reads));

    /// <summary>
    /// The node of an app: <c>app:&lt;name&gt;</c> in <paramref name="project"/>, reading each semantic model and each entity model its manifest lists, with the members it uses where its build can tell, and writing each entity model it
    /// writes, or proposes changes to, through the model's web service calls.
    /// </summary>
    public static PackageNode App(string project, string name, IEnumerable<DefinitionRead> reads, IEnumerable<string> writtenEntityModels) =>
        new(new PackageNodeKey(project, DefinitionKindNames.App, name), [], [], NodeReports.None, ReadsEntityModels: Reads(reads),
            WritesEntityModels: [.. writtenEntityModels.Select(n => Lowered(DefinitionKindNames.EntityModel, n)).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(n => new EntityModelWrite(DefinitionReference(DefinitionKindNames.EntityModel, n)))]);

    // one read per definition: the union of the members each use names, none listed when any use cannot tell which, and the types known for the members listed
    private static List<EntityModelRead> Reads(IEnumerable<DefinitionRead> reads)
    {
        var result = new List<EntityModelRead>();
        foreach (var group in reads.Select(r => r with { Name = Lowered(r.Kind, r.Name) }).Where(r => r.Name.Length > 0).GroupBy(r => (r.Kind, r.Name)).OrderBy(g => DefinitionReference(g.Key.Kind, g.Key.Name), StringComparer.Ordinal))
        {
            IReadOnlyList<string> members = group.Any(r => r.Members is null) ? [] : [.. group.SelectMany(r => r.Members!).Where(m => m.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            var types = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var read in group)
                foreach (var (member, type) in read.Types ?? new Dictionary<string, string>())
                    if (members.Contains(member, StringComparer.Ordinal)) types[member] = type;
            result.Add(new EntityModelRead(DefinitionReference(group.Key.Kind, group.Key.Name), members, types.Count > 0 ? types : null));
        }
        return result;
    }

    /// <summary>The file a version carries for <paramref name="node"/>: a <c>package-lineage/1</c> document with no graph and the one node.</summary>
    public static string Write(PackageNode node) => PackageLineage.Write(LineageGraph.Empty, [node]);

    // a semantic model's and a page's definition name is lower case (its name, lowered when published); an entity model keeps the name its file gives it
    private static string Lowered(string kind, string name) => kind == DefinitionKindNames.EntityModel ? name.Trim() : name.Trim().ToLowerInvariant();

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    // the column a catalog column reads when its expression is a name: the first dialect's text without quotes or brackets
    private static string? Expression(JsonObject column)
    {
        if (column["expression"]?["dialects"] is not JsonArray dialects) return null;
        foreach (var d in dialects.OfType<JsonObject>())
            if (Text(d["expression"]) is { } text) return text.Trim().Trim('[', ']', '"', '`');
        return null;
    }
}
