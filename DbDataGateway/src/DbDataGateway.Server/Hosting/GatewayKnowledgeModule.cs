using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Serving;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.Hosting;

/// <summary>
/// Runs the <c>knowledge</c> module on this instance (<see cref="GatewayKnowledge"/>): a pass every <see cref="GatewayOptions.DefinitionPollSeconds"/> stages the knowledge projects the channel has staged, activates the ones every live instance has
/// ready and embeds what the served versions lack. A pass that cannot read the state is logged and the next one tries again; what is served stays.
/// </summary>
public sealed class GatewayKnowledgeModule(GatewayKnowledge knowledge, DbDataKit.Serving.IServingServices services, IOptionsMonitor<GatewayOptions> options, ILogger<GatewayKnowledgeModule> log) : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await knowledge.StartAsync(services, cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await knowledge.DrainAsync(cancellationToken);
        await base.StopAsync(cancellationToken);
        await knowledge.StopAsync(cancellationToken);
    }

    [DbDataKit.Failures.FailureEdge("each pass of the knowledge module")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var pass = await knowledge.PassAsync(stoppingToken);
                foreach (var (project, version) in pass.Activated) log.LogInformation("Knowledge project {Project} version {Version} is active: every instance has its index ready.", project, version);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException or TimeoutException or IOException)
            {
                // the state or the model could not be reached: what is served stays, and the next pass tries again from where this one stood
                DbDataKit.Failures.FailureLog.Fail(log, ex, "a pass of the knowledge module", level: LogLevel.Warning);
            }
            try { await Task.Delay(TimeSpan.FromSeconds(options.CurrentValue.DefinitionPollSeconds), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
