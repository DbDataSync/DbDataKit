using DbDataKit.Delivery;
using DbDataKit.Monitoring;
using DbDataKit.State;
using DbDataGateway.Server.State;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataGateway.Server.Hosting;

/// <summary>
/// The Gateway's own alerts: each instance's stale link to the console, sent through the group's outbox and the delivery channels in <c>alerting/</c> of the Gateway's configuration folder, each with the connection the console handed the Gateway,
/// so it reaches a person while the console is down. It takes only the messages of server alerts from the outbox, which the subscriptions share.
/// Design: docs/alerts.md
/// </summary>
public sealed class GatewayAlerts(ServerAlerter alerter) : BackgroundService
{
    /// <summary>What raises and sends the alerts.</summary>
    public ServerAlerter Alerter => alerter;

    /// <summary>The Gateway's alerts over its configuration folder, its state and its links.</summary>
    public static GatewayAlerts Create(string configurationFolder, StateDatabase state, LinkBook links, DbDataKit.Secrets.ISecretResolver secrets, DbDataKit.Outbound.OutboundGate? outbound = null,
        Func<DbDataKit.Dialect.ReleaseChannelList>? releaseChannels = null, ILogger? log = null, TimeProvider? time = null) =>
        new(new ServerAlerter(configurationFolder, state, "gateway", Environment.MachineName, ServerAlertFolder.GatewayKinds, links, secrets,
            connections: name => Management.GatewayConnectionCopies.In(state).Get(name)?.Definition,
            feed: new NotificationFeedStore(state, GatewayState.ServiceId),
            outbound: outbound is null ? null : (host, port) => outbound.Check(DeliveryService.OutboundOperation, host, port),
            releaseChannels: releaseChannels, time: time, log: log));

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => alerter.RunAsync(stoppingToken);
}
