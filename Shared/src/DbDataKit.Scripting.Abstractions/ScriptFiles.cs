namespace DbDataKit.Scripting.Abstractions;

/// <summary>Which language a body of author code is written in: a <c>.csx</c> script, or a SQL statement, which has no entry point to compile.</summary>
public enum ScriptLanguage
{
    CSharp,
    Sql,
}

/// <summary>The files a body of author code is kept in, beside the manifest that names it.</summary>
public static class ScriptFiles
{
    public const string CSharpExtension = ".csx";
    public const string SqlExtension = ".sql";

    /// <summary>The hashes of the packages a <c>.csx</c> script names, committed beside it.</summary>
    public const string LockExtension = ".lock";

    public static string ExtensionOf(ScriptLanguage language) => language switch
    {
        ScriptLanguage.CSharp => CSharpExtension,
        ScriptLanguage.Sql => SqlExtension,
        _ => throw new ArgumentOutOfRangeException(nameof(language), language, "This language has no file extension; add it to ScriptFiles.ExtensionOf."),
    };
}
