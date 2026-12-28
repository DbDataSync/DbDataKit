namespace DbDataKit.Dialect;

/// <summary>
/// The port each database engine listens on when a connection names none, the one place these ports are written. The outbound list of a
/// connection (<c>ConnectionDestinations.Stored</c>), the engine registry's <c>DefaultPort</c> and lineage's dataset names read them from here.
/// </summary>
public static class EnginePorts
{
    /// <summary>SQL Server's port, also Fabric's warehouse.</summary>
    public const int SqlServer = 1433;

    /// <summary>PostgreSQL's port.</summary>
    public const int Postgres = 5432;

    /// <summary>MySQL's port, also MariaDB's.</summary>
    public const int MySql = 3306;

    /// <summary>The Oracle listener's port.</summary>
    public const int Oracle = 1521;

    /// <summary>
    /// The usual port of <paramref name="engine"/> (a name or an alias, in any case); null for an engine that has none: a file (DuckDB, SQLite),
    /// a driver or service that names its own address (ODBC, Flight SQL), or an engine the suite does not know.
    /// </summary>
    /// <example><c>Usual("mssql")</c> is 1433, <c>Usual("postgres")</c> 5432, <c>Usual("duckdb")</c> null.</example>
    public static int? Usual(string? engine) => string.IsNullOrWhiteSpace(engine) ? null : EngineNames.Canonical(engine) switch
    {
        EngineNames.SqlServer or EngineNames.Fabric => SqlServer,
        EngineNames.Postgres => Postgres,
        EngineNames.MySql or EngineNames.MariaDb => MySql,
        EngineNames.Oracle => Oracle,
        _ => null,
    };
}
