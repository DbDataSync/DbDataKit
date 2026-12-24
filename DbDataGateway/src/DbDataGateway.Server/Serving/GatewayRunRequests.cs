using DbDataKit.RunRequests;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Hosting;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// The Gateway's outbox of run requests to its linked Runner group (<see cref="RunRequestOutbox"/>), composed from what the Gateway holds: its state, the
/// Runner group <c>gateway/link.yaml</c> of its configuration copy names (read again at each call, so a link the console changes is followed), its group
/// as its suite certificate names it, and its suite certificate and outbound list for the calls.
/// Design: docs/suite-trust.md#a-gateway-group-asks-its-runner-group-to-run-a-task
/// </summary>
public static class GatewayRunRequests
{
    public static RunRequestOutbox Create(IServiceProvider services)
    {
        var copy = services.GetRequiredService<DbDataKit.Config.Git.LocalConfigCopy>();
        var trust = services.GetRequiredService<SuiteTrustService>();
        var link = GatewayLinkConfig.Open(copy);
        return new RunRequestOutbox(services.GetRequiredService<DbDataKit.State.StateDatabase>(), State.GatewayState.ServiceId, () => GroupOf(trust.Folder),
            () => RunnerLink.Of(GatewayLinkConfig.Runners(link)),
            RunnerCalls.Handler(trust.Client, services.GetRequiredService<Management.GatewayOutboundParts>().Gate),
            log: services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataGateway.RunRequests"));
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
