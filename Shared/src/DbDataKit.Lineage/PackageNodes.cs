using DbDataKit.Dialect;
using System.Text.Json.Nodes;

namespace DbDataKit.Lineage;

/// <summary>What identifies a definition in a package: its project, its kind (<c>build-model</c>, <c>sync-mapping</c>, ...) and its name. <see cref="Reference"/> is how the package names it.</summary>
public sealed record PackageNodeKey(string Project, string Kind, string Name)
{
    /// <summary><c>&lt;project&gt;/&lt;kind&gt;:&lt;name&gt;</c> (<see cref="LineageIdentity.PackageReference"/>).</summary>
    public string Reference => LineageIdentity.PackageReference(Project, Kind, Name);

    /// <summary><c>&lt;kind&gt;:&lt;name&gt;</c>, the key of the node in the file's <c>nodes</c> section (the project is the file's).</summary>
    public string Local => $"{Kind}:{Name}";
}

/// <summary>A table a node reads, by its package-lineage id (<c>engine://@&lt;slot&gt;/schema.table</c>), with the columns it reads (none when nothing says which).</summary>
public sealed record TableRead(string Table, IReadOnlyList<string> Columns);

/// <summary>
/// A node a node reads by reference, with the attributes it reads (none when nothing says which): an entity model as <c>&lt;project&gt;/entity-model:&lt;name&gt;</c>, or, in a node published to a Gateway, a semantic model or an entity model of that
/// Gateway by its definition name, <c>semantic-model:&lt;name&gt;</c> or <c>entity-model:&lt;name&gt;</c> (<see cref="GatewayNodes.DefinitionReference"/>). A semantic model's members are named as its catalog names them
/// (<c>orders.total</c>, <c>customers.region</c>); <paramref name="Types"/> gives the catalog's type of each member the build knows it for (<c>number</c>, <c>string</c>), and is null or leaves a member out when it does not.
/// </summary>
public sealed record EntityModelRead(string Model, IReadOnlyList<string> Attributes, IReadOnlyDictionary<string, string>? Types = null);

/// <summary>A column of a table a node writes, with its type as the target engine names it.</summary>
public sealed record WrittenColumn(string Name, string Type);

/// <summary>A table a node writes, by its package-lineage id, with the shape it needs: its columns and their types, and its key.</summary>
public sealed record TableWrite(string Table, IReadOnlyList<WrittenColumn> Columns, IReadOnlyList<string> Key);

/// <summary>An entity model a node writes through the model's web service calls, as <c>&lt;project&gt;/entity-model:&lt;name&gt;</c>, or as <c>entity-model:&lt;name&gt;</c> in a node published to a Gateway.</summary>
public sealed record EntityModelWrite(string Model);

/// <summary>
/// What a node's runs are recorded under and what is expected of them: the job, <c>expected_every</c>, <c>max_runtime</c> and <c>max_lag</c> as <c>JobExpectation</c> of <c>DbDataKit.Monitoring</c> has them (written as durations, <c>15m</c>, <c>1d</c>),
/// and the id of the <c>freshness</c> check (<c>check/1</c>) on a table it writes. Each is left out when the definition says nothing.
/// </summary>
public sealed record NodeReports(string? Job = null, string? ExpectedEvery = null, string? MaxRuntime = null, string? MaxLag = null, string? Freshness = null)
{
    public static readonly NodeReports None = new();
}

/// <summary>
/// The description of one definition as a node of the dependency graph: which tables and entity models it reads and writes, the shape of each table it writes, and what its runs report. Each kind's build computes it; the author never writes it.
/// Design: docs/lineage.md#the-node-description
/// </summary>
public sealed record PackageNode(PackageNodeKey Key, IReadOnlyList<TableRead> Reads, IReadOnlyList<TableWrite> Writes, NodeReports Reports,
    IReadOnlyList<EntityModelRead>? ReadsEntityModels = null, IReadOnlyList<EntityModelWrite>? WritesEntityModels = null)
{
    public IReadOnlyList<EntityModelRead> EntityModelReads => ReadsEntityModels ?? [];

    public IReadOnlyList<EntityModelWrite> EntityModelWrites => WritesEntityModels ?? [];
}

/// <summary>
/// A node as a server serves it: its <c>dbdatakit://</c> id in the deployment that runs it, and its description with each table and entity model it names resolved to the ids of the graph beside it. Two nodes meet where they name one id.
/// </summary>
public sealed record DependencyNode(string Id, PackageNode Node);

