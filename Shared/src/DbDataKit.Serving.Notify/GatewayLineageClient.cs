using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using DbDataKit.Lineage;
using DbDataKit.Web.Trust;

namespace DbDataKit.Serving.Notify;

/// <summary>
/// How a server reaches the lineage of the Gateways it is linked with: <c>GET /api/v1/lineage</c> on each link, as the server itself (its suite certificate, as for <see cref="DataChangeNotifier"/>; the
/// Gateway lets a peer the policy gives its area <c>lineage</c> read it, without the names of the readers), keeping the nodes it serves (<c>definitions</c>). Build's apply asks it before a column is dropped or retyped, with
/// <see cref="CompatibilityCheck"/>. With no link the answer is empty and nothing is unreachable: a server linked to no Gateway has no readers there. A Gateway that does not answer is named in <see cref="GatewayLineageResult.Unreachable"/> and never skipped silently.
/// </summary>
public sealed class GatewayLineageClient(IGatewayLinks links, Func<GatewayLink, CancellationToken, Task<HttpMessageHandler>> handler, TimeSpan? callTimeout = null) : IGatewayLineage
{
    public async Task<GatewayLineageResult> FetchAsync(CancellationToken ct = default)
    {
        IReadOnlyList<GatewayLink> all;
        try { all = links.All(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new GatewayLineageResult([], [("gateways", $"the list of linked Gateways could not be read: {ex.Message}")]);
        }

        var definitions = new List<(string, IReadOnlyList<DependencyNode>)>();
        var unreachable = new List<(string, string)>();
        foreach (var link in all)
        {
            try { definitions.Add((link.Name, await FetchOneAsync(link, ct).ConfigureAwait(false))); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IncompatibleServerException or LineageGraphException or InvalidOperationException or System.Text.Json.JsonException or FormatException)
            {
                if (ct.IsCancellationRequested) throw;
                unreachable.Add((link.Name, ex is InvalidOperationException or LineageGraphException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}"));
            }
        }

        return new GatewayLineageResult(definitions, unreachable);
    }

    private async Task<IReadOnlyList<DependencyNode>> FetchOneAsync(GatewayLink link, CancellationToken ct)
    {
        using var http = new HttpClient(await handler(link, ct).ConfigureAwait(false)) { BaseAddress = link.Url, Timeout = callTimeout ?? TimeSpan.FromSeconds(20) };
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

        return LineageJson.ReadDefinitions(JsonNode.Parse(text));
    }
}
