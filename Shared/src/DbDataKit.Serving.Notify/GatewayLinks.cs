using System.Text.Json.Nodes;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Serving.Notify;

/// <summary>
/// A Gateway group a server tells of data changes and asks for lineage: its address, the group its certificate must name, the name it has in logs
/// and screens (the address's host and port), and the address of each of the group's instances, <see cref="Url"/>'s first. A call to the group goes to
/// an instance that answers (<see cref="GatewayCalls.Handler"/>).
/// </summary>
public sealed record GatewayLink(string Name, Uri Url, string Group) : IGroupInstances
{
    /// <summary>The link to the Gateway of <paramref name="address"/>.</summary>
    public static GatewayLink Of(SuiteAddress address) => new(address.Url.IsDefaultPort ? address.Url.Host : address.Url.Authority, address.Url, address.Group);

    /// <summary>The address of each instance of the group, <see cref="Url"/>'s first; <see cref="Url"/> alone when the link names one.</summary>
    public IReadOnlyList<Uri> Addresses
    {
        get => _addresses is { Count: > 0 } held ? held : [Url];
        init => _addresses = [.. value.DistinctBy(RegisteredInstance.Authority, StringComparer.OrdinalIgnoreCase)];
    }

    private readonly IReadOnlyList<Uri>? _addresses;

    string IGroupInstances.GroupKey => SuiteKinds.Gateway + "/" + Group;

    /// <summary>What a call to the Gateway takes of its certificate: a Gateway of the link's group.</summary>
    public SuiteExpectation Expect => SuiteExpectation.Exactly(SuiteKinds.Gateway, Group);
}

/// <summary>Where a server finds the Gateways it is linked with. The Runner reads them from its group's settings (<c>gateways</c> in <c>runner.yaml</c>).</summary>
public interface IGatewayLinks
{
    IReadOnlyList<GatewayLink> All();
}

/// <summary>
/// The links of a list of entries (<c>gateway/edge https://gw.example.com:7810</c>), read each time they are asked for: one link per Gateway group, in the
/// order of each group's first entry, whose further entries are the addresses of the group's other instances. An entry that is not one is left out (the
/// setting's check names it).
/// </summary>
public sealed class GatewayLinkList(Func<IReadOnlyList<string>?> entries) : IGatewayLinks
{
    public IReadOnlyList<GatewayLink> All() =>
        [.. (entries() ?? []).Select(e => SuiteAddress.Parse(e, SuiteKinds.Gateway).Address).OfType<SuiteAddress>()
            .GroupBy(a => a.Group, StringComparer.Ordinal)
            .Select(g => GatewayLink.Of(g.First()) with { Addresses = [.. g.Select(a => a.Url)] })];
}

/// <summary>
/// How a server calls a linked Gateway: over mutual TLS with its own suite certificate, taking only a server whose certificate is a Gateway's, and with
/// the management API's version check. A call goes to the instance of the group that answered last, and on to the next while one cannot be connected
/// to (<see cref="GroupAddressHandler"/>). The Gateway decides by the published policy whether this server's group may call it in the area of the call
/// (<see cref="SuiteAccess"/>); no token is sent.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
public static class GatewayCalls
{
    /// <summary>A handler for one call to a Gateway, presenting <paramref name="client"/>'s certificate; with <paramref name="outbound"/>, every connection is checked by the server's outbound gate under <paramref name="operation"/> first.</summary>
    public static Func<GatewayLink, CancellationToken, Task<HttpMessageHandler>> Handler(SuiteClient client, DbDataKit.Outbound.OutboundGate? outbound = null, string? operation = null) =>
        ToAnyInstance(async (link, ct) =>
        {
            var socket = await client.HandlerAsync(link.Expect, ct: ct).ConfigureAwait(false);
            socket.ConnectTimeout = GroupAddressHandler.ConnectTimeout;
            return new ManagementVersionHandler(outbound is null ? socket : outbound.CreateHttpHandler(operation ?? "gateway", socket));
        });

    /// <summary>
    /// Handlers that send a call to a link's address on to an instance of its group that answers (<see cref="GroupAddressHandler"/>), each over a handler
    /// <paramref name="oneInstance"/> makes. The instance of each group that answered last is kept across the calls, so the next call goes there first.
    /// </summary>
    public static Func<GatewayLink, CancellationToken, Task<HttpMessageHandler>> ToAnyInstance(Func<GatewayLink, CancellationToken, Task<HttpMessageHandler>> oneInstance)
    {
        var live = new GroupAddresses();
        return async (link, ct) => new GroupAddressHandler(await oneInstance(link, ct).ConfigureAwait(false), () => link, live);
    }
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
            ["gateways"] = new JsonArray([.. links.All().Select(p => (JsonNode)new JsonObject
            {
                ["name"] = p.Name, ["url"] = p.Url.AbsoluteUri, ["group"] = p.Group,
                ["addresses"] = new JsonArray([.. p.Addresses.Select(a => (JsonNode)JsonValue.Create(a.AbsoluteUri))]),
            })]),
            ["notifications"] = stats is null ? null : new JsonObject
            {
                ["sent"] = stats.Sent, ["not_served"] = stats.NotServed, ["retried"] = stats.Retried, ["failed"] = stats.Failed,
                ["last_sent_at"] = stats.LastSentAt, ["last_failure_at"] = stats.LastFailureAt, ["last_failure"] = stats.LastFailure,
            },
        };
    }
}
