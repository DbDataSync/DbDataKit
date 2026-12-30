using DbDataKit.Testing.State;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.State;
using DbDataKit.State.Api;
using DbDataKit.Web.Trust;

namespace DbDataRunner.Tests;

/// <summary>The runner takes a signed version from the publisher keys the suite's policy names, through its <c>require_signatures</c> switch, and its instances verify what they prepare.</summary>
public sealed class PublishTrustTests
{
    private static string Text(JsonNode? node, string key) => (string)node![key]!;

    private static JsonObject Signed(FakePackage package, ConsoleSigningKey key, string? manifestSigned = null)
    {
        var body = JsonSerializer.SerializeToNode(package.Body("dev", "stage"))!.AsObject();
        var files = package.Files.Select(f => new ArtifactRef(f.Key, FakePackage.Sha(f.Value), f.Value.Length, null));
        body["signature"] = DefinitionSigning.Sign(key, "integration", package.Name, manifestSigned ?? package.Manifest(), files);
        return body;
    }

    [Fact]
    public async Task With_require_signatures_a_version_signed_by_a_key_the_policy_names_is_accepted_and_an_unsigned_a_forged_an_unnamed_or_a_replaced_one_is_refused()
    {
        await using var h = new RunnerHarness();
        await h.StartAsync();
        using var publisher = await PublisherClient.PairAsync(h, "builder-a");
        var package = FakePackage.Make("orders");
        await package.UploadAllAsync(publisher);
        var key = h.SuiteConsole.Publisher;

        // the keys are the ones the suite's policy names: no call adds one
        Assert.Equal(HttpStatusCode.NotFound, (await h.CallAsync(HttpMethod.Put, "/api/v1/trust/integration/keys", ServerRole.Admin, new { public_key = Url.Encode(key.PublicKey), label = "ci" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/require_signatures", ServerRole.Admin, new { value = true })).Status);
        var trust = (await h.GetAsync("/api/v1/trust/integration")).Body!;
        Assert.True((bool)trust["required"]!);
        Assert.Equal([key.Fingerprint], trust["keys"]!.AsArray().Select(k => Text(k, "key_id")));
        // every kind the runner takes, as one read
        var all = (await h.GetAsync("/api/v1/trust")).Body!;
        // the agents and skills a package depends on are kinds of the runner too, with the same keys
        Assert.Equal(["agent", "integration", "skill"], all["kinds"]!.AsArray().Select(k => Text(k, "kind")));
        Assert.All(all["kinds"]!.AsArray(), k => Assert.Equal([key.Fingerprint], k!["keys"]!.AsArray().Select(x => Text(x, "key_id"))));

        // unsigned: refused in the runner's own words; forged (signed over another manifest) and unknown key: refused with the verifier's
        Assert.Equal(HttpStatusCode.Forbidden, (await publisher.JsonAsync(HttpMethod.Put, "/api/v1/definitions/integration/orders", package.Body("dev", "stage"))).Status);
        var (forged, forgedBody) = await publisher.JsonAsync(HttpMethod.Put, "/api/v1/definitions/integration/orders", Signed(package, key, manifestSigned: "something else"));
        Assert.Equal(HttpStatusCode.Forbidden, forged);
        Assert.Contains("does not hold", Text(forgedBody, "error"));
        var (stranger, strangerBody) = await publisher.JsonAsync(HttpMethod.Put, "/api/v1/definitions/integration/orders", Signed(package, ConsoleSigningKey.Generate()));
        Assert.Equal(HttpStatusCode.Forbidden, stranger);
        Assert.Contains("not a publisher key the suite's policy names", Text(strangerBody, "error"));
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync("/api/v1/definitions/integration/orders")).Status);

        // signed with the key the policy names: accepted, recorded with its signer
        var (ok, published) = await publisher.JsonAsync(HttpMethod.Put, "/api/v1/definitions/integration/orders", Signed(package, key));
        Assert.Equal(HttpStatusCode.OK, ok);
        Assert.Equal("verified", Text(published, "signature"));
        var stored = new DefinitionStore(h.State).Get(RunnerPublishing.Kind, "orders", 1)!;
        Assert.Equal(key.Fingerprint, stored.Signer);
        Assert.NotNull(stored.Signature);

        // a key the signer replaced refuses new versions (and says why), and the version it signed stays
        h.SuiteConsole.Issuer.Publishers = [.. h.SuiteConsole.Issuer.Publishers.Select(p => p with { RetiredAt = DateTimeOffset.UtcNow })];
        h.SuiteConsole.Publish();
        var next = FakePackage.Make("orders", "2");
        await next.UploadAllAsync(publisher);
        var (revoked, revokedBody) = await publisher.JsonAsync(HttpMethod.Put, "/api/v1/definitions/integration/orders", Signed(next, key));
        Assert.Equal(HttpStatusCode.Forbidden, revoked);
        Assert.Contains("was replaced by the suite's signer", Text(revokedBody, "error"));
        Assert.Null(RunnerVersionGate.Create(h.State, RunnerGroupConfig.Open(RunnerConfigCopyApi.Open(h.Settings.Volume)), new PolicyPublisherKeys(h.TrustFolder))(stored));
    }

    [Fact]
    public async Task Without_require_signatures_a_version_is_accepted_unsigned_but_a_signature_that_is_there_is_still_checked()
    {
        await using var h = new RunnerHarness();
        await h.StartAsync();
        using var publisher = await PublisherClient.PairAsync(h, "builder-a");
        var package = FakePackage.Make("orders");
        await package.UploadAllAsync(publisher);
        var (bad, badBody) = await publisher.JsonAsync(HttpMethod.Put, "/api/v1/definitions/integration/orders", Signed(package, ConsoleSigningKey.Generate()));
        Assert.Equal(HttpStatusCode.Forbidden, bad);   // a signature from a key the policy does not name is not ignored
        Assert.Contains("not a publisher key the suite's policy names", Text(badBody, "error"));
        Assert.Equal(HttpStatusCode.OK, (await publisher.JsonAsync(HttpMethod.Put, "/api/v1/definitions/integration/orders", package.Body("dev", "stage"))).Status);
    }

    [Fact]
    public async Task The_version_gate_of_an_instance_refuses_an_unsigned_version_only_when_require_signatures_is_on_and_verifies_a_signature_that_is_there()
    {
        await using var h = new RunnerHarness();
        await h.StartAsync();
        using var publisher = await PublisherClient.PairAsync(h, "builder-a");
        var package = FakePackage.Make("orders");
        await package.UploadAllAsync(publisher);
        Assert.Equal(HttpStatusCode.OK, (await publisher.JsonAsync(HttpMethod.Put, "/api/v1/definitions/integration/orders", package.Body("dev", "stage"))).Status);
        var gate = RunnerVersionGate.Create(h.State, RunnerGroupConfig.Open(RunnerConfigCopyApi.Open(h.Settings.Volume)), new PolicyPublisherKeys(h.TrustFolder));
        var version = new DefinitionStore(h.State).Get(RunnerPublishing.Kind, "orders", 1)!;
        Assert.Null(gate(version));   // unsigned, and nothing requires signatures

        await h.CallAsync(HttpMethod.Put, "/api/v1/settings/require_signatures", ServerRole.Admin, new { value = true });
        Assert.Contains("is unsigned and signatures are required for integration", gate(version));
        // a signature that does not verify is refused whatever the switch says
        Assert.Contains("is not a publisher key the suite's policy names", gate(version with { Signature = DefinitionSigning.Sign(ConsoleSigningKey.Generate(), "integration", "orders", version.Content, []) }));
    }
}
