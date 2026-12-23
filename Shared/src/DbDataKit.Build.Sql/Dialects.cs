using EngineNames = DbDataKit.Dialect.EngineNames;
using PolyglotDialectNames = DbDataKit.Dialect.PolyglotDialectNames;

namespace DbDataKit.Build.Sql;

/// <summary>Maps DbDataBuild targets to polyglot dialect names. DuckDB is the canonical dialect.</summary>
public static class Dialects
{
    public const string Canonical = EngineNames.DuckDb;

    public static string ForTarget(string target) => target switch
    {
        EngineNames.SqlServer => "tsql",
        EngineNames.Fabric => EngineNames.Fabric,
        EngineNames.Postgres => PolyglotDialectNames.PostgreSql,
        EngineNames.Oracle => EngineNames.Oracle,
        "spark" => "spark",
        "bigquery" => "bigquery",
        _ => throw new ArgumentException($"Unknown target `{target}`.", nameof(target)),
    };
}
