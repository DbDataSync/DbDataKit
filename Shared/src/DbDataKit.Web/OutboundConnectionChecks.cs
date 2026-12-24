using DbDataKit.Outbound;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Web.Trust;

/// <summary>
/// A service's connections checked against its outbound list: at the start, after every change of the list (on this instance or read from the group's state) and after a connection changes. What the
/// check finds is kept for the settings card and the service's health, and each problem newly found is told to <paramref name="flagged"/> once, for the audit.
/// Design: Shared/src/DbDataKit.Outbound/README.md#connections-and-data-sources
/// </summary>
/// <param name="check">Finds the problems now (<c>ConnectionDestinations.Problems</c> over the service's connections and the list its gate uses).</param>
/// <param name="flagged">Records a problem the previous check did not have.</param>
/// <param name="what">What the warning calls the checked connections ("The runner's connections", "The Gateway's data sources").</param>
/// <param name="log">Where a check that could not run is logged, with its exception.</param>
public sealed class OutboundConnectionChecks(Func<IReadOnlyList<OutboundConnectionProblem>> check, Action<OutboundConnectionProblem> flagged, string what, ILogger? log = null)
{
    private readonly Lock _running = new();
    private IReadOnlyList<OutboundConnectionProblem> _current = [];

    /// <summary>The problems the last check found.</summary>
    public IReadOnlyList<OutboundConnectionProblem> Current => Volatile.Read(ref _current);

    /// <summary>Checks again; one check at a time, so a problem is recorded once.</summary>
    public void Run()
    {
        lock (_running)
        {
            IReadOnlyList<OutboundConnectionProblem> found;
            try { found = check(); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Data.Common.DbException)
            {
                // recovery: the connections could not be read now: the problems found before stay shown, and the next change checks again
                log?.LogWarning(ex, "{What} could not be checked against the outbound list.", what);
                return;
            }

            var before = Current.ToHashSet();
            Volatile.Write(ref _current, found);
            foreach (var problem in found.Where(p => !before.Contains(p))) flagged(problem);
        }
    }
}
