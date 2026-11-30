using System.Data.Common;
using System.Globalization;
using Apache.Arrow;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Dialect;
using DbDataKit.Dialect.Arrow;
using DbDataKit.Metadata;
using DbDataKit.Transfer;

namespace DbDataKit.Connectors;

/// <summary>
/// Reads the rows of a <see cref="DbDataReader"/> as Arrow record batches. Each column's canonical type comes from the type the driver reports (<see cref="ClrCanonicalMap"/>) and its Arrow type from the canonical table (<see cref="ArrowTypeMap"/>);
/// a column whose type has no Arrow form travels as text. Column names are made unique, as an Arrow schema read by name needs: an empty name becomes <c>column1</c> by its position, a repeated one gets <c>_2</c>, <c>_3</c>.
/// </summary>
internal sealed class ArrowRowReader
{
    private readonly TransferSchema _schema;
    private readonly Func<object, object?>[] _values;

    private ArrowRowReader(TransferSchema schema, Func<object, object?>[] values)
    {
        _schema = schema;
        _values = values;
        Schema = new RowDataBatch(schema, []).AsArrow().Schema;
    }

    public Schema Schema { get; }

    public static ArrowRowReader Plan(DbDataReader reader)
    {
        var described = reader.CanGetColumnSchema() ? reader.GetColumnSchema() : null;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var columns = new List<TransferColumn>();
        var values = new List<Func<object, object?>>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var column = described?[i];
            var clr = reader.GetFieldType(i);
            // a driver that hands binary values out as streams (DuckDB's blobs) is read as bytes
            var type = typeof(Stream).IsAssignableFrom(clr) ? CanonicalType.Binary() : ClrCanonicalMap.FromClr(clr, reader.GetDataTypeName(i), column?.NumericPrecision, column?.NumericScale).Result!;
            if (!ArrowTypeMap.ToArrow(type).IsMapped || type.Kind == CanonicalKind.Decimal && type.Precision > 38) type = CanonicalType.String();
            columns.Add(new TransferColumn(UniqueName(reader.GetName(i), i, names), type, column?.AllowDBNull ?? true));
            values.Add(ValueOf(type));
        }

        return new ArrowRowReader(new TransferSchema(columns), [.. values]);
    }

    /// <summary>The next batch of at most <paramref name="rows"/> rows, or null when the reader is at its end.</summary>
    public async Task<RecordBatch?> ReadAsync(DbDataReader reader, int rows, CancellationToken cancellationToken)
    {
        var batch = new List<object?[]>(Math.Min(rows, 1024));
        while (batch.Count < rows && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new object?[_values.Length];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : _values[i](reader.GetValue(i));
            batch.Add(row);
        }

        return batch.Count == 0 ? null : new RowDataBatch(_schema, batch).AsArrow();
    }

    /// <summary>A catalog shape as the API describes it: the columns as Arrow fields with the database's own type in their metadata.</summary>
    public static DatabaseCatalogEntry Entry(TableShape shape)
    {
        var fields = shape.Columns.OrderBy(c => c.Ordinal).Select(c =>
        {
            var arrow = ArrowTypeMap.ToArrow(c.Type);
            var type = arrow.IsMapped && !(c.Type.Kind == CanonicalKind.Decimal && c.Type.Precision > 38) ? arrow.Result! : Apache.Arrow.Types.StringType.Default;
            return new Field(c.Name, type, c.Nullable, [new KeyValuePair<string, string>(DatabaseApi.NativeTypeKey, c.NativeType)]);
        });
        var kind = shape.Table.Kind == TableKind.View ? DatabaseObjectKind.View : DatabaseObjectKind.Table;
        return new DatabaseCatalogEntry(shape.Table.Catalog, shape.Table.Schema, shape.Table.Name, kind, new Schema(fields, null), shape.PrimaryKey?.Columns ?? []);
    }

    private static byte[] Bytes(Stream stream)
    {
        using (stream)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }

    private static string UniqueName(string name, int ordinal, HashSet<string> taken)
    {
        var baseName = string.IsNullOrEmpty(name) ? "column" + (ordinal + 1).ToString(CultureInfo.InvariantCulture) : name;
        var candidate = baseName;
        for (var n = 2; !taken.Add(candidate); n++) candidate = baseName + "_" + n.ToString(CultureInfo.InvariantCulture);
        return candidate;
    }

    /// <summary>The value the canonical contract holds for a column of <paramref name="type"/> (<see cref="ClrContract"/>), from what the driver gave.</summary>
    private static Func<object, object?> ValueOf(CanonicalType type) => type.Kind switch
    {
        CanonicalKind.Date => v => v switch { DateTime d => DateOnly.FromDateTime(d), DateTimeOffset o => DateOnly.FromDateTime(o.DateTime), _ => v },
        CanonicalKind.Time => v => v switch
        {
            TimeSpan t when t >= TimeSpan.Zero && t < TimeSpan.FromDays(1) => TimeOnly.FromTimeSpan(t),
            TimeSpan => throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "time-out-of-range"), "A time value is outside one day (00:00 to 24:00), which a time of day cannot hold: read it as text or as an interval in the query."),
            _ => v,
        },
        CanonicalKind.String => v => v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture),
        CanonicalKind.Binary => v => v is Stream stream ? Bytes(stream) : v,
        _ => v => v,
    };
}
