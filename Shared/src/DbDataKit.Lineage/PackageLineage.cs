using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Connections;
using DbDataKit.Dialect;

namespace DbDataKit.Lineage;

/// <summary>
/// The design lineage a Runner package carries (plan 18 G18): the file <see cref="Path"/> of the package, <c>{"schema": "package-lineage/1", "graph": {nodes, edges}}</c> in the wire form of <see cref="LineageJson"/>, written by the product that builds the
/// package (Build's models and column edges, Sync's replications) and read by the Runner's lineage route, which lays it beside the deployment, so the console's Lineage page has the graph the deleted Build and Sync servers served.
/// <para>A package is built where its connections' addresses are not known (a Build project takes them from the logins of the environment it runs in): a table of such a connection is named by its slot, with the host <c>@&lt;slot&gt;</c>
/// (<see cref="SlotConnection"/>), and the Runner names it again with the connection the channel binds to the slot (<see cref="Resolve"/>), so the node is the one the run reports (<c>run.Lineage</c>) and a Gateway serves. A definition that names
/// another database of the slot's server than the connection's own writes it before the schema (<c>engine://@&lt;slot&gt;/&lt;database&gt;/schema.table</c>, <see cref="SlotDataset"/>), and it is kept whatever the slot is bound to.</para>
/// </summary>
public static class PackageLineage
{
    /// <summary>The file in the package (under its <c>files/</c>).</summary>
    public const string Path = "lineage/design.json";

    /// <summary>The value of <c>schema</c>.</summary>
    public const string Schema = "package-lineage/1";

    /// <summary>The host of a table that is named by its slot.</summary>
    public const string SlotPrefix = "@";

    /// <summary>The connection a slot stands for while the package is built: its engine and the host <c>@&lt;slot&gt;</c>, no database (the bound connection's).</summary>
    public static ConnectionDefinition SlotConnection(string slot, string engine) =>
        new() { Name = slot, Engine = engine, Address = new AddressSpec { Host = SlotPrefix + slot } };

    /// <summary>
    /// A table of a slot (<see cref="SlotConnection"/>): <c>engine://@&lt;slot&gt;/schema.table</c>, or <c>engine://@&lt;slot&gt;/&lt;database&gt;/schema.table</c> when <paramref name="otherDatabase"/> names a database the binding does not decide.
    /// </summary>
    public static DatasetIdentity SlotDataset(ConnectionDefinition slot, string? otherDatabase, string? schema, string table)
    {
        var dataset = LineageIdentity.Dataset(slot, schema, table);
        if (string.IsNullOrWhiteSpace(otherDatabase)) return dataset;
        var database = LineageIdentity.DatasetIn(slot, otherDatabase, null, table).Name;
        return dataset with { Name = $"{database[..database.LastIndexOf('.')]}/{dataset.Name}" };
    }

    // the database before the schema of a slot's table name, when it names one: before the first `/`, which is not in the table's own name (that comes after the schema's `.`)
    private static (string? Database, string Name) SplitDatabase(string name)
    {
        var slash = name.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && name[slash - 1] != '.' && name.IndexOf('.', slash) > 0 ? (name[..slash], name[(slash + 1)..]) : (null, name);
    }

    /// <summary>
    /// The document, LF and indented, the same bytes for the same graph (so publishing it again sends nothing). <paramref name="nodes"/> are the descriptions of the package's definitions as nodes of the dependency graph
    /// (<see cref="PackageNodeJson"/>); a package that has none writes no <c>nodes</c> section.
    /// </summary>
    public static string Write(LineageGraph graph, IReadOnlyList<PackageNode>? nodes = null)
    {
        var document = new JsonObject { ["schema"] = Schema, ["graph"] = LineageJson.Write(graph) };
        PackageNodeJson.Write(document, nodes ?? []);
        return document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n") + "\n";
    }

    /// <summary>
    /// The graph of a document; a document of another schema or shape is a <see cref="LineageGraphException"/> naming <paramref name="file"/> (a newer number says so: a clean break, never a silent one), and so is one that holds an id
    /// of the retired scheme <c>suite://</c> (<see cref="LineageSchemes.Retired"/>): the package is built again with this version.
    /// </summary>
    public static LineageGraph Read(string text, string file) => ReadDocument(text, file).Graph;

