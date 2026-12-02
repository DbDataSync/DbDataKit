using System.Text.Json;

namespace DbDataKit.Sql.Polyglot;

/// <summary>Outcome of one native call. Status 0 is success; otherwise <see cref="Error"/> holds the engine's message.</summary>
public sealed record PolyglotResult(int Status, string? Data, string? Error)
{
    public bool Ok => Status == 0;
}

/// <summary>Outcome of a validation: whether the SQL is valid, the engine's findings as JSON, and the call's status and error.</summary>
public sealed record PolyglotValidationResult(bool Valid, string ErrorsJson, int Status, string? Error);

/// <summary>
/// Managed facade over polyglot-sql-ffi, the SQL parser and transpiler of the suite. It copies native strings, frees native memory and never throws on an engine error: a SQL text the engine cannot read is
/// an outcome with a status and a message. The calls take polyglot's own dialect names (<c>duckdb</c>, <c>tsql</c>, <c>postgresql</c>, ...). The native library is found by <see cref="PolyglotNative"/>;
/// <see cref="IsAvailable"/> says whether it loads.
/// </summary>
public static class PolyglotSql
{
    /// <summary>The upstream commit of the pinned release.</summary>
    public static string PinnedCommit => PolyglotNative.PinnedCommit;

    /// <summary>Whether the native library loads on this machine.</summary>
    public static bool IsAvailable()
    {
        try { _ = Version(); return true; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
    }

    /// <summary>Library version. The native string is static and must not be freed.</summary>
    public static string Version() => PolyglotNative.Read(PolyglotNative.Version()) ?? "";

    public static IReadOnlyList<string> DialectNames()
    {
        var p = PolyglotNative.DialectList();
        try
        {
            using var doc = JsonDocument.Parse(PolyglotNative.Read(p) ?? "[]");
            return doc.RootElement.EnumerateArray().Select(e => e.GetString()!).ToList();
        }
        finally { PolyglotNative.FreeString(p); }
    }

    public static PolyglotResult Transpile(string sql, string from, string to, string optionsJson = "{}") =>
        Wrap(PolyglotNative.TranspileWithOptions(sql, from, to, optionsJson));

    /// <summary>
    /// Transpiles a text that holds one statement and returns that statement's SQL. Two or more statements are a failure with status 5, so a caller that renders
    /// one query never runs a second one it did not expect.
    /// </summary>
    public static (PolyglotResult Result, string? Sql) TranspileOne(string sql, string from, string to, string optionsJson = "{}")
    {
        var r = Transpile(sql, from, to, optionsJson);
        if (!r.Ok) return (r, null);
        using var doc = JsonDocument.Parse(r.Data!);
        var items = doc.RootElement.EnumerateArray().Select(e => e.GetString()!).ToList();
        return items.Count == 1 ? (r, items[0]) : (new PolyglotResult(5, r.Data, $"Expected one statement, got {items.Count}."), null);
    }

    /// <summary>Parses the text into polyglot's JSON AST: an array with one externally tagged node per statement (<c>[{"select": {...}}]</c>).</summary>
    public static PolyglotResult Parse(string sql, string dialect) => Wrap(PolyglotNative.Parse(sql, dialect));

    public static PolyglotResult Generate(string astJson, string dialect) => Wrap(PolyglotNative.Generate(astJson, dialect));

    public static PolyglotResult Format(string sql, string dialect) => Wrap(PolyglotNative.Format(sql, dialect));

    public static PolyglotResult OutputColumns(string sql, string dialect) => Wrap(PolyglotNative.OutputColumns(sql, dialect));

    public static PolyglotResult AnalyzeQuery(string sql, string optionsJson = "{}") => Wrap(PolyglotNative.AnalyzeQuery(sql, optionsJson));

    public static PolyglotValidationResult Validate(string sql, string dialect, string optionsJson = "{}")
    {
        var r = PolyglotNative.ValidateWithOptions(sql, dialect, optionsJson);
        try { return new(r.Valid == 1, PolyglotNative.Read(r.ErrorsJson) ?? "[]", r.Status, PolyglotNative.Read(r.Error)); }
        finally { PolyglotNative.FreeValidationResult(r); }
    }

    private static PolyglotResult Wrap(PolyglotResultNative r)
    {
        try { return new(r.Status, PolyglotNative.Read(r.Data), PolyglotNative.Read(r.Error)); }
        finally { PolyglotNative.FreeResult(r); }
    }
}
