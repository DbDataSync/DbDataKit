using DbDataKit.Sync.Core.Config;

namespace DbDataKit.Sync.Core.Sql;

/// <summary>The dialect of each built-in driver, by its type: what statements and column types are written in without opening a connection. A descriptor or plugin driver's dialect is not known offline.</summary>
public static class BuiltInSqlDialects
{
    private static readonly IReadOnlyDictionary<string, SqlDialect> ByDriver = new Dictionary<string, SqlDialect>(StringComparer.OrdinalIgnoreCase)
    {
        [DriverIds.MsSql] = MsSqlDialect.Instance,
        [DriverIds.Postgres] = PostgresDialect.Instance,
        [DriverIds.MySql] = MySqlDialect.Instance,
        [DriverIds.Oracle] = OracleDialect.Instance,
        [DriverIds.DuckDb] = DuckDbDialect.Instance,
    };

    /// <summary>The dialect of a driver type, or null when it is not a built-in one.</summary>
    public static SqlDialect? Find(string driverType) => ByDriver.GetValueOrDefault(driverType);
}
