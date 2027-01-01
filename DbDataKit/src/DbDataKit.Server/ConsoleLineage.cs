using System.Collections.Concurrent;
using DbDataKit.Lineage;
using DbDataKit.State;

namespace DbDataKit.Server;

/// <summary>What one server said about its lineage when it was asked: its graph, what it left out, or why it gave none.</summary>
public sealed record ServerLineageAnswer(string Server, string InstanceId, string? Product, LineageGraph? Graph, IReadOnlyList<string> Problems, string? Error, DateTimeOffset At, IReadOnlyList<EdgeRun>? Runs = null, IReadOnlyList<DependencyNode>? Definitions = null);

/// <summary>The graphs of every server, joined (plan 18, G09).</summary>
/// <param name="Definitions">The nodes of the dependency graph the servers sent, ordered by id.</param>
/// <param name="Runs">The newest run of each edge of the joined graph (plan 18, G10b): of the runs the servers sent, the latest per edge, only for an edge the graph has.</param>
public sealed record JoinedLineage(LineageGraph Graph, IReadOnlyList<ServerLineageAnswer> Servers, string? JoinError, IReadOnlyList<EdgeRun>? Runs = null, IReadOnlyList<DependencyNode>? Definitions = null);

/// <summary>
/// The suite's lineage as the console sees it: each server that keeps one (a runner, a Gateway) is asked for its design graph through the relay, as the signed-in person, and the graphs are joined by identity, so a
/// table one server writes and another reads is one node and the flow runs through it. An answer is kept for <see cref="Lifetime"/> and asked again after that or when a refresh is asked for. A server that does not answer, or
/// answers something that is not a graph, is named and left out; the others still show. Graphs that cannot be joined (together they would make data flow in a circle) are said, and the answers are still returned.
/// </summary>
public sealed class ConsoleLineage(ConsoleInstances instances, ConsoleRelay relay, TimeProvider? clock = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, ServerLineageAnswer> _answers = new(StringComparer.Ordinal);

    /// <summary>The path of a product's lineage on its management API, or null for a product that keeps none (yet).</summary>
    public static string? PathOf(string? product) => product switch { ServerProducts.Runner => "/api/v1/lineage", ServerProducts.Gateway => "/api/v1/lineage", _ => null };

    public async Task<JoinedLineage> JoinedAsync(bool refresh, CancellationToken ct)
    {
        var statuses = await instances.StatusOfAllAsync(ct);
        var answers = await Task.WhenAll(statuses.Select(status => AnswerAsync(status, refresh, ct)));
        var kept = answers.Where(a => a is not null).Select(a => a!).OrderBy(a => a.Server, StringComparer.Ordinal).ToList();
        try
        {
            var joined = JoinServedModels(kept);
            var graph = LineageGraph.Merge(joined.Where(a => a.Graph is not null).Select(a => a.Graph!));
            var edges = graph.Edges.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
            // two servers can know one edge (a table both read); the newer run is what happened last
            var runs = joined.SelectMany(a => a.Runs ?? []).Where(r => edges.Contains(r.EdgeKey)).GroupBy(r => r.EdgeKey, StringComparer.Ordinal).Select(g => g.OrderByDescending(r => r.At).First()).ToList();
            var definitions = joined.SelectMany(a => a.Definitions ?? []).DistinctBy(d => d.Id).OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
            return new JoinedLineage(graph, kept, null, runs, definitions);
        }
        catch (LineageGraphException ex) { return new JoinedLineage(LineageGraph.Empty, kept, $"The servers' graphs cannot be joined: {ex.Message}"); }
    }

    /// <summary>
    /// The answers with each served entity model under one id. A Runner that runs a model's package and a Gateway that serves the model name it by the same channel, project and model, each in its own group, so where both name it, every
    /// such node takes the Runner's id (the first in ordinal order when several Runner groups run the package). A model that only Runners or only Gateways name keeps each group's node.
    /// </summary>
    private static IReadOnlyList<ServerLineageAnswer> JoinServedModels(IReadOnlyList<ServerLineageAnswer> answers)
    {
        var served = new List<(string? Product, string Channel, string Name, string Id)>();
        foreach (var answer in answers)
            foreach (var node in answer.Graph?.Nodes ?? [])
                if (node.Kind == NodeKind.Serving && LineageIdentity.TrySuiteObject(node.Id, out var deployment, out var kind, out var name) && kind == DefinitionKindNames.EntityModel
                    && deployment.Split(LineageIdentity.ChannelSeparator) is [_, var channel])
                    served.Add((answer.Product, channel, name, node.Id));

        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var model in served.GroupBy(s => (s.Channel, s.Name)))
        {
            if (!model.Any(s => s.Product == ServerProducts.Gateway)) continue;
            var target = model.Where(s => s.Product == ServerProducts.Runner).Select(s => s.Id).Order(StringComparer.Ordinal).FirstOrDefault();
            if (target is null) continue;
            targets.Add(target);
            foreach (var other in model) renamed[other.Id] = target;
        }
        if (targets.Count == 0) return answers;

        string Id(string id) => renamed.GetValueOrDefault(id, id);
        // the Gateway's edges name no definition; into a joined node they belong to it, as the Runner's do, so that joining the two edges of one table keeps it
        LineageEdge Edge(LineageEdge e) => e with { From = Id(e.From), To = Id(e.To), Node = e.Node is not null ? Id(e.Node) : targets.Contains(Id(e.To)) ? Id(e.To) : null };
        return [.. answers.Select(a => a with
        {
            Graph = a.Graph is null ? null : new LineageGraph(a.Graph.Nodes.Select(n => n with { Id = Id(n.Id) }), a.Graph.Edges.Select(Edge)),
            Runs = a.Runs is null ? null : [.. a.Runs.Select(r => r with { From = Id(r.From), To = Id(r.To) })],
            // a definition keeps its own id, which says where it runs; the entity models it names are the joined ones
            Definitions = a.Definitions is null ? null : [.. a.Definitions.Select(d => d with
            {
                Node = d.Node with
                {
                    ReadsEntityModels = [.. d.Node.EntityModelReads.Select(r => r with { Model = Id(r.Model) })],
                    WritesEntityModels = [.. d.Node.EntityModelWrites.Select(w => w with { Model = Id(w.Model) })],
                },
            })],
        })];
    }

    private async Task<ServerLineageAnswer?> AnswerAsync(InstanceStatus status, bool refresh, CancellationToken ct)
    {
        var instance = status.Instance;
        if (!status.Reachable) return new(instance.Name, instance.InstanceId, status.Product, null, [], status.Problem ?? "It did not answer.", _clock.GetUtcNow());
        if (PathOf(status.Product) is not { } path) return null;                      // a product with no lineage of its own yet (a Store) is not part of this
        if (!refresh && _answers.TryGetValue(instance.InstanceId, out var known) && _clock.GetUtcNow() - known.At < Lifetime) return known;

        var (code, body) = await relay.CallAsync(instance, HttpMethod.Get, path, null, ct);
        ServerLineageAnswer answer;
        if (code != 200) answer = new(instance.Name, instance.InstanceId, status.Product, null, [], body?["error"]?.GetValue<string>() ?? $"It answered {code}.", _clock.GetUtcNow());
        else
        {
            try
            {
                var problems = body?["problems"] is System.Text.Json.Nodes.JsonArray list ? list.Select(p => p?.GetValue<string>() ?? "").ToList() : [];
                answer = new(instance.Name, instance.InstanceId, status.Product, LineageJson.Read(body), problems, null, _clock.GetUtcNow(), LineageJson.ReadRuns(body), LineageJson.ReadDefinitions(body));
            }
            catch (Exception ex) when (ex is LineageGraphException or InvalidOperationException or FormatException)
            {
                answer = new(instance.Name, instance.InstanceId, status.Product, null, [], $"It sent something that is not a lineage graph: {ex.Message}", _clock.GetUtcNow());
            }
        }
        // only an answer is kept: a server that was down is asked again next time
        if (answer.Error is null) _answers[instance.InstanceId] = answer; else _answers.TryRemove(instance.InstanceId, out _);
        return answer;
    }
}
