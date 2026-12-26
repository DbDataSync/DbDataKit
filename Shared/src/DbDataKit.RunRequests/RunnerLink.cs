using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.RunRequests;

/// <summary>
/// The Runner group a Gateway group is linked with, as <c>gateway/link.yaml</c> names it (<see cref="GatewayLinkConfig"/>): the group, and the management
/// address of each of its instances, the first one's first. A call to the group goes to an instance that answers (<see cref="RunnerCalls.Handler"/>).
/// </summary>
public sealed record RunnerLink(string Group, IReadOnlyList<Uri> Addresses) : IGroupInstances
{
    /// <summary>The link the entries of <c>runners</c> give; null when they name no Runner group.</summary>
    public static RunnerLink? Of(IReadOnlyList<SuiteAddress> runners) =>
        runners.Count == 0 ? null : new RunnerLink(runners[0].Group, [.. runners.Where(r => r.Group == runners[0].Group).Select(r => r.Url).DistinctBy(RegisteredInstance.Authority, StringComparer.OrdinalIgnoreCase)]);

    /// <summary>The address a call to the group is addressed to: its first instance's.</summary>
    public Uri Url => Addresses[0];

    /// <summary>The group as messages name it.</summary>
    public string Name => $"the Runner group {Group}";

    string IGroupInstances.GroupKey => SuiteKinds.Runner + "/" + Group;

    /// <summary>What a call to the group takes of its certificate: a Runner of the link's group.</summary>
    public SuiteExpectation Expect => SuiteExpectation.Exactly(SuiteKinds.Runner, Group);
}

/// <summary>
/// How a Gateway calls its linked Runner group: over mutual TLS with its own suite certificate, taking only a server whose certificate is a Runner of the
/// linked group, with the management API's version check, and, with an outbound gate, every connection checked against the Gateway's outbound list. A call
/// goes to the instance that answered last, and on to the next while one cannot be connected to (<see cref="GroupAddressHandler"/>). The Runner decides by
/// the published policy whether the Gateway's group may call its area <c>runs</c>; no token is sent.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
public static class RunnerCalls
{
    /// <summary>The name of the Gateway's outbound operation for these calls, as its outbound audit names a refusal.</summary>
    public const string Operation = "runner.run-request";

    /// <summary>Handlers for calls to a Runner group, presenting <paramref name="client"/>'s certificate.</summary>
    public static Func<RunnerLink, CancellationToken, Task<HttpMessageHandler>> Handler(SuiteClient client, DbDataKit.Outbound.OutboundGate? outbound = null)
    {
        var live = new GroupAddresses();
        return async (link, ct) =>
        {
            var socket = await client.HandlerAsync(link.Expect, ct: ct).ConfigureAwait(false);
            socket.ConnectTimeout = GroupAddressHandler.ConnectTimeout;
            HttpMessageHandler inner = new ManagementVersionHandler(outbound is null ? socket : outbound.CreateHttpHandler(Operation, socket));
            return new GroupAddressHandler(inner, () => link, live);
        };
    }
}
