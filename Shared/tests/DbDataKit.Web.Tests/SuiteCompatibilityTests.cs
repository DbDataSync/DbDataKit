using System.Net;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace DbDataKit.Web.Tests;

/// <summary>
/// The compatibility generation on every call (the join checks it too, in <see cref="JoinTests"/>): a server one generation behind answers; two behind is
/// refused with a message that names both program versions and generations and the side to upgrade; after the server's upgrade the next call succeeds; a
/// registry file without the key loads; the management API integer check is untouched (<see cref="ManagementApiVersionTests"/>).
/// </summary>
public sealed class SuiteCompatibilityTests : IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("generation").FullName;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_directory, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(3, 4, true)]
    [InlineData(3, 3, true)]
    [InlineData(3, 2, true)]
    [InlineData(3, 1, false)]
    [InlineData(3, 5, false)]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, true)]
    [InlineData(1, 3, false)]
    public void APairIsSupportedWithinOneGenerationEitherWay(int own, int peer, bool supported)
    {
        Assert.Equal(supported, SuiteCompatibility.Supports(peer, own));
        Assert.Equal(supported, SuiteCompatibility.Incompatibility(peer, "1.0", own) is null);
    }

    [Fact]
    public void AServerThatStatesNoGenerationPredatesTheIdeaAndIsTakenToBeInRange() =>
        Assert.Null(SuiteCompatibility.Incompatibility(null, null, own: 5));

    [Fact]
    public void TheMessageNamesBothVersionsBothGenerationsAndTheSideToUpgrade()
    {
        var behind = SuiteCompatibility.Incompatibility(1, "2026.9.1.1000", own: 3, ownProgram: "2026.11.7.1200")!;
        Assert.Contains("2026.9.1.1000", behind);
        Assert.Contains("2026.11.7.1200", behind);
        Assert.Contains("generation 1", behind);
        Assert.Contains("generation 3", behind);
        Assert.Contains("2 generations apart", behind);
        Assert.EndsWith("Upgrade this server.", behind);

        var ahead = SuiteCompatibility.Incompatibility(5, "2027.1.1.0900", own: 3, ownProgram: "2026.11.7.1200")!;
        Assert.EndsWith("Upgrade this console.", ahead);

        // the server's half of the same check, about a client
        var client = SuiteCompatibility.Incompatibility(1, "2026.9.1.1000", own: 3, ownProgram: "2026.11.7.1200", peerRole: "console")!;
        Assert.StartsWith("The console (version 2026.9.1.1000", client);
        Assert.EndsWith("Upgrade this console.", client);
        Assert.EndsWith("Upgrade this server.", SuiteCompatibility.Incompatibility(5, "x", own: 3, peerRole: "console")!);
    }

    // ---- every call ----

    private sealed class Stub(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Seen { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen = request;
            return Task.FromResult(answer());
        }
    }

    private static HttpResponseMessage Reply(int? generation, string? program = "2026.9.1.1000")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.TryAddWithoutValidation(ManagementApi.VersionHeader, ManagementApi.Version.ToString());
        if (generation is { } g) response.Headers.TryAddWithoutValidation(SuiteCompatibility.GenerationHeader, g.ToString());
        if (program is not null) response.Headers.TryAddWithoutValidation(SuiteCompatibility.ProgramVersionHeader, program);
        return response;
    }

    [Fact]
    public async Task EveryCallStatesTheClientsGenerationAndRefusesAServerTwoBehindWithTheMessageAndAnUpgradedServerIsReachedAgain()
    {
        var generation = 1;
        var stub = new Stub(() => Reply(generation));
        var seen = new List<int>();
        using var http = new HttpClient(new ManagementVersionHandler(stub, ownGeneration: 3, observedGeneration: seen.Add));

        var error = await Assert.ThrowsAsync<IncompatibleServerException>(() => http.GetAsync("https://server.invalid/x", TestContext.Current.CancellationToken));
        Assert.Equal("3", stub.Seen!.Headers.GetValues(SuiteCompatibility.GenerationHeader).Single());
        Assert.Equal(1, error.ServerGeneration);
        Assert.Contains("2026.9.1.1000", error.Message);
        Assert.EndsWith("Upgrade this server.", error.Message);

        // the server is upgraded to generation 2 (one behind): the next call, the reconnection, succeeds
        generation = 2;
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("https://server.invalid/x", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal([1, 2], seen);
    }

    [Fact]
    public async Task AServerOneBehindOrOneAheadAnswersAndOneThatStatesNoGenerationIsServed()
    {
        foreach (var generation in new int?[] { 2, 4, null })
        {
            using var http = new HttpClient(new ManagementVersionHandler(new Stub(() => Reply(generation)), ownGeneration: 3));
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("https://server.invalid/x", TestContext.Current.CancellationToken)).StatusCode);
        }
    }

    [Fact]
    public async Task TheManagementApiIntegerIsStillCheckedFirst()
    {
        var response = Reply(1);
        response.Headers.Remove(ManagementApi.VersionHeader);
        response.Headers.TryAddWithoutValidation(ManagementApi.VersionHeader, "9");
        using var http = new HttpClient(new ManagementVersionHandler(new Stub(() => response), ownGeneration: 3));
        var error = await Assert.ThrowsAsync<IncompatibleServerException>(() => http.GetAsync("https://server.invalid/x", TestContext.Current.CancellationToken));
        Assert.Contains("management API version 9", error.Message);
        Assert.Null(error.ServerGeneration);
    }

    // ---- the files ----

    [Fact]
    public void TheRegistryRecordsTheGenerationAndAFileWithoutTheKeyLoads()
    {
        var path = Path.Combine(_directory, "instances.yaml");
        File.WriteAllText(path, "instances:\n  - {id: old-1, name: old, url: 'https://old.example:8443/', peer: 'spiffe://suite.test/runner/old-1/old-1', apiVersion: 1, joined: '2026-10-01T00:00:00Z'}\n");
        var registry = new InstanceRegistry(path);

        var old = Assert.Single(registry.All());
        Assert.Null(old.Generation);

        registry.Add(new JoinedServer("new-1", "new", "runner", new Uri("https://new.example:8443/"), "def", [], ServerRole.Operator, "night", "token-1", "user-7", DateTimeOffset.UtcNow, Generation: 3) { TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain });
        Assert.Equal(3, registry.Find("new-1")!.Generation);
        Assert.Contains("generation: 3", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Null(registry.Find("old-1")!.Generation);

        // the server reports another generation after its upgrade; the entry follows, and an unchanged one is not rewritten
        Assert.Equal(4, registry.SetGeneration("new-1", 4)!.Generation);
        var before = File.ReadAllText(path);
        registry.SetGeneration("new-1", 4);
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Null(registry.SetGeneration("nobody", 2));

        // an entry that has a key this reader does not know (a newer console wrote it) still reads
        File.AppendAllText(path, "  - {id: odd-1, name: odd, url: 'https://odd.example:8443/', peer: 'spiffe://suite.test/runner/odd-1/odd-1', apiVersion: 1, generation: seven, future: yes, joined: '2026-10-01T00:00:00Z'}\n");
        Assert.Null(registry.Find("odd-1")!.Generation);
    }

    [Fact]
    public void An_entry_written_when_servers_were_paired_is_refused_naming_the_file_and_saying_to_join_again()
    {
        var path = Path.Combine(_directory, "instances.yaml");
        File.WriteAllText(path, "instances:\n  - {id: runner-1, name: night, url: 'https://runner.example:7840/', certificates: [{fingerprint: abc, added: '2026-10-01T00:00:00Z'}], apiVersion: 1}\n");

        var refused = Assert.Throws<InvalidDataException>(() => new InstanceRegistry(path).All());

        Assert.Contains(path, refused.Message);
        Assert.Contains("'runner-1'", refused.Message);
        Assert.Contains("join the server again", refused.Message);
    }
}
