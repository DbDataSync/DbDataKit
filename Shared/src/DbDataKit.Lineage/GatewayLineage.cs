namespace DbDataKit.Lineage;

/// <summary>The graphs of the linked Gateways that answered, and the ones that did not (a name and why), so a caller can refuse a step it cannot check instead of passing it.</summary>
public sealed record GatewayLineageResult(IReadOnlyList<(string Server, LineageGraph Graph)> Graphs, IReadOnlyList<(string Server, string Why)> Unreachable);

/// <summary>
/// Where a step that would remove a column asks who reads it: the lineage of the Gateways the caller is linked with. The host of the step gives it (a server's <c>GatewayLineageClient</c>), so a library that only asks the
/// question, such as Build's apply, references no Gateway client.
/// </summary>
public interface IGatewayLineage
{
    Task<GatewayLineageResult> FetchAsync(CancellationToken ct = default);
}
