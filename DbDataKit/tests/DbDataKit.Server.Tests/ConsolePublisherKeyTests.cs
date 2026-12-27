using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.State;
using DbDataKit.State.Api;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// A version the console deploys is signed by the suite's signer with its publisher key, which the policy the console pushes names: a Runner it
/// manages (the real engine and publish API in this process, <see cref="PairedRunner"/>) takes it with signatures required, with no key registered there,
/// and refuses one signed by a key the policy does not name.
/// </summary>
public sealed class ConsolePublisherKeyTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-publisher-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;

    public async ValueTask InitializeAsync()
    {
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private T Get<T>() where T : notnull => app.Services.GetRequiredService<T>();

    private const string Manifest = "schema: package/1\nname: sample\nlaunch: { kind: assembly, assembly: DbDataKit.Runner.TestPackage.dll }\n"
        + "built_against: { dotnet: \"10.0\", jobs: \"1\", protocol: dbdatakit.runner.v1 }\ntasks:\n  - name: ok\n    entry: { type: T }\n";

    private static readonly byte[] Dll = Encoding.UTF8.GetBytes("a stand-in assembly");

    [Fact]
    public async Task A_runner_the_console_manages_takes_a_version_the_signer_signed_and_refuses_one_signed_by_a_key_the_policy_does_not_name()
    {
        await using var runner = await PairedRunner.StartAsync();
        await runner.JoinAsync(app);
        var instance = Get<InstanceRegistry>().All().Single();
        runner.Publishing.SetRequireSignatures(true, new RunnerActor("admin", "Admin", "test", null));

        // the runner's policy names the signer's publisher key, and nothing was registered on the runner for it
        var named = Assert.Single(runner.Publishing.Publishers.All());
        Assert.False(named.Retired);

        var relay = Get<ConsoleRelay>();
        var person = Get<IUserAccounts>().CreateUser("Ana", null);
        var sha = Convert.ToHexStringLower(SHA256.HashData(Dll));
        using (var upload = await relay.SendAsAsync(instance, person.Id, person.DisplayName, HttpMethod.Put, $"api/v1/artifacts/{sha}", new ByteArrayContent(Dll), default))
            Assert.True(upload.IsSuccessStatusCode, await upload.Content.ReadAsStringAsync());
        var files = new[] { new ArtifactRef("DbDataKit.Runner.TestPackage.dll", sha, Dll.Length, null) };
        var artifacts = new[] { new { path = "DbDataKit.Runner.TestPackage.dll", sha256 = sha, size = Dll.Length } };
        var signature = await DefinitionSigning.SignAsync(Get<IConsoleKeys>().Versions, RunnerPublishing.Kind, "sample", Manifest, files, null, default);
        Assert.StartsWith($"ed25519:{named.KeyId}:", signature);

        using var publish = await relay.SendAsAsync(instance, person.Id, person.DisplayName, HttpMethod.Put, "api/v1/definitions/integration/sample",
            JsonContent.Create(new { manifest = Manifest, channel = "dev", mode = "serve", artifacts, signature }), default);
        var answer = JsonNode.Parse(await publish.Content.ReadAsStringAsync());
        Assert.True(publish.IsSuccessStatusCode, answer?.ToJsonString());
        Assert.Equal("verified", (string?)answer!["signature"]);
        var stored = new DefinitionStore(runner.State).Get(RunnerPublishing.Kind, "sample", 1)!;
        Assert.Equal(named.KeyId, stored.Signer);
        Assert.Null(RunnerVersionGate.Create(runner.State, runner.Publishing.Config, runner.Publishing.Publishers)(stored));

        // the same version signed with a key the policy does not name is refused, and says so
        using var forged = await relay.SendAsAsync(instance, person.Id, person.DisplayName, HttpMethod.Put, "api/v1/definitions/integration/other",
            JsonContent.Create(new { manifest = Manifest, channel = "dev", mode = "serve", artifacts, signature = DefinitionSigning.Sign(ConsoleSigningKey.Generate(), RunnerPublishing.Kind, "other", Manifest, files) }), default);
        Assert.False(forged.IsSuccessStatusCode);
        Assert.Contains("not a publisher key the suite's policy names", await forged.Content.ReadAsStringAsync());
    }
}
