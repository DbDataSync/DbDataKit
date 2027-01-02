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
    public async Task An_admitted_server_takes_the_consoles_call_and_token_and_refuses_another_key_or_one_the_signer_did_not_sign_for_it()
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

        // the console's key alone is not taken: the token must carry it signed by the suite's signer, for this console
        var request = new ConsoleTokenRequest("runner-1", "ada", "Ada", ServerRole.Viewer);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call((console.Identity with { ManagementKey = null }).Issuer().Issue(request))).StatusCode);
        var stranger = ConsoleSigningKey.Generate();
        var signedForAnother = new ConsoleIdentity(TestSuiteConsole.InstanceId, stranger) { ManagementKey = console.Issuer.ManagementKey("console-other", stranger.PublicKey) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(signedForAnother.Issuer().Issue(request))).StatusCode);
        var otherKeySigned = console.Identity with { Key = stranger };
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(otherKeySigned.Issuer().Issue(request))).StatusCode);
        await app.StopAsync(ct);
    }

    [Fact]
    public async Task A_server_s_ceiling_is_the_one_its_signed_policy_lists_by_its_name_and_none_takes_no_token()
    {
        var ct = TestContext.Current.CancellationToken;
        using var console = new TestSuiteConsole();
        var folder = new SuiteTrustFolder(SuiteTrustFolder.In(_directory), new FileSuiteKeys(Path.Combine(_directory, "key.pem")));
        await console.AdmitAsync(folder, SuiteKinds.Runner, "main", "runner-1", ServerRole.Operator, ct);
        var validator = new ConsoleTokenValidator("runner-1", new PolicyConsoles(folder), new MemoryReplayCache());
        TokenFailure Check(ServerRole roles) => validator.Validate(console.Token("runner-1", "ada", roles)).Failure;

        // the join's ceiling, as the policy lists it: up to operator
        Assert.Equal(TokenFailure.None, Check(ServerRole.Operator));
        Assert.Equal(TokenFailure.AboveCeiling, Check(ServerRole.Admin));

        // a policy that lists no ceiling for the server's name: no token is taken, whatever the certificate
        console.Issuer.SetCeiling(console.Issuer.Name(SuiteKinds.Runner, "main", "runner-1"), []);
        console.Issuer.Publish(folder);
        Assert.Equal(TokenFailure.AboveCeiling, Check(ServerRole.Viewer));

        // a ceiling the signer lists after a new join holds at once, with the certificate unchanged
        console.Issuer.SetCeiling(console.Issuer.Name(SuiteKinds.Runner, "main", "runner-1"), ["admin"]);
        console.Issuer.Publish(folder);
        Assert.Equal(TokenFailure.None, Check(ServerRole.Admin));

        // no policy at all: no token
        File.Delete(folder.PolicyPath);
        Assert.Equal(TokenFailure.AboveCeiling, Check(ServerRole.Viewer));
    }
}
