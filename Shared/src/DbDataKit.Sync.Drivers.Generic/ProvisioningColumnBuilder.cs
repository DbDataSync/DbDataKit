using DbDataKit.Dialect;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Core.Sql;

namespace DbDataKit.Sync.Drivers.Generic;

/// <summary>
/// Turns a mapping's <see cref="ColumnMapping"/> list plus the source's introspected
/// <see cref="ColumnMetadata"/> into the <see cref="ProvisioningColumn"/> list a
/// <see cref="ProvisioningActions.CreateTargetTable"/> request carries — shared by
/// the provisioning plan (<c>dbdatasync provisioning plan</c>, the Workspace's preview) and
/// <c>DbDataKit.Sync.Engine.RunExecutor</c> (the automatic <c>CreateTargetTableIfMissing</c> path), so the
/// column a run creates unattended is never computed by a second code path than the one an operator
/// previewed.
/// </summary>
public static class ProvisioningColumnBuilder
{
    /// <summary>
    /// <paramref name="sourceColumns"/> with the mapped columns this source lacks and the mapping allows it to lack: the ones with a default, and every one when a source that does not match is
    /// left out (<see cref="SourceMismatch.Skip"/>). Each is taken from the mapping's column cache, or else declared by its <see cref="ColumnMapping.TargetType"/>, so the target's shape is the mapping's
    /// whichever source it is planned from. A column with neither is not added, and <see cref="Build"/> refuses it.
    /// Design: DbDataSync/docs/replication-concepts.md#a-source-that-does-not-match
    /// </summary>
    public static IReadOnlyList<ColumnMetadata> WithLacking(IReadOnlyList<ColumnMetadata> sourceColumns, TableMappingConfig mapping)
    {
        var present = sourceColumns.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<ColumnMetadata>();
        foreach (var column in mapping.ColumnMappings.Where(c => string.IsNullOrEmpty(c.Relationship) && (c.HasDefault || SourceMismatch.Skips(mapping))))
        {
            if (!present.Add(column.SourceColumn))
                continue;
            if (mapping.SourceColumns.FirstOrDefault(c => string.Equals(c.Name, column.SourceColumn, StringComparison.OrdinalIgnoreCase)) is { } cached)
                added.Add(cached.ToColumnMetadata() with { Name = column.SourceColumn });
            else if (column.TargetType is { Length: > 0 })
                added.Add(new ColumnMetadata(column.SourceColumn, "", IsNullable: true, IsPrimaryKey: false, IsIdentity: false));
        }

        return added.Count == 0 ? sourceColumns : [.. sourceColumns, .. added];
    }

    public static (IReadOnlyList<ProvisioningColumn> Columns, IReadOnlyList<string> Warnings) Build(
        SqlDialect sourceDialect, IReadOnlyList<ColumnMetadata> sourceColumns, IReadOnlyList<ColumnMapping> columnMappings)
    {
        var byName = sourceColumns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var columns = new List<ProvisioningColumn>();

        foreach (var mapping in columnMappings)
        {
            if (!byName.TryGetValue(mapping.SourceColumn, out var sourceColumn))
                throw new InvalidOperationException(
                    $"Source column '{mapping.SourceColumn}' was not found while planning provisioning."
                    + (mapping.HasDefault ? " State the column's targetType, so the target's column can be declared from a source that lacks it." : ""));

            // Never recreated on the target: DbDataSync writes explicit values into every column it
            // writes, and an identity column there would need every write to bracket itself with
            // SET IDENTITY_INSERT or OVERRIDING SYSTEM VALUE. The column still gets created — just
            // plain — so the warning is the only place this decision is visible.
            if (sourceColumn.IsIdentity)
                warnings.Add(
                    $"Column '{mapping.TargetColumn}': the source's identity/generated column is created " +
                    "plain — DbDataSync writes explicit values into the target.");

            var read = sourceDialect.ReadColumnType(sourceColumn.NativeType);
            var canonical = read is { IsMapped: true, Result: { } type } ? type : CanonicalType.Unmappable;
            columns.Add(new ProvisioningColumn(
                mapping.TargetColumn, canonical, sourceColumn.IsNullable || mapping.DefaultNull, sourceColumn.IsPrimaryKey,
                mapping.TargetType, mapping.Renames, sourceColumn.KeyOrdinal, read.Fidelity == Fidelity.Exact ? null : read.Note));
        }

        return (columns, warnings);
    }

    /// <summary>
    /// The columns with the mapping's source column first, when it declares one: not null, of its stated type (a text column of <see cref="SourceColumnConfig.DefaultLength"/>
    /// characters when none is stated), and the first column of the key when the table has one, so two sources' rows with the same key are two rows.
    /// Design: DbDataSync/docs/replication-concepts.md#many-sources-into-one-table
    /// </summary>
    public static IReadOnlyList<ProvisioningColumn> WithSourceColumn(IReadOnlyList<ProvisioningColumn> columns, SourceColumnConfig? sourceColumn)
    {
        if (sourceColumn is null)
            return columns;
        var keyed = columns.Any(c => c.IsPrimaryKey);
        var ordered = keyed && columns.Where(c => c.IsPrimaryKey).All(c => c.KeyOrdinal > 0);
        return
        [
            new ProvisioningColumn(sourceColumn.Name, CanonicalType.String(SourceColumnConfig.DefaultLength), IsNullable: false, IsPrimaryKey: keyed, sourceColumn.Type, KeyOrdinal: ordered ? 1 : 0),
            .. columns.Select(c => ordered && c.IsPrimaryKey ? c with { KeyOrdinal = c.KeyOrdinal + 1 } : c),
        ];
    }
}
