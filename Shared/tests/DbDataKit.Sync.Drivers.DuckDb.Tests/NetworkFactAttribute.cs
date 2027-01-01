using System.Runtime.CompilerServices;

namespace DbDataKit.Sync.Drivers.DuckDb.Tests;

/// <summary>
/// A test that needs the internet (DuckDB's extension server). It runs only when <c>DBDATAKIT_TEST_NETWORK</c> is <c>true</c> — the
/// integration job in CI sets it — and is skipped, with the reason, everywhere else.
/// </summary>
public sealed class NetworkFactAttribute : FactAttribute
{
    public const string Variable = "DBDATAKIT_TEST_NETWORK";

    public NetworkFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable(Variable), "true", StringComparison.OrdinalIgnoreCase))
            Skip = $"Needs network access: set {Variable}=true.";
    }
}
