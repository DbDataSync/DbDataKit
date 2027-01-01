using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.Lineage;

public enum NodeKind { Dataset, Column, Job, SemanticMember, Serving, Consumer, Deployment, ExternalSystem }

/// <summary>How data moves along an edge; the edge runs from the upstream object to the downstream one.</summary>
public enum EdgeKind { Replicates, Derives, Copies, Binds, Serves, Extracts, Reads, Promotes, Deploys, Runs }

public enum Granularity { Column, Table }

/// <summary>How an edge is known: written in a definition, computed from one, or seen in a run.</summary>
public enum Confidence { Declared, Derived, Observed }

public enum RunOutcome { Succeeded, Failed }

/// <summary>
/// An object of the graph. <paramref name="Id"/> is its identity (see <see cref="LineageIdentity"/> for datasets and columns; a suite object is its server's instance id and its own name). <paramref name="UnknownUpstream"/> is true where the owning
/// product cannot say what feeds this object.
/// </summary>
public sealed record LineageNode(string Id, NodeKind Kind, string Name, bool UnknownUpstream = false, IReadOnlyDictionary<string, string>? Properties = null)
{
    public IReadOnlyDictionary<string, string> PropertyMap => Properties ?? new Dictionary<string, string>();

    /// <summary>The description its definition gives it (<see cref="LineageDescriptions"/>), or null: never an empty string.</summary>
    public string? Description => Properties is not null && Properties.TryGetValue(LineageDescriptions.DescriptionKey, out var d) && !string.IsNullOrWhiteSpace(d) ? d : null;

    /// <summary>The owner its definition names, or null.</summary>
    public string? Owner => Properties is not null && Properties.TryGetValue(LineageDescriptions.OwnerKey, out var o) && !string.IsNullOrWhiteSpace(o) ? o : null;
}

/// <summary>
/// Data flowing from <paramref name="From"/> to <paramref name="To"/>. <paramref name="Detail"/> is the kind's own word (the transform of a <c>derives</c>: identity, expression, aggregate). <paramref name="Node"/> names the definition the edge
/// belongs to, as a node of the dependency graph (<c>&lt;project&gt;/&lt;kind&gt;:&lt;name&gt;</c> in a package, <c>dbdatakit://&lt;deployment&gt;/...</c> once a Runner serves it), or null when no definition's node is known for it.
/// </summary>
public sealed record LineageEdge(string From, string To, EdgeKind Kind, Granularity Granularity, Confidence Confidence, string? Detail = null, string? Node = null)
{
    /// <summary>
    /// The <see cref="Detail"/> of a key edge: a <c>derives</c> from the column of a surrogate key in the model that owns it to a column that holds that key, because the model's query calls the key.
    /// <paramref name="role"/> is the column's name when it is not the key's own (<c>key as order_date_key</c>).
    /// </summary>
    public static string KeyDetail(string? role) => role is null ? "key" : $"key as {role}";

    /// <summary>What names the edge: its ends and kind. Two edges with one key are one edge.</summary>
    public string Key => $"{From}\n{To}\n{Kind}";

    /// <summary>The key as a fixed-length text, for a store that indexes it.</summary>
    public string KeyHash => Hash(Key);

    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

/// <summary>
/// What happened along an edge when it ran: when, how it ended and how many rows moved (null when the product does not count). <paramref name="Late"/> says the edge is overdue by its product's own expectation of how often it runs
/// (<see cref="LineageFreshness"/>, the rule <c>Overdue</c> of <c>DbDataKit.Monitoring</c>); it is worked out when a server answers and is not stored.
/// </summary>
public sealed record EdgeRun(string From, string To, EdgeKind Kind, DateTimeOffset At, RunOutcome Outcome, long? Rows = null, bool Late = false)
{
    public string EdgeKey => $"{From}\n{To}\n{Kind}";
}

/// <summary>A graph that has a cycle in it, or an edge to a node it does not have.</summary>
public sealed class LineageGraphException(string message, Exception? inner = null) : Exception(message, inner);
