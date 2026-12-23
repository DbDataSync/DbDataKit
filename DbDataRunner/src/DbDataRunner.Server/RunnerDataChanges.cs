using DbDataKit.Runner.Execution;
using DbDataKit.Trust;
using DbDataKit.Serving.Notify;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Logging;

namespace DbDataRunner.Server;

/// <summary>
/// The Runner's producer of <c>data.changed/1</c>: when a task's run ends, the datasets it reported writing with the DbDataKit.Jobs library's <c>run.Lineage(reads, writes)</c> are told to the Gateways the group is linked with
/// (<c>gateways</c> in the group's <c>runner.yaml</c>; the console's Link writes it). A write line that is a dataset identity (<c>engine://server/database.schema.table</c>, what
/// <c>LineageIdentity.Dataset</c> gives, the name a Gateway's graph holds) is sent; a free-text name a task chose for a table, and an outside system (<c>external://</c>), are not: no Gateway serves them. The server calls as itself with its suite certificate
/// (a run has no person), the Gateway takes it when the policy lets the Runner's group call its area <c>data</c>, delivery never changes the run, and a runner with no link sends nothing.
/// </summary>
public sealed class RunnerDataChanges(IDataChangeNotifier notifier, IGatewayLinks links)
{
    public const string Product = "runner";

    public IDataChangeNotifier Notifier => notifier;

    public IGatewayLinks Links => links;

    /// <summary>
    /// The notifier of a runner: it calls the Gateways <paramref name="links"/> names with the runner's suite certificate (<paramref name="client"/>). With <paramref name="outbound"/>,
    /// each call to a Gateway goes through the server's outbound gate.
    /// </summary>
    public static RunnerDataChanges Create(IGatewayLinks links, SuiteClient client, ILogger? log = null, DataChangeNotifierOptions? options = null, DbDataKit.Outbound.OutboundGate? outbound = null) =>
        new(new DataChangeNotifier(Product, links, GatewayCalls.Handler(client, outbound, RunnerOutbound.GatewayNotifyOperation), log, options), links);

    /// <summary>Whether a line a task reported is a dataset identity (<c>namespace/name</c> with a scheme) rather than a free-text name or an outside system.</summary>
    public static bool IsDataset(string line) =>
        line.Length is > 0 and <= DbDataKit.Serving.DataChangedMessage.MaxLength && line.Contains("://", StringComparison.Ordinal) && !line.StartsWith("external://", StringComparison.Ordinal)
        && !line.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) && line.IndexOf('/', line.IndexOf("://", StringComparison.Ordinal) + 3) > 0;

    /// <summary>A run ended: tells the serving groups the datasets it reported writing. Never throws and never waits for the network.</summary>
    public void Completed(TaskRunResult result)
    {
        try
        {
            if (result.Lineage is not { Count: > 0 } lines) return;
            var datasets = lines.SelectMany(l => l.Writes).Select(w => w.Trim()).Where(IsDataset).Distinct(StringComparer.Ordinal).ToList();
            if (datasets.Count == 0) return;
            notifier.Publish(datasets.Select(d => new DataChange(d, result.RunId.ToString())));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // the run is over: not telling the groups is a counted failure of the notifier, never an error of the run
        }
    }
}

/// <summary>An <see cref="ITaskRunner"/> that tells the serving groups what the runs of its inner runner wrote, after each one ends (<see cref="RunnerDataChanges"/>).</summary>
internal sealed class DataChangeRunner(ITaskRunner inner, RunnerDataChanges changes) : ITaskRunner
{
    public async Task<TaskRunResult> RunAsync(TaskRunRequest request, CancellationToken ct = default)
    {
        var result = await inner.RunAsync(request, ct).ConfigureAwait(false);
        changes.Completed(result);
        return result;
    }
}
