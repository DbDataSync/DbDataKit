using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace DbDataKit.Host.Tests;

/// <summary>
/// A release's attestation and what the host does with it. Two bundles in <c>attestations/</c> are Sigstore's own, made by GitHub's release
/// workflows of other repositories: the release of sigstore-js 2.1.0 (Rekor's signed entry timestamp, Sigstore's public root, which the suite's
/// trust file holds) and a bundle of Sigstore's conformance suite (an inclusion proof in a Rekor v2 log and a timestamp authority's token, on
/// Sigstore's staging root). The others are signed here by <see cref="TestSigstore"/>.
/// </summary>
public sealed class ReleaseAttestationTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "attestations");
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly TestSigstore sigstore = new();
    private readonly string root = Directory.CreateTempSubdirectory("release-attestation-").FullName;

    public void Dispose()
    {
        sigstore.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private static ReleaseTrust TrustOf(JsonNode sigstoreRoot, ReleaseSigner signer) => ReleaseTrust.Parse(new JsonObject
    {
        ["schema"] = ReleaseTrust.Schema,
        ["signer"] = new JsonObject { ["repository"] = signer.Repository, ["workflow"] = signer.Workflow, ["ref"] = signer.Ref, ["issuer"] = signer.Issuer },
        ["sigstore"] = sigstoreRoot.DeepClone(),
    }.ToJsonString(), "the test's trust");

    [Fact]
    public void A_bundle_GitHub_made_checks_against_Sigstore_s_root_in_the_suite_s_trust_and_is_refused_for_another_workflow()
    {
        var bundle = Path.Combine(Fixtures, "sigstore-js-2.1.0.sigstore.json");
        // the suite's own trust file, with the signer of that release
        var suiteRoot = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "release-trust.json")))!["sigstore"]!;
        var sigstoreJs = new ReleaseSigner("sigstore/sigstore-js", ".github/workflows/release.yml", "refs/heads/main", "https://token.actions.githubusercontent.com");

        var subjects = ReleaseAttestation.Verify(bundle, TrustOf(suiteRoot, sigstoreJs));
        var subject = Assert.Single(subjects.Subjects);
        Assert.Equal("pkg:npm/sigstore@2.1.0", subject.Name);
        Assert.StartsWith("90f223f992e4c88d", subject.Digests["sha512"]);

        // the suite trusts only its own release workflow
        var refused = Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(bundle, ReleaseTrust.Suite));
        Assert.Contains("it was signed by https://github.com/sigstore/sigstore-js/.github/workflows/release.yml@refs/heads/main, another repository or workflow than " +
            "https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/main", refused.Message);

        // another ref of the same workflow is another signer
        var branch = sigstoreJs with { Ref = "refs/heads/feature" };
        Assert.Contains("another repository or workflow", Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(bundle, TrustOf(suiteRoot, branch))).Message);
    }

    [Fact]
    public void A_bundle_with_an_inclusion_proof_and_a_timestamp_authority_s_token_checks()
    {
        var staging = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "rekor2-dsse.trusted_root.json")))!;
        var beacon = new ReleaseSigner("sigstore-conformance/extremely-dangerous-public-oidc-beacon", ".github/workflows/extremely-dangerous-oidc-beacon.yml",
            "refs/heads/main", "https://token.actions.githubusercontent.com");
        var bundle = Path.Combine(Fixtures, "rekor2-dsse.sigstore.json");

        var subject = Assert.Single(ReleaseAttestation.Verify(bundle, TrustOf(staging, beacon)).Subjects);
        Assert.Equal("a.txt", subject.Name);
        Assert.Equal("a0cfc71271d6e278e57cd332ff957c3f7043fdda354c4cbb190a30d56efa01bf", subject.Sha256);

        // a proof whose hashes were changed leads to another root
        var changed = JsonNode.Parse(File.ReadAllText(bundle))!;
        var hashes = changed["verificationMaterial"]!["tlogEntries"]![0]!["inclusionProof"]!["hashes"]!.AsArray();
        hashes[0] = hashes[1]!.GetValue<string>();
        Assert.Contains("its inclusion proof does not lead to the log's root",
            Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(changed.ToJsonString(), TrustOf(staging, beacon), "changed")).Message);

        // without its timestamp authority's token nothing shows when it was signed
        changed = JsonNode.Parse(File.ReadAllText(bundle))!;
        changed["verificationMaterial"]!.AsObject().Remove("timestampVerificationData");
        Assert.Contains("nothing in it shows when it was signed",
            Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(changed.ToJsonString(), TrustOf(staging, beacon), "changed")).Message);
    }

    [Fact]
    public void A_bundle_is_refused_when_its_statement_was_changed_it_is_not_logged_or_its_root_or_log_is_not_trusted()
    {
        var subjects = new[] { ("images.json", new string('a', 64)) };
        Assert.Single(ReleaseAttestation.Verify(sigstore.Sign(subjects), sigstore.Trust, "good").Subjects);

        Assert.Contains("the statement was changed after it was signed",
            Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(sigstore.Sign(subjects, tamper: true), sigstore.Trust, "tampered")).Message);
        Assert.Contains("it has no transparency log entry",
            Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(sigstore.Sign(subjects, logged: false), sigstore.Trust, "unlogged")).Message);
        var other = new ReleaseSigner("someone/fork", ".github/workflows/suite-release.yml", "refs/heads/main", TestSigstore.Suite.Issuer);
        var refused = Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(sigstore.Sign(subjects, by: other), sigstore.Trust, "fork"));
        Assert.Contains("https://github.com/someone/fork/.github/workflows/suite-release.yml@refs/heads/main, another repository or workflow", refused.Message);
        Assert.StartsWith("fork: ", refused.Message);

        // a certificate of another Fulcio, or a log the trust does not hold
        using var elsewhere = new TestSigstore();
        Assert.Contains("is in a log the trust does not hold",
            Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(elsewhere.Sign(subjects), sigstore.Trust, "elsewhere")).Message);
        // the log's time is outside the certificate's ten minutes
        var late = sigstore.Sign(subjects, at: DateTimeOffset.UtcNow.AddHours(-1));
        var node = JsonNode.Parse(late)!;
        Assert.Single(ReleaseAttestation.Verify(late, sigstore.Trust, "late").Subjects);
        node["verificationMaterial"]!["tlogEntries"]![0]!["integratedTime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("signed timestamp does not check", Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(node.ToJsonString(), sigstore.Trust, "moved")).Message);

        Assert.Contains("is not a Sigstore bundle", Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify("{}", sigstore.Trust, "empty")).Message);
    }

    // a release folder: images.json naming the images given, its SHA256SUMS, and the attestation of both files and every image
    private string Release(params string[] images)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "release")).FullName;
        var path = Path.Combine(folder, "images.json");
        File.WriteAllText(path, $$"""
            {
              "schema": "release-images/3",
              "version": "2026.12.20.900",
              "commit": "abc",
              "images": {
                "console": "{{images[0]}}",
                "gateway": "{{images[0].Replace("console", "gateway", StringComparison.Ordinal)}}",
                "runner": "{{images[0].Replace("console", "runner", StringComparison.Ordinal)}}",
                "workspace": "{{images[0].Replace("console", "workspace", StringComparison.Ordinal)}}",
                "runtime": "{{images[1]}}",
                "egress": "{{images[3]}}",
                "state": "{{images[2]}}"
              }
            }
            """);
        WriteSums(folder);
        sigstore.SignInto(folder, [.. TestSigstore.Files(path, Path.Combine(folder, HostRelease.SumsFile)), .. TestSigstore.Images(images)]);
        return path;
    }

    private static void WriteSums(string folder) =>
        File.WriteAllText(Path.Combine(folder, HostRelease.SumsFile), $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, "images.json"))))}  images.json\n");

    private const string Console = "ghcr.io/example/dbdatakit-console@sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Runtime = "ghcr.io/example/dbdatakit-runtime@sha256:2222222222222222222222222222222222222222222222222222222222222222";
    private const string State = "ghcr.io/example/dbdatakit-state@sha256:3333333333333333333333333333333333333333333333333333333333333333";
    private const string Egress = "ghcr.io/example/dbdatakit-egress@sha256:7777777777777777777777777777777777777777777777777777777777777777";

    [Fact]
    public void A_byte_of_images_json_changed_after_signing_is_refused_naming_the_file_even_with_its_SHA256SUMS_written_again()
    {
        var path = Release(Console, Runtime, State, Egress);
        var release = HostRelease.Read(path, sigstore.Trust);
        Assert.Contains("sha256:" + new string('1', 64), release.Attested);

        File.WriteAllText(path, File.ReadAllText(path).Replace("1111", "1112", StringComparison.Ordinal));
        WriteSums(Path.GetDirectoryName(path)!);
        var refused = Assert.Throws<HostSettingsException>(() => HostRelease.Read(path, sigstore.Trust));
        Assert.StartsWith($"{path} has the SHA-256 ", refused.Message);
        Assert.Contains($"which the release's attestation {Path.Combine(Path.GetDirectoryName(path)!, ReleaseTrust.BundleFile)} does not name", refused.Message);

        // a release with no attestation is not read
        File.Delete(Path.Combine(Path.GetDirectoryName(path)!, ReleaseTrust.BundleFile));
        Assert.Contains("the release's attestation release.sigstore.json is not beside it", Assert.Throws<HostSettingsException>(() => HostRelease.Read(path, sigstore.Trust)).Message);
    }

    [Fact]
    public async Task An_image_the_release_s_attestation_does_not_name_is_refused_and_never_pulled()
    {
        var release = HostRelease.Read(Release(Console, Runtime, State, Egress), sigstore.Trust);
        var platform = new HostUpgradeTests.Images();
        var pushed = "ghcr.io/example/dbdatakit-runner@sha256:" + new string('4', 64);

        Assert.Contains($"{pushed} is not an image the release's attestation names", await HostRelease.CheckImageAsync(platform, pushed, release.Attested, Cancel));
        Assert.Contains("postgres:17 names no digest", await HostRelease.CheckImageAsync(platform, "postgres:17", release.Attested, Cancel));
        Assert.Empty(platform.Pulled);

        platform.Held[Console] = new ServiceImage("sha256:" + new string('a', 64), "10100:10100") { RepoDigests = [Console] };
        Assert.Null(await HostRelease.CheckImageAsync(platform, Console, release.Attested, Cancel));
    }

    [Fact]
    public async Task The_host_pulls_as_it_starts_only_an_image_a_release_it_holds_attests()
    {
        var path = Release(Console, Runtime, State, Egress);
        var program = Path.GetDirectoryName(path)!;
        var folders = Directory.CreateDirectory(Path.Combine(root, "etc")).FullName;
        var images = new HostAttestedImages(sigstore.Trust, [program, Path.Combine(folders, "releases")]);

        await images.CheckAsync(State, Cancel);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => images.CheckAsync("ghcr.io/example/dbdatakit-gateway@sha256:" + new string('5', 64), Cancel));
        Assert.Contains("is not an image the release's attestation names", refused.Message);
        Assert.Contains($"The attestations the host holds: {Path.Combine(program, ReleaseTrust.BundleFile)}.", refused.Message);
        Assert.Contains("pull it yourself (`docker pull ghcr.io/example/dbdatakit-gateway@sha256:5555", refused.Message);

        // a release fetched for an upgrade the console asked for counts too; one whose attestation fails is named, and counts for nothing
        var fetched = Directory.CreateDirectory(Path.Combine(folders, "releases", "2026.12.21.900")).FullName;
        sigstore.SignInto(fetched, TestSigstore.Images("ghcr.io/example/dbdatakit-gateway@sha256:" + new string('5', 64)));
        await images.CheckAsync("ghcr.io/example/dbdatakit-gateway@sha256:" + new string('5', 64), Cancel);
        using var elsewhere = new TestSigstore();
        File.WriteAllText(Path.Combine(fetched, ReleaseTrust.BundleFile), elsewhere.Sign(TestSigstore.Images("ghcr.io/example/dbdatakit-gateway@sha256:" + new string('5', 64))));
        refused = await Assert.ThrowsAsync<InvalidOperationException>(() => images.CheckAsync("ghcr.io/example/dbdatakit-gateway@sha256:" + new string('5', 64), Cancel));
        Assert.Contains($"{Path.Combine(fetched, ReleaseTrust.BundleFile)} (refused: ", refused.Message);
    }
}
