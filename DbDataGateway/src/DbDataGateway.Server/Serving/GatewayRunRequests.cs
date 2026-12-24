using DbDataKit.RunRequests;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Hosting;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// The Gateway's outbox of run requests to its linked Runner group (<see cref="RunRequestOutbox"/>), composed from what the Gateway holds: its state, the
/// Runner group <c>gateway/link.yaml</c> of its configuration copy names (read again at each call, so a link the console changes is followed), its group
/// as its suite certificate names it, and its suite certificate and outbound list for the calls; the linked group's instances are added to the outbound checks by the Gateway itself.
/// Design: docs/suite-trust.md#a-gateway-group-asks-its-runner-group-to-run-a-task
/// </summary>
public static class GatewayRunRequests
{
    public static RunRequestOutbox Create(IServiceProvider services)
    {
        var copy = services.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>();
        var trust = services.GetRequiredService<SuiteTrustService>();
        var link = GatewayLinkConfig.Open(copy);
        var gate = services.GetRequiredService<Management.GatewayOutboundParts>().Gate;
        return new RunRequestOutbox(services.GetRequiredService<DbDataKit.State.StateDatabase>(), State.GatewayState.ServiceId, () => GroupOf(trust.Folder),
            () => Followed(gate, RunnerLink.Of(GatewayLinkConfig.Runners(link))),
            RunnerCalls.Handler(trust.Client, gate),
            log: services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.RunRequests"));
    }

    /// <summary>The reason the Gateway's outbound checks give for the instances of its linked Runner group, which it adds itself.</summary>
    public const string LinkedRunnerGroup = "the linked Runner group";

    /// <summary>
    /// Makes the instances of <paramref name="link"/> the destinations the Gateway adds itself for its linked Runner group, in place of those it had, so a
    /// limited outbound list needs no entry for them and a group the link no longer names leaves the checks. Returns <paramref name="link"/>.
    /// </summary>
    public static RunnerLink? Followed(DbDataKit.Outbound.OutboundGate gate, RunnerLink? link)
    {
        gate.Reset(LinkedRunnerGroup, link is null ? [] : link.Addresses.Select(DbDataKit.Outbound.OutboundDestination.FromUri).OfType<DbDataKit.Outbound.OutboundDestination>());
        return link;
    }

    /// <summary>The Gateway's group as its suite certificate names it; the default group before it joined.</summary>
    public static string GroupOf(SuiteTrustFolder folder)
    {
        using var certificate = folder.Certificate();
        return certificate is not null && SuiteCertificates.NameOf(certificate)?.Group is { } group ? group : State.GatewayState.DefaultGroup;
    }
}

/// <summary>The sender of the outbox, running while the Gateway runs.</summary>
public sealed class GatewayRunRequestSender(RunRequestOutbox outbox) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => outbox.RunAsync(stoppingToken);
}
