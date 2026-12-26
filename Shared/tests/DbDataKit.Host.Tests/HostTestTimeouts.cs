namespace DbDataKit.Host.Tests;

/// <summary>
/// The time each asynchronous test of the suite may take before it fails by name, well inside the CI job's own limit. A test that hangs (a call to
/// the Docker engine or a socket that never answers) then fails as itself and its token stops its calls, rather than the job being cancelled at its
/// limit with no test named. xunit only times out asynchronous tests, so every <c>async</c> test of the suite carries one of these.
/// Design: docs/ci-lessons.md#a-test-suite-that-never-ends
/// </summary>
internal static class HostTestTimeouts
{
    /// <summary>A test on the machine's Docker engine: it may pull an image and start several containers (the slowest took about 2 minutes in CI).</summary>
    public const int Docker = 6 * 60 * 1000;

    /// <summary>Any other test: it works in a temporary folder and over local sockets, and takes seconds even on a loaded runner.</summary>
    public const int Ordinary = 2 * 60 * 1000;
}
