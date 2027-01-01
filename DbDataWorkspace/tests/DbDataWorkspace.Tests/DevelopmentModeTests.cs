using System.Net;
using DbDataKit.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The development flag (<c>server run --development</c>): on a loopback listener a management call without a token is the development administrator,
/// with every server role; a listener that is not loopback refuses the start, naming the flag; without the flag a call without a token is refused.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class DevelopmentModeTests : IDisposable
{
    private const string Orders = """{"id":"orders","title":"Orders"}""";

    private readonly string _directory = Directory.CreateTempSubdirectory("dbdw-dev-").FullName;

    public void Dispose()
    {
        TestFolderStates.Release(_directory);
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    [Fact]
    public async Task With_the_flag_a_call_without_a_token_is_the_development_administrator_and_a_bad_token_is_still_refused()
    {
        await using var server = await WorkspaceHarness.StartAsync(development: true);

        using var made = await server.Http.PostAsync("/api/v1/workspaces", new StringContent(Orders, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var entry = Assert.Single(server.Audit(), a => a.Command == "project.create");
        Assert.Equal((DevelopmentAdministrator.Id, DevelopmentAdministrator.Name, "ok"), (entry.UserId, entry.UserName, entry.Outcome));
        Assert.Contains(server.Log, l => l.Contains("Development mode", StringComparison.Ordinal));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/workspaces");
        request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, "garbage");
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Http.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Without_the_flag_a_call_without_a_token_is_refused()
    {
        await using var server = await WorkspaceHarness.StartAsync();

        using var made = await server.Http.PostAsync("/api/v1/workspaces", new StringContent(Orders, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, made.StatusCode);
        Assert.DoesNotContain(server.Log, l => l.Contains("Development mode", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_the_flag_a_listener_that_is_not_loopback_refuses_the_start_naming_the_flag()
    {
        var (output, error) = (new StringWriter(), new StringWriter());

        var exit = await WorkspaceCli.Router(TestFolderStates.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", "https://0.0.0.0:0", DevelopmentFlag.Flag],
            new CliContext(output, error, TextReader.Null));

        Assert.NotEqual(0, exit);
        var text = File.ReadAllText(SuiteServices.Workspace.FailureFileIn(SuiteServices.LogsRootFor(SuiteServices.Workspace, _directory)));
        Assert.Contains("failed at the folder step", text);
        Assert.Contains("https://0.0.0.0:0, which is not a loopback address", text);
        Assert.Contains("Flag: --development", text);
        Assert.Contains("--development", error.ToString());
        Assert.DoesNotContain("Serving on", output.ToString());
    }
}
