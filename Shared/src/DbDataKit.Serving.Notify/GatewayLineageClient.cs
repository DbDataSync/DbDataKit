using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using DbDataKit.Lineage;
using DbDataKit.Web.Trust;

namespace DbDataKit.Serving.Notify;

/// <summary>The graphs of the linked Gateways that answered, and the ones that did not (a name and why), so a caller can refuse a step it cannot check instead of passing it.</summary>
public sealed record GatewayLineageResult(IReadOnlyList<(string Server, LineageGraph Graph)> Graphs, IReadOnlyList<(string Server, string Why)> Unreachable);

/// <summary>
/// How a server reaches the lineage of the Gateways it is linked with: <c>GET /api/v1/lineage</c> on each link, as the server itself (its suite certificate, as for <see cref="DataChangeNotifier"/>; the
/// Gateway lets a peer the policy gives its area <c>lineage</c> read its graph, without the names of the readers). Build's apply asks it before a column is dropped or retyped, with <see cref="ContractGuard"/>. With no link the answer is
/// empty and nothing is unreachable: a server linked to no Gateway has no published consumers to protect. A Gateway that does not answer is named in <see cref="GatewayLineageResult.Unreachable"/> and never skipped silently.
/// </summary>
public sealed class GatewayLineageClient(IGatewayLinks pairings, Func<GatewayLink, CancellationToken, Task<HttpMessageHandler>> handler, TimeSpan? callTimeout = null)
{
    public async Task<GatewayLineageResult> FetchAsync(CancellationToken ct = default)
    {
        IReadOnlyList<GatewayLink> all;
        try { all = pairings.All(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new GatewayLineageResult([], [("gateways", $"the list of linked Gateways could not be read: {ex.Message}")]);
        }

        var graphs = new List<(string, LineageGraph)>();
        var unreachable = new List<(string, string)>();
        foreach (var pairing in all)
        {
            try { graphs.Add((pairing.Name, await FetchOneAsync(pairing, ct).ConfigureAwait(false))); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IncompatibleServerException or LineageGraphException or InvalidOperationException or System.Text.Json.JsonException or FormatException)
            {
                if (ct.IsCancellationRequested) throw;
                unreachable.Add((pairing.Name, ex is InvalidOperationException or LineageGraphException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}"));
            }
        }

        return new GatewayLineageResult(graphs, unreachable);
    }

    private async Task<LineageGraph> FetchOneAsync(GatewayLink pairing, CancellationToken ct)
    {
        using var http = new HttpClient(await handler(pairing, ct).ConfigureAwait(false)) { BaseAddress = pairing.Url, Timeout = callTimeout ?? TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/lineage");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = "";
            try { detail = (string?)(JsonNode.Parse(text) as JsonObject)?["error"] ?? ""; } catch (System.Text.Json.JsonException) { }
            throw new InvalidOperationException($"it answered {(int)response.StatusCode}{(detail.Length > 0 ? " " + detail : "")}");
        }

        return LineageJson.Read(JsonNode.Parse(text));
    }
}
