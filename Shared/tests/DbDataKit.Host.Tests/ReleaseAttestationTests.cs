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
        ["signer"] = new JsonObject
        {
            ["repository"] = signer.Repository, ["workflow"] = signer.Workflow, ["refs"] = new JsonArray([.. signer.Refs.Select(r => (JsonNode?)r)]), ["issuer"] = signer.Issuer,
        },
        ["certificate"] = TestSigstore.Extensions(),
        ["sigstore"] = sigstoreRoot.DeepClone(),
    }.ToJsonString(), "the test's trust");

    [Fact]
    public void A_bundle_GitHub_made_checks_against_Sigstore_s_root_in_the_suite_s_trust_and_is_refused_for_another_workflow()
    {
        var bundle = Path.Combine(Fixtures, "sigstore-js-2.1.0.sigstore.json");
        // the suite's own trust file, with the signer of that release
        var suiteRoot = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "release-trust.json")))!["sigstore"]!;
        var sigstoreJs = new ReleaseSigner("sigstore/sigstore-js", ".github/workflows/release.yml", ["refs/heads/main"], "https://token.actions.githubusercontent.com");

        var subjects = ReleaseAttestation.Verify(bundle, TrustOf(suiteRoot, sigstoreJs));
        // the certificate's commit and ref: where the workflow ran
        Assert.Equal("26d16513386ffaa790b1c32f927544f1322e4194", subjects.Commit);
        Assert.Equal("refs/heads/main", subjects.Ref);
        Assert.False(subjects.ByListedCommit);
        var subject = Assert.Single(subjects.Subjects);
        Assert.Equal("pkg:npm/sigstore@2.1.0", subject.Name);
        Assert.StartsWith("90f223f992e4c88d", subject.Digests["sha512"]);

        // the suite trusts only its own release workflow
        var refused = Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(bundle, ReleaseTrust.Suite));
        Assert.Contains("it was signed by https://github.com/sigstore/sigstore-js/.github/workflows/release.yml@refs/heads/main, another repository or workflow than " +
            "https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml.", refused.Message);
        Assert.Contains("The host trusts only a release attested by https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml on refs/heads/main or refs/tags/dbdatakit/v*.", refused.Message);

        // the workflow on a ref the trust does not name is refused, unless the trust lists the commit it ran at
        var tags = sigstoreJs with { Refs = ["refs/tags/v*"] };
        Assert.Contains("the host trusts that workflow only on refs/tags/v*", Assert.Throws<HostSettingsException>(() => ReleaseAttestation.Verify(bundle, TrustOf(suiteRoot, tags))).Message);
        Assert.True(ReleaseAttestation.Verify(bundle, TrustOf(suiteRoot, tags).WithCommits(["26D16513386FFAA790B1C32F927544F1322E4194"])).ByListedCommit);
    }

    [Fact]
    public void A_bundle_with_an_inclusion_proof_and_a_timestamp_authority_s_token_checks()
    {
        var staging = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "rekor2-dsse.trusted_root.json")))!;
        var beacon = new ReleaseSigner("sigstore-conformance/extremely-dangerous-public-oidc-beacon", ".github/workflows/extremely-dangerous-oidc-beacon.yml",
            ["refs/heads/main"], "https://token.actions.githubusercontent.com");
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
        var other = TestSigstore.Suite with { Repository = "someone/fork" };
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
    private string Release(params string[] images) => ReleaseAt(TestSigstore.Commit, TestSigstore.Main, TestSigstore.Commit, images);

    // a release whose images.json records `commit`, signed by the workflow on `gitRef` at `signedAt`
    private string ReleaseAt(string commit, string gitRef, string signedAt, params string[] images)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "release")).FullName;
        var path = Path.Combine(folder, "images.json");
        File.WriteAllText(path, $$"""
            {
              "schema": "dbdatakit-release-images/3",
              "version": "2026.12.20.900",
              "commit": "{{commit}}",
              "images": {
                "console": "{{images[0]}}",
                "gateway": "{{images[0].Replace("console", "gateway", StringComparison.Ordinal)}}",
                "runner": "{{images[0].Replace("console", "runner", StringComparison.Ordinal)}}",
                "workspace": "{{images[0].Replace("console", "workspace", StringComparison.Ordinal)}}",
                "runtime": "{{images[1]}}",
                "egress": "{{images[3]}}",
                "state": "{{images[2]}}",
                "host": "{{images[0].Replace("console", "host", StringComparison.Ordinal)}}"
              }
            }
            """);
        WriteSums(folder);
        sigstore.SignInto(folder, [.. TestSigstore.Files(path, Path.Combine(folder, HostRelease.SumsFile)), .. TestSigstore.Images(images)], gitRef, signedAt);
        return path;
    }

    private static void WriteSums(string folder) =>
        File.WriteAllText(Path.Combine(folder, HostRelease.SumsFile), $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, "images.json"))))}  images.json\n");

    private const string Console = "ghcr.io/example/dbdatakit-console@sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Runtime = "ghcr.io/example/dbdatakit-runtime@sha256:2222222222222222222222222222222222222222222222222222222222222222";
    private const string State = "ghcr.io/example/dbdatakit-state@sha256:3333333333333333333333333333333333333333333333333333333333333333";
    private const string Egress = "ghcr.io/example/dbdatakit-egress@sha256:7777777777777777777777777777777777777777777777777777777777777777";

    [Fact]
    public void A_trust_file_under_the_schema_name_release_trust_1_is_refused_naming_the_file_and_the_new_name()
    {
        var e = Assert.Throws<HostSettingsException>(() => ReleaseTrust.Parse("{\"schema\":\"release-trust/1\"}", "dist/release-trust.json"));
        Assert.Equal("dist/release-trust.json: `schema` is 'release-trust/1', and this host reads dbdatakit-release-trust/1.", e.Message);
    }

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

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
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

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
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

    [Fact]
    public void A_release_from_main_or_a_version_tag_is_accepted_and_one_of_another_branch_only_at_a_listed_commit()
    {
        const string branchCommit = "0123456789abcdef0123456789abcdef01234567";
        var suiteTrust = sigstore.Trust;

        // main and the host's version tags are trusted by themselves
        var fromMain = HostRelease.Read(Release(Console, Runtime, State, Egress), suiteTrust);
        Assert.Equal(TestSigstore.Commit, fromMain.Commit);
        Assert.False(fromMain.ByListedCommit);
        var fromTag = HostRelease.Read(ReleaseAt(TestSigstore.Commit, "refs/tags/dbdatakit/v2026.12.1.1200", TestSigstore.Commit, Console, Runtime, State, Egress), suiteTrust);
        Assert.Equal(TestSigstore.Commit, fromTag.Commit);
        // a tag of another product is not one
        var otherTag = Assert.Throws<HostSettingsException>(() => HostRelease.Read(ReleaseAt(TestSigstore.Commit, "refs/tags/dbdatakit-console/v2026.12.1.1200", TestSigstore.Commit, Console, Runtime, State, Egress), suiteTrust));
        Assert.Contains("the host trusts that workflow only on refs/heads/main or refs/tags/dbdatakit/v*", otherTag.Message);

        // a snapshot of a feature branch: refused, naming the commit to list
        var path = ReleaseAt(branchCommit, "refs/heads/feature-x", branchCommit, Console, Runtime, State, Egress);
        var refused = Assert.Throws<HostSettingsException>(() => HostRelease.Read(path, suiteTrust));
        Assert.Contains($"it was signed by https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/feature-x at the commit {branchCommit}", refused.Message);
        Assert.Contains($"lists {branchCommit} in trusted_release_commits of host.yaml", refused.Message);
        // listed: accepted, and marked as trusted by the list; another listed commit does not help
        var listed = HostRelease.Read(path, suiteTrust.WithCommits([branchCommit]));
        Assert.True(listed.ByListedCommit);
        Assert.Equal(branchCommit, listed.Commit);
        Assert.Contains("trusted_release_commits", Assert.Throws<HostSettingsException>(() => HostRelease.Read(path, suiteTrust.WithCommits([new string('f', 40)]))).Message);
    }

    [Fact]
    public void A_release_whose_images_json_records_another_commit_than_the_one_it_was_signed_at_is_refused()
    {
        var other = new string('e', 40);
        var path = ReleaseAt(other, TestSigstore.Main, TestSigstore.Commit, Console, Runtime, State, Egress);
        var refused = Assert.Throws<HostSettingsException>(() => HostRelease.Read(path, sigstore.Trust));
        Assert.Contains($"{path} records the commit {other}, and its attestation", refused.Message);
        Assert.Contains($"at the commit {TestSigstore.Commit}", refused.Message);
        // listing the commit images.json records does not make it the commit the run built
        Assert.Contains("records the commit", Assert.Throws<HostSettingsException>(() => HostRelease.Read(path, sigstore.Trust.WithCommits([other]))).Message);
    }

    [Fact]
    public void A_certificate_whose_ref_is_not_the_ref_of_its_workflow_is_refused()
    {
        var subjects = new[] { ("images.json", new string('a', 64)) };
        var refused = Assert.Throws<HostSettingsException>(() =>
            ReleaseAttestation.Verify(sigstore.Sign(subjects, gitRef: "refs/heads/main", certificateRef: "refs/heads/feature-x"), sigstore.Trust, "mixed"));
        Assert.Contains("its certificate's ref refs/heads/feature-x is not the ref of the workflow it names, refs/heads/main", refused.Message);
    }

    [Fact]
    public void A_running_service_whose_image_no_release_attests_is_marked_as_an_unreleased_build()
    {
        var path = Release(Console, Runtime, State, Egress);
        var images = new HostAttestedImages(sigstore.Trust, [Path.GetDirectoryName(path)!]);
        var built = "sha256:" + new string('9', 64);
        var marked = images.Mark([
            new ServiceStatus("console", "c1", ServiceContainerState.Running, "healthy", null) { Image = built },
            new ServiceStatus("runner", "r1", ServiceContainerState.Running, null, null) { Image = "ghcr.io/example/dbdatakit-runner@sha256:" + new string('4', 64) },
            new ServiceStatus("gateway", "g1", ServiceContainerState.Running, null, null) { Image = Console.Replace("console", "gateway", StringComparison.Ordinal) },
            new ServiceStatus("workspace", null, null, null, "no container") { Image = built },
            new ServiceStatus(HostStateServer.Service, "s1", ServiceContainerState.Running, null, null) { Image = built },
        ]);
        Assert.Equal(["unreleased console build", "unreleased Runner build", null, null, "unreleased state database build"], marked.Select(s => s.Build));
    }

    [Fact]
    public void The_release_the_services_run_is_the_held_release_that_names_every_image()
    {
        var path = Release(Console, Runtime, State, Egress);
        var images = new HostAttestedImages(sigstore.Trust, [Path.GetDirectoryName(path)!]);
        var named = HostInstall.ReadImages(path).Images;
        var settings = new HostSettings("/run/docker.sock", root, [.. Hosting.Startup.SuiteServices.All.Select(s => new HostedService(s, named[HostedService.NameOf(s)], []))]);
        var running = images.Running(settings);
        Assert.Equal("2026.12.20.900", running?.Version);
        Assert.Equal(TestSigstore.Commit, running?.Commit);

        var other = new HostSettings("/run/docker.sock", root, [.. settings.Services.Select(s => s.Name == "runner" ? s with { Image = "sha256:" + new string('9', 64) } : s)]);
        Assert.Null(images.Running(other));
    }
}
