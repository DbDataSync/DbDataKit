namespace DbDataKit.Sql.Polyglot.Tests;

/// <summary>The native library for the tests: they skip without it, and fail without it when <c>DBDATAKIT_TEST_REQUIRE_POLYGLOT=true</c> (CI).</summary>
internal static class Native
{
    public const string RequireVariable = "DBDATAKIT_TEST_REQUIRE_POLYGLOT";

    public static void Need()
    {
        if (PolyglotSql.IsAvailable()) return;
        Assert.False(string.Equals(Environment.GetEnvironmentVariable(RequireVariable), "true", StringComparison.OrdinalIgnoreCase),
            $"The polyglot library is required ({RequireVariable}=true) but does not load. Run DbDataBuild/scripts/fetch-native.sh.");
        Assert.Skip("The polyglot library is not here: run DbDataBuild/scripts/fetch-native.sh.");
    }
}