/// <summary>
/// The <c>nodes</c> section of <c>package-lineage/1</c> (<see cref="PackageLineage"/>): <c>{"project": "sales-dw", "nodes": {"build-model:fct_orders": {"reads": {...}, "writes": {...}, "reports": {...}}}}</c>. A read is
/// <c>"&lt;table id&gt;": {"columns": [...]}</c> or <c>"&lt;project&gt;/entity-model:&lt;name&gt;": {"attributes": [...]}</c>, with <c>"types": {"member": "type"}</c> where the build knows them; a write is <c>"&lt;table id&gt;": {"columns": {"name": "type"}, "key": [...]}</c> or
/// <c>"&lt;project&gt;/entity-model:&lt;name&gt;": {}</c>; a node published to a Gateway names what it reads of that Gateway as <c>"&lt;kind&gt;:&lt;name&gt;"</c>. Reading is strict: another shape is a <see cref="LineageGraphException"/> saying where.
/// </summary>
public static class PackageNodeJson
{
    private static readonly string[] Sections = ["reads", "writes", "reports"];
    public static void Write(JsonObject document, IReadOnlyList<PackageNode> nodes)
    {
        if (nodes.Count == 0) return;
        var projects = nodes.Select(n => n.Key.Project).Distinct(StringComparer.Ordinal).ToList();
        if (projects.Count != 1) throw new ArgumentException($"The nodes of one package are of one project; these are of {string.Join(", ", projects)}.", nameof(nodes));
        var section = new JsonObject();
        foreach (var node in nodes.OrderBy(n => n.Key.Local, StringComparer.Ordinal))
            section[node.Key.Local] = Body(node);
        document["project"] = projects[0];
        document["nodes"] = section;
    }

