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
        _signer = new SuiteSigner(_secrets, _secrets, _folder, _clock);
        _client = new SignerClient(new LocalSignerChannel(_signer));
    }

    public void Dispose()
    {
        _signer.Dispose();
        try { Directory.Delete(_folder, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> RecordAsync(string product = "runner", string? group = null, string[]? ceiling = null)
    {
        var token = JoinTokenText.New();
        await _client.RecordTokenAsync(new SuiteToken(JoinTokenText.VerifierFor(token)!, product, group, ceiling ?? ["admin"], _clock.GetUtcNow().AddMinutes(30)), Ct);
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

    private static SuiteName Runner(string instance = "runner-1", string group = "default") => SuiteName.Of(SuiteKinds.Runner, group, instance);

    private static async Task<string> RefusedAsync(Func<Task> call) => (await Assert.ThrowsAsync<SignerRefusedException>(call)).Message;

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
        Assert.Equal(["admin"], SuiteCertificates.CeilingOf(certificate));

        Assert.Contains("was spent", await RefusedAsync(() => _client.JoinAsync(join, Runner(), Ct)));
        Assert.Contains("recorded a token with this verifier before",
            await RefusedAsync(() => _client.RecordTokenAsync(new SuiteToken(join.TokenKey!, "runner", null, ["admin"], _clock.GetUtcNow().AddMinutes(5)), Ct)));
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

    [Fact]
    public async Task A_renewal_needs_the_current_key_s_proof_and_a_certificate_the_signer_issued_and_did_not_revoke()
    {
        var (join, key) = await JoinAsync(await RecordAsync());
        var issued = await _client.JoinAsync(join, Runner(), Ct);
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));

        Assert.Contains("no proof", await RefusedAsync(() => _client.RenewAsync(certificate, request, null, Ct)));
        Assert.Contains("not signed with the key", await RefusedAsync(() => _client.RenewAsync(certificate, request, RenewalProof.Make(SuiteCredential.NewKey(), request, _clock.GetUtcNow()), Ct)));
        var renewed = await _client.RenewAsync(certificate, request, RenewalProof.Make(key, request, _clock.GetUtcNow()), Ct);
        using var next = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(renewed.Certificate));
        Assert.Equal(Runner(), SuiteCertificates.NameOf(next));

        Assert.Equal(2, await _client.RevokeAsync("runner-1", Ct));
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Contains("was revoked", await RefusedAsync(() => _client.RenewAsync(certificate, request, RenewalProof.Make(key, request, _clock.GetUtcNow()), Ct)));

        // a certificate another authority issued is not one of the signer's
        using var stranger = new SuiteSigner(new MemorySecrets(), new MemorySecrets(), _folder + "-other", _clock);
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
                await RefusedAsync(() => _client.RenewAsync(foreign, request, RenewalProof.Make(otherKey, request, _clock.GetUtcNow()), Ct)));
        }
        finally
        {
            Directory.Delete(_folder + "-other", recursive: true);
        }
    }

    [Fact]
    public async Task The_policy_number_grows_with_each_change_and_a_peer_holding_a_higher_one_stops_renewals_until_a_person_confirms()
    {
        var first = await _client.PublishAsync(null, null, null, Ct);
        Assert.True(first.Sequence >= _clock.GetUtcNow().ToUnixTimeSeconds());
        _clock.Advance(TimeSpan.FromHours(1));
        var same = await _client.PublishAsync(null, null, null, Ct);
        Assert.Equal(first.Sequence, same.Sequence);

        var wider = await _client.PublishAsync("schema: trust-policy/1\nzones:\n  - name: work\n    groups: [runner/eu]\n    secrets: [db/*]\nrules:\n  - caller: runner/eu\n    read_secrets: [db/login]\n", null, null, Ct);
        Assert.True(wider.Sequence > first.Sequence);
        Assert.Equal(["runner/eu read the secret db/login"], wider.Widened);
        // the text it signs next, with none given, is the last one
        Assert.Empty((await _client.PublishAsync(null, null, null, Ct)).Widened);

        Assert.Contains("trust-policy", await RefusedAsync(() => _client.PublishAsync("schema: nonsense/9\n", null, null, Ct)));

        // a peer holds a number at or above the signer's: its records were restored
        var restored = await _client.PublishAsync(null, null, wider.Sequence + 100, Ct);
        Assert.NotNull(restored.RestoredAt);
        Assert.True(restored.Sequence > wider.Sequence + 100);
        var (join, key) = await JoinAsync(await RecordAsync());
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((await _client.JoinAsync(join, Runner(), Ct)).Certificate));
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
        Assert.Contains("restored from a backup", await RefusedAsync(() => _client.RenewAsync(certificate, request, RenewalProof.Make(key, request, _clock.GetUtcNow()), Ct)));
        Assert.True(await _signer.ConfirmRestoreAsync(Ct));
        await _client.RenewAsync(certificate, request, RenewalProof.Make(key, request, _clock.GetUtcNow()), Ct);
    }

    [Fact]
    public async Task The_policy_lists_only_the_proxies_the_signer_holds_a_current_certificate_for()
    {
        var product = DbDataKit.Hosting.Startup.SuiteServices.OdbcProxy64.DataFolder;
        var (join, _) = await JoinAsync(await RecordAsync(product, "windows"), product: product, group: "windows", instance: "proxy-1");
        await _client.JoinAsync(join, SuiteName.Of(SuiteKinds.Proxy, "windows", "proxy-1"), Ct);
        JoinedProxy[] named =
        [
            new("winsrv01", "proxy-1", "windows", new Uri("https://winsrv01:7881")),
            // named by the console, never issued by the signer
            new("rogue", "proxy-2", "windows", new Uri("https://rogue.example.com:7881")),
            // the issued instance under another group
            new("winsrv01-other", "proxy-1", "other", new Uri("https://winsrv01:7882")),
        ];
        var signed = await _client.PublishAsync(null, null, null, Ct, named);
        var authority = await _client.AuthorityAsync(Ct);
        var policy = PublishedPolicy.Verify(signed.Text, authority.Root, "the test", _clock.GetUtcNow());
        Assert.Equal([named[0]], policy.Proxies);

        // the proxy is forgotten: its certificate is revoked and the next policy lists it no more
        await _client.RevokeAsync("proxy-1", Ct);
        var after = await _client.PublishAsync(null, null, null, Ct, named);
        Assert.True(after.Sequence > signed.Sequence);
        Assert.Empty(PublishedPolicy.Verify(after.Text, authority.Root, "the test", _clock.GetUtcNow()).Proxies);
    }

    [Fact]
    public async Task The_console_gets_one_certificate_and_renews_it_and_the_console_s_records_are_taken_over_once()
    {
        var key = SuiteCredential.NewKey();
        var issued = await _client.ConsoleAsync("console-1", SuiteCredential.Request(key), ["console.example.com"], Ct);
        using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
        Assert.Equal(SuiteKinds.Console, SuiteCertificates.NameOf(certificate)!.Kind);
        Assert.Contains("holds a current certificate", await RefusedAsync(() => _client.ConsoleAsync("console-1", SuiteCredential.Request(SuiteCredential.NewKey()), [], Ct)));

        Assert.Contains("keeps records of its own", await RefusedAsync(() => _client.AdoptAsync(new SignerAdoption([], 5, "d", null, null), Ct)));

        using var fresh = new SuiteSigner(new MemorySecrets(), new MemorySecrets(), _folder + "-fresh", _clock);
        try
        {
            var client = new SignerClient(new LocalSignerChannel(fresh));
            var adopted = new SignerCertificateRow("01", new string('b', 64), Runner().ToString(), "runner-1", _clock.GetUtcNow().AddDays(10), _clock.GetUtcNow(), null, null);
            await client.AdoptAsync(new SignerAdoption([adopted], 1_900_000_000, "digest", null, null), Ct);
            Assert.Contains("keeps records of its own", await RefusedAsync(() => client.AdoptAsync(new SignerAdoption([], null, null, null, null), Ct)));
            var status = await fresh.StatusAsync(Ct);
            Assert.Equal((1_900_000_000L, 1), (status.Sequence, status.Issued));
            Assert.NotNull(status.AdoptedAt);
            // the next number continues from the adopted one
            Assert.True((await client.PublishAsync(null, null, null, Ct)).Sequence > 1_900_000_000);
        }
        finally
        {
            Directory.Delete(_folder + "-fresh", recursive: true);
        }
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
    public async Task A_signer_in_its_own_container_takes_the_console_s_keys_and_records_once_and_refuses_them_once_in_use()
    {
        // what the signer in the console's process holds: a certificate issued, a policy signed, the root still held
        var (join, key) = await JoinAsync(await RecordAsync());
        using var issued = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((await _client.JoinAsync(join, Runner(), Ct)).Certificate));
        var published = await _client.PublishAsync(null, null, null, Ct);
        var root = (await _client.AuthorityAsync(Ct)).Fingerprint;
        var handOver = new SignerHandOver(_secrets.Values[SuiteSigner.AuthorityName.ToString()], _secrets.Values[SuiteSigner.RootName.ToString()],
            await File.ReadAllTextAsync(_signer.Records.FilePath, Ct));

        // the signer in its own container, reached over a socket as the host carries the console's calls to it
        var folder = Path.Combine(Path.GetTempPath(), "ddk-signer-" + Guid.NewGuid().ToString("N")[..8]);
        var socket = Path.Combine(folder, "signer.sock");
        Directory.CreateDirectory(folder);
        var secrets = new MemorySecrets();
        using var other = new SuiteSigner(secrets, secrets, Path.Combine(folder, "records"), _clock);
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
            // a signer that made its own keys at its start and has used none of them yet takes the console's
            Assert.NotEqual(root, (await remote.AuthorityAsync(Ct)).Fingerprint);
            Assert.Equal(root, await remote.HandOverAsync(handOver, Ct));
            Assert.Equal(root, (await remote.AuthorityAsync(Ct)).Fingerprint);
            Assert.True((await remote.StatusAsync(Ct)).RootHeld);
            Assert.Equal([issued.SerialNumber.ToLowerInvariant()], (await remote.CertificatesAsync(null, Ct)).Select(c => c.Serial.ToLowerInvariant()));
            // the policy's number goes on from the console's, and the certificate it issued renews
            Assert.Equal(published.Sequence, (await remote.PublishAsync(null, null, null, Ct)).Sequence);
            var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
            await remote.RenewAsync(issued, request, RenewalProof.Make(key, request, _clock.GetUtcNow()), Ct);

            // once in use it takes no keys from a console again, so a console cannot replace them
            var foreign = new SignerHandOver(handOver.Authority, null, null);
            Assert.Contains("issued certificates or signed a policy already", (await Assert.ThrowsAsync<SignerRefusedException>(() => remote.HandOverAsync(foreign, Ct))).Message);
        }
        finally
        {
            await channel.DisposeAsync();
            await serving;
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_hand_over_whose_root_is_not_the_root_of_its_keys_is_refused()
    {
        (await _client.AuthorityAsync(Ct)).Dispose();
        var authority = _secrets.Values[SuiteSigner.AuthorityName.ToString()];
        using var stranger = SuiteRoot.Create("s-stranger", _clock.GetUtcNow());
        var secrets = new MemorySecrets();
        using var fresh = new SuiteSigner(secrets, secrets, Path.Combine(_folder, "fresh"), _clock);
        var client = new SignerClient(new LocalSignerChannel(fresh));
        Assert.Contains("not the root of its keys",
            (await Assert.ThrowsAsync<SignerRefusedException>(() => client.HandOverAsync(new SignerHandOver(authority, stranger.Export(), null), Ct))).Message);
        Assert.Contains("do not read", (await Assert.ThrowsAsync<SignerRefusedException>(() => client.HandOverAsync(new SignerHandOver("{}", null, null), Ct))).Message);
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
