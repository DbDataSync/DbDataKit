namespace DbDataKit.Testing;

/// <summary>
/// The variables of testenv's file servers and object stores (<c>testenv/testenv.sh up sftp ssh ftps s3 azurite</c>; docs/testing-environment.md).
/// A suite reads each through <see cref="Variable"/>: without it the test is skipped, naming what to start, and when <see cref="RequireVariable"/> is
/// <c>true</c>, as CI sets it in the jobs that start the servers, a missing one fails the test, so a server that did not start is never a run of skips.
/// </summary>
public static class TestFileServers
{
    /// <summary>The variable that makes a missing file server a failure.</summary>
    public const string RequireVariable = "DBDATAKIT_TEST_REQUIRE_FILE_SERVERS";

    /// <summary>Whether a missing file server fails the test.</summary>
    public static bool Required => Environment.GetEnvironmentVariable(RequireVariable) is "true";

    /// <summary>
    /// The variable's value, or null when it is not set and not required: the caller skips with <see cref="SkipReason"/>. Throws, naming the variable
    /// and the profiles to start, when it is required.
    /// </summary>
    public static string? Variable(string name, string profiles)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrEmpty(value)) return value;
        if (Required) throw new InvalidOperationException($"{name} is required ({RequireVariable}=true) but not set: start the servers (testenv/testenv.sh up {profiles}) and set their variables (testenv/testenv.sh env).");
        return null;
    }

    /// <summary>The reason a test gives when it skips for a missing variable.</summary>
    public static string SkipReason(string name, string profiles) => $"Start the test servers (testenv/testenv.sh up {profiles}) and set {name}";
}
