using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Signer.Tests;

/// <summary>
/// The signer's own rules, through its protocol: a certificate only for a join token it recorded and a proof made with that token over its root, a
/// renewal only with the current key's proof of a certificate it issued and did not revoke, a policy only from a text that reads, numbered so that a
/// restore is found, and the console's records taken over once.
/// </summary>
public sealed class SuiteSignerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ddk-signer-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.Parse("2026-12-20T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly MemorySecrets _secrets = new();
    private readonly SuiteSigner _signer;
    private readonly SignerClient _client;

    public SuiteSignerTests()
    {
        _signer = new SuiteSigner(_secrets, _secrets, _folder, _clock, LocalSuiteIssuer.TestDomain);
        _client = new SignerClient(new LocalSignerChannel(_signer));
    }

    public void Dispose()
    {
        _signer.Dispose();
        try { Directory.Delete(_folder, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> RecordAsync(string product = "runner", string? group = null, string[]? ceiling = null, string? machine = null)
    {
        var token = JoinTokenText.New();
        await _client.RecordTokenAsync(new SuiteToken(JoinTokenText.VerifierFor(token)!, product, group, ceiling ?? ["admin"], _clock.GetUtcNow().AddMinutes(30), machine), Ct);
        return token;
    }

    // a server's join request as the join client makes it, signed with the token's key over the root the server pinned
    private async Task<(JoinRequest Join, ECDsa Key)> JoinAsync(string token, string product = "runner", string? group = null, string instance = "runner-1", string? root = null)
    {
        var key = SuiteCredential.NewKey();
        var join = new JoinRequest("j-1", JoinTokenText.VerifierFor(token), null, product, group, instance, instance, $"https://{instance}.example.com:7822", new string('a', 64),
            Base64Url.Encode(new byte[32]), CertificateRequest: Convert.ToBase64String(SuiteCredential.Request(key)));
        var proof = JoinTokenText.KeyFor(token)!.Sign(JoinProof.Request(root ?? (await _client.AuthorityAsync(Ct)).Fingerprint, join));
        return (join with { Proof = Base64Url.Encode(proof) }, key);
    }

    private static SuiteName Runner(string instance = "runner-1", string group = "default") => SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, group, instance);

    // a proof of a call signed with key, for the name certificate carries, as a peer makes it with its own certificate
    private PeerProof Prove(ECDsa key, X509Certificate2 certificate, string call, string request) =>
        PeerProof.Make(key, call, SuiteCertificates.NameOf(certificate)!.ToString(), request, _clock.GetUtcNow());

    // a proof of a call for the certificate name asked for, as a host asks for a vault node's or a reconciler's
    private PeerProof Prove(ECDsa key, string call, SuiteName name, string request) => PeerProof.Make(key, call, name.ToString(), request, _clock.GetUtcNow());

    private static async Task<string> RefusedAsync(Func<Task> call) => (await Assert.ThrowsAsync<SignerRefusedException>(call)).Message;

    [Fact]
    public async Task The_signer_takes_back_the_records_of_a_copy_whole_and_refuses_text_that_is_not_records()
    {
        var kept = await RecordAsync();
        var file = _signer.Records.FilePath;
        var copy = File.ReadAllText(file);
        var before = await _signer.StatusAsync(Ct);
        var token = await RecordAsync();
        Assert.NotEqual(copy, File.ReadAllText(file));

        var restored = await _signer.RestoreRecordsAsync(copy, Ct);
        Assert.Equal(before.Sequence, restored.Sequence);
        Assert.Equal(copy, File.ReadAllText(file));
        Assert.Contains("signer-records/9", (await Assert.ThrowsAsync<InvalidDataException>(() => _signer.RestoreRecordsAsync("""{"schema": "signer-records/9"}""", Ct))).Message);
        Assert.Equal(copy, File.ReadAllText(file));
        // the token recorded after the copy is gone with it: its machine is given a new one
        var (lost, _) = await JoinAsync(token);
        Assert.Contains("recorded no join token", await RefusedAsync(() => _client.JoinAsync(lost, Runner(), Ct)));
        Assert.NotNull((await _client.JoinAsync((await JoinAsync(kept)).Join, Runner(), Ct)).Certificate);

    }

    [Fact]
    public async Task A_join_is_issued_only_for_a_token_the_signer_recorded_once_and_with_a_proof_over_its_root()
    {
        var (unrecorded, _) = await JoinAsync(JoinTokenText.New());
        Assert.Contains("recorded no join token", await RefusedAsync(() => _client.JoinAsync(unrecorded, Runner(), Ct)));

        var token = await RecordAsync();
        var (elsewhere, _) = await JoinAsync(token, root: new string('0', 64));
        Assert.Contains("does not verify", await RefusedAsync(() => _client.JoinAsync(elsewhere, Runner(), Ct)));

        var (join, _) = await JoinAsync(token);
        var issued = await _client.JoinAsync(join, Runner(), Ct);
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
        Assert.Equal(Runner(), SuiteCertificates.NameOf(certificate));

        Assert.Contains("was spent", await RefusedAsync(() => _client.JoinAsync(join, Runner(), Ct)));
        Assert.Contains("recorded a token with this verifier before",
            await RefusedAsync(() => _client.RecordTokenAsync(new SuiteToken(join.TokenKey!, "runner", null, ["admin"], _clock.GetUtcNow().AddMinutes(5)), Ct)));
    }

    [Fact]
    public async Task A_server_join_issues_only_the_kinds_a_server_joins_as()
    {
        // a machine's token spent by a server's join would make a host certificate for any address the join states; it is refused and spends nothing
        var machine = await RecordAsync(HostJoinPaths.Product, machine: "vault-1.example.com");
        var (asHost, _) = await JoinAsync(machine, product: HostJoinPaths.Product, instance: "h-1");
        var host = SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Host, null, "h-1");
        var refused = await RefusedAsync(() => _client.JoinAsync(asHost, host, Ct));
        Assert.Contains("issues only the kinds gateway, runner, workspace, proxy, not host", refused);
        Assert.DoesNotContain(await _signer.Records.ReadAsync(book => book.Certificates.Select(c => c.Name).ToList(), Ct), n => n == host.ToString());
        Assert.Null(await _signer.Records.ReadAsync(book => book.Tokens.Single(t => t.Verifier == asHost.TokenKey).SpentAt, Ct));

        foreach (var (product, kind, group) in new[] { ("gateway", SuiteKinds.Gateway, "main"), ("runner", SuiteKinds.Runner, "main"), ("workspace", SuiteKinds.Workspace, (string?)null), ("proxy-x64", SuiteKinds.Proxy, "windows") })
        {
            var (join, _) = await JoinAsync(await RecordAsync(product), product: product, instance: product + "-1");
            var issued = await _client.JoinAsync(join, SuiteName.Of(LocalSuiteIssuer.TestDomain, kind, group, product + "-1"), Ct);
            using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
            Assert.Equal(kind, SuiteCertificates.NameOf(certificate)!.Kind);
        }
    }

    [Fact]
    public async Task A_join_s_group_product_and_name_follow_the_token_and_the_console_s_expectation()
    {
        var token = await RecordAsync(group: "eu");
        var (otherGroup, _) = await JoinAsync(token, group: "us");
        Assert.Contains("the token is for group eu", await RefusedAsync(() => _client.JoinAsync(otherGroup, Runner(group: "eu"), Ct)));
        var (gateway, _) = await JoinAsync(token, product: "gateway");
        Assert.Contains("the token is for a runner", await RefusedAsync(() => _client.JoinAsync(gateway, Runner(group: "eu"), Ct)));
        var (join, _) = await JoinAsync(token);
        Assert.Contains("the console asked for a certificate for", await RefusedAsync(() => _client.JoinAsync(join, Runner("runner-2", "eu"), Ct)));

        // a cancelled token joins nothing
        var cancelled = await RecordAsync();
        await _client.CancelTokenAsync(JoinTokenText.VerifierFor(cancelled)!, Ct);
        var (late, _) = await JoinAsync(cancelled);
        Assert.Contains("was cancelled", await RefusedAsync(() => _client.JoinAsync(late, Runner(), Ct)));

        // a token for a product the suite does not join, or for longer than a day, is not recorded
        Assert.Contains("not a server", await RefusedAsync(() => _client.RecordTokenAsync(new SuiteToken(Base64Url.Encode(new byte[32]), "mailer", null, [], _clock.GetUtcNow().AddMinutes(5)), Ct)));
        Assert.Contains("at most 24 hours", await RefusedAsync(() => _client.RecordTokenAsync(new SuiteToken(Base64Url.Encode(new byte[32]), "runner", null, [], _clock.GetUtcNow().AddDays(2)), Ct)));
    }

    // the ceiling the policy part of the runner group "default" lists for name, as a peer of that group reads it
    private async Task<IReadOnlyList<string>> CeilingInPartAsync(SuiteName name, string? text = null)
    {
        var key = PolicyParts.KeyOf(name)!;
        var signed = await _client.PublishAsync(text, null, Ct, parts: [key]);
        using var authority = await _client.AuthorityAsync(Ct);
        var part = PublishedPolicy.Verify(signed.Parts[key], authority.Root, "the test", _clock.GetUtcNow());
        // the whole policy, which only the console holds, lists it too
        Assert.Equal(part.CeilingOf(name), PublishedPolicy.Verify(signed.Text, authority.Root, "the test", _clock.GetUtcNow()).CeilingOf(name));
        return part.CeilingOf(name);
    }

    [Fact]
    public async Task A_peer_s_ceiling_is_the_signer_s_from_the_join_token_listed_in_the_policy_by_name_and_never_in_the_certificate()
    {
        var (join, key) = await JoinAsync(await RecordAsync(ceiling: ["operator", "viewer"]));
        var issued = await _client.JoinAsync(join, Runner(), Ct);
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
        // the certificate carries one URI, its name
        Assert.Equal(Runner(), SuiteCertificates.NameOf(certificate));
        Assert.DoesNotContain("dbdatakit-ceiling", System.Text.Encoding.ASCII.GetString(certificate.RawData), StringComparison.Ordinal);
        Assert.Equal(["operator", "viewer"], await CeilingInPartAsync(Runner()));

        // the console's policy text cannot set or raise a ceiling
        var refused = await RefusedAsync(() => _client.PublishAsync($"schema: trust-policy/1\nceilings:\n  {Runner()}: [admin]\n", null, Ct));
        Assert.Contains("line 2: the key 'ceilings' is not the policy's to set", refused);
        Assert.Equal(["operator", "viewer"], await CeilingInPartAsync(Runner()));

        // a renewed certificate has its ceiling at once, in the next part
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
        var renewed = await _client.RenewAsync(certificate, request, Prove(key, certificate, ProofCalls.Renew, request), Ct);
        using var next = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(renewed.Certificate));
        Assert.Equal(Runner(), SuiteCertificates.NameOf(next));
        Assert.Equal(["operator", "viewer"], await CeilingInPartAsync(Runner()));

        // a new join of the name replaces it
        _clock.Advance(TimeSpan.FromSeconds(1));
        var (again, _) = await JoinAsync(await RecordAsync(ceiling: ["viewer"]));
        await _client.JoinAsync(again, Runner(), Ct);
        Assert.Equal(["viewer"], await CeilingInPartAsync(Runner()));

        // another group's part lists no ceiling of this runner, and a revoked peer has none
        var other = await _client.PublishAsync(null, null, Ct, parts: ["runner/eu"]);
        Assert.DoesNotContain("viewer", other.Parts["runner/eu"], StringComparison.Ordinal);
        await _client.RevokeAsync("runner-1", Ct);
        Assert.Empty(await CeilingInPartAsync(Runner()));

        // a token whose ceiling is not role names is not recorded
        Assert.Contains("not a role name", await RefusedAsync(() => _client.RecordTokenAsync(new SuiteToken(Base64Url.Encode(new byte[32]), "runner", null, ["ad min"], _clock.GetUtcNow().AddMinutes(5)), Ct)));
    }

    [Fact]
    public async Task A_renewal_needs_the_current_key_s_proof_and_a_certificate_the_signer_issued_and_did_not_revoke()
    {
        var (join, key) = await JoinAsync(await RecordAsync());
        var issued = await _client.JoinAsync(join, Runner(), Ct);
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));

        Assert.Contains("no proof", await RefusedAsync(() => _client.RenewAsync(certificate, request, null, Ct)));
        Assert.Contains("not signed with the key", await RefusedAsync(() => _client.RenewAsync(certificate, request, Prove(SuiteCredential.NewKey(), certificate, ProofCalls.Renew, request), Ct)));
        var renewed = await _client.RenewAsync(certificate, request, Prove(key, certificate, ProofCalls.Renew, request), Ct);
        using var next = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(renewed.Certificate));
        Assert.Equal(Runner(), SuiteCertificates.NameOf(next));

        Assert.Equal(2, await _client.RevokeAsync("runner-1", Ct));
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Contains("was revoked", await RefusedAsync(() => _client.RenewAsync(certificate, request, Prove(key, certificate, ProofCalls.Renew, request), Ct)));

        // a certificate another authority issued is not one of the signer's
        using var stranger = new SuiteSigner(new MemorySecrets(), new MemorySecrets(), _folder + "-other", _clock, LocalSuiteIssuer.TestDomain);
        try
        {
            var otherClient = new SignerClient(new LocalSignerChannel(stranger));
            var token = JoinTokenText.New();
            await otherClient.RecordTokenAsync(new SuiteToken(JoinTokenText.VerifierFor(token)!, "runner", null, [], _clock.GetUtcNow().AddMinutes(5)), Ct);
            var otherKey = SuiteCredential.NewKey();
            var otherJoin = new JoinRequest("j-2", JoinTokenText.VerifierFor(token), null, "runner", null, "runner-9", "runner-9", "https://runner-9.example.com", new string('a', 64),
                Base64Url.Encode(new byte[32]), CertificateRequest: Convert.ToBase64String(SuiteCredential.Request(otherKey)));
            otherJoin = otherJoin with { Proof = Base64Url.Encode(JoinTokenText.KeyFor(token)!.Sign(JoinProof.Request((await otherClient.AuthorityAsync(Ct)).Fingerprint, otherJoin))) };
            using var foreign = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((await otherClient.JoinAsync(otherJoin, Runner("runner-9"), Ct)).Certificate));
            Assert.Contains("not issued by this suite's signer",
                await RefusedAsync(() => _client.RenewAsync(foreign, request, Prove(otherKey, foreign, ProofCalls.Renew, request), Ct)));
        }
        finally
        {
            Directory.Delete(_folder + "-other", recursive: true);
        }
    }

    [Fact]
    public async Task A_proof_names_its_call_and_name_and_is_taken_once_also_after_the_signer_restarts()
    {
        await _client.PublishAsync(ThreeNodes, null, Ct);
        var (host, key) = await HostAsync("m2.example.com", "h-2");
        using var _ = host;
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
        var node = SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "work", "m2.example.com");
        var reconciler = SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, "work", "m2.example.com");

        // a proof made for one call, or for one name, is refused by every other
        Assert.Contains("for another call or name", await RefusedAsync(() => _client.RenewAsync(host, request, Prove(key, ProofCalls.Vault, node, request), Ct)));
        Assert.Contains("for another call or name", await RefusedAsync(() => _client.VaultAsync(host, request, Prove(key, host, ProofCalls.Renew, request), node, Ct)));
        Assert.Contains("for another call or name", await RefusedAsync(() => _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, node, request), reconciler, Ct)));
        Assert.Contains("for another call or name", await RefusedAsync(() => _client.SealStateAsync(host, "work", Prove(key, host, ProofCalls.SealSetUp, "work"), Ct)));

        // a proof is taken once, and the signer keeps its nonces in its records: a replay after a restart is refused too
        var proof = Prove(key, host, ProofCalls.Renew, request);
        await _client.RenewAsync(host, request, proof, Ct);
        Assert.Contains("used before", await RefusedAsync(() => _client.RenewAsync(host, request, proof, Ct)));
        using var restarted = new SuiteSigner(_secrets, _secrets, _folder, _clock, LocalSuiteIssuer.TestDomain);
        var again = new SignerClient(new LocalSignerChannel(restarted));
        Assert.Contains("used before", await RefusedAsync(() => again.RenewAsync(host, request, proof, Ct)));
        // once its life is over the nonce leaves the records, and the proof is refused for its time
        _clock.Advance(PeerProof.NonceLife + TimeSpan.FromMinutes(1));
        Assert.Contains("check the peer's clock", await RefusedAsync(() => again.RenewAsync(host, request, proof, Ct)));
    }

    [Fact]
    public async Task The_trust_domain_given_at_setup_is_written_into_the_root_and_kept_whatever_a_restart_is_given()
    {
        await _signer.EnsureAsync(Ct);
        Assert.Equal(LocalSuiteIssuer.TestDomain, _signer.TrustDomain);
        using var restarted = new SuiteSigner(_secrets, _secrets, _folder, _clock, "another.test");
        await restarted.EnsureAsync(Ct);
        Assert.Equal(LocalSuiteIssuer.TestDomain, restarted.TrustDomain);

        // a signer given none makes one of its own
        var secrets = new MemorySecrets();
        using var made = new SuiteSigner(secrets, secrets, _folder + "-made", _clock);
        await made.EnsureAsync(Ct);
        Assert.Matches("^dbdatakit-[0-9a-f]{12}$", made.TrustDomain);
        Assert.Throws<ArgumentException>(() => new SuiteSigner(secrets, secrets, _folder + "-bad", _clock, "Not A Domain"));
    }

    [Fact]
    public async Task The_policy_number_grows_with_each_change_and_a_peer_that_proves_it_holds_a_higher_one_stops_renewals_until_a_person_confirms()
    {
        var first = await _client.PublishAsync(null, null, Ct);
        Assert.True(first.Sequence >= _clock.GetUtcNow().ToUnixTimeSeconds());
        _clock.Advance(TimeSpan.FromHours(1));
        var same = await _client.PublishAsync(null, null, Ct);
        Assert.Equal(first.Sequence, same.Sequence);

        var wider = await _client.PublishAsync("schema: trust-policy/1\nzones:\n  - name: work\n    groups: [runner/eu]\n    secrets: [db/*]\n    vault: {provider: hashicorp-vault}\nrules:\n  - caller: runner/eu\n    read_secrets: [db/login]\n", null, Ct);
        Assert.True(wider.Sequence > first.Sequence);
        Assert.Equal(["runner/eu read the secret db/login", "the zone work keep its secrets in hashicorp-vault"], wider.Widened);
        // the text it signs next, with none given, is the last one
        Assert.Empty((await _client.PublishAsync(null, null, Ct)).Widened);
        // a zone's vault widens: another place, and a machine, that will hold the zone's secrets
        var nodes = await _client.PublishAsync("schema: trust-policy/1\nzones:\n  - name: work\n    groups: [runner/eu]\n    secrets: [db/*]\n    vault:\n      nodes: [{machine: m1}]\nrules:\n  - caller: runner/eu\n    read_secrets: [db/login]\n", null, Ct);
        Assert.Equal(["the zone work keep its secrets in openbao", "the machine m1 hold a vault node of the zone work"], nodes.Widened);
        // so does the machine named for the one zone of a policy that names no zones
        Assert.Equal(["the zone main keep its secrets in openbao", "the machine console-1 hold a vault node of the zone main"],
            (await _client.PublishAsync("schema: trust-policy/1\nvault: {nodes: [{machine: console-1}]}\n", null, Ct)).Widened);

        Assert.Contains("trust-policy", await RefusedAsync(() => _client.PublishAsync("schema: nonsense/9\n", null, Ct)));

        var (join, key) = await JoinAsync(await RecordAsync());
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((await _client.JoinAsync(join, Runner(), Ct)).Certificate));
        var current = (await _client.PublishAsync(null, null, Ct)).Sequence;
        SignerHeld Held(long number, ECDsa? by = null) =>
            new(number, Convert.ToBase64String(certificate.RawData), Prove(by ?? key, certificate, ProofCalls.Held, HeldNumber.Text(number)));

        // a held number the peer did not prove, or proved with another key, or far above the time, is not taken: the number and the mode stay
        var unproven = await _client.PublishAsync(null, new SignerHeld(current + 100, Convert.ToBase64String(certificate.RawData), null), Ct);
        Assert.Contains("no proof", unproven.HeldRefused);
        var otherKey = await _client.PublishAsync(null, Held(current + 100, SuiteCredential.NewKey()), Ct);
        Assert.Contains("not signed with the key", otherKey.HeldRefused);
        var otherNumber = await _client.PublishAsync(null, Held(current + 100) with { Number = current + 200 }, Ct);
        Assert.Contains("not signed with the key", otherNumber.HeldRefused);
        var far = _clock.GetUtcNow().ToUnixTimeSeconds() + (long)SuiteSigner.HeldAhead.TotalSeconds + 60;
        var tooHigh = await _client.PublishAsync(null, Held(far), Ct);
        Assert.Contains("above the signer's time", tooHigh.HeldRefused);
        foreach (var refused in new[] { unproven, otherKey, otherNumber, tooHigh })
        {
            Assert.Equal(current, refused.Sequence);
            Assert.Null(refused.RestoredAt);
        }
        Assert.Null((await _signer.StatusAsync(Ct)).RestoredAt);
        // a number below the signer's own needs no proof: it changes nothing
        Assert.Null((await _client.PublishAsync(null, new SignerHeld(current - 1, null, null), Ct)).HeldRefused);

        // a peer proves it holds a number at or above the signer's: its records were restored
        var proof = Held(current + 100);
        var restored = await _client.PublishAsync(null, proof, Ct);
        Assert.Null(restored.HeldRefused);
        Assert.NotNull(restored.RestoredAt);
        Assert.True(restored.Sequence > current + 100);
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
        Assert.Contains("restored from a backup", await RefusedAsync(() => _client.RenewAsync(certificate, request, Prove(key, certificate, ProofCalls.Renew, request), Ct)));
        Assert.True(await _signer.ConfirmRestoreAsync(Ct));
        await _client.RenewAsync(certificate, request, Prove(key, certificate, ProofCalls.Renew, request), Ct);
    }

    // a machine's join by its host, as the host's join client makes it, with a token made for the machine; the host's certificate names the machine
    private async Task<(X509Certificate2 Certificate, ECDsa Key)> HostAsync(string machine, string id) =>
        await HostJoinAsync(await RecordAsync(HostJoinPaths.Product, machine: machine), machine, id);

    // a host's join with a recorded token, stating the machine it joins as
    private async Task<(X509Certificate2 Certificate, ECDsa Key)> HostJoinAsync(string token, string stated, string id)
    {
        var key = SuiteCredential.NewKey();
        var join = new HostJoinRequest(JoinTokenText.VerifierFor(token), null, stated, Base64Url.Encode(RandomNumberGenerator.GetBytes(32)), [],
            Convert.ToBase64String(SuiteCredential.Request(key)));
        var proof = JoinTokenText.KeyFor(token)!.Sign(HostJoinProof.Join((await _client.AuthorityAsync(Ct)).Fingerprint, join));
        var issued = await _client.HostJoinAsync(join with { Proof = Base64Url.Encode(proof) }, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Host, null, id), Ct);
        return (X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate)), key);
    }

    [Fact]
    public async Task A_host_s_certificate_names_the_machine_its_token_names_and_a_machine_that_holds_one_gets_no_second()
    {
        // the host states the machine the token names, in another letter case: the certificate names the token's
        var token = await RecordAsync(HostJoinPaths.Product, machine: "Runner-1.example.com");
        var (host, key) = await HostJoinAsync(token, "runner-1.example.com", "h-1");
        using (host)
        {
            Assert.Equal(["Runner-1.example.com"], SuiteCertificates.AddressesOf(host));
            // a renewal keeps the machine, and a renewed certificate is no second join
            var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
            using var renewed = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((await _client.RenewAsync(host, request, Prove(key, host, ProofCalls.Renew, request), Ct)).Certificate));
            Assert.Equal(["Runner-1.example.com"], SuiteCertificates.AddressesOf(renewed));
        }

        // a join with a token made for runner-1 that states runner-2 is refused, naming both, and the token stays unspent
        var other = await RecordAsync(HostJoinPaths.Product, machine: "runner-2.example.com");
        Assert.Contains("the token was made for the machine runner-2.example.com, and the host joins as runner-1.example.com",
            await RefusedAsync(() => HostJoinAsync(other, "runner-1.example.com", "h-2")));
        // a second join as a machine that holds a certificate is refused, also with a token made for it, until the machine is forgotten
        var again = await RecordAsync(HostJoinPaths.Product, machine: "runner-1.example.com");
        Assert.Contains("the machine runner-1.example.com holds a host's certificate already (spiffe://suite.test/host/h-1",
            await RefusedAsync(() => HostJoinAsync(again, "runner-1.example.com", "h-3")));
        Assert.Equal(2, await _client.RevokeAsync("h-1", Ct));
        var (rejoined, _) = await HostJoinAsync(again, "runner-1.example.com", "h-3");
        using (rejoined) Assert.Equal(["runner-1.example.com"], SuiteCertificates.AddressesOf(rejoined));
        var (second, _) = await HostJoinAsync(other, "runner-2.example.com", "h-2");
        second.Dispose();

        // a machine's token names its machine, and a server's none
        Assert.Contains("names the machine it joins", await RefusedAsync(() => RecordAsync(HostJoinPaths.Product)));
        Assert.Contains("names the machine it joins", await RefusedAsync(() => RecordAsync(HostJoinPaths.Product, machine: "not a name")));
        Assert.Contains("a runner's token names no machine", await RefusedAsync(() => RecordAsync(machine: "runner-1.example.com")));

        // a machine's token recorded before tokens named their machine is refused at the join, saying a new token is needed
        var old = JoinTokenText.New();
        await _signer.Records.ChangeAsync(book =>
        {
            book.Tokens.Add(new SignerTokenRow(JoinTokenText.VerifierFor(old)!, HostJoinPaths.Product, null, [], _clock.GetUtcNow().AddMinutes(30), _clock.GetUtcNow()));
            return 0;
        }, Ct);
        Assert.Contains("make a new token for the machine on the console", await RefusedAsync(() => HostJoinAsync(old, "runner-9.example.com", "h-9")));
    }

    [Fact]
    public async Task A_host_s_certificate_recorded_with_no_machine_takes_its_machine_at_renewal_and_the_machine_then_gets_no_second()
    {
        var (host, key) = await HostAsync("runner-1.example.com", "h-1");
        using var _ = host;
        // the row as the signer recorded a host's certificate before it kept the machine
        await _signer.Records.ChangeAsync(book =>
        {
            for (var i = 0; i < book.Certificates.Count; i++) book.Certificates[i] = book.Certificates[i] with { Machine = null };
            return 0;
        }, Ct);
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
        using var renewed = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((await _client.RenewAsync(host, request, Prove(key, host, ProofCalls.Renew, request), Ct)).Certificate));
        var fingerprint = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(renewed);
        Assert.Equal("runner-1.example.com", await _signer.Records.ReadAsync(book => book.Certificates.Single(c => c.Fingerprint == fingerprint).Machine, Ct));

        var again = await RecordAsync(HostJoinPaths.Product, machine: "runner-1.example.com");
        Assert.Contains("the machine runner-1.example.com holds a host's certificate already (spiffe://suite.test/host/h-1",
            await RefusedAsync(() => HostJoinAsync(again, "runner-1.example.com", "h-2")));
    }

    private const string ThreeNodes = "schema: trust-policy/1\nzones:\n  - name: work\n    groups: [runner/eu]\n    secrets: [db/*]\n    vault:\n      nodes: [{machine: m1.example.com}, {machine: m2.example.com}, {machine: m3.example.com}]\n";

    [Fact]
    public async Task A_vault_node_s_certificate_goes_to_the_host_of_a_machine_the_policy_places_the_node_on_and_is_revoked_with_the_host_or_the_node()
    {
        await _client.PublishAsync(ThreeNodes, null, Ct);
        var (host, key) = await HostAsync("m2.example.com", "h-2");
        using var _ = host;
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
        var node = SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "work", "m2.example.com");

        var issued = await _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, node, request), node, Ct);
        using (var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate)))
        {
            Assert.Equal(node, SuiteCertificates.NameOf(certificate));
            Assert.Equal(["m2.example.com"], SuiteCertificates.AddressesOf(certificate));
        }

        // the request is signed with the host's key, for the machine its certificate names, of the zone that places a node there
        Assert.Contains("not signed with the key", await RefusedAsync(() => _client.VaultAsync(host, request, Prove(SuiteCredential.NewKey(), ProofCalls.Vault, node, request), node, Ct)));
        Assert.Contains("of the machine m2.example.com", await RefusedAsync(() =>
            _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "work", "m1.example.com"), request), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "work", "m1.example.com"), Ct)));
        Assert.Contains("places no node of the zone 'other'", await RefusedAsync(() =>
            _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "other", "m2.example.com"), request), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "other", "m2.example.com"), Ct)));
        var (outside, outsideKey) = await HostAsync("m9.example.com", "h-9");
        using (outside)
            Assert.Contains("places no node of the zone 'work' on the machine m9.example.com", await RefusedAsync(() =>
                _client.VaultAsync(outside, request, Prove(outsideKey, ProofCalls.Vault, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "work", "m9.example.com"), request), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "work", "m9.example.com"), Ct)));
        // only a host asks for one
        var (join, runnerKey) = await JoinAsync(await RecordAsync());
        using var runner = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((await _client.JoinAsync(join, Runner(), Ct)).Certificate));
        Assert.Contains("is not a host", await RefusedAsync(() => _client.VaultAsync(runner, request, Prove(runnerKey, ProofCalls.Vault, node, request), node, Ct)));

        // a policy that no longer places the node revokes its certificate; forgetting the host revokes the one issued after
        var dropped = await _client.PublishAsync(ThreeNodes.Replace("m2.example.com", "m4.example.com", StringComparison.Ordinal), null, Ct);
        using var authority = await _client.AuthorityAsync(Ct);
        var policy = PublishedPolicy.Verify(dropped.Text, authority.Root, "the test", _clock.GetUtcNow());
        Assert.Contains(policy.Revoked, r => r.Name == node.ToString());
        await _client.PublishAsync(ThreeNodes, null, Ct);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, node, request), node, Ct);
        Assert.Equal(2, await _client.RevokeAsync("h-2", Ct));
        Assert.Equal(2, (await _client.CertificatesAsync(null, Ct)).Count(c => c.Name == node.ToString() && c.RevokedAt is not null));
    }

    [Fact]
    public async Task A_zone_s_reconciler_s_certificate_goes_to_the_host_of_a_machine_that_holds_a_node_and_is_revoked_with_the_host_or_the_node()
    {
        await _client.PublishAsync(ThreeNodes, null, Ct);
        var (host, key) = await HostAsync("m2.example.com", "h-2");
        using var _ = host;
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
        var reconciler = SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, "work", "m2.example.com");

        var issued = await _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, reconciler, request), reconciler, Ct);
        using (var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate)))
            Assert.Equal(reconciler, SuiteCertificates.NameOf(certificate));
        // the same checks as a node's: the host's own machine, a zone that places a node there
        Assert.Contains("of the machine m2.example.com", await RefusedAsync(() =>
            _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, "work", "m1.example.com"), request), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, "work", "m1.example.com"), Ct)));
        Assert.Contains("places no node of the zone 'other'", await RefusedAsync(() =>
            _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, "other", "m2.example.com"), request), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, "other", "m2.example.com"), Ct)));
        // no other kind is issued this way
        Assert.Contains("names no vault node or reconciler", await RefusedAsync(() =>
            _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "work", "m2.example.com"), request), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "work", "m2.example.com"), Ct)));

        // a policy that no longer places a node on the machine revokes the reconciler's certificate; forgetting the host revokes the one issued after
        var dropped = await _client.PublishAsync(ThreeNodes.Replace("m2.example.com", "m4.example.com", StringComparison.Ordinal), null, Ct);
        using var authority = await _client.AuthorityAsync(Ct);
        Assert.Contains(PublishedPolicy.Verify(dropped.Text, authority.Root, "the test", _clock.GetUtcNow()).Revoked, r => r.Name == reconciler.ToString());
        await _client.PublishAsync(ThreeNodes, null, Ct);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, reconciler, request), reconciler, Ct);
        Assert.Equal(2, await _client.RevokeAsync("h-2", Ct));
        Assert.Equal(2, (await _client.CertificatesAsync(null, Ct)).Count(c => c.Name == reconciler.ToString() && c.RevokedAt is not null));
    }

    [Fact]
    public async Task A_zone_s_seal_key_is_made_for_the_host_of_its_first_node_sealed_for_its_request_and_the_other_hosts_are_told_to_ask_the_cluster()
    {
        await _client.PublishAsync(ThreeNodes, null, Ct);
        var (first, firstKey) = await HostAsync("m1.example.com", "h-1");
        var (second, secondKey) = await HostAsync("m2.example.com", "h-2");
        using var _ = first;
        using var __ = second;
        using var request = VaultSealKey.NewRequestKey();
        var asked = new VaultSealRequest("work", "m1.example.com", Convert.ToBase64String(request.ExportSubjectPublicKeyInfo())).Text();

        var answer = await _client.SealAsync(first, asked, Prove(firstKey, first, ProofCalls.Seal, asked), Ct);
        var key = VaultSealKey.Unwrap(answer.SealKey!, request, "work");
        Assert.Equal(VaultSealKey.Length, key.Length);
        // the signer keeps that it gave it, never the key
        var records = await File.ReadAllTextAsync(Directory.GetFiles(_folder, SignerRecords.FileName, SearchOption.AllDirectories).Single(), Ct);
        Assert.Contains("\"zone\": \"work\"", records);
        Assert.DoesNotContain(Convert.ToBase64String(key), records);

        // a node that is not the first gets it from a host of the cluster
        var other = new VaultSealRequest("work", "m2.example.com", Convert.ToBase64String(request.ExportSubjectPublicKeyInfo())).Text();
        var held = await _client.SealAsync(second, other, Prove(secondKey, second, ProofCalls.Seal, other), Ct);
        Assert.True(held.SealHeld);
        Assert.Null(held.SealKey);
        // the request names the host's own machine, in a zone that places a node there, signed with its key
        Assert.Contains("the host's certificate is of the machine m2.example.com", await RefusedAsync(() =>
            _client.SealAsync(second, asked, Prove(secondKey, second, ProofCalls.Seal, asked), Ct)));
        Assert.Contains("not signed with the key", await RefusedAsync(() =>
            _client.SealAsync(second, other, Prove(SuiteCredential.NewKey(), second, ProofCalls.Seal, other), Ct)));
        var elsewhere = new VaultSealRequest("other", "m2.example.com", Convert.ToBase64String(request.ExportSubjectPublicKeyInfo())).Text();
        Assert.Contains("places no node of the zone 'other'", await RefusedAsync(() =>
            _client.SealAsync(second, elsewhere, Prove(secondKey, second, ProofCalls.Seal, elsewhere), Ct)));

        // once the first node's host says the cluster is set up, the signer makes no second key for the zone, and only that host may say so
        var report = new VaultSetUpReport("work", "c808c508-ed91-89e5-64f5-1211abd91324").Text();
        Assert.Contains("places no first node of the zone 'work'", await RefusedAsync(() =>
            _client.SealSetUpAsync(second, report, Prove(secondKey, second, ProofCalls.SealSetUp, report), Ct)));
        // a report that names no cluster id, as a host of an earlier release sends it, is refused naming why
        Assert.Contains("a host of an earlier release sends only the zone", await RefusedAsync(() =>
            _client.SealSetUpAsync(first, "work", Prove(firstKey, first, ProofCalls.SealSetUp, "work"), Ct)));
        // any host of the zone may ask whether it is set up; until the first node's host says so, the answer is no
        Assert.Equal(new SealState(false), await _client.SealStateAsync(second, "work", Prove(secondKey, second, ProofCalls.SealState, "work"), Ct));
        Assert.Contains("places no node of the zone 'other'", await RefusedAsync(() =>
            _client.SealStateAsync(second, "other", Prove(secondKey, second, ProofCalls.SealState, "other"), Ct)));
        Assert.Contains("not signed with the key", await RefusedAsync(() =>
            _client.SealStateAsync(second, "work", Prove(SuiteCredential.NewKey(), second, ProofCalls.SealState, "work"), Ct)));
        await _client.SealSetUpAsync(first, report, Prove(firstKey, first, ProofCalls.SealSetUp, report), Ct);
        // every host of the zone gets the id of the cluster the first node's host set up, which it compares its node's with
        Assert.Equal(new SealState(true, "c808c508-ed91-89e5-64f5-1211abd91324"), await _client.SealStateAsync(second, "work", Prove(secondKey, second, ProofCalls.SealState, "work"), Ct));
        Assert.Equal(new SealState(true, "c808c508-ed91-89e5-64f5-1211abd91324"), await _client.SealStateAsync(first, "work", Prove(firstKey, first, ProofCalls.SealState, "work"), Ct));
        // after a person reset the cluster, the first node's host reports the new one, and the signer keeps its id in place of the old
        var reset = new VaultSetUpReport("work", "3c422f67-0523-15d7-6530-7272f41dc9ab").Text();
        await _client.SealSetUpAsync(first, reset, Prove(firstKey, first, ProofCalls.SealSetUp, reset), Ct);
        Assert.Equal("3c422f67-0523-15d7-6530-7272f41dc9ab", (await _client.SealStateAsync(second, "work", Prove(secondKey, second, ProofCalls.SealState, "work"), Ct)).Cluster);
        Assert.Contains("\"cluster\": \"3c422f67-0523-15d7-6530-7272f41dc9ab\"", await File.ReadAllTextAsync(Directory.GetFiles(_folder, SignerRecords.FileName, SearchOption.AllDirectories).Single(), Ct));
        var again = await _client.SealAsync(first, asked, Prove(firstKey, first, ProofCalls.Seal, asked), Ct);
        Assert.True(again.SealHeld);
        Assert.Null(again.SealKey);

        // a policy that no longer runs the zone's cluster forgets the key was given
        await _client.PublishAsync("schema: trust-policy/1\nzones:\n  - name: work\n    groups: [runner/eu]\n    secrets: [db/*]\n    vault:\n      provider: azure-key-vault\n", null, Ct);
        Assert.DoesNotContain("\"zone\": \"work\"", await File.ReadAllTextAsync(Directory.GetFiles(_folder, SignerRecords.FileName, SearchOption.AllDirectories).Single(), Ct));
    }

    [Fact]
    public async Task The_one_zone_s_node_goes_only_to_the_host_of_the_machine_the_policy_names_and_is_revoked_once_the_policy_names_another()
    {
        var (console, consoleKey) = await HostAsync("console.example.com", "h-1");
        var (other, otherKey) = await HostAsync("other.example.com", "h-2");
        using var _ = console;
        using var __ = other;
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
        SuiteName Of(string kind, string machine) => SuiteName.Of(LocalSuiteIssuer.TestDomain, kind, TrustPolicy.DefaultZone, machine);
        Task<SuiteIssued> Ask(X509Certificate2 host, ECDsa key, SuiteName name) => _client.VaultAsync(host, request, Prove(key, ProofCalls.Vault, name, request), name, Ct);

        // a policy that names no machine for the zone gives no host its node, the console's machine included
        await _client.PublishAsync("schema: trust-policy/1\n", null, Ct);
        Assert.Contains("places no node of the zone 'main' on the machine console.example.com",
            await RefusedAsync(() => Ask(console, consoleKey, Of(SuiteKinds.Vault, "console.example.com"))));

        // setup names the console's machine: only its host gets the node's and the reconciler's certificates
        await _client.PublishAsync("schema: trust-policy/1\nvault:\n  nodes:\n    - machine: console.example.com\n", null, Ct);
        Assert.Contains("places no node of the zone 'main' on the machine other.example.com",
            await RefusedAsync(() => Ask(other, otherKey, Of(SuiteKinds.Vault, "other.example.com"))));
        var issued = await Ask(console, consoleKey, Of(SuiteKinds.Vault, "console.example.com"));
        using (var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate)))
            Assert.Equal(Of(SuiteKinds.Vault, "console.example.com"), SuiteCertificates.NameOf(certificate));
        await Ask(console, consoleKey, Of(SuiteKinds.Reconciler, "console.example.com"));

        // a policy that names another machine revokes the certificates of the machine it no longer names
        await _client.PublishAsync("schema: trust-policy/1\nvault:\n  nodes:\n    - machine: other.example.com\n", null, Ct);
        var certificates = await _client.CertificatesAsync(null, Ct);
        Assert.NotNull(certificates.Single(c => c.Name == Of(SuiteKinds.Vault, "console.example.com").ToString()).RevokedAt);
        Assert.NotNull(certificates.Single(c => c.Name == Of(SuiteKinds.Reconciler, "console.example.com").ToString()).RevokedAt);
        Assert.Contains("places no node of the zone 'main' on the machine console.example.com",
            await RefusedAsync(() => Ask(console, consoleKey, Of(SuiteKinds.Vault, "console.example.com"))));
        await Ask(other, otherKey, Of(SuiteKinds.Vault, "other.example.com"));
    }

    [Fact]
    public async Task The_policy_lists_only_the_proxies_the_signer_holds_a_current_certificate_for()
    {
        var product = DbDataKit.Hosting.Startup.SuiteServices.OdbcProxy64.DataFolder;
        var (join, _) = await JoinAsync(await RecordAsync(product, "windows"), product: product, group: "windows", instance: "proxy-1");
        await _client.JoinAsync(join, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Proxy, "windows", "proxy-1"), Ct);
        JoinedProxy[] named =
        [
            new("winsrv01", "proxy-1", "windows", new Uri("https://winsrv01:7881")),
            // named by the console, never issued by the signer
            new("rogue", "proxy-2", "windows", new Uri("https://rogue.example.com:7881")),
            // the issued instance under another group
            new("winsrv01-other", "proxy-1", "other", new Uri("https://winsrv01:7882")),
        ];
        var signed = await _client.PublishAsync(null, null, Ct, named);
        var authority = await _client.AuthorityAsync(Ct);
        var policy = PublishedPolicy.Verify(signed.Text, authority.Root, "the test", _clock.GetUtcNow());
        Assert.Equal([named[0]], policy.Proxies);

        // the proxy is forgotten: its certificate is revoked and the next policy lists it no more
        await _client.RevokeAsync("proxy-1", Ct);
        var after = await _client.PublishAsync(null, null, Ct, named);
        Assert.True(after.Sequence > signed.Sequence);
        Assert.Empty(PublishedPolicy.Verify(after.Text, authority.Root, "the test", _clock.GetUtcNow()).Proxies);
    }

    [Fact]
    public async Task Each_group_s_part_is_signed_with_the_whole_policy_and_the_signer_s_machine_exports_it_again_for_a_peer_that_cannot_reach_the_console()
    {
        const string text = "schema: trust-policy/1\ngroups:\n  gateway/dmz:\n    stale_days: 2\nzones:\n  - name: work\n    groups: [runner/eu, gateway/main]\n    secrets: [db/*]\n    vault: {nodes: [{machine: w1}]}\n" +
            "  - name: dmz\n    groups: [gateway/dmz]\n    secrets: [web/*]\n    vault:\n      nodes: [{machine: m1}]\nrules:\n  - caller: runner/eu\n    call: gateway/main\n  - caller: gateway/dmz\n    read_secrets: [web/login]\n";
        Assert.Contains("signed no policy yet", (await SignerService.AnswerMachineAsync(_signer, """{"call":"export-policy","part":"runner/eu"}""", Ct))["error"]!.GetValue<string>());
        var signed = await _client.PublishAsync(text, null, Ct, parts: ["runner/eu", "gateway/dmz", PolicyParts.Hosts]);
        var root = (await _client.AuthorityAsync(Ct)).Root;
        var now = _clock.GetUtcNow();
        var runner = PublishedPolicy.Verify(signed.Parts["runner/eu"], root, "the test", now);
        Assert.Equal(("runner/eu", signed.Sequence), (runner.For, runner.Sequence));
        Assert.Equal(["work"], runner.Policy.Zones.Select(z => z.Name));
        Assert.DoesNotContain("web/*", runner.Policy.Zones.SelectMany(z => z.Secrets));
        var dmz = PublishedPolicy.Verify(signed.Parts["gateway/dmz"], root, "the test", now);
        Assert.Equal(now + TimeSpan.FromDays(2), dmz.ExpiresAt);
        Assert.Empty(PublishedPolicy.Verify(signed.Parts[PolicyParts.Hosts], root, "the test", now).Policy.Rules);
        Assert.Contains("is not a part of the policy", await RefusedAsync(() => _client.PublishAsync(null, null, Ct, parts: ["runner/eu/x"])));

        // the signer's machine signs the part of the last policy again, later, with the same number
        _clock.Advance(TimeSpan.FromHours(3));
        var exported = await SignerService.AnswerMachineAsync(_signer, """{"call":"export-policy","part":"gateway/dmz"}""", Ct);
        var again = PublishedPolicy.Verify(exported["policy"]!.GetValue<string>(), root, "the export", _clock.GetUtcNow());
        Assert.Equal(("gateway/dmz", signed.Sequence, _clock.GetUtcNow()), (again.For, again.Sequence, again.Issued));
        Assert.Equal(["dmz"], again.Policy.Zones.Select(z => z.Name));
        Assert.Contains("needs the part", (await SignerService.AnswerMachineAsync(_signer, """{"call":"export-policy"}""", Ct))["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_console_gets_one_certificate_while_it_holds_a_current_one()
    {
        var key = SuiteCredential.NewKey();
        var issued = await _client.ConsoleAsync("console-1", SuiteCredential.Request(key), ["console.example.com"], Ct);
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
        Assert.Equal(SuiteKinds.Console, SuiteCertificates.NameOf(certificate)!.Kind);
        Assert.Contains("holds a current certificate", await RefusedAsync(() => _client.ConsoleAsync("console-1", SuiteCredential.Request(SuiteCredential.NewKey()), [], Ct)));
    }

    [Fact]
    public async Task A_console_that_lost_its_key_is_issued_a_new_certificate_once_the_command_on_the_signer_s_machine_revokes_its_own()
    {
        var issued = await _client.ConsoleAsync("console-1", SuiteCredential.Request(SuiteCredential.NewKey()), ["console.example.com"], Ct);
        Assert.Contains("holds a current certificate", await RefusedAsync(() => _client.ConsoleAsync("console-1", SuiteCredential.Request(SuiteCredential.NewKey()), [], Ct)));
        var (join, _) = await JoinAsync(await RecordAsync());
        await _client.JoinAsync(join, Runner(), Ct);

        // the command revokes the console's certificate alone, and the next policy lists it
        Assert.Equal(["spiffe://suite.test/console/console-1"], await _signer.RevokeConsoleAsync(Ct));
        using var old = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
        var authority = await _client.AuthorityAsync(Ct);
        var policy = PublishedPolicy.Verify((await _client.PublishAsync(null, null, Ct)).Text, authority.Root, "the test", _clock.GetUtcNow());
        Assert.Equal([old.SerialNumber], policy.Revoked.Select(r => r.Serial));

        var again = await _client.ConsoleAsync("console-1", SuiteCredential.Request(SuiteCredential.NewKey()), ["console.example.com"], Ct);
        using var renewed = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(again.Certificate));
        Assert.Equal("console-1", SuiteCertificates.NameOf(renewed)!.Instance);
        // the machine's command (`dbdatakit signer revoke-console`) revokes the new certificate; with none current it revokes nothing
        var command = await SignerService.AnswerMachineAsync(_signer, """{"call":"revoke-console"}""", Ct);
        Assert.Equal(["spiffe://suite.test/console/console-1"], command["revoked"]!.AsArray().Select(n => (string?)n));
        Assert.Empty((await SignerService.AnswerMachineAsync(_signer, """{"call":"revoke-console"}""", Ct))["revoked"]!.AsArray());
    }

    [Fact]
    public async Task The_console_s_management_key_is_signed_for_an_hour_only_against_its_current_certificate_and_its_key()
    {
        var key = SuiteCredential.NewKey();
        var issued = await _client.ConsoleAsync("console-1", SuiteCredential.Request(key), ["console.example.com"], Ct);
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
        var management = ConsoleSigningKey.Generate();
        var text = Base64Url.Encode(management.PublicKey);
        var authority = await _client.AuthorityAsync(Ct);
        var root = authority.Root;
        var keys = SuiteKeyList.Verify(authority.KeyList!, root, "the signer's answer");

        var (signed, notAfter) = await _client.ManagementKeyAsync(certificate, text, Prove(key, certificate, ProofCalls.ManagementKey, text), Ct);
        var read = ManagementKey.Verify(signed, root, keys, _clock.GetUtcNow());
        Assert.Equal("console-1", read.Console);
        Assert.Equal(management.PublicKey, read.PublicKey);
        Assert.Equal(_clock.GetUtcNow() + ManagementKey.Lifetime, notAfter);

        // a copy of the console's volume holds the certificate and not its key: the proof fails
        Assert.Contains("not signed with the key", await RefusedAsync(() => _client.ManagementKeyAsync(certificate, text, Prove(SuiteCredential.NewKey(), certificate, ProofCalls.ManagementKey, text), Ct)));
        // a server's certificate is not the console's
        var (join, serverKey) = await JoinAsync(await RecordAsync());
        using var server = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((await _client.JoinAsync(join, Runner(), Ct)).Certificate));
        Assert.Contains("not a console", await RefusedAsync(() => _client.ManagementKeyAsync(server, text, Prove(serverKey, server, ProofCalls.ManagementKey, text), Ct)));
        // a revoked console certificate gets none
        await _signer.RevokeConsoleAsync(Ct);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Contains("was revoked", await RefusedAsync(() => _client.ManagementKeyAsync(certificate, text, Prove(key, certificate, ProofCalls.ManagementKey, text), Ct)));

        // the key is taken for its hour and no longer
        _clock.Advance(ManagementKey.Lifetime + TimeSpan.FromMinutes(10));
        Assert.Throws<ManagementKeyException>(() => ManagementKey.Verify(signed, root, keys, _clock.GetUtcNow()));
    }

    [Fact]
    public async Task The_publisher_key_signs_only_a_version_s_message_the_policy_names_it_and_a_new_one_leaves_the_old_named_as_replaced()
    {
        var message = System.Text.Encoding.UTF8.GetBytes(VersionMessage.Plain + "\nintegration\nsales\n" + new string('a', 64) + "\n");
        var signature = await _client.SignVersionAsync(message, Ct);
        var parts = signature.Split(':');
        Assert.Equal(VersionMessage.Scheme, parts[0]);
        var authority = await _client.AuthorityAsync(Ct);
        var policy = PublishedPolicy.Verify((await _client.PublishAsync(null, null, Ct)).Text, authority.Root, "the test", _clock.GetUtcNow());
        var named = Assert.Single(policy.Publishers);
        Assert.Equal(parts[1], named.KeyId);
        Assert.False(named.Retired);
        Assert.True(ConsoleSigningKey.Verify(Base64Url.Decode(named.PublicKey)!, message, Base64Url.Decode(parts[2])!));
        Assert.Equal(parts[1], (await _signer.StatusAsync(Ct)).Publisher);
        // the root signed a key list for the keys made at the first start, numbered by the time, naming the publisher key
        var first = _clock.GetUtcNow().ToUnixTimeSeconds();
        Assert.Equal((first, parts[1]), (policy.Keys!.Number, policy.Keys.Publisher));
        Assert.True(policy.Keys.ListsIssuing(authority.Issuing) && policy.Keys.ListsPolicy(authority.PolicyKey));
        Assert.Equal(first, (await _signer.StatusAsync(Ct)).KeyList);

        // a token, a policy or any other text is refused
        Assert.Contains("only a version's message", await RefusedAsync(() => _client.SignVersionAsync("eyJhbGciOiJFZERTQSJ9.e30"u8.ToArray(), Ct)));

        // new keys: the old publisher key stays named, as replaced
        var sealedRoot = await _signer.ExportRootAsync("a long passphrase for the test", Ct);
        _clock.Advance(TimeSpan.FromMinutes(5));
        await _signer.ReplaceKeysAsync(sealedRoot, "a long passphrase for the test", Ct);
        authority = await _client.AuthorityAsync(Ct);
        policy = PublishedPolicy.Verify((await _client.PublishAsync(null, null, Ct)).Text, authority.Root, "the test", _clock.GetUtcNow());
        Assert.Equal(2, policy.Publishers.Count);
        Assert.False(policy.Publishers[0].Retired);
        Assert.NotEqual(parts[1], policy.Publishers[0].KeyId);
        Assert.Equal(parts[1], policy.Publishers[1].KeyId);
        Assert.Equal(_clock.GetUtcNow(), policy.Publishers[1].RetiredAt);
        Assert.Equal(policy.Publishers[0].KeyId, (await _client.SignVersionAsync(message, Ct)).Split(':')[1]);
        // the new keys' list is numbered by the time of replace-keys, naming the new publisher key and not the replaced issuing key
        Assert.Equal((first + 300, policy.Publishers[0].KeyId), (policy.Keys!.Number, policy.Keys.Publisher));
        Assert.True(policy.Keys.ListsIssuing(authority.Issuing));
        Assert.Equal(first + 300, (await _signer.StatusAsync(Ct)).KeyList);
    }

    [Fact]
    public async Task Keys_made_before_the_signer_kept_a_key_list_sign_no_policy_until_replace_keys_makes_them_again_with_one()
    {
        // keys as a signer stored them before it kept key lists: no key list beside them
        await _signer.StatusAsync(Ct);
        var stored = System.Text.Json.Nodes.JsonNode.Parse(_secrets.Values[SuiteSigner.AuthorityName.ToString()])!.AsObject();
        Assert.True(stored.Remove("KeyList"));
        _secrets.Values[SuiteSigner.AuthorityName.ToString()] = stored.ToJsonString();
        using var older = new SuiteSigner(_secrets, _secrets, _folder, _clock, LocalSuiteIssuer.TestDomain);
        var client = new SignerClient(new LocalSignerChannel(older));
        Assert.Null((await older.StatusAsync(Ct)).KeyList);
        Assert.Contains("dbdatakit signer replace-keys", await RefusedAsync(() => client.PublishAsync(null, null, Ct)));

        var sealedRoot = await older.ExportRootAsync("a long passphrase for the test", Ct);
        await older.ReplaceKeysAsync(sealedRoot, "a long passphrase for the test", Ct);
        var authority = await client.AuthorityAsync(Ct);
        var policy = PublishedPolicy.Verify((await client.PublishAsync(null, null, Ct)).Text, authority.Root, "the test", _clock.GetUtcNow());
        Assert.Equal(_clock.GetUtcNow().ToUnixTimeSeconds(), policy.Keys!.Number);
        Assert.True(policy.Keys.ListsIssuing(authority.Issuing));
    }

    [Fact]
    public async Task The_root_leaves_the_signer_sealed_and_the_records_survive_a_new_signer_on_the_same_folder()
    {
        var (join, _) = await JoinAsync(await RecordAsync());
        await _client.JoinAsync(join, Runner(), Ct);
        var root = (await _client.AuthorityAsync(Ct)).Fingerprint;
        Assert.True((await _signer.StatusAsync(Ct)).RootHeld);
        var sealedRoot = await _signer.ExportRootAsync("a long passphrase for the test", Ct);
        Assert.False((await _signer.StatusAsync(Ct)).RootHeld);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _signer.ExportRootAsync("again", Ct));

        await _signer.ReplaceKeysAsync(sealedRoot, "a long passphrase for the test", Ct);
        Assert.Equal(root, (await _client.AuthorityAsync(Ct)).Fingerprint);
        Assert.Equal(1, (await _signer.StatusAsync(Ct)).Issued);
    }

    [Fact]
    public async Task A_signer_in_its_own_container_makes_its_own_root_and_answers_the_console_s_calls_over_a_socket()
    {
        var root = (await _client.AuthorityAsync(Ct)).Fingerprint;

        // the signer in its own container, reached over a socket as the host carries the console's calls to it
        var folder = Path.Combine(Path.GetTempPath(), "ddk-signer-" + Guid.NewGuid().ToString("N")[..8]);
        var socket = Path.Combine(folder, "signer.sock");
        Directory.CreateDirectory(folder);
        var secrets = new MemorySecrets();
        using var other = new SuiteSigner(secrets, secrets, Path.Combine(folder, "records"), _clock, LocalSuiteIssuer.TestDomain);
        using var listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        listener.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(socket));
        listener.Listen();
        var serving = Task.Run(async () =>
        {
            using var connection = await listener.AcceptAsync(Ct);
            await using var stream = new System.Net.Sockets.NetworkStream(connection, ownsSocket: false);
            await SignerLines.ServeAsync(other, stream, Ct);
        }, Ct);
        var channel = new StreamSignerChannel("the signer through the host", async ct =>
        {
            var client = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            await client.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(socket), ct);
            return new System.Net.Sockets.NetworkStream(client, ownsSocket: true);
        });
        var remote = new SignerClient(channel);
        try
        {
            // a root of its own, made at its first start
            var own = (await remote.AuthorityAsync(Ct)).Fingerprint;
            Assert.NotEqual(root, own);
            Assert.True((await remote.StatusAsync(Ct)).RootHeld);

            // a join for a token it recorded, a policy, and a renewal of the certificate it issued, all over the socket
            var token = JoinTokenText.New();
            await remote.RecordTokenAsync(new SuiteToken(JoinTokenText.VerifierFor(token)!, "runner", null, ["admin"], _clock.GetUtcNow().AddMinutes(30)), Ct);
            var (join, key) = await JoinAsync(token, root: own);
            using var issued = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((await remote.JoinAsync(join, Runner(), Ct)).Certificate));
            Assert.Equal([issued.SerialNumber.ToLowerInvariant()], (await remote.CertificatesAsync(null, Ct)).Select(c => c.Serial.ToLowerInvariant()));
            Assert.True((await remote.PublishAsync(null, null, Ct)).Sequence > 0);
            var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
            await remote.RenewAsync(issued, request, Prove(key, issued, ProofCalls.Renew, request), Ct);

            // a package that carries its libraries has hundreds of files with long paths: its version's message is signed over the socket too
            var lines = new System.Text.StringBuilder(VersionMessage.Plain + "\nrunner-package\nsync-libraries\n" + new string('a', 64) + "\n");
            for (var i = 0; i < 2000; i++) lines.Append($"repo/libraries/microsoft-data-sqlclient/lib/some.package.name/9.0.13/lib/net10.0/file-{i:D4}.dll\t").Append(new string('b', 64)).Append('\n');
            var message = System.Text.Encoding.UTF8.GetBytes(lines.ToString());
            Assert.True(message.Length > 256 * 1024);
            Assert.StartsWith(VersionMessage.Scheme + ":", await remote.SignVersionAsync(message, Ct));
        }
        finally
        {
            await channel.DisposeAsync();
            await serving;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A connection on which the signer never answers fails the call after the wait, naming the signer, and the next call opens a new one.</summary>
    [Fact]
    public async Task A_call_the_signer_never_answers_fails_after_the_wait_and_the_next_call_opens_a_new_connection()
    {
        var opened = 0;
        var silent = new List<System.IO.Pipelines.Pipe>();
        await using var channel = new StreamSignerChannel("the signer through the host", _ =>
        {
            opened++;
            // a connection that takes the request and answers nothing
            var pipe = new System.IO.Pipelines.Pipe();
            silent.Add(pipe);
            return Task.FromResult<Stream>(new DuplexStream(pipe.Reader.AsStream(), Stream.Null));
        }, TimeSpan.FromMilliseconds(200));
        var remote = new SignerClient(channel);

        var hung = await Assert.ThrowsAsync<SignerUnreachableException>(() => remote.StatusAsync(Ct));
        Assert.Equal("the signer through the host did not answer within 0.2 s", hung.Message);
        await Assert.ThrowsAsync<SignerUnreachableException>(() => remote.StatusAsync(Ct));
        Assert.Equal(2, opened);
    }

    // reads one stream and writes another, as a connection does
    private sealed class DuplexStream(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => write.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => write.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => read.ReadAsync(buffer, cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => write.WriteAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>
    /// The signer's program answers its machine's commands on a socket of its own: the root's export comes in two steps, so the signer forgets the root
    /// only once the file that holds it was written, and only for the export it made.
    /// </summary>
    [Fact]
    public async Task The_signer_forgets_its_root_only_for_the_digest_of_an_export_it_made()
    {
        await _signer.EnsureAsync(Ct);

        var exported = await SignerService.AnswerMachineAsync(_signer, """{"call":"export-root","passphrase":"a long passphrase"}""", Ct);
        var sealedText = exported["sealed"]!.GetValue<string>();
        // the root is still held until the file is kept
        Assert.True((await _client.StatusAsync(Ct)).RootHeld);
        Assert.Equal("the signer made no export with that digest since it started; export the root again",
            (await SignerService.AnswerMachineAsync(_signer, $$"""{"call":"forget-root","digest":"{{new string('0', 64)}}"}""", Ct))["error"]!.GetValue<string>());
        Assert.True((await _client.StatusAsync(Ct)).RootHeld);

        var forgotten = await SignerService.AnswerMachineAsync(_signer, $$"""{"call":"forget-root","digest":"{{SuiteSigner.Digest(sealedText)}}"}""", Ct);
        Assert.True(forgotten["forgotten"]!.GetValue<bool>());
        var status = await SignerService.AnswerMachineAsync(_signer, """{"call":"status"}""", Ct);
        Assert.False(status["root_held"]!.GetValue<bool>());
        Assert.Contains("no longer holds the suite's root",
            (await SignerService.AnswerMachineAsync(_signer, """{"call":"export-root","passphrase":"again"}""", Ct))["error"]!.GetValue<string>());

        // the export replaces the keys under the same root
        var before = (await _client.AuthorityAsync(Ct)).Issuing.Thumbprint;
        var replaced = await SignerService.AnswerMachineAsync(_signer, new System.Text.Json.Nodes.JsonObject { ["call"] = "replace-keys", ["sealed"] = sealedText, ["passphrase"] = "a long passphrase" }.ToJsonString(), Ct);
        Assert.True(replaced["replaced"]!.GetValue<bool>());
        Assert.NotEqual(before, (await _client.AuthorityAsync(Ct)).Issuing.Thumbprint);
        Assert.Equal("the signer's machine has no command 'sign'", (await SignerService.AnswerMachineAsync(_signer, """{"call":"sign"}""", Ct))["error"]!.GetValue<string>());
    }
}
