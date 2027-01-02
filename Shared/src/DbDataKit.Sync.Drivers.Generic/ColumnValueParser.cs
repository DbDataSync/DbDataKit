using System.Data;
using System.Globalization;
using DbDataKit.Dialect;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;

namespace DbDataKit.Sync.Drivers.Generic;

/// <summary>
/// Reads a value written as text in a configuration, such as a segment's bound or a column's default, as a value of a column's type.
/// </summary>
public static class ColumnValueParser
{
    /// <summary>
    /// <paramref name="raw"/> as a value of <paramref name="column"/>'s type, read through <paramref name="dialect"/>, with the ADO.NET type that binds it. A type the dialect does not read keeps the
    /// text. A text that is not a value of the type throws <see cref="FormatException"/>, <see cref="OverflowException"/> or <see cref="ArgumentException"/>.
    /// </summary>
    public static (DbType Type, object Value) Parse(SqlDialect dialect, ColumnMetadata column, string raw)
    {
        var type = dialect.ReadColumnType(column.NativeType).Result ?? DbDataKit.Dialect.CanonicalType.Unmappable;
        return (type.Kind, type.Unsigned == true) switch
        {
            (CanonicalKind.Boolean, _) => (DbType.Boolean, ParseBool(raw)),
            (CanonicalKind.Int8, false) => (DbType.SByte, sbyte.Parse(raw, CultureInfo.InvariantCulture)),
            (CanonicalKind.Int8, true) => (DbType.Byte, byte.Parse(raw, CultureInfo.InvariantCulture)),
            (CanonicalKind.Int16, false) => (DbType.Int16, short.Parse(raw, CultureInfo.InvariantCulture)),
            // Providers rarely take the unsigned DbTypes, so a 16-, 32- or 64-bit unsigned value is bound as the next wider signed type.
            (CanonicalKind.Int16, true) => (DbType.Int32, (int)ushort.Parse(raw, CultureInfo.InvariantCulture)),
            (CanonicalKind.Int32, false) => (DbType.Int32, int.Parse(raw, CultureInfo.InvariantCulture)),
            (CanonicalKind.Int32, true) => (DbType.Int64, (long)uint.Parse(raw, CultureInfo.InvariantCulture)),
            (CanonicalKind.Int64, false) => (DbType.Int64, long.Parse(raw, CultureInfo.InvariantCulture)),
            (CanonicalKind.Int64, true) => (DbType.Decimal, (decimal)ulong.Parse(raw, CultureInfo.InvariantCulture)),
            (CanonicalKind.Decimal, _) => (DbType.Decimal, decimal.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture)),
            (CanonicalKind.Float, _) => (DbType.Single, float.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture)),
            (CanonicalKind.Double, _) => (DbType.Double, double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture)),
            (CanonicalKind.Date, _) => (DbType.Date, DateOnly.FromDateTime(ParseDateTime(raw))),
            (CanonicalKind.Time, _) => (DbType.Time, TimeSpan.Parse(raw, CultureInfo.InvariantCulture)),
            (CanonicalKind.Timestamp, _) when type.TimeZone == true =>
                (DbType.DateTimeOffset, DateTimeOffset.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)),
            (CanonicalKind.Timestamp, _) => (DbType.DateTime2, DateTime.SpecifyKind(ParseDateTime(raw), DateTimeKind.Unspecified)),
            (CanonicalKind.Guid, _) => (DbType.Guid, Guid.Parse(raw)),
            (CanonicalKind.Binary, _) => (DbType.Binary, ParseBinary(raw)),
            // String, Json, Xml, Unmappable and anything future: text is always a valid value, even when it is not the column's real type.
            _ => (DbType.String, raw),
        };
    }

    private static bool ParseBool(string raw) => raw switch
    {
        "1" or "t" or "true" or "TRUE" => true,
        "0" or "f" or "false" or "FALSE" => false,
        _ => bool.Parse(raw),
    };

    private static DateTime ParseDateTime(string raw) =>
        DateTime.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static byte[] ParseBinary(string raw) =>
        Convert.FromHexString(raw.StartsWith("\\x", StringComparison.Ordinal) ? raw[2..]
            : raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? raw[2..] : raw);
}
