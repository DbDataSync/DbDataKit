using DbDataKit.State;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Serving;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.State;

/// <summary>
/// Serves on this instance what the group publishes (plan 20 O03): every published definition is handed to what serves its kind when the instance
/// starts, and the change log is read again every <see cref="GatewayOptions.DefinitionPollSeconds"/>. A version that cannot be used here is logged, and the one served before keeps serving.
/// </summary>
public sealed class DefinitionFollowerService(DefinitionFollower follower, PublishedDataSources dataSources, IOptionsMonitor<GatewayOptions> options, ILogger<DefinitionFollowerService> log) : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // a data source the group stopped serving while this instance was stopped goes before the rest is applied
        dataSources.Reconcile();
        follower.Start();
        await base.StartAsync(cancellationToken);
    }

    [DbDataKit.Failures.FailureEdge("each pass of the definition follower")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(options.CurrentValue.DefinitionPollSeconds), stoppingToken); }
            catch (OperationCanceledException) { return; }
            try { follower.Poll(); }
            catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException or TimeoutException)
            {
                // the state could not be read: what is served stays, and the next poll tries again from where this one stood
                DbDataKit.Failures.FailureLog.Fail(log, ex, "reading the published definitions from the state", level: Microsoft.Extensions.Logging.LogLevel.Warning);
            }
        }
    }
}
