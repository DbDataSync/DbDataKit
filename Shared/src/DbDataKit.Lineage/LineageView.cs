using System.ComponentModel;

namespace DbDataKit.Lineage;

/// <summary>One property of a node, as a pair, so its key is kept as the product wrote it.</summary>
public sealed record LineagePropertyView(string Key, string Value);

/// <summary>A node of a lineage graph as an operation gives it: its identity, kind (lower case), name, whether its upstream is unknown, and its properties.</summary>
public sealed record LineageNodeView(string Id, string Kind, string Name, bool UnknownUpstream, IReadOnlyList<LineagePropertyView> Properties);

/// <summary>An edge of a lineage graph: from the upstream node to the downstream one, its kind, granularity and confidence (lower case), and the kind's own word.</summary>
public sealed record LineageEdgeView(string From, string To, string Kind, string Granularity, string Confidence, string? Detail);

/// <summary>The newest run along an edge: when, how it ended, the rows it moved when its product counts them, and whether the edge is overdue.</summary>
public sealed record LineageRunView(string From, string To, string Kind, DateTimeOffset At, string Outcome, long? Rows, bool Late);

/// <summary>A table a node reads, with the columns it reads; an entity model it reads, with the attributes.</summary>
public sealed record LineageReadView(string Id, IReadOnlyList<string> Columns);

/// <summary>A column a node writes, with its type as the target engine names it.</summary>
public sealed record LineageColumnView(string Name, string Type);

/// <summary>A table a node writes, with its columns and key; an entity model it writes has neither.</summary>
public sealed record LineageWriteView(string Id, IReadOnlyList<LineageColumnView> Columns, IReadOnlyList<string> Key);

/// <summary>What a node's runs are recorded under and what is expected of them; each is null when the definition says nothing.</summary>
public sealed record LineageReportsView(string? Job, string? ExpectedEvery, string? MaxRuntime, string? MaxLag, string? Freshness);

/// <summary>A node of the dependency graph: a definition with what it reads and writes, its tables named as the graph names them.</summary>
public sealed record LineageDefinitionView(string Id, string Project, string Kind, string Name, IReadOnlyList<LineageReadView> Reads, IReadOnlyList<LineageWriteView> Writes, LineageReportsView Reports);

/// <summary>
/// A server's lineage as an operation gives it: the same graph as the lineage wire form (<see cref="LineageJson"/>), in types, so its schema is closed and an agent reads it the way
/// the screens read the wire form. <see cref="Problems"/> names what was left out of the graph and why.
/// </summary>
public sealed record LineageView(
    [property: Description("The objects of the graph: datasets, columns, jobs, deployments, outside systems and the like.")] IReadOnlyList<LineageNodeView> Nodes,
    [property: Description("How data moves between them, from the upstream object to the downstream one.")] IReadOnlyList<LineageEdgeView> Edges,
    [property: Description("The newest run along each edge that has run.")] IReadOnlyList<LineageRunView> Runs,
    [property: Description("What was left out of the graph, in words.")] IReadOnlyList<string> Problems,
    [property: Description("The definitions that run, each with the tables it reads and writes; two meet where they name one table.")] IReadOnlyList<LineageDefinitionView> Definitions)
{
    /// <summary>The view of a graph, the runs along it and what was left out, in the order the wire form writes them.</summary>
    public static LineageView Of(LineageGraph graph, IEnumerable<EdgeRun>? runs = null, IEnumerable<string>? problems = null, IEnumerable<DependencyNode>? definitions = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return new(
            [.. graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => new LineageNodeView(n.Id, Lower(n.Kind), n.Name, n.UnknownUpstream,
                [.. n.PropertyMap.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new LineagePropertyView(p.Key, p.Value))]))],
            [.. graph.Edges.Select(e => new LineageEdgeView(e.From, e.To, Lower(e.Kind), Lower(e.Granularity), Lower(e.Confidence), e.Detail))],
            [.. (runs ?? []).OrderBy(r => r.From, StringComparer.Ordinal).ThenBy(r => r.To, StringComparer.Ordinal).ThenBy(r => r.Kind)
                .Select(r => new LineageRunView(r.From, r.To, Lower(r.Kind), r.At, Lower(r.Outcome), r.Rows, r.Late))],
            [.. problems ?? []],
            [.. (definitions ?? []).OrderBy(d => d.Id, StringComparer.Ordinal).Select(Definition)]);
    }

    private static LineageDefinitionView Definition(DependencyNode d)
    {
        var node = d.Node;
        return new(d.Id, node.Key.Project, node.Key.Kind, node.Key.Name,
            [.. node.Reads.Select(r => new LineageReadView(r.Table, r.Columns)).Concat(node.EntityModelReads.Select(r => new LineageReadView(r.Model, r.Attributes))).OrderBy(r => r.Id, StringComparer.Ordinal)],
            [.. node.Writes.Select(w => new LineageWriteView(w.Table, [.. w.Columns.Select(c => new LineageColumnView(c.Name, c.Type))], w.Key))
                .Concat(node.EntityModelWrites.Select(w => new LineageWriteView(w.Model, [], []))).OrderBy(w => w.Id, StringComparer.Ordinal)],
            new(node.Reports.Job, node.Reports.ExpectedEvery, node.Reports.MaxRuntime, node.Reports.MaxLag, node.Reports.Freshness));
    }

    private static string Lower<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
}
