namespace DbDataKit.Lineage;

/// <summary>The nodes each linked Gateway group serves (the <c>definitions</c> of its lineage), and the groups that did not answer (a name and why), so a caller can warn of what it could not check instead of passing it silently.</summary>
public sealed record GatewayLineageResult(IReadOnlyList<(string Server, IReadOnlyList<DependencyNode> Nodes)> Definitions, IReadOnlyList<(string Server, string Why)> Unreachable);

/// <summary>
/// Where a step that would remove a column asks which nodes read it: the nodes the Gateways the caller is linked with serve. The host of the step gives it (a server's <c>GatewayLineageClient</c>), so a library that only asks the
/// question, such as Build's apply, references no Gateway client.
/// </summary>
public interface IGatewayLineage
{
    Task<GatewayLineageResult> FetchAsync(CancellationToken ct = default);
}