    /// <summary><see cref="Read"/> and the <c>nodes</c> section (none when the file has none); a section of another shape is refused naming <paramref name="file"/>.</summary>
    public static (LineageGraph Graph, IReadOnlyList<PackageNode> Nodes) ReadDocument(string text, string file)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(text); }
        catch (JsonException ex) { throw new LineageGraphException($"{file} is not JSON.", ex); }
        var schema = root is JsonObject o && o["schema"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (schema != Schema)
            throw new LineageGraphException(schema is null ? $"{file} has no `schema`; this reads {Schema}." : $"{file} is `{schema}`; this reads {Schema} (a newer package needs a newer runner).");
        LineageGraph graph;
        try { graph = LineageJson.Read(root!["graph"]); }
        catch (LineageGraphException ex) { throw new LineageGraphException($"{file}: {ex.Message}", ex); }
        if (RetiredId(graph) is { } retired) throw new LineageGraphException(LineageSchemes.RetiredRefusal(file, retired));
        IReadOnlyList<PackageNode> nodes;
        try { nodes = PackageNodeJson.Read((JsonObject)root!); }
        catch (Exception ex) when (ex is LineageGraphException or InvalidOperationException) { throw new LineageGraphException($"{file}: {ex.Message}", ex); }
        return (graph, nodes);
    }

    /// <summary>The first id of the graph, a node's or an edge end's, that is of the retired scheme <c>suite://</c>; null when it has none.</summary>
    public static string? RetiredId(LineageGraph graph) =>
        graph.Nodes.Select(n => n.Id).Concat(graph.Edges.SelectMany(e => new[] { e.From, e.To })).FirstOrDefault(LineageSchemes.IsRetired);

    /// <summary>The slot a dataset or column id names, or null when it names a table by its own identity (<c>engine://@slot/schema.table[#column]</c>).</summary>
    public static string? SlotOf(string id)
    {
        var scheme = id.IndexOf("://", StringComparison.Ordinal);
        if (scheme <= 0 || string.CompareOrdinal(id, scheme + 3, SlotPrefix, 0, SlotPrefix.Length) != 0) return null;
        var end = id.IndexOf('/', scheme + 3);
        return end < 0 ? null : id[(scheme + 3 + SlotPrefix.Length)..end];
    }

    /// <summary>
    /// The graph with every table and column of a slot named by the connection <paramref name="connectionOfSlot"/> gives for it (the one the channel binds, as the Runner holds it): <c>engine://@slot/schema.table#column</c> becomes the identity
    /// <see cref="LineageIdentity.Dataset"/> and <see cref="LineageIdentity.Column"/> give. A slot it gives none for is left as it is and said once in <paramref name="problems"/>, so its tables stay apart rather than joining a wrong node.
    /// A node the package names by reference (<c>&lt;project&gt;/&lt;kind&gt;:&lt;name&gt;</c>, <see cref="LineageIdentity.PackageReference"/>), and the node an edge belongs to, becomes the node of <paramref name="deployment"/>,
    /// <c>dbdatakit://&lt;deployment&gt;/&lt;kind&gt;/&lt;project&gt;/&lt;name&gt;</c>; with no deployment it is left as the package names it.
    /// </summary>
    public static LineageGraph Resolve(LineageGraph graph, Func<string, ConnectionDefinition?> connectionOfSlot, List<string> problems, string? deployment = null) =>
        ResolveAll(graph, [], connectionOfSlot, problems, deployment).Graph;

    /// <summary>
    /// <see cref="Resolve(LineageGraph, Func{string, ConnectionDefinition?}, List{string}, string?)"/> of a package's graph and of its node descriptions, with one naming: a table or entity model a node reads or writes has the id the graph has
    /// for it, and each node takes its <c>dbdatakit://</c> id in <paramref name="deployment"/>. A table of a slot the deployment leaves unbound is named in the package's own scope, <c>engine://@&lt;slot&gt;@&lt;package&gt;@&lt;deployment&gt;/schema.table</c>
    /// (<see cref="UnboundSlotHost"/>), so it joins no table of another package or deployment that leaves a slot of the same name unbound.
    /// </summary>
    public static (LineageGraph Graph, IReadOnlyList<DependencyNode> Nodes) ResolveNodes(LineageGraph graph, IReadOnlyList<PackageNode> nodes, Func<string, ConnectionDefinition?> connectionOfSlot, List<string> problems, string deployment, string package)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deployment);
        ArgumentException.ThrowIfNullOrWhiteSpace(package);
        return ResolveAll(graph, nodes, connectionOfSlot, problems, deployment, package);
    }

    /// <summary>The host of a table of <paramref name="slot"/> that <paramref name="deployment"/> leaves unbound, in the scope of <paramref name="package"/>: <c>@&lt;slot&gt;@&lt;package&gt;@&lt;deployment&gt;</c>.</summary>
    public static string UnboundSlotHost(string slot, string package, string deployment) => $"{SlotPrefix}{slot}@{package}@{deployment}";

    private static (LineageGraph Graph, IReadOnlyList<DependencyNode> Nodes) ResolveAll(LineageGraph graph, IReadOnlyList<PackageNode> descriptions, Func<string, ConnectionDefinition?> connectionOfSlot, List<string> problems, string? deployment, string? package = null)
    {
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var known = new Dictionary<string, ConnectionDefinition?>(StringComparer.Ordinal);
        string Rename(string id)
        {
            if (renamed.TryGetValue(id, out var done)) return done;
            if (deployment is not null && LineageIdentity.TryPackageReference(id, out var project, out var kind, out var own)) return renamed[id] = LineageIdentity.SuiteObject(deployment, kind, project, own);
            if (SlotOf(id) is not { } slot) return renamed[id] = id;
            if (!known.TryGetValue(slot, out var connection)) known[slot] = connection = connectionOfSlot(slot);
            if (connection is null)
            {
                missing.Add(slot);
                if (deployment is null || package is null) return renamed[id] = id;
                var host = id.IndexOf("://", StringComparison.Ordinal) + 3;
                return renamed[id] = id[..host] + UnboundSlotHost(slot, package, deployment) + id[(host + SlotPrefix.Length + slot.Length)..];
            }
            var rest = id[(id.IndexOf('/', id.IndexOf("://", StringComparison.Ordinal) + 3) + 1)..];
            var hash = rest.IndexOf('#', StringComparison.Ordinal);
            var (database, name) = SplitDatabase(hash < 0 ? rest : rest[..hash]);
            var dot = name.IndexOf('.', StringComparison.Ordinal);
            var dataset = LineageIdentity.DatasetIn(connection, database, dot < 0 ? null : name[..dot], dot < 0 ? name : name[(dot + 1)..]);
            return renamed[id] = hash < 0 ? dataset.ToString() : LineageIdentity.Column(connection, dataset, rest[(hash + 1)..]);
        }

        var nodes = graph.Nodes.Select(n => n with { Id = Rename(n.Id) }).ToList();
        var edges = graph.Edges.Select(e => e with { From = Rename(e.From), To = Rename(e.To), Node = e.Node is null ? null : Rename(e.Node) }).Where(e => e.From != e.To).ToList();
        var served = descriptions.Select(d => new DependencyNode(LineageIdentity.SuiteObject(deployment!, d.Key.Kind, d.Key.Project, d.Key.Name), d with
        {
            Reads = [.. d.Reads.Select(r => r with { Table = Rename(r.Table) })],
            Writes = [.. d.Writes.Select(w => w with { Table = Rename(w.Table) })],
            ReadsEntityModels = [.. d.EntityModelReads.Select(r => r with { Model = Rename(r.Model) })],
            WritesEntityModels = [.. d.EntityModelWrites.Select(w => w with { Model = Rename(w.Model) })],
        })).ToList();
        foreach (var slot in missing) problems.Add($"The slot `{slot}` is not bound to a connection or data source this server has, so its tables are named by the slot.");
        return (new LineageGraph(nodes, edges), served);
    }

    /// <summary>
    /// What ran along the graph (plan 18 G06, G10b, on the Runner): for each dataset a task reported it wrote (<c>run.Lineage</c>), the newest run that wrote it laid along every table-level edge into it and every column edge into one of its columns,
    /// as the deleted Build and Sync servers laid their loads. <paramref name="written"/> is the dataset with when that run ended and how.
    /// </summary>
    public static IReadOnlyList<EdgeRun> Runs(LineageGraph graph, IEnumerable<(string Dataset, DateTimeOffset At, RunOutcome Outcome)> written)
    {
        var newest = new Dictionary<string, (DateTimeOffset At, RunOutcome Outcome)>(StringComparer.Ordinal);
        foreach (var (dataset, at, outcome) in written)
            if (!newest.TryGetValue(dataset, out var seen) || seen.At < at) newest[dataset] = (at, outcome);
        var columnsOf = graph.Nodes.Where(n => n.Kind == NodeKind.Column && n.Id.LastIndexOf('#') > 0)
            .GroupBy(n => n.Id[..n.Id.LastIndexOf('#')], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(n => n.Id).ToList(), StringComparer.Ordinal);
        var runs = new List<EdgeRun>();
        foreach (var (dataset, (at, outcome)) in newest.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            if (graph.Node(dataset) is null) continue;
            foreach (var edge in graph.Upstream(dataset).Where(e => e.Granularity == Granularity.Table && e.Kind is EdgeKind.Derives or EdgeKind.Copies or EdgeKind.Replicates))
                runs.Add(new EdgeRun(edge.From, edge.To, edge.Kind, at, outcome));
            foreach (var column in columnsOf.GetValueOrDefault(dataset) ?? [])
                foreach (var edge in graph.Upstream(column).Where(e => e.Granularity == Granularity.Column && e.Kind is EdgeKind.Derives or EdgeKind.Copies or EdgeKind.Replicates))
                    runs.Add(new EdgeRun(edge.From, edge.To, edge.Kind, at, outcome));
        }
        return runs;
    }

    /// <summary>The bytes of <paramref name="text"/> as the package carries them (UTF-8, no mark).</summary>
    public static byte[] Bytes(string text) => new UTF8Encoding(false).GetBytes(text);
}
