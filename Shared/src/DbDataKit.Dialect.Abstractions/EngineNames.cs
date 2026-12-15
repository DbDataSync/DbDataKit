namespace DbDataKit.Dialect;

/// <summary>
/// The names of the database engines, the one place they are spelt. A connection's <c>engine</c>, a SQL dialect's id, a Build target, a
/// Gateway data source's provider and a state database's <c>engine</c> all use these names. Code compares with and passes these
/// constants, never a string of its own: <c>scripts/check_engine_names.py</c> refuses a string literal that spells one of them outside this file.
/// <para>
/// A connection may also name its engine by an alias (<see cref="Aliases"/>, such as <c>mssql</c> for <see cref="SqlServer"/>).
/// The state settings and the host's settings take only the names themselves, and refuse an alias naming the name to write.
/// </para>
/// </summary>
public static class EngineNames
{
    /// <summary>Microsoft SQL Server and Azure SQL.</summary>
    public const string SqlServer = "sqlserver";

    /// <summary>PostgreSQL.</summary>
    public const string Postgres = "postgres";

    /// <summary>DuckDB, a file or <c>:memory:</c>.</summary>
    public const string DuckDb = "duckdb";

    /// <summary>A source reached through an ODBC driver (<c>odbc:&lt;name&gt;</c> names one driver's flavour of it).</summary>
    public const string Odbc = "odbc";

    /// <summary>An Arrow Flight SQL server.</summary>
    public const string FlightSql = "flightsql";

    /// <summary>MySQL.</summary>
    public const string MySql = "mysql";

    /// <summary>MariaDB, served by the MySQL provider.</summary>
    public const string MariaDb = "mariadb";

    /// <summary>Oracle Database.</summary>
    public const string Oracle = "oracle";

    /// <summary>Microsoft Fabric's warehouse (SQL Server's dialect with Fabric's limits).</summary>
    public const string Fabric = "fabric";

    /// <summary>SQLite, the file a state database can be.</summary>
    public const string Sqlite = "sqlite";

    /// <summary>Snowflake.</summary>
    public const string Snowflake = "snowflake";

    /// <summary>Standard SQL, the dialect of a source whose engine is not known (ODBC, Flight SQL).</summary>
    public const string Ansi = "ansi";

    /// <summary>Every name, in the order above.</summary>
    public static IReadOnlyList<string> All { get; } = [SqlServer, Postgres, DuckDb, Odbc, FlightSql, MySql, MariaDb, Oracle, Fabric, Sqlite, Snowflake, Ansi];

    /// <summary>The other names a connection may give its engine, each with the name it stands for. Matched without regard to case.</summary>
    public static IReadOnlyDictionary<string, string> Aliases { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["mssql"] = SqlServer,
        ["sql-server"] = SqlServer,
        ["postgresql"] = Postgres,
        ["pgsql"] = Postgres,
        ["pg"] = Postgres,
        ["duck"] = DuckDb,
    };

    /// <summary>Whether <paramref name="name"/> is one of the names (not an alias), in any case.</summary>
    public static bool IsName(string? name) => name is not null && All.Contains(name.Trim().ToLowerInvariant());

    /// <summary>The name <paramref name="alias"/> stands for, when it is an alias.</summary>
    public static bool TryAlias(string? alias, out string name)
    {
        name = "";
        if (alias is null || !Aliases.TryGetValue(alias.Trim(), out var found)) return false;
        name = found;
        return true;
    }

    /// <summary>The name <paramref name="engine"/> means: an alias becomes its name, anything else is trimmed and lower-cased.</summary>
    public static string Canonical(string engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return TryAlias(engine, out var name) ? name : engine.Trim().ToLowerInvariant();
    }
}

/// <summary>
/// Names PostgreSQL gives its own objects that are spelt like its engine name. They are kept beside <see cref="EngineNames"/> because
/// a string spelt like an engine name is written only in that file.
/// </summary>
public static class PostgresDefaults
{
    /// <summary>The database every PostgreSQL server has, which a connection uses to create or drop another.</summary>
    public const string Database = "postgres";

    /// <summary>The superuser <c>initdb</c> makes, and the account of the official image that owns the database's files.</summary>
    public const string Superuser = "postgres";
}

/// <summary>
/// The names polyglot-sql (the SQL parser and transpiler the suite binds to) gives its dialects where one is spelt like an alias of an engine.
/// They are kept beside <see cref="EngineNames"/> because a string spelt like an engine name or an alias is written only in that file.
/// </summary>
public static class PolyglotDialectNames
{
    /// <summary>polyglot-sql's PostgreSQL dialect.</summary>
    public const string PostgreSql = "postgresql";
}
