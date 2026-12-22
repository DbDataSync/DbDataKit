using System.Text.Json.Nodes;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Serving.Notify;

/// <summary>A Gateway a server tells of data changes and asks for lineage: its address, and the name it has in logs and screens (the address's host and port).</summary>
public sealed record GatewayLink(string Name, Uri Url)
{
    /// <summary>The link to the Gateway at <paramref name="url"/>.</summary>
    public static GatewayLink At(Uri url) => new(url.IsDefaultPort ? url.Host : url.Authority, url);
}

/// <summary>Where a server finds the Gateways it is linked with. The Runner reads them from its group's settings (<c>gateways</c> in <c>runner.yaml</c>).</summary>
public interface IGatewayLinks
{
    IReadOnlyList<GatewayLink> All();
}

/// <summary>The links of a list of addresses, read each time they are asked for; an address that is not https is left out.</summary>
public sealed class GatewayLinkList(Func<IReadOnlyList<string>?> addresses) : IGatewayLinks
{
    public IReadOnlyList<GatewayLink> All() =>
        [.. (addresses() ?? []).Select(a => Uri.TryCreate(a, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? GatewayLink.At(url) : null).OfType<GatewayLink>()];
}

/// <summary>
/// How a server calls a linked Gateway: over mutual TLS with its own suite certificate, taking only a server whose certificate is a Gateway's, and with
/// the management API's version check. The Gateway decides by the published policy whether this server's group may call it in the area of the call
/// (<see cref="SuiteAccess"/>); no token is sent.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
public static class GatewayCalls
{
    /// <summary>What a call to a Gateway takes of its certificate: a Gateway of any group (the address chose which).</summary>
    public static SuiteExpectation Expect { get; } = SuiteExpectation.Of(SuiteKinds.Gateway);

    /// <summary>The area of a data-change notice on a Gateway, as the policy's rules name it.</summary>
    public const string DataArea = "data";

    /// <summary>The area of a Gateway's lineage, as the policy's rules name it.</summary>
    public const string LineageArea = "lineage";

    /// <summary>A handler for one call to a Gateway, presenting <paramref name="client"/>'s certificate; with <paramref name="outbound"/>, every connection is checked by the server's outbound gate under <paramref name="operation"/> first.</summary>
    public static Func<GatewayLink, CancellationToken, Task<HttpMessageHandler>> Handler(SuiteClient client, DbDataKit.Outbound.OutboundGate? outbound = null, string? operation = null) =>
        async (_, ct) =>
        {
            var socket = await client.HandlerAsync(Expect, ct: ct).ConfigureAwait(false);
            return new ManagementVersionHandler(outbound is null ? socket : outbound.CreateHttpHandler(operation ?? "gateway", socket));
        };
}

/// <summary>
/// The Gateways a server is linked with and what its notifier did, on the server's management API: <c>GET {prefix}/gateways</c> (viewer) lists the
/// links (name, address) and the notifier's counters. The links themselves are a setting of the server's group, changed where its other settings are.
/// </summary>
public static class GatewayLinkApi
{
    public static void Map(IEndpointRouteBuilder app, string prefix, IGatewayLinks links, Func<IDataChangeNotifier?> notifier)
    {
        app.MapGet(prefix.TrimEnd('/') + "/gateways", (HttpContext context) =>
        {
            if (!ManagementAuthorization.Authorize(context.ManagementToken(), ServerRole.Viewer).Allowed) return Results.Json(new { error = "This needs the viewer role." }, statusCode: StatusCodes.Status403Forbidden);
            return Results.Json(Describe(links, notifier()));
        });
    }

    /// <summary>The document of <c>GET .../gateways</c>.</summary>
    public static JsonObject Describe(IGatewayLinks links, IDataChangeNotifier? notifier)
    {
        var stats = notifier?.Stats;
        return new JsonObject
        {
            ["gateways"] = new JsonArray([.. links.All().Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["url"] = p.Url.AbsoluteUri })]),
            ["notifications"] = stats is null ? null : new JsonObject
            {
                ["sent"] = stats.Sent, ["not_served"] = stats.NotServed, ["retried"] = stats.Retried, ["failed"] = stats.Failed,
                ["last_sent_at"] = stats.LastSentAt, ["last_failure_at"] = stats.LastFailureAt, ["last_failure"] = stats.LastFailure,
            },
        };
    }
}
