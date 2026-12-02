using System.Text.Json;
using DbDataKit.Sql.Polyglot;

namespace DbDataBuild.Sql;

/// <summary>Outcome of one native call. Status 0 is success; otherwise <see cref="Error"/> holds the engine's message.</summary>
public sealed record PolyglotOutcome(int Status, string? Data, string? Error)
{
    public bool Ok => Status == 0;
}

public sealed record PolyglotValidation(bool Valid, string ErrorsJson, int Status, string? Error);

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

/// <summary>
/// Build's facade over polyglot-sql, kept with its own types over the shared library <see cref="PolyglotSql"/>: the canonical dialect's statements get Build's parse hints
/// (<see cref="DbDataBuild.Core.SqlParseHints"/>) before they are parsed or analysed. Copies native strings, frees native memory, never throws on engine errors.
/// </summary>
public static class Polyglot
{
    public static string PinnedCommit => PolyglotSql.PinnedCommit;

    public static bool IsAvailable() => PolyglotSql.IsAvailable();

    /// <summary>Library version.</summary>
    public static string Version() => PolyglotSql.Version();

    public static IReadOnlyList<string> DialectNames() => PolyglotSql.DialectNames();

    public static PolyglotOutcome Transpile(string sql, string from, string to, string optionsJson = "{}") =>
        Of(PolyglotSql.Transpile(sql, from, to, optionsJson));

    /// <summary>Transpile a single statement and return its SQL, or the failing outcome.</summary>
    public static (PolyglotOutcome Outcome, string? Sql) TranspileOne(string sql, string from, string to, string optionsJson = "{}")
    {
        var o = Transpile(sql, from, to, optionsJson);
        if (!o.Ok) return (o, null);
        using var doc = JsonDocument.Parse(o.Data!);
        var items = doc.RootElement.EnumerateArray().Select(e => e.GetString()!).ToList();
        return items.Count == 1 ? (o, items[0]) : (new PolyglotOutcome(5, o.Data, $"Expected one statement, got {items.Count}."), null);
    }

    public static PolyglotOutcome Parse(string sql, string dialect) => Of(PolyglotSql.Parse(dialect == Dialects.Canonical ? DbDataBuild.Core.SqlParseHints.ForParser(sql) : sql, dialect));
    public static PolyglotOutcome Generate(string astJson, string dialect) => Of(PolyglotSql.Generate(astJson, dialect));
    public static PolyglotOutcome Format(string sql, string dialect) => Of(PolyglotSql.Format(sql, dialect));
    public static PolyglotOutcome OutputColumns(string sql, string dialect) => Of(PolyglotSql.OutputColumns(dialect == Dialects.Canonical ? DbDataBuild.Core.SqlParseHints.ForParser(sql) : sql, dialect));
    public static PolyglotOutcome AnalyzeQuery(string sql, string optionsJson = "{}") => Of(PolyglotSql.AnalyzeQuery(DbDataBuild.Core.SqlParseHints.ForParser(sql), optionsJson));

    public static PolyglotValidation Validate(string sql, string dialect, string optionsJson = "{}")
    {
        var r = PolyglotSql.Validate(sql, dialect, optionsJson);
        return new(r.Valid, r.ErrorsJson, r.Status, r.Error);
    }

    private static PolyglotOutcome Of(PolyglotResult r) => new(r.Status, r.Data, r.Error);
}
