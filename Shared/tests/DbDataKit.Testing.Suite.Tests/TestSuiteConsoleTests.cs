using System.Net;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Testing.Suite.Tests;

/// <summary>
/// A server admitted by the test console serves its suite certificate, takes the console's calls with the console's tokens, and refuses a token the
/// console did not sign.
/// </summary>
public sealed class TestSuiteConsoleTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("test-suite-server").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task An_admitted_server_takes_the_consoles_call_and_token_and_refuses_another_key()
    {
        var ct = TestContext.Current.CancellationToken;
        using var console = new TestSuiteConsole();
        var folder = new SuiteTrustFolder(SuiteTrustFolder.In(_directory), new FileSuiteKeys(Path.Combine(_directory, "key.pem")));
        await console.AdmitAsync(folder, SuiteKinds.Runner, "main", "runner-1", ServerRole.Operator, ct);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, listen => listen.UseSuiteHttps(new SuiteListener(folder, () => null))));
        await using var app = builder.Build();
        app.UseManagementAuthentication(new ConsoleTokenValidator("runner-1", new PolicyConsoles(folder), new MemoryReplayCache()), _ => { });
        app.MapGet("/api/v1/whoami", (HttpContext context) => context.ManagementToken().SubjectId);
        await app.StartAsync(ct);

        using var http = new HttpClient(await console.HandlerAsync(SuiteKinds.Runner, "main", ct)) { BaseAddress = new Uri(app.Urls.First()) };
        async Task<HttpResponseMessage> Call(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/whoami");
            request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, token);
            return await http.SendAsync(request, ct);
        }

        var answered = await Call(console.Token("runner-1", "ada", ServerRole.Viewer));
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal("ada", await answered.Content.ReadAsStringAsync(ct));

        var other = new ConsoleIdentity("console-other", ConsoleSigningKey.Generate()).Issuer().Issue(new ConsoleTokenRequest("runner-1", "ada", "Ada", ServerRole.Viewer));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(other)).StatusCode);
        await app.StopAsync(ct);
    }
}
