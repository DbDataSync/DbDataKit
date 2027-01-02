using System.Data;
using System.Data.Common;
using DbDataKit.Dialect;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;

namespace DbDataKit.Sync.Drivers.Generic;

/// <summary>
/// The <see cref="ISegmentValueBinder"/> a <see cref="GenericDriver"/> falls back to when its
/// <see cref="GenericDriverSpec"/> supplies none.
/// <para>
/// Every existing binder (<c>MsSqlValueBinding</c>, <c>PostgresValueBinding</c>) types its parameter
/// through the provider's own enum (<c>SqlDbType</c>, <c>NpgsqlDbType</c>) because "no common ancestor"
/// is exactly right — but a provider's generic <see cref="DbProviderFactory.CreateParameter"/> plus the
/// BCL's <see cref="System.Data.DbType"/> *is* a common ancestor, just a coarser one. Routing a native
/// type through the dialect's own <see cref="SqlDialect.ReadColumnType"/> — a table that already
/// exists for provisioning — and from there to <see cref="DbType"/> gets a typed, index-seekable
/// parameter for any engine with a working <see cref="DbProviderFactory"/>, at the cost of the
/// precision a provider-specific enum carries (no distinction between <c>Npgsql</c>'s
/// <c>Numeric</c>/<c>Money</c>, no <c>tinyint(1)</c>-is-boolean branching). That loss is exactly the
/// signal for when to write a compiled driver instead.
/// </para>
/// </summary>
public sealed class GenericValueBinder(SqlDialect dialect, DbProviderFactory providerFactory) : ISegmentValueBinder
{
    public DbParameter CreateParameter(string name, string rawValue, ColumnMetadata column)
    {
        try
        {
            var (dbType, value) = ColumnValueParser.Parse(dialect, column, rawValue);
            var parameter = providerFactory.CreateParameter()
                ?? throw new InvalidOperationException("The provider factory did not produce a parameter.");
            parameter.ParameterName = name;
            parameter.DbType = dbType;
            parameter.Value = value;
            return parameter;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            throw new InvalidOperationException(
                $"Segment bound '{rawValue}' is not a valid value for column '{column.Name}' " +
                $"({column.NativeType}): {ex.Message}", ex);
        }
    }
}
