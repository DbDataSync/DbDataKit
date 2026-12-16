using DbDataKit.Testing;

namespace DbDataKit.Testing.FileServers.Tests;

/// <summary>A missing file server's variable skips a test, or fails it when the run requires the servers. The variables are this process's, so the tests run one at a time.</summary>
[Collection(nameof(TestFileServersTests))]
[CollectionDefinition(nameof(TestFileServersTests), DisableParallelization = true)]
public sealed class TestFileServersTests
{
    private const string Name = "DBDATAKIT_TEST_FILE_SERVERS_PROBE_VALUE";

    [Fact]
    public void A_set_variable_is_returned_and_a_missing_one_is_null_unless_the_run_requires_the_servers()
    {
        var before = Environment.GetEnvironmentVariable(TestFileServers.RequireVariable);
        try
        {
            Environment.SetEnvironmentVariable(TestFileServers.RequireVariable, null);
            Assert.Null(TestFileServers.Variable(Name, "sftp"));
            Assert.Contains("testenv/testenv.sh up sftp", TestFileServers.SkipReason(Name, "sftp"), StringComparison.Ordinal);

            Environment.SetEnvironmentVariable(Name, "value");
            Assert.Equal("value", TestFileServers.Variable(Name, "sftp"));
            Environment.SetEnvironmentVariable(Name, null);

            Environment.SetEnvironmentVariable(TestFileServers.RequireVariable, "true");
            var failure = Assert.Throws<InvalidOperationException>(() => TestFileServers.Variable(Name, "sftp ftps"));
            Assert.Contains(Name, failure.Message, StringComparison.Ordinal);
            Assert.Contains("testenv/testenv.sh up sftp ftps", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(TestFileServers.RequireVariable, before);
            Environment.SetEnvironmentVariable(Name, null);
        }
    }
}
