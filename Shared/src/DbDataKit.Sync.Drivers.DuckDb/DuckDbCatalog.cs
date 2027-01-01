using System.Data.Common;
using DbDataKit.Metadata;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;

namespace DbDataKit.Sync.Drivers.DuckDb;

/// <summary>
/// A DuckDB table's columns through the shared <see cref="DuckDbCatalogReader"/>: the full type text DuckDB reports (<c>DECIMAL(18,3)</c>,
/// <c>VARCHAR</c>) and the primary key in key order. The staging table and the writers read the target's columns from the mapping's cache; this
/// answers the one live question the writers still ask of a target.
/// </summary>
internal sealed class DuckDbCatalog : ITableCatalog
{
    public static DuckDbCatalog Instance { get; } = new();

    private DuckDbCatalog() { }

    public Task<IReadOnlyList<ColumnMetadata>> GetColumnsAsync(
        DbConnection connection, string schema, string table, CancellationToken cancellationToken) =>
        SharedCatalog.ColumnsAsync(
            new DuckDbCatalogReader(connection, options: SharedCatalog.OptionsFor(connection)),
            string.IsNullOrWhiteSpace(schema) ? "main" : schema, table, cancellationToken);
}
