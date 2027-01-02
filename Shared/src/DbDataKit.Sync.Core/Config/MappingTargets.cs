using DbDataKit.Sync.Core.Sql;

namespace DbDataKit.Sync.Core.Config;

/// <summary>
/// The targets of a table mapping, each under its name. A mapping may write one source into several target databases; each pair of a source and a target runs on its own and
/// keeps its own position, so a target that fails does not hold the others back. A mapping of one target is what it always was, and its positions keep their key.
/// Design: DbDataSync/docs/replication-concepts.md#one-source-into-several-targets
/// </summary>
public static class MappingTargets
{
    /// <summary>One target of a mapping: its configured side, where it resolves, and its name.</summary>
    public sealed record Target(TableSpec Spec, TableRef At, string Name);

    /// <summary>One source and one target of a mapping: what a pass runs as when the mapping writes several targets.</summary>
    public sealed record Pair(MappingSources.Source Source, Target Target);

    /// <summary>The name of <paramref name="spec"/> in a run's log and its failures: its own <see cref="TableSpec.Name"/>, else the connection it resolves to.</summary>
    public static string NameOf(ReplicationTaskConfig task, TableSpec spec) =>
        string.IsNullOrWhiteSpace(spec.Name) ? EndpointResolution.TargetConnectionName(task, spec) : spec.Name;

    /// <summary>
    /// Every target of <paramref name="mapping"/>, in the file's order, resolved against the replication's endpoints and the connections <paramref name="connection"/> loads. A name two targets share, such as the connection of
    /// two targets on one connection, is followed by the target's schema and table, so a log line tells them apart.
    /// </summary>
    public static IReadOnlyList<Target> Of(ReplicationTaskConfig task, TableMappingConfig mapping, Func<string, ConnectionConfig> connection)
    {
        var targets = mapping.Targets.Select(t => (Spec: t, At: EndpointResolution.ResolveTarget(task, t, connection), Name: NameOf(task, t))).ToList();
        return [.. targets.Select(t => new Target(t.Spec, t.At,
            targets.Count(o => string.Equals(o.Name, t.Name, StringComparison.Ordinal)) > 1 ? $"{t.Name} ({t.At.Schema}.{t.At.Table})" : t.Name))];
    }

    /// <summary>Every pair of a source and a target of <paramref name="mapping"/>: each source in the file's order, and for each, every target in the file's order.</summary>
    public static IReadOnlyList<Pair> Pairs(ReplicationTaskConfig task, TableMappingConfig mapping, Func<string, ConnectionConfig> connection)
    {
        var targets = Of(task, mapping, connection);
        return [.. MappingSources.Of(task, mapping, connection).SelectMany(s => targets.Select(t => new Pair(s, t)))];
    }

    /// <summary>
    /// The key each position of <paramref name="mapping"/> is kept under, one for each source of a mapping of one target and one for each pair of a mapping of several targets.
    /// <paramref name="connection"/> loads a connection and <paramref name="dialectOf"/> gives the SQL dialect of a source connection, both by its name.
    /// </summary>
    public static IReadOnlyList<string> PositionKeys(ReplicationTaskConfig task, TableMappingConfig mapping, Func<string, ConnectionConfig> connection, Func<string, SqlDialect> dialectOf)
    {
        var several = mapping.Targets.Count > 1;
        var targets = several ? Of(task, mapping, connection) : [];
        var keys = new List<string>();
        foreach (var source in MappingSources.Of(task, mapping, connection))
        {
            var dialect = dialectOf(source.At.ConnectionName);
            var key = WatermarkKey.Build(source.At, dialect);
            if (several)
                keys.AddRange(targets.Select(t => WatermarkKey.ForTarget(key, t.At, dialect)));
            else
                keys.Add(key);
        }

        return keys;
    }
}
