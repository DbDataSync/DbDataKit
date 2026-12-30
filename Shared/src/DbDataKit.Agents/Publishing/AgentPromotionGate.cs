using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Agents.Evaluation;
using DbDataKit.State;

namespace DbDataKit.Agents.Publishing;

/// <summary>
/// The evaluation check of a promotion of an agent from one runner group to another: the version promoted should have been evaluated in the channel it is read from, on the source group, with a score at least the minimum set for the agent in
/// the channel it goes to (<see cref="EvaluationGate"/>). The score is read from the source group's kept evaluations (<c>GET agents/{name}/evaluations?channel=&amp;version=</c>), so the check is of the version that moves, evaluated on the
/// model its channel binds there. A version below the minimum, or never evaluated, gives a warning the person confirms before the promotion goes on. With no minimum set, nothing is read.
/// Design: docs/agent-tools.md#evaluation-on-a-runner
/// </summary>
public static class AgentPromotionGate
{
    /// <summary>The code of a promotion held for the person to confirm the evaluation's warning.</summary>
    public const string Code = "evaluation";

    /// <summary>The warning that names the score (or says the version was never evaluated) when <paramref name="request"/> promotes an agent whose evaluation does not reach <paramref name="minimum"/>; null for another kind, with no minimum, or at the minimum.</summary>
    public static async Task<string?> WarningAsync(IDefinitionsLink source, PromoteRequest request, decimal? minimum, CancellationToken ct)
    {
        if (request.Kind != AgentDefinitions.Agent || minimum is null) return null;
        var name = Uri.EscapeDataString(request.Name);
        var version = request.Version ?? await ServedAsync(source, request, name, ct);
        var latest = await LatestAsync(source, name, request.FromChannel, version, ct);
        return EvaluationGate.Warning(request.Name, $"version {version} of {request.FromChannel} on {source.Name}", request.ToChannel, minimum,
            (decimal?)latest?["score"], (int?)latest?["passed"], (int?)latest?["total"]);
    }

    private static async Task<int> ServedAsync(IDefinitionsLink source, PromoteRequest request, string name, CancellationToken ct)
    {
        var described = await ReadAsync(source, $"definitions/{AgentDefinitions.Agent}/{name}", ct);
        var head = (described?["channels"] as JsonArray ?? []).FirstOrDefault(c => (string?)c?["channel"] == request.FromChannel);
        return head?["active"]?.GetValue<int>() is > 0 and var active
            ? active
            : throw new DefinitionPromotionException($"agent '{request.Name}' has no active version in channel '{request.FromChannel}' of {source.Name} to promote.", 409, "refused");
    }

    private static async Task<JsonObject?> LatestAsync(IDefinitionsLink source, string name, string channel, int version, CancellationToken ct)
    {
        var runs = await ReadAsync(source, $"agents/{name}/evaluations?channel={Uri.EscapeDataString(channel)}&version={version}", ct);
        return (runs?["runs"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault();
    }

    private static async Task<JsonObject?> ReadAsync(IDefinitionsLink link, string path, CancellationToken ct)
    {
        using var response = await link.SendAsync(HttpMethod.Get, path, null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new DefinitionPromotionException($"{link.Name} refused to say how agent evaluations scored ({(int)response.StatusCode}): {(body.Length > 0 ? body : response.ReasonPhrase)}", (int)response.StatusCode);
        return JsonNode.Parse(body) as JsonObject;
    }
}
