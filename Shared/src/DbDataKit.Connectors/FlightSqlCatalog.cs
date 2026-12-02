using System.Runtime.CompilerServices;
using Apache.Arrow;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.FlightSql;

namespace DbDataKit.Connectors;

/// <summary>
/// The catalog of a Flight SQL server through the protocol's metadata calls (<see cref="FlightSqlMetadataReader"/>): <c>GetTables</c> with each table's Arrow schema, then <c>GetPrimaryKeys</c> for each table. The columns are the server's
/// Arrow fields as they are, each with its type name under <see cref="DatabaseApi.NativeTypeKey"/>. A call the server does not offer reads as nothing: no tables, or no primary key.
/// </summary>
internal static class FlightSqlCatalog
{
    /// <summary>The field metadata key a Flight SQL server may put a column's type name in, as its database names it.</summary>
    private const string TypeNameKey = "ARROW:FLIGHT:SQL:TYPE_NAME";

    public static async IAsyncEnumerable<DatabaseCatalogEntry> ReadAsync(FlightSqlConnection connection, DatabaseCatalogRequest request, TimeSpan timeout, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var reader = new FlightSqlMetadataReader(connection);
        // the filters are LIKE patterns with no escape the protocol defines, so a name is passed as it is and compared exactly below
        var tables = await reader.TablesAsync(null, request.Schema, request.Table, includeSchema: true, timeout, cancellationToken).ConfigureAwait(false) ?? [];
        foreach (var table in tables)
        {
            if (table.Name is not { Length: > 0 } name || KindOf(table.Type) is not { } kind) continue;
            if (request.Schema is not null && table.Schema != request.Schema) continue;
            if (request.Table is not null && name != request.Table) continue;
            var key = await reader.PrimaryKeysAsync(table.Catalog, table.Schema, name, timeout, cancellationToken).ConfigureAwait(false) ?? [];
            yield return new DatabaseCatalogEntry(table.Catalog, table.Schema, name, kind, Columns(table.ReadSchema()),
                key.OrderBy(k => k.Sequence ?? int.MaxValue).Select(k => k.Column).ToList());
        }
    }

    /// <summary>A table or a view by the server's table type; a system table, a temporary one or another kind is not one the catalog lists.</summary>
    internal static DatabaseObjectKind? KindOf(string type)
    {
        var upper = type.Trim().ToUpperInvariant();
        if (upper.Contains("SYSTEM", StringComparison.Ordinal) || upper.Contains("TEMPORARY", StringComparison.Ordinal)) return null;
        if (upper.Contains("VIEW", StringComparison.Ordinal)) return DatabaseObjectKind.View;
        return upper.Contains("TABLE", StringComparison.Ordinal) ? DatabaseObjectKind.Table : null;
    }

    private static Schema Columns(Schema? schema) => new(
        (schema?.FieldsList ?? []).Select(f =>
        {
            var native = f.Metadata is { } m && m.TryGetValue(TypeNameKey, out var named) && !string.IsNullOrEmpty(named) ? named : ArrowValues.NativeTypeName(f.DataType);
            return new Field(f.Name, f.DataType, f.IsNullable, [new KeyValuePair<string, string>(DatabaseApi.NativeTypeKey, native)]);
        }), null);
}
