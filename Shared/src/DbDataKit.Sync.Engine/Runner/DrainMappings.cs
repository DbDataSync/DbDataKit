using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Sync.Core.Config;

namespace DbDataKit.Sync.Engine.Runner;

/// <summary>
/// The mappings a drain is limited to (<see cref="DrainInput.Mappings"/>). It narrows <c>run_all</c>, so there is one way to ask for a pass now; a mapping of a <c>Continuous</c> replication cannot be named, since the
/// replication's own drain keeps it current. Each refusal is a permanent failure of the run, naming the mapping.
/// </summary>
internal static class DrainMappings
{
    /// <summary>The named mappings, each once and in name order; null when the run is not limited.</summary>
    public static IReadOnlyList<string>? Resolve(DrainInput input, ConfigRepository config)
    {
        if (input.Mappings is not { } given) return null;
        var named = given.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (named.Count == 0) throw Refuse("`mappings` names no mapping. Name at least one, or leave it out to run every mapping.", null);
        var list = string.Join(", ", named.Select(n => $"'{n}'"));
        if (!input.RunAll) throw Refuse($"`mappings` ({list}) narrows `run_all`, and this run has no `run_all`: give `run_all` too.", named[0]);

        var known = config.ListTableMappings(input.Replication).ToHashSet(StringComparer.Ordinal);
        if (named.FirstOrDefault(n => !known.Contains(n)) is { } unknown)
            throw Refuse($"The replication '{input.Replication}' has no mapping '{unknown}'.", unknown);
        if (config.LoadReplicationTask(input.Replication).Scheduling.Mode == ScheduleMode.Continuous)
            throw Refuse($"The mapping {list} cannot be run on its own: the replication '{input.Replication}' is Continuous, and its own drain keeps it current.", named[0]);
        return named;
    }

    private static TaskFailureException Refuse(string message, string? mapping) => new(TaskFailureKind.Permanent, message, mapping);
}
