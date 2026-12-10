namespace DbDataKit.Testing.State;

/// <summary>
/// The engine a test asked for is not available here. When the engine is not required, the message starts with the token by which xunit v3
/// reports a test as skipped rather than failed (<c>Assert.Skip</c> throws the same), so a test of that framework is skipped with the reason;
/// when it is required (<c>DBDATAKIT_TEST_REQUIRE_*</c>), the test fails.
/// </summary>
public sealed class TestStateEngineUnavailableException(string engine, string why, bool required)
    : Exception(required ? $"{engine} is required but not available. {why}" : SkipToken + why)
{
    /// <summary>The start of the message of an exception xunit v3 reports as a skip.</summary>
    public const string SkipToken = "$XunitDynamicSkip$";

    /// <summary>The engine asked for.</summary>
    public string Engine { get; } = engine;

    /// <summary>Whether the engine was required, so the test fails rather than skips.</summary>
    public bool Required { get; } = required;
}
