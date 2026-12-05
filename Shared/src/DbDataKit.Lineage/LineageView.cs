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

/// <summary>
/// A server's lineage as an operation gives it: the same graph as the lineage wire form (<see cref="LineageJson"/>), in types, so its schema is closed and an agent reads it the way
/// the screens read the wire form. <see cref="Problems"/> names what was left out of the graph and why.
/// </summary>
public sealed record LineageView(
    [property: Description("The objects of the graph: datasets, columns, jobs, deployments, outside systems and the like.")] IReadOnlyList<LineageNodeView> Nodes,
    [property: Description("How data moves between them, from the upstream object to the downstream one.")] IReadOnlyList<LineageEdgeView> Edges,
    [property: Description("The newest run along each edge that has run.")] IReadOnlyList<LineageRunView> Runs,
    [property: Description("What was left out of the graph, in words.")] IReadOnlyList<string> Problems)
{
    /// <summary>The view of a graph, the runs along it and what was left out, in the order the wire form writes them.</summary>
    public static LineageView Of(LineageGraph graph, IEnumerable<EdgeRun>? runs = null, IEnumerable<string>? problems = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return new(
            [.. graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => new LineageNodeView(n.Id, Lower(n.Kind), n.Name, n.UnknownUpstream,
                [.. n.PropertyMap.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new LineagePropertyView(p.Key, p.Value))]))],
            [.. graph.Edges.Select(e => new LineageEdgeView(e.From, e.To, Lower(e.Kind), Lower(e.Granularity), Lower(e.Confidence), e.Detail))],
            [.. (runs ?? []).OrderBy(r => r.From, StringComparer.Ordinal).ThenBy(r => r.To, StringComparer.Ordinal).ThenBy(r => r.Kind)
                .Select(r => new LineageRunView(r.From, r.To, Lower(r.Kind), r.At, Lower(r.Outcome), r.Rows, r.Late))],
            [.. problems ?? []]);
    }

    private static string Lower<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
}
