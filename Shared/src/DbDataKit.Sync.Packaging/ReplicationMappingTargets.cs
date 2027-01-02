using DbDataKit.Sync.Core.Config;

namespace DbDataKit.Sync.Packaging;

/// <summary>One column of the table a mapping writes: its name, its type as the target engine writes it, and whether it takes null.</summary>
public sealed record MappingTargetColumn(string Name, string Type, bool Nullable);

/// <summary>
/// One table a mapping writes, as a run would create it: the target connection, the slot it becomes in the set's package, its engine, the schema and table, the columns and the key. A mapping with several targets
/// writes one of these for each.
/// </summary>
public sealed record MappingTarget(string Connection, string Slot, string Engine, string Schema, string Table, IReadOnlyList<MappingTargetColumn> Columns, IReadOnlyList<string> Key);

/// <summary>
/// The tables a mapping writes, worked out from the repository alone, with no connection: the same shape the package's node of the mapping carries (<see cref="ReplicationSetNodes"/>), from the mapping's column cache.
/// A mapping whose cache is empty has no columns here; a target whose connection is not configured is left out.
/// Design: docs/lineage.md#the-node-description
/// </summary>
public static class ReplicationMappingTargets
{
    public static IReadOnlyList<MappingTarget> Describe(ReplicationTaskConfig task, TableMappingConfig mapping, IReadOnlyDictionary<string, ConnectionConfig> connections)
    {
        var copied = ReplicationSetNodes.CopiedColumns(mapping);
        ConnectionConfig? source = mapping.Sources.Count == 0 ? null
            : connections.GetValueOrDefault(EndpointResolution.ResolveSource(task, mapping.Sources[0]).ConnectionName);
        var targets = new List<MappingTarget>();
        foreach (var target in mapping.Targets)
        {
            var at = EndpointResolution.ResolveTarget(task, target);
            if (!connections.TryGetValue(at.ConnectionName, out var connection)) continue;
            var (columns, key) = ReplicationSetNodes.Shape(task, mapping, copied, source, connection);
            targets.Add(new MappingTarget(connection.Name, ReplicationSetPackage.SlotNameOf(connection.Name), DbDataKit.Sync.Core.Sql.DriverFailures.EngineFor(connection.DriverType).Value, target.Schema, target.Table, columns, key));
        }
        return targets;
    }
}