    /// <summary>The <c>reads</c>, <c>writes</c> and <c>reports</c> of one node, as the <c>nodes</c> section and a served lineage's <c>definitions</c> (<see cref="LineageJson"/>) write them.</summary>
    internal static JsonObject Body(PackageNode node)
    {
        var reads = new JsonObject();
        foreach (var read in node.Reads.OrderBy(r => r.Table, StringComparer.Ordinal))
            reads[read.Table] = new JsonObject { ["columns"] = Texts(read.Columns) };
        foreach (var read in node.EntityModelReads.OrderBy(r => r.Model, StringComparer.Ordinal))
        {
            var body = new JsonObject { ["attributes"] = Texts(read.Attributes) };
            if (read.Types is { Count: > 0 } types)
                body["types"] = new JsonObject(types.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => KeyValuePair.Create(t.Key, (JsonNode?)JsonValue.Create(t.Value))));
            reads[read.Model] = body;
        }
        var writes = new JsonObject();
        foreach (var write in node.Writes.OrderBy(w => w.Table, StringComparer.Ordinal))
            writes[write.Table] = new JsonObject
            {
                ["columns"] = new JsonObject(write.Columns.Select(c => KeyValuePair.Create(c.Name, (JsonNode?)JsonValue.Create(c.Type)))),
                ["key"] = Texts(write.Key),
            };
        foreach (var write in node.EntityModelWrites.OrderBy(w => w.Model, StringComparer.Ordinal))
            writes[write.Model] = new JsonObject();
        var reports = new JsonObject();
        void Report(string key, string? value) { if (value is not null) reports[key] = value; }
        Report("job", node.Reports.Job);
        Report("expected_every", node.Reports.ExpectedEvery);
        Report("max_runtime", node.Reports.MaxRuntime);
        Report("max_lag", node.Reports.MaxLag);
        Report("freshness", node.Reports.Freshness);
        return new JsonObject { ["reads"] = reads, ["writes"] = writes, ["reports"] = reports };
    }

    public static IReadOnlyList<PackageNode> Read(JsonObject document)
    {
        if (document["nodes"] is null) return [];
        if (document["nodes"] is not JsonObject section) throw new LineageGraphException("`nodes` is not an object.");
        var project = document["project"] is JsonValue p && p.TryGetValue<string>(out var text) && text.Length > 0 ? text : throw new LineageGraphException("The file has `nodes` and no `project`.");
        var nodes = new List<PackageNode>();
        foreach (var (local, value) in section)
        {
            var where = $"nodes.{local}";
            var colon = local.IndexOf(':');
            if (colon <= 0 || colon == local.Length - 1) throw new LineageGraphException($"{where}: a node is named `<kind>:<name>`.");
            if (value is not JsonObject node) throw new LineageGraphException($"{where} is not an object.");
            foreach (var (key, _) in node)
                if (!Sections.Contains(key)) throw new LineageGraphException($"{where} has `{key}`, which is not one of: {string.Join(", ", Sections)}.");
            nodes.Add(ReadBody(new PackageNodeKey(project, local[..colon], local[(colon + 1)..]), node, where));
        }
        return nodes;
    }

    /// <summary>The node of <paramref name="key"/> from its <c>reads</c>, <c>writes</c> and <c>reports</c>; another shape is a <see cref="LineageGraphException"/> saying where.</summary>
    internal static PackageNode ReadBody(PackageNodeKey key, JsonObject node, string where)
    {
        var reads = new List<TableRead>();
        var entityReads = new List<EntityModelRead>();
        foreach (var (id, read) in Section(node, "reads", where))
        {
            if (read is not JsonObject r) throw new LineageGraphException($"{where}.reads.{id} is not an object.");
            if (!IsTable(id) && !IsReference(id)) throw new LineageGraphException($"{where}.reads has `{id}`, which is neither a table (`engine://...`), a node (`<project>/<kind>:<name>` or `dbdatakit://...`) nor a definition (`<kind>:<name>`).");
            if (IsTable(id)) reads.Add(new TableRead(id, List(r, "columns", $"{where}.reads.{id}")));
            else entityReads.Add(new EntityModelRead(id, List(r, "attributes", $"{where}.reads.{id}"), Types(r, $"{where}.reads.{id}")));
        }
        var writes = new List<TableWrite>();
        var entityWrites = new List<EntityModelWrite>();
        foreach (var (id, write) in Section(node, "writes", where))
        {
            if (write is not JsonObject w) throw new LineageGraphException($"{where}.writes.{id} is not an object.");
            if (!IsTable(id) && !IsReference(id)) throw new LineageGraphException($"{where}.writes has `{id}`, which is neither a table (`engine://...`), a node (`<project>/<kind>:<name>` or `dbdatakit://...`) nor a definition (`<kind>:<name>`).");
            if (!IsTable(id)) { entityWrites.Add(new EntityModelWrite(id)); continue; }
            if (w["columns"] is not JsonObject columns) throw new LineageGraphException($"{where}.writes.{id} has no `columns` object.");
            var written = new List<WrittenColumn>();
            foreach (var (name, type) in columns)
                written.Add(new WrittenColumn(name, type is JsonValue t && t.TryGetValue<string>(out var s) ? s : throw new LineageGraphException($"{where}.writes.{id}.columns.{name} is not a type name.")));
            writes.Add(new TableWrite(id, written, List(w, "key", $"{where}.writes.{id}")));
        }
        var reports = node["reports"] is null ? new JsonObject() : node["reports"] as JsonObject ?? throw new LineageGraphException($"{where}.reports is not an object.");
        string? Report(string name) => reports[name] is null ? null : reports[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new LineageGraphException($"{where}.reports.{name} is not text.");
        foreach (var (name, _) in reports)
            if (name is not ("job" or "expected_every" or "max_runtime" or "max_lag" or "freshness")) throw new LineageGraphException($"{where}.reports has `{name}`, which is not one of: job, expected_every, max_runtime, max_lag, freshness.");
        return new PackageNode(key, reads, writes,
            new NodeReports(Report("job"), Report("expected_every"), Report("max_runtime"), Report("max_lag"), Report("freshness")), entityReads, entityWrites);
    }

    // a table is named by its package-lineage id, which has a scheme; another node by its package reference or its definition name, which have none, or, once a server has named it in its deployment, by its suite id (dbdatakit://)
    private static bool IsTable(string id) => id.Contains("://", StringComparison.Ordinal) && !id.StartsWith(LineageSchemes.Suite, StringComparison.Ordinal);

    private static bool IsReference(string id) =>
        LineageIdentity.TryPackageReference(id, out _, out _, out _) || GatewayNodes.TryDefinitionReference(id, out _, out _) || LineageIdentity.TrySuiteObject(id, out _, out _, out _);

    private static JsonArray Texts(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]);

    private static JsonObject Section(JsonObject node, string key, string where) =>
        node[key] is null ? new JsonObject() : node[key] as JsonObject ?? throw new LineageGraphException($"{where}.{key} is not an object.");

    // the type of each member a read names, when the build knew it: {"orders.total": "number"}; null when there is none
    private static IReadOnlyDictionary<string, string>? Types(JsonObject o, string where)
    {
        if (o["types"] is null) return null;
        if (o["types"] is not JsonObject types) throw new LineageGraphException($"{where}.types is not an object.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (member, type) in types)
            result[member] = type is JsonValue t && t.TryGetValue<string>(out var s) ? s : throw new LineageGraphException($"{where}.types.{member} is not a type name.");
        return result;
    }

    private static IReadOnlyList<string> List(JsonObject o, string key, string where)
    {
        if (o[key] is null) return [];
        if (o[key] is not JsonArray list) throw new LineageGraphException($"{where}.{key} is not a list.");
        return [.. list.Select((v, i) => v is JsonValue s && s.TryGetValue<string>(out var t) ? t : throw new LineageGraphException($"{where}.{key}[{i}] is not text."))];
    }
}
