using DbDataKit.Dialect;
using DbDataKit.Lineage;
using DbDataKit.Metadata;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Lineage;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;

namespace DbDataKit.Sync.Packaging;

/// <summary>
/// The node of each mapping of a replication set in the package's dependency graph (<see cref="PackageNode"/>): the tables it reads with the columns it copies, the table it writes with the columns, key and types the target
/// engine names them by, and the task its runs are recorded under. Worked out from the repository alone, with no connection.
/// Design: docs/lineage.md#the-node-description
/// </summary>
internal static class ReplicationSetNodes
{
    /// <summary>The nodes of the replications' mappings. <paramref name="tasks"/> is the task each replication becomes in the package (the job its runs are recorded under).</summary>
    public static IReadOnlyList<PackageNode> Describe(SyncPackageNaming package, IReadOnlyList<SyncReplication> replications, IReadOnlyDictionary<string, ConnectionConfig> connections,
        IReadOnlyDictionary<string, string> tasks)
    {
        var nodes = new List<PackageNode>();
        foreach (var replication in replications)
            foreach (var mapping in replication.Mappings)
                nodes.Add(Describe(package, replication.Task, mapping, connections, tasks.GetValueOrDefault(replication.Task.Name)));
        return nodes;
    }

    private static PackageNode Describe(SyncPackageNaming package, ReplicationTaskConfig task, TableMappingConfig mapping, IReadOnlyDictionary<string, ConnectionConfig> connections, string? job)
    {
        var reads = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Read(ConnectionConfig connection, string? database, string schema, string table, IEnumerable<string> columns)
        {
            var id = package.Dataset(connection, database, schema, table).ToString();
            if (!reads.TryGetValue(id, out var list)) reads[id] = list = [];
            foreach (var column in columns)
                if (!list.Contains(column, StringComparer.OrdinalIgnoreCase)) list.Add(column);
        }

        var copied = CopiedColumns(mapping);
        var related = mapping.Relationships.Where(r => copied.Any(c => c.Relationship == r.Name)).ToList();
        ConnectionConfig? sourceConnection = null;
        foreach (var source in mapping.Sources)
        {
            var at = EndpointResolution.ResolveSource(task, source);
            if (!connections.TryGetValue(at.ConnectionName, out var connection)) continue;
            var primary = source == mapping.Sources[0];
            if (primary) sourceConnection = connection;
            // a hand-written query reads tables the configuration does not name, so the node does not either
            if (!string.IsNullOrWhiteSpace(source.Query)) continue;
            var joinKeys = primary ? related.SelectMany(r => r.JoinKeys.Select(k => k.LocalColumn)) : [];
            Read(connection, at.Database, source.Schema, source.Table, copied.Where(c => c.Relationship is null).Select(c => c.SourceColumn).Concat(joinKeys));
        }

        if (sourceConnection is not null)
        {
            var at = EndpointResolution.ResolveSource(task, mapping.Sources[0]);
            foreach (var relationship in related)
                Read(sourceConnection, at.Database, relationship.Schema, relationship.Table,
                    copied.Where(c => c.Relationship == relationship.Name).Select(c => c.SourceColumn).Concat(relationship.JoinKeys.Select(k => k.ForeignColumn)));
        }

        var writes = new List<TableWrite>();
        foreach (var target in mapping.Targets)
        {
            var at = EndpointResolution.ResolveTarget(task, target);
            if (!connections.TryGetValue(at.ConnectionName, out var connection)) continue;
            var (columns, key) = Shape(task, mapping, copied, sourceConnection, connection);
            writes.Add(new TableWrite(package.Dataset(connection, at.Database, target.Schema, target.Table).ToString(), [.. columns.Select(c => new WrittenColumn(c.Name, c.Type))], key));
        }

        return new PackageNode(new PackageNodeKey(package.Project, SyncLineage.MappingNodeKind, $"{task.Name}/{mapping.Name}"),
            [.. reads.Select(r => new TableRead(r.Key, r.Value))], writes, new NodeReports(Job: job));
    }

    /// <summary>The columns the mapping copies: its column list, or, when it lists none, every column of its source column cache under the same name.</summary>
    internal static IReadOnlyList<ColumnMapping> CopiedColumns(TableMappingConfig mapping) =>
        mapping.ColumnMappings.Count > 0 ? mapping.ColumnMappings : [.. mapping.SourceColumns.Select(c => new ColumnMapping { SourceColumn = c.Name, TargetColumn = c.Name })];

    /// <summary>
    /// The columns the target needs and its key, as a run would create them: the cached source columns read by the source's dialect and written by the target's (a column's chosen type as it is), with the columns the writer adds.
    /// A column whose type cannot be worked out offline (a driver whose dialect is not known, a type with no translation) takes the type the target's column cache has; one that has neither is left out.
    /// </summary>
    internal static (IReadOnlyList<MappingTargetColumn> Columns, IReadOnlyList<string> Key) Shape(ReplicationTaskConfig task, TableMappingConfig mapping, IReadOnlyList<ColumnMapping> copied,
        ConnectionConfig? source, ConnectionConfig target)
    {
        var sourceDialect = source is null ? null : BuiltInSqlDialects.Find(source.DriverType);
        var targetDialect = BuiltInSqlDialects.Find(target.DriverType);
        var primary = Metadata(mapping.SourceColumns).WithKey(mapping.PrimaryKey);
        var columns = new List<ProvisioningColumn>();
        foreach (var column in copied)
        {
            var from = column.Relationship is { } name ? Metadata(mapping.RelationshipColumns.GetValueOrDefault(name) ?? []) : primary;
            var found = from.FirstOrDefault(c => string.Equals(c.Name, column.SourceColumn, StringComparison.OrdinalIgnoreCase));
            if (found is not null && sourceDialect is not null)
                // a joined column is not part of the key of the table the mapping writes
                columns.Add(ProvisioningColumnBuilder.Build(sourceDialect, [column.Relationship is null ? found : found with { IsPrimaryKey = false, KeyOrdinal = 0 }], [column]).Columns[0]);
            else
                columns.Add(new ProvisioningColumn(column.TargetColumn, CanonicalType.Unmappable, IsNullable: true, found is { IsPrimaryKey: true }, column.TargetType, KeyOrdinal: found?.KeyOrdinal ?? 0));
        }

        var provisioned = HistorizedProvisioning.Extend(ProvisioningColumnBuilder.WithSourceColumn(columns, mapping.SourceColumn), PipelineResolution.Writer(task, mapping).Kind);
        var written = new List<MappingTargetColumn>();
        foreach (var column in provisioned)
        {
            var type = column.TypeOverride
                ?? (targetDialect is not null && column.Type.Kind != CanonicalKind.Unmappable ? targetDialect.WriteColumnType(column.Type, column.TypeNote).Sql : null)
                ?? mapping.TargetColumns.FirstOrDefault(c => string.Equals(c.Name, column.Name, StringComparison.OrdinalIgnoreCase))?.NativeType;
            if (type is not null) written.Add(new MappingTargetColumn(column.Name, type, column.IsNullable && !column.IsPrimaryKey));
        }

        var key = provisioned.Where(c => c.IsPrimaryKey).OrderBy(c => c.KeyOrdinal == 0 ? int.MaxValue : c.KeyOrdinal).Select(c => c.Name).ToList();
        return (written, key);
    }

    private static IReadOnlyList<ColumnMetadata> Metadata(IEnumerable<CachedColumn> columns) =>
        [.. columns.Select(c => new ColumnMetadata(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity) with { KeyOrdinal = c.KeyOrdinal })];
}
