namespace DbDataBuild.Sql;

/// <summary>Maps DbDataBuild targets to polyglot dialect names. DuckDB is the canonical dialect.</summary>
public static class Dialects
{
    public const string Canonical = "duckdb";

    public static string ForTarget(string target) => target switch
    {
        "sqlserver" => "tsql",
        "fabric" => "fabric",
        "postgres" => "postgresql",
        "oracle" => "oracle",
        "spark" => "spark",
        "bigquery" => "bigquery",
        _ => throw new ArgumentException($"Unknown target `{target}`.", nameof(target)),
    };
}
