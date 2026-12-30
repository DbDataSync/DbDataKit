using DbDataKit.Delivery;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.Secrets;
using DbDataKit.State;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataRunner.Server;

/// <summary>
/// The Runner's own alerts: a task of the group whose last run failed, told by the group's leading instance (the running one that started first), and each instance's own stale link to the
/// console. They go through the group's outbox and the delivery channels in <c>alerting/</c> of the Runner's configuration folder.
/// Design: docs/alerts.md
/// </summary>
public sealed class RunnerAlerts(ServerAlerter alerter) : BackgroundService
{
    /// <summary>What raises and sends the alerts.</summary>
    public ServerAlerter Alerter => alerter;

    /// <summary>The Runner's alerts over its state, its links and its engine.</summary>
    public static RunnerAlerts Create(RunnerSettings settings, StateDatabase state, LinkBook links, RunnerHost engine, DbDataKit.Outbound.OutboundGate? outbound, ILogger? log, TimeProvider? time = null) =>
        new(new ServerAlerter(settings.Volume, state, "runner", Environment.MachineName, ServerAlertFolder.RunnerKinds, links, new EngineSecrets(engine),
            connections: name => Held(state, engine.ConnectionsDirectory, name),
            runs: new RunHistoryAlertSource(new RunStore(state, RunnerNames.EngineService), time),
            leads: () => Leads(state, engine),
            feed: new NotificationFeedStore(state, RunnerNames.ServiceId),
            outbound: outbound is null ? null : (host, port) => outbound.Check(DeliveryService.OutboundOperation, host, port),
            releaseChannels: () => settings.ReleaseChannelsNow(), time: time, log: log));

    // the runner's own file of the name answers before the copy the console handed over, as for a run
    private static string? Held(StateDatabase state, string directory, string name) =>
        new[] { ".yaml", ".yml" }.Select(e => Path.Combine(directory, name + e)).FirstOrDefault(File.Exists) is { } file ? File.ReadAllText(file) : new ConnectionCopies(state).Get(name)?.Definition;

    // the running instance of the group that started first; before the engine has registered itself, none
    private static bool Leads(StateDatabase state, RunnerHost engine) =>
        engine.InstanceId is { } own && new RunnerInstances(state).ListLive(engine.Lease).OrderBy(i => i.StartedAt).ThenBy(i => i.Id).FirstOrDefault()?.Id == own;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => alerter.RunAsync(stoppingToken);

    private sealed class EngineSecrets(RunnerHost engine) : ISecretResolver
    {
        public ValueTask<SecretValue> ResolveAsync(SecretRef reference, CancellationToken ct = default) =>
            (engine.SecretResolver ?? throw new InvalidOperationException("The runner's engine has not started, so no secret can be read yet.")).ResolveAsync(reference, ct);
    }
}
