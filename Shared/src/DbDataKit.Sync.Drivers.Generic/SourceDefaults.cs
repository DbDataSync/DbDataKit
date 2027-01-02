using DbDataKit.Dialect;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;

namespace DbDataKit.Sync.Drivers.Generic;

/// <summary>
/// The value a column's default writes for a source that lacks the column: the text of <see cref="ColumnMapping.Default"/> read as the type of the target column (as the mapping's column cache
/// has it), else of the source column, else as text.
/// Design: DbDataSync/docs/replication-concepts.md#a-source-that-does-not-match
/// </summary>
public static class SourceDefaults
{
    /// <summary>The value, or null for <see cref="ColumnMapping.DefaultNull"/>. A default that is not a value of the type throws <see cref="FormatException"/>, <see cref="OverflowException"/> or <see cref="ArgumentException"/>.</summary>
    public static object? Value(TableMappingConfig mapping, ColumnMapping column, SqlDialect? sourceDialect, SqlDialect? targetDialect)
    {
        if (column.Default is not { } raw)
            return null;

        static CachedColumn? Find(IEnumerable<CachedColumn> columns, string name) =>
            columns.FirstOrDefault(c => c.NativeType.Length > 0 && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

        var (dialect, cached) = Find(mapping.TargetColumns, column.TargetColumn) is { } t && targetDialect is not null
            ? (targetDialect, t)
            : (sourceDialect, Find(mapping.SourceColumns, column.SourceColumn));
        if (dialect is null || cached is null)
            return raw;

        var (_, value) = ColumnValueParser.Parse(dialect, cached.ToColumnMetadata(), raw);
        // a reader gives a date as a date and time, which every staging provider takes
        return value is DateOnly date ? date.ToDateTime(TimeOnly.MinValue) : value;
    }
}
