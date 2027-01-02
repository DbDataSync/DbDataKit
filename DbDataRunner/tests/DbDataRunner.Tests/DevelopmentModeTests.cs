using System.Net;
using DbDataKit.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.Runner;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;
using DbDataRunner.Server;

namespace DbDataRunner.Tests;

/// <summary>
/// The development flag (<c>server run --development</c>): on a loopback listener a management call without a token is the development administrator,
/// with every server role; a listener that is not loopback refuses the start, naming the flag; without the flag a call without a token is refused.
/// </summary>
public sealed class DevelopmentModeTests : IDisposable
{
    private const string Set = "/api/v1/tasks/sample/dev/ok/checkpoints/watermark/set";

    private readonly string _directory = Directory.CreateTempSubdirectory("dbdr-dev-").FullName;

    public void Dispose()
    {
        TestFolderStates.Release(_directory);
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    private static object Body => new { key = "k1", version = 0, set = new { hold = new { type = "text", value = "Paused" } } };

    [Fact]
    public async Task With_the_flag_a_call_without_a_token_is_the_development_administrator()
    {
        await using var h = new RunnerHarness();
        h.Settings = h.Settings with { Development = true };
        h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();

        var (status, _) = await h.CallAsync(HttpMethod.Post, Set, ServerRole.Viewer, Body, token: false);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(DevelopmentAdministrator.Name, new ProgressStore(h.State, TaskDeployments.ProgressKeyOf(h.State, new TaskRef("sample", "dev", "ok"))).GetCheckpoint("watermark", "k1")!.UpdatedBy);
        Assert.Contains(h.Log, l => l.Contains("Development mode", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_the_flag_a_call_without_a_token_is_refused()
    {
        await using var h = new RunnerHarness();
        h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await h.CallAsync(HttpMethod.Post, Set, ServerRole.Viewer, Body, token: false)).Status);
        Assert.Null(new ProgressStore(h.State, TaskDeployments.ProgressKeyOf(h.State, new TaskRef("sample", "dev", "ok"))).GetCheckpoint("watermark", "k1"));
    }

    [Fact]
    public async Task With_the_flag_a_listener_that_is_not_loopback_refuses_the_start_naming_the_flag()
    {
        var (output, error) = (new StringWriter(), new StringWriter());

        var exit = await RunnerCli.Router(TestFolderStates.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", "https://0.0.0.0:0", DevelopmentFlag.Flag],
            new CliContext(output, error, TextReader.Null));

        Assert.NotEqual(0, exit);
        var text = File.ReadAllText(SuiteServices.Runner.FailureFileIn(SuiteServices.LogsRootFor(SuiteServices.Runner, _directory)));
        Assert.Contains("failed at the folder step", text);
        Assert.Contains("https://0.0.0.0:0, which is not a loopback address", text);
        Assert.Contains("Flag: --development", text);
        Assert.Contains("--development", error.ToString());
    }
}
