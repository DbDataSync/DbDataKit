using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Secrets;

namespace DbDataKit.Trust.Tests;

public sealed class SuiteTrustTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private readonly SuiteRoot _root;
    private readonly SuiteAuthority _authority;
    private readonly List<string> _folders = [];

    // the key list of the test's keys, as a peer holds it from the policy
    private SuiteKeyList Keys => SuiteKeyList.Verify(_authority.KeyList!, _authority.Root, "the test");

    public SuiteTrustTests()
    {
        _root = SuiteRoot.Create("console-test", Now.AddDays(-1), LocalSuiteIssuer.TestDomain);
        _authority = _root.MakeAuthority(Now.AddDays(-1));
    }

    public void Dispose()
    {
        _authority.Dispose();
        _root.Dispose();
        foreach (var folder in _folders) if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    private SuiteCredential Issue(SuiteName name, DateTimeOffset? at = null, SuiteAuthority? by = null)
    {
        var key = SuiteCredential.NewKey();
        var authority = by ?? _authority;
        using var certificate = authority.Issue(SuiteCredential.Request(key), name, ["srv-1.example.com", "10.0.0.5"], at ?? Now);
        return new SuiteCredential(key, certificate, authority.Issuing, authority.Root);
    }

    private static Fixed ClockAt(DateTimeOffset at) => new(at);

    [Fact]
    public void A_management_key_is_taken_only_signed_by_the_suite_s_policy_key_in_its_hour()
    {
        var key = new byte[32];
        RandomNumberGenerator.Fill(key);
        var signed = ManagementKey.Sign(_authority, "console-1", key, Now);
        var read = ManagementKey.Verify(signed, _authority.Root, Keys, Now.AddMinutes(59));
        Assert.Equal("console-1", read.Console);
        Assert.Equal(key, read.PublicKey);
        Assert.Equal(Now + ManagementKey.Lifetime, read.NotAfter);

        // after its hour (and the clock tolerance), before it began, from another suite, or not a key at all
        Assert.Contains("ended at", Assert.Throws<ManagementKeyException>(() => ManagementKey.Verify(signed, _authority.Root, Keys, Now.AddHours(1) + SuiteClock.Tolerance + TimeSpan.FromSeconds(1))).Message);
        Assert.Contains("begins at", Assert.Throws<ManagementKeyException>(() => ManagementKey.Verify(signed, _authority.Root, Keys, Now - SuiteClock.Tolerance - TimeSpan.FromSeconds(1))).Message);
        using var otherRoot = SuiteRoot.Create("console-other", Now.AddDays(-1), LocalSuiteIssuer.TestDomain);
        using var other = otherRoot.MakeAuthority(Now.AddDays(-1));
        Assert.Contains("not signed by this suite's policy key", Assert.Throws<ManagementKeyException>(() => ManagementKey.Verify(ManagementKey.Sign(other, "console-1", key, Now), _authority.Root, Keys, Now)).Message);
        Assert.Throws<ManagementKeyException>(() => ManagementKey.Verify("bm90IGEga2V5", _authority.Root, Keys, Now));
        Assert.Throws<ManagementKeyException>(() => ManagementKey.Verify(null, _authority.Root, Keys, Now));

        // a published policy's body, signed with the same key and carried as a key, is read as a policy and refused
        var policy = System.Text.Json.Nodes.JsonNode.Parse(PublishedPolicy.Sign(_authority, 1, Now, TrustPolicy.Empty, [], []))!;
        var asKey = System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(
            new System.Text.Json.Nodes.JsonObject { ["key"] = (string?)policy["policy"], ["signature"] = (string?)policy["signature"], ["signer"] = (string?)policy["signer"] }.ToJsonString()));
        Assert.Contains("this program reads management-key/1", Assert.Throws<ManagementKeyException>(() => ManagementKey.Verify(asKey, _authority.Root, Keys, Now)).Message);
    }

    private sealed class Fixed(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_certificate_names_its_member_and_its_addresses_alone_and_both_uses_and_lasts_30_days_from_a_backdated_start()
    {
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "runner-4f2a"));
        Assert.Equal("spiffe://suite.test/runner/eu/runner-4f2a", runner.Name.ToString());
        Assert.True(SuiteCertificates.ForClientAndServer(runner.Certificate));
        Assert.Equal(["srv-1.example.com", "10.0.0.5"], SuiteCertificates.AddressesOf(runner.Certificate));
        // its name is its one URI: a certificate with a second one names no peer
        Assert.Equal(runner.Name, SuiteCertificates.NameOf(runner.Certificate));
        Assert.Equal((Now - SuiteClock.Tolerance).UtcDateTime, runner.Certificate.NotBefore.ToUniversalTime());
        Assert.Equal(Now.AddDays(30).UtcDateTime, runner.Certificate.NotAfter.ToUniversalTime());
        Assert.False(runner.RenewalDue(Now.AddDays(19)));
        Assert.True(runner.RenewalDue(Now.AddDays(20)));
    }

    [Fact]
    public void Every_object_id_in_the_suites_certificates_has_arcs_Windows_can_read_and_the_policy_key_is_marked_by_its_uri()
    {
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "runner-4f2a"));
        foreach (var certificate in new[] { _authority.Root, _authority.Issuing, _authority.Policy, runner.Certificate })
            foreach (var oid in ObjectIds(certificate))
                Assert.True(oid.Split('.').All(arc => ulong.TryParse(arc, out var n) && n <= uint.MaxValue), $"{certificate.Subject} holds {oid}, which Windows cannot read");
        Assert.True(SuiteCertificates.ForPolicy(_authority.Policy));
        Assert.False(SuiteCertificates.ForPolicy(runner.Certificate));
        Assert.False(SuiteCertificates.ForPolicy(_authority.Issuing));
        Assert.Equal("spiffe://suite.test/runner/eu/runner-4f2a", SuiteCertificates.NameOf(runner.Certificate)?.ToString());
    }

    [Fact]
    public void No_two_roots_issuing_keys_or_policy_keys_share_a_name_even_for_one_console()
    {
        using var again = SuiteRoot.Create("console-test", Now.AddDays(-1), LocalSuiteIssuer.TestDomain);
        using var second = again.MakeAuthority(Now);
        using var replaced = _root.MakeAuthority(Now);
        var names = new[] { _authority.Root, _authority.Issuing, _authority.Policy, second.Root, second.Issuing, second.Policy, replaced.Issuing, replaced.Policy }
            .Select(c => c.SubjectName.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(names, n => Assert.InRange(n.Length - "CN=".Length, 1, 64));
        Assert.StartsWith("CN=DbDataKit suite root ", _authority.Root.Subject);
        Assert.Contains("console-test", _authority.Root.Subject);
        // a long console id is cut, never the key's tag
        using var longId = SuiteRoot.Create(new string('c', 80), Now, LocalSuiteIssuer.TestDomain);
        Assert.Equal(64, longId.Certificate.SubjectName.Name.Length - "CN=".Length);
        Assert.Matches("^CN=DbDataKit suite root [0-9a-f]{16} c+$", longId.Certificate.SubjectName.Name);
    }

    // what Windows turns into text when a certificate is read: each extension's id and each key use
    private static List<string> ObjectIds(X509Certificate2 certificate)
    {
        var found = new List<string>();
        var reader = new System.Formats.Asn1.AsnReader(certificate.RawData, System.Formats.Asn1.AsnEncodingRules.DER).ReadSequence().ReadSequence();   // the certificate's to-be-signed part
        var extensions = new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 3, isConstructed: true);
        while (reader.HasData)
        {
            if (!reader.PeekTag().HasSameClassAndValue(extensions)) { reader.ReadEncodedValue(); continue; }
            var list = reader.ReadSequence(extensions).ReadSequence();
            while (list.HasData)
            {
                var extension = list.ReadSequence();
                var id = extension.ReadObjectIdentifier();
                found.Add(id);
                if (extension.PeekTag().HasSameClassAndValue(System.Formats.Asn1.Asn1Tag.Boolean)) extension.ReadBoolean();
                var value = extension.ReadOctetString();
                if (id != "2.5.29.37") continue;
                var uses = new System.Formats.Asn1.AsnReader(value, System.Formats.Asn1.AsnEncodingRules.DER).ReadSequence();
                while (uses.HasData) found.Add(uses.ReadObjectIdentifier());
            }
        }
        return found;
    }

    [Fact]
    public void A_name_without_a_group_reads_back_whole_and_a_colon_or_a_glob_character_is_never_in_a_name()
    {
        var name = SuiteName.Of(LocalSuiteIssuer.TestDomain, "workspace", null, "ws-1");
        Assert.Equal("spiffe://suite.test/workspace/ws-1", name.ToString());
        Assert.Equal(name, SuiteName.Parse(name.ToString()));
        Assert.Equal(SuiteName.Of(LocalSuiteIssuer.TestDomain, "vault", "work", "node-1"), SuiteName.Parse("spiffe://suite.test/vault/work/node-1"));
        Assert.Null(SuiteName.Parse("dbdatakit:printer:x:y"));
        Assert.Null(SuiteName.Parse("spiffe://suite.test/runner/eu/r:1"));
        foreach (var bad in new[] { "e:u", "e*", "e?", "[eu]" })
            Assert.Throws<ArgumentException>(() => SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", bad, "r1"));
        Assert.Throws<ArgumentException>(() => SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r*"));
        Assert.Equal("proxy", SuiteKinds.ForProduct("proxy-x32"));
    }

    [Fact]
    public void A_vault_node_s_instance_is_its_machine_s_full_DNS_name_however_long()
    {
        // a cloud machine's full name, longer than a group may be
        const string machine = "runnervmee2he.sxjb5ythl4qunnae1mgmuymsbe.xx.internal.cloudapp.net";
        var name = SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "main", machine);
        Assert.Equal(name, SuiteName.Parse($"spiffe://suite.test/vault/main/{machine}"));
        using var node = Issue(name);
        Assert.Equal(name, node.Name);
        Assert.Throws<ArgumentException>(() => SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "main", new string('a', DnsName.MaxLength + 1)));
        Assert.Throws<ArgumentException>(() => SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, machine, "node-1"));
    }

    [Fact]
    public void The_check_takes_a_peer_of_the_suite_and_refuses_another_suites_a_revoked_one_and_one_of_another_kind()
    {
        using var gateway = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "gateway", "main", "gateway-1"));
        using var otherRoot = SuiteRoot.Create("console-other", Now.AddDays(-1), LocalSuiteIssuer.TestDomain);
        using var other = otherRoot.MakeAuthority(Now);
        using var stranger = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "gateway", "main", "gateway-1"), by: other);
        var revoked = new List<RevokedCertificate>();
        var peers = new SuitePeers(_authority.Root, () => [_authority.Issuing], () => revoked, ClockAt(Now));

        Assert.Equal(gateway.Name, peers.Check(gateway.Certificate, SuiteExpectation.Of("gateway")).Peer);
        Assert.Contains("not issued by this suite's authority", peers.Check(stranger.Certificate).Problem);
        Assert.Contains("is not a peer this end takes (runner)", peers.Check(gateway.Certificate, SuiteExpectation.Of("runner")).Problem);
        Assert.Contains("not a peer this end takes", peers.Check(gateway.Certificate, new SuiteExpectation(["gateway"], ["eu"])).Problem);
        // a call to one named peer takes that instance and no other of its group
        Assert.True(peers.Check(gateway.Certificate, SuiteExpectation.Exactly(gateway.Name)).Ok);
        Assert.Contains("instance gateway-2", peers.Check(gateway.Certificate, SuiteExpectation.Exactly(SuiteName.Of(LocalSuiteIssuer.TestDomain, "gateway", "main", "gateway-2"))).Problem);
        Assert.Contains("not valid at", new SuitePeers(_authority.Root, () => [_authority.Issuing], clock: ClockAt(Now.AddDays(31))).Check(gateway.Certificate).Problem);
        // the issuing key's certificate comes from the handshake when the checking peer does not hold it
        Assert.True(new SuitePeers(_authority.Root, clock: ClockAt(Now)).Check(gateway.Certificate, sent: [_authority.Issuing]).Ok);
        Assert.False(new SuitePeers(_authority.Root, clock: ClockAt(Now)).Check(gateway.Certificate).Ok);

        revoked.Add(new RevokedCertificate(gateway.Certificate.SerialNumber, gateway.Name.ToString(), Now.AddDays(90)));
        Assert.Contains("was revoked", peers.Check(gateway.Certificate).Problem);
    }

    [Fact]
    public void The_authority_refuses_a_request_that_is_not_signed_by_its_key_or_not_P256()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=x", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequest();
        Assert.Contains("ECDSA P-256", Assert.Throws<SuiteIssueException>(() => _authority.Issue(request, SuiteName.Of(LocalSuiteIssuer.TestDomain, "host", null, "h1"), [], Now)).Message);

        using var key = SuiteCredential.NewKey();
        var tampered = SuiteCredential.Request(key);
        tampered[^1] ^= 0x55;
        Assert.Throws<SuiteIssueException>(() => _authority.Issue(tampered, SuiteName.Of(LocalSuiteIssuer.TestDomain, "host", null, "h1"), [], Now));
        Assert.NotNull(SuiteAuthority.RequestProblem(Convert.ToBase64String(tampered)));
        Assert.Null(SuiteAuthority.RequestProblem(Convert.ToBase64String(SuiteCredential.Request(key))));
    }

    [Fact]
    public void The_keys_read_back_as_stored_and_the_root_only_from_its_sealed_export_with_its_passphrase()
    {
        using var again = SuiteAuthority.Load(_authority.Export());
        Assert.Equal(_authority.Fingerprint, again.Fingerprint);
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"), by: again);
        Assert.True(new SuitePeers(_authority.Root, () => [_authority.Issuing], clock: ClockAt(Now)).Check(runner.Certificate).Ok);

        var sealedText = _root.ExportSealed("correct horse");
        Assert.DoesNotContain("BEGIN PRIVATE KEY", sealedText);
        Assert.Contains("wrong passphrase", Assert.Throws<InvalidDataException>(() => SuiteRoot.Load(sealedText, "wrong")).Message);
        // a stolen issuing key is replaced from the root: a peer issued under the new one is taken by a peer that holds only the root
        using var opened = SuiteRoot.Load(sealedText, "correct horse");
        using var replaced = opened.MakeAuthority(Now);
        using var renewed = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"), by: replaced);
        Assert.True(new SuitePeers(_authority.Root, () => [replaced.Issuing], clock: ClockAt(Now)).Check(renewed.Certificate).Ok);
    }

    [Fact]
    public void A_joining_peer_takes_a_console_whose_chain_ends_at_the_pinned_root_and_no_other()
    {
        using var console = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "console", null, "c1"));
        using var chain = new X509Chain();
        chain.ChainPolicy.ExtraStore.Add(_authority.Issuing);
        chain.ChainPolicy.ExtraStore.Add(_authority.Root);
        Assert.NotNull(SuiteRootPin.Find(console.Certificate, chain, _authority.Fingerprint, Now));
        Assert.Null(SuiteRootPin.Find(console.Certificate, chain, new string('0', 64), Now));
        using var bare = new X509Chain();
        Assert.Null(SuiteRootPin.Find(console.Certificate, bare, _authority.Fingerprint, Now));
    }

    [Fact]
    public async Task Two_peers_accept_each_other_on_a_mutual_TLS_connection_and_refuse_a_revoked_peer_on_both_ends()
    {
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "runner-1"), DateTimeOffset.UtcNow);
        using var gateway = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "gateway", "main", "gateway-1"), DateTimeOffset.UtcNow);
        var revoked = new List<RevokedCertificate>();
        var peers = new SuitePeers(_authority.Root, revoked: () => revoked);

        var (client, server) = await HandshakeAsync(runner, gateway, peers);
        Assert.Equal(gateway.Name, client);
        Assert.Equal(runner.Name, server);

        revoked.Add(new RevokedCertificate(runner.Certificate.SerialNumber, runner.Name.ToString(), DateTimeOffset.UtcNow.AddDays(90)));
        await Assert.ThrowsAnyAsync<Exception>(() => HandshakeAsync(runner, gateway, peers));
        revoked[0] = new RevokedCertificate(gateway.Certificate.SerialNumber, gateway.Name.ToString(), DateTimeOffset.UtcNow.AddDays(90));
        await Assert.ThrowsAnyAsync<Exception>(() => HandshakeAsync(runner, gateway, peers));
    }

    // a TLS connection over loopback: the client presents `caller`, the server `service`, and each end checks the other with `peers`
    private static async Task<(SuiteName? Client, SuiteName? Server)> HandshakeAsync(SuiteCredential caller, SuiteCredential service, SuitePeers peers)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);   // held for the whole handshake, so no other test takes its port
        listener.Start();
        SuiteName? seenByClient = null, seenByServer = null;
        var serverContext = service.ServerContext();
        var serving = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            await using var tls = new SslStream(socket.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = serverContext,
                ClientCertificateRequired = true,
                RemoteCertificateValidationCallback = (_, c, chain, errors) => peers.ValidateClient(observe: k => seenByServer = k.Peer)((X509Certificate2)c!, chain, errors),
            });
            await tls.WriteAsync(new byte[] { 1 });
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        await using var stream = new SslStream(client.GetStream());
        var options = peers.ClientOptions(caller, SuiteExpectation.Exactly(service.Name.Kind, service.Name.Group), k => seenByClient = k.Peer);
        options.TargetHost = "suite";
        await stream.AuthenticateAsClientAsync(options);
        var buffer = new byte[1];
        await stream.ReadExactlyAsync(buffer);
        await serving;
        return (seenByClient, seenByServer);
    }

    [Fact]
    public void A_policy_reads_its_rules_and_decides_by_them()
    {
        var policy = TrustPolicy.Read("""
            schema: trust-policy/1
            rules:
              - caller: runner/eu
                call: gateway/main
                areas: [flight]
              - caller: runner/eu
                read_source: erp
                proxy: proxy/windows
              - caller: gateway
                read_secrets: [connections/erp/*, keys/one]
            """, "trust-policy.yaml");
        var runner = SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r");
        var gateway = SuiteName.Of(LocalSuiteIssuer.TestDomain, "gateway", "main", "g");
        var proxy = SuiteName.Of(LocalSuiteIssuer.TestDomain, "proxy", "windows", "p");
        Assert.True(policy.MayCall(runner, gateway, "flight"));
        Assert.False(policy.MayCall(runner, gateway, "management"));
        Assert.False(policy.MayCall(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "us", "r"), gateway, "flight"));
        Assert.True(policy.MayCall(SuiteName.Of(LocalSuiteIssuer.TestDomain, "console", null, "c"), runner));
        Assert.True(policy.MayCall(runner, SuiteName.Of(LocalSuiteIssuer.TestDomain, "console", null, "c")));
        Assert.True(policy.MayReadSource(runner, proxy, "erp"));
        Assert.False(policy.MayReadSource(runner, SuiteName.Of(LocalSuiteIssuer.TestDomain, "proxy", "other", "p"), "erp"));
        Assert.False(policy.MayReadSource(runner, proxy, "crm"));
        Assert.True(policy.MayReadSecret(gateway, "connections/erp/password"));
        Assert.True(policy.MayReadSecret(gateway, "keys/one"));
        Assert.False(policy.MayReadSecret(gateway, "keys/two"));
        Assert.False(policy.MayReadSecret(runner, "keys/one"));
    }

    [Theory]
    [InlineData("schema: trust-policy/2\n", "is trust-policy/2")]
    [InlineData("schema: trust-policy/1\nrule: []\n", "line 2: the key 'rule'")]
    [InlineData("schema: trust-policy/1\nrules:\n  - caller: printer\n    call: gateway\n", "line 3: 'caller': 'printer' is not a kind")]
    [InlineData("schema: trust-policy/1\nrules:\n  - caller: runner\n    call: gateway\n    read_source: erp\n", "line 3: a rule has exactly one of")]
    [InlineData("schema: trust-policy/1\nrules:\n  - caller: runner\n    read_source: erp\n    areas: [x]\n", "line 5: 'areas' belongs to a rule with 'call'")]
    public void A_policy_that_is_not_one_is_refused_naming_the_file_and_line(string text, string expected)
    {
        var refused = Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read(text, "repo/trust-policy.yaml"));
        Assert.Contains("'repo/trust-policy.yaml'", refused.Message);
        Assert.Contains(expected, refused.Message);
    }

    [Theory]
    [InlineData("console")]
    [InlineData("host")]
    [InlineData("vault")]
    [InlineData("reconciler")]
    public void Only_a_server_reads_secrets_and_sources(string kind)
    {
        var caller = SuiteKinds.Grouped(kind) ? kind + "/main" : kind;
        var secret = Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read($"schema: trust-policy/1\nrules:\n  - caller: runner\n    call: gateway\n  - caller: {caller}\n    read_secrets: ['*']\n", "repo/trust-policy.yaml"));
        Assert.Contains("'repo/trust-policy.yaml'", secret.Message);
        Assert.Contains($"line 5: a {kind} reads no secret", secret.Message);
        var source = Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read($"schema: trust-policy/1\nrules:\n  - caller: {caller}\n    read_source: erp\n", "repo/trust-policy.yaml"));
        Assert.Contains($"line 3: a {kind} reads no source", source.Message);

        // a published policy that carries such a rule grants nothing by it
        var carried = new TrustPolicy([new TrustRule(new PeerSelector(kind, null), ReadSource: "erp"), new TrustRule(new PeerSelector(kind, null), ReadSecrets: ["*"])]);
        var peer = SuiteName.Of(LocalSuiteIssuer.TestDomain, kind, SuiteKinds.Grouped(kind) ? "main" : null, "i-1");
        var proxy = SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Proxy, "windows", "p");
        Assert.False(carried.MayReadSource(peer, proxy, "erp"));
        Assert.False(carried.MayReadSecret(peer, "db/orders"));

        var runner = TrustPolicy.Read("schema: trust-policy/1\nrules:\n  - caller: runner\n    read_secrets: ['*']\n  - caller: runner\n    read_source: erp\n", "repo/trust-policy.yaml");
        var runnerName = SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "r1");
        Assert.True(runner.MayReadSecret(runnerName, "db/orders"));
        Assert.True(runner.MayReadSource(runnerName, proxy, "erp"));
    }

    [Fact]
    public async Task A_policy_is_kept_only_signed_by_the_suites_policy_key_and_never_with_a_lower_number_than_the_one_held()
    {
        var folder = NewFolder();
        var keys = new MemoryKeys();
        var trust = new SuiteTrustFolder(folder, keys, ClockAt(Now));
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"));
        // a key that is not the certificate's is not kept
        using (var wrong = SuiteCredential.NewKey())
            await Assert.ThrowsAsync<InvalidDataException>(() => trust.KeepAsync(wrong, runner.Certificate, _authority.Issuing, _authority.Root));
        Assert.Null(keys.Pem);
        Assert.Contains("holds no suite root", Assert.Throws<PublishedPolicyException>(() => trust.KeepPolicy("{}", "from the console")).Message);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        Assert.Contains("holds no policy", trust.PolicyProblem());
        var policy = TrustPolicy.Read("schema: trust-policy/1\nrules:\n  - caller: runner\n    call: gateway\n", "p.yaml");

        PolicyPublisher[] publishers = [new("0123456789abcdef", "cHVibGlzaGVy", Now), new("fedcba9876543210", "b2xk", Now.AddDays(-9), Now.AddDays(-1))];
        // the key list names the publisher key that is not retired, as the signer's names its current one
        _authority.KeyList = _root.SignKeyList(_authority, 1, "0123456789abcdef", Now.AddDays(-1));
        var kept = trust.KeepPolicy(PublishedPolicy.Sign(_authority, 7, Now, policy, [], publishers), "from the console");
        Assert.True(kept.Policy.MayCall(runner.Name, SuiteName.Of(LocalSuiteIssuer.TestDomain, "gateway", "x", "g")));
        Assert.Equal(_authority.Fingerprint, kept.Authority);
        Assert.Equal(publishers, kept.Publishers);
        Assert.True(kept.Publisher("fedcba9876543210")!.Retired);
        Assert.Null(trust.PolicyProblem());
        Assert.Empty(kept.Proxies);

        using var otherRoot = SuiteRoot.Create("console-other", Now, LocalSuiteIssuer.TestDomain);
        using var other = otherRoot.MakeAuthority(Now);
        var forged = PublishedPolicy.Sign(other, 8, Now, TrustPolicy.Empty, [], null);
        // another suite's policy carries its own root's key list, which this suite's root did not sign
        Assert.Contains("is not signed by this suite's root", Assert.Throws<PublishedPolicyException>(() => trust.KeepPolicy(forged, "from the console")).Message);
        Assert.Contains("older than number 7", Assert.Throws<PublishedPolicyException>(() => trust.KeepPolicy(PublishedPolicy.Sign(_authority, 6, Now.AddMinutes(1), TrustPolicy.Empty, [], null), "from the console")).Message);
        // the same number made later is the hourly publication again, and is kept
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 7, Now.AddHours(1), policy, [], publishers), "from the console");

        // a file put in place by hand, unsigned or signed by another key, is refused naming the file
        File.WriteAllText(trust.PolicyPath, forged);
        var refused = Assert.Throws<PublishedPolicyException>(() => new SuiteTrustFolder(folder, keys, ClockAt(Now)).Policy());
        Assert.Contains(trust.PolicyPath, refused.Message);
        File.WriteAllText(trust.PolicyPath, "{\"policy\":\"e30=\"}");
        Assert.Contains("has no 'signature'", Assert.Throws<PublishedPolicyException>(() => new SuiteTrustFolder(folder, keys, ClockAt(Now)).Policy()).Message);
    }

    [Fact]
    public void A_policy_another_object_of_the_same_folder_kept_is_read_even_after_a_read_that_found_none()
    {
        // the host's own vault placement reads the folder before the host joins its console, and the join keeps the policy through another object
        var folder = NewFolder();
        var keys = new MemoryKeys();
        var reader = new SuiteTrustFolder(folder, keys, ClockAt(Now));
        Assert.Null(reader.Policy());
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        Assert.Null(reader.Policy());

        var writer = new SuiteTrustFolder(folder, keys, ClockAt(Now));
        writer.KeepPolicy(PublishedPolicy.Sign(_authority, 3, Now, TrustPolicy.Empty, [], null), "from the console");
        Assert.Equal(3, reader.Policy()?.Sequence);
        writer.KeepPolicy(PublishedPolicy.Sign(_authority, 4, Now.AddMinutes(1), TrustPolicy.Empty, [], null), "from the console");
        Assert.Equal(4, reader.Policy()?.Sequence);
    }

    [Fact]
    public void A_revocation_a_peer_saw_stays_until_the_certificate_ends_even_when_a_later_policy_drops_it_and_an_old_policy_warns()
    {
        var folder = NewFolder();
        var clock = ClockAt(Now);
        var trust = new SuiteTrustFolder(folder, new MemoryKeys(), clock);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        var gone = new RevokedCertificate("0A1B", "spiffe://suite.test/runner/eu/r9", Now.AddDays(10));
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 1, Now, TrustPolicy.Empty, [gone], null), "from the console");
        // a console restored from a backup that no longer lists the revocation
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 2, Now, TrustPolicy.Empty, [], null), "from the console");
        Assert.Equal(["0A1B"], new SuiteTrustFolder(folder, new MemoryKeys(), clock).Revoked().Select(r => r.Serial));
        clock.Now = Now.AddDays(2);
        Assert.Contains("more than a day ago", new SuiteTrustFolder(folder, new MemoryKeys(), clock).PolicyProblem());
        Assert.Null(new SuiteTrustFolder(folder, new MemoryKeys(), clock).Expired());
        clock.Now = Now.AddDays(11);
        Assert.Empty(new SuiteTrustFolder(folder, new MemoryKeys(), clock).Revoked());
        Assert.Contains("refuses secret reads, source reads and calls from peers", new SuiteTrustFolder(folder, new MemoryKeys(), clock).PolicyProblem());
    }

    [Fact]
    public void A_peer_past_its_staleness_ceiling_refuses_every_caller_but_the_console_and_the_ceiling_is_the_policys()
    {
        var folder = NewFolder();
        var clock = ClockAt(Now);
        var trust = new SuiteTrustFolder(folder, new MemoryKeys(), clock);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"), Now);
        using var console = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "console", null, "c1"), Now);
        var issued = new[] { Listed(runner), Listed(console) };
        var policy = TrustPolicy.Read("schema: trust-policy/1\nstale_days: 2\n", "p.yaml");
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 1, Now, policy, [], null, issued), "from the console");
        Assert.True(trust.Peers()!.CheckCaller(runner.Certificate).Ok);
        clock.Now = Now.AddDays(3);
        var refused = trust.Peers()!.CheckCaller(runner.Certificate);
        Assert.Contains("more than 2 days ago", refused.Problem);
        Assert.Equal(Now.AddDays(2), trust.Policy()!.ExpiresAt);
        Assert.True(trust.Peers()!.CheckCaller(console.Certificate).Ok);
        // a client's own check of a server it calls is not refused: it fetches the newer policy from the console
        Assert.True(trust.Peers()!.Check(runner.Certificate).Ok);
    }

    [Fact]
    public void A_peer_not_on_the_published_list_or_made_with_a_replaced_issuing_key_is_refused_even_with_a_copied_serial()
    {
        var folder = NewFolder();
        var trust = new SuiteTrustFolder(folder, new MemoryKeys(), ClockAt(Now));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.IssuingFile), _authority.Issuing.ExportCertificatePem());
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"));
        using var stray = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r2"));
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 1, Now, TrustPolicy.Empty, [], null, [Listed(runner)]), "from the console");
        Assert.True(trust.Peers()!.Check(runner.Certificate).Ok);
        Assert.Contains("is not on the console's published list", trust.Peers()!.Check(stray.Certificate).Problem);
        // the list names the kind and group too: a serial listed for another group does not pass
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 2, Now, TrustPolicy.Empty, [], null, [Listed(runner) with { Group = "us" }]), "from the console");
        Assert.False(trust.Peers()!.Check(runner.Certificate).Ok);
        // and the fingerprint: a certificate made outside the signer that copies a listed serial, kind and group is another certificate
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 3, Now, TrustPolicy.Empty, [], null, [Listed(runner) with { Fingerprint = Listed(stray).Fingerprint }]), "from the console");
        Assert.Contains("is not on the console's published list", trust.Peers()!.Check(runner.Certificate).Problem);
        // a list without fingerprints is refused whole, naming where it came from
        var unprinted = PublishedPolicy.Sign(_authority, 4, Now, TrustPolicy.Empty, [], null, [Listed(runner) with { Fingerprint = "" }]);
        Assert.Contains("with no SHA-256 fingerprint", Assert.Throws<PublishedPolicyException>(() => trust.KeepPolicy(unprinted, "from the console")).Message);

        // the issuing key is replaced from the root: the old key's certificates are refused, the new one's taken
        using var replaced = _root.MakeAuthority(Now, 2);
        using var renewed = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"), Now, replaced);
        trust.KeepPolicy(PublishedPolicy.Sign(replaced, 3, Now, TrustPolicy.Empty, [], null, [Listed(runner), Listed(renewed)]), "from the console");
        Assert.Contains("which key list 2", trust.Peers()!.Check(runner.Certificate).Problem);
        Assert.True(trust.Peers()!.Check(renewed.Certificate).Ok);
    }

    [Fact]
    public void After_the_keys_are_replaced_a_peer_refuses_a_policy_a_management_key_a_version_s_publisher_and_a_console_certificate_of_the_old_keys()
    {
        var folder = NewFolder();
        var trust = new SuiteTrustFolder(folder, new MemoryKeys(), ClockAt(Now));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        PolicyPublisher oldPublisher = new("0123456789abcdef", "b2xk", Now.AddDays(-9));
        _authority.KeyList = _root.SignKeyList(_authority, 1, oldPublisher.KeyId, Now.AddDays(-1));
        var oldList = _authority.KeyList;
        using var console = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Console, null, "console-1"));
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"));
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 1, Now, TrustPolicy.Empty, [], [oldPublisher], [Listed(console), Listed(runner)]), "from the console");
        Assert.Equal(1, trust.Keys()!.Number);
        Assert.True(trust.Peers()!.Check(console.Certificate).Ok);

        // `replace-keys`: the root signs key list 2, naming the new issuing key, policy key and publisher key
        PolicyPublisher newPublisher = new("fedcba9876543210", "bmV3", Now);
        using var replaced = _root.MakeAuthority(Now, 2, newPublisher.KeyId);
        using var renewedConsole = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Console, null, "console-1"), Now, replaced);
        var kept = trust.KeepPolicy(PublishedPolicy.Sign(replaced, 2, Now, TrustPolicy.Empty, [], [newPublisher, oldPublisher with { RetiredAt = Now }],
            [Listed(console), Listed(runner), Listed(renewedConsole)]), "from the console");
        Assert.Equal(2, trust.Keys()!.Number);
        Assert.Equal(2, new SuiteTrustFolder(folder, new MemoryKeys(), ClockAt(Now)).Keys()!.Number);

        // a policy signed with the old policy key, even under a higher number and naming the old publisher as current, is refused: it carries the old
        // key list, and with the new list beside it the old policy key is named by none
        var oldPolicy = PublishedPolicy.Sign(_authority, 9, Now.AddMinutes(1), TrustPolicy.Empty, [], [oldPublisher], [Listed(console)]);
        Assert.Contains("older than key list 2", Assert.Throws<PublishedPolicyException>(() => trust.KeepPolicy(oldPolicy, "from the console")).Message);
        _authority.KeyList = replaced.KeyList;
        var withNewList = PublishedPolicy.Sign(_authority, 9, Now.AddMinutes(1), TrustPolicy.Empty, [], [oldPublisher], [Listed(console)]);
        Assert.Contains("which key list 2", Assert.Throws<PublishedPolicyException>(() => trust.KeepPolicy(withNewList, "from the console")).Message);
        Assert.Equal(2, trust.Policy()!.Sequence);

        // a management key signed with the old policy key is refused; one signed with the new one is taken
        var managementKey = new byte[32];
        RandomNumberGenerator.Fill(managementKey);
        Assert.Contains("does not name", Assert.Throws<ManagementKeyException>(() => ManagementKey.Verify(ManagementKey.Sign(_authority, "console-1", managementKey, Now), _authority.Root, trust.Keys(), Now)).Message);
        Assert.Equal("console-1", ManagementKey.Verify(ManagementKey.Sign(replaced, "console-1", managementKey, Now), _authority.Root, trust.Keys(), Now).Console);

        // the old publisher key is retired in every policy the peer keeps, so a version it signs is refused (a version signed before stays)
        Assert.True(kept.Publisher(oldPublisher.KeyId)!.Retired);
        Assert.False(kept.Publisher(newPublisher.KeyId)!.Retired);

        // the console's certificate made with the old issuing key, presented with that key's certificate as a TLS handshake presents it, is refused
        // like any other peer's; the renewed one is taken
        Assert.Contains("which key list 2", trust.Peers()!.Check(console.Certificate, sent: [_authority.Issuing]).Problem);
        Assert.Contains("which key list 2", trust.Peers()!.Check(runner.Certificate, sent: [_authority.Issuing]).Problem);
        Assert.True(trust.Peers()!.Check(renewedConsole.Certificate).Ok);

        // a key list numbered lower than the one held is refused, from the console's route or carried by a policy
        Assert.Contains("older than key list 2", Assert.Throws<SuiteKeyListException>(() => trust.KeepKeys(oldList, "from the console")).Message);
        Assert.Equal(2, trust.Keys()!.Number);
        Assert.Contains("older than key list 2", Assert.Throws<PublishedPolicyException>(() => PublishedPolicy.Verify(oldPolicy, _authority.Root, "from the console", Now, trust.Keys())).Message);
        // a list another root signed is refused
        using var otherRoot = SuiteRoot.Create("console-other", Now, LocalSuiteIssuer.TestDomain);
        using var other = otherRoot.MakeAuthority(Now, 5);
        Assert.Throws<SuiteKeyListException>(() => trust.KeepKeys(other.KeyList!, "from the console"));
        Assert.Equal(2, trust.Keys()!.Number);
    }

    [Fact]
    public void A_key_list_with_the_number_held_and_other_keys_is_refused_naming_both_and_lists_are_numbered_by_the_time()
    {
        var folder = NewFolder();
        var trust = new SuiteTrustFolder(folder, new MemoryKeys(), ClockAt(Now));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        var number = SuiteKeyList.NumberAt(Now, null);
        Assert.Equal(Now.ToUnixTimeSeconds(), number);
        // keys replaced twice in one second, or replaced again after keys were restored from an older copy, get a higher number all the same
        Assert.Equal(number + 1, SuiteKeyList.NumberAt(Now, number));
        Assert.Equal(number + 100, SuiteKeyList.NumberAt(Now.AddSeconds(100), number));

        using var first = _root.MakeAuthority(Now, number);
        Assert.Equal(number, trust.KeepKeys(first.KeyList!, "from the console").Number);
        // the same list signed again is the same list
        Assert.Equal(number, trust.KeepKeys(_root.SignKeyList(first, number, null, Now), "from the console").Number);
        using var other = _root.MakeAuthority(Now, number);
        var refused = Assert.Throws<SuiteKeyListException>(() => trust.KeepKeys(other.KeyList!, "from the console")).Message;
        Assert.Contains("two lists of one number name different keys", refused);
        Assert.Contains(first.Issuing is var held ? CertificateFingerprint.Of(held)[..16] : "", refused);
        Assert.Contains(CertificateFingerprint.Of(other.Issuing)[..16], refused);
        Assert.Contains("dbdatakit signer replace-keys", refused);
        Assert.True(trust.Keys()!.ListsIssuing(first.Issuing));
    }

    [Fact]
    public void A_key_list_file_that_does_not_read_refuses_a_policy_a_management_key_and_a_peer_with_one_message()
    {
        var folder = NewFolder();
        var trust = new SuiteTrustFolder(folder, new MemoryKeys(), ClockAt(Now));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"));
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 1, Now, TrustPolicy.Empty, [], null, [Listed(runner)]), "from the console");
        Assert.True(trust.Peers()!.Check(runner.Certificate).Ok);

        File.WriteAllText(trust.KeysPath, "{\"key_list\":\"e30=\",\"signature\":\"AAAA\"}");
        var expected = Assert.Throws<SuiteKeyListException>(() => new SuiteTrustFolder(folder, new MemoryKeys(), ClockAt(Now)).Keys()).Message;
        Assert.StartsWith($"This peer's key list '{trust.KeysPath}' does not read", expected);
        var reader = new SuiteTrustFolder(folder, new MemoryKeys(), ClockAt(Now));
        // the peer presents its chain, as a TLS handshake does: the issuing certificates a policy that does not read would give are not there
        Assert.Equal(expected, reader.Peers()!.Check(runner.Certificate, sent: [_authority.Issuing]).Problem);
        Assert.Equal(expected, Assert.Throws<PublishedPolicyException>(() => reader.Policy()).Message);
        Assert.Equal(expected, Assert.Throws<PublishedPolicyException>(() => reader.KeepPolicy(PublishedPolicy.Sign(_authority, 2, Now, TrustPolicy.Empty, [], null), "from the console")).Message);
        // the console's management key is checked with the list Keys gives (PolicyConsoles), which refuses it with the same message
        Assert.Equal(expected, Assert.Throws<SuiteKeyListException>(() => reader.Keys()).Message);
        // a list the root signed, as the console's listener gives it, takes the place of the file, and the checks decide again
        reader.KeepKeys(_authority.KeyList!, "from the console");
        Assert.True(reader.Peers()!.Check(runner.Certificate).Ok);
    }

    [Fact]
    public void A_policy_with_no_key_list_is_refused_naming_its_source_and_the_command_that_makes_one()
    {
        var folder = NewFolder();
        var trust = new SuiteTrustFolder(folder, new MemoryKeys(), ClockAt(Now));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        var signed = System.Text.Json.Nodes.JsonNode.Parse(PublishedPolicy.Sign(_authority, 1, Now, TrustPolicy.Empty, [], null))!.AsObject();
        signed.Remove("keys");
        var refused = Assert.Throws<PublishedPolicyException>(() => trust.KeepPolicy(signed.ToJsonString(), "from the console at https://console.example.com:7802"));
        Assert.Contains("from the console at https://console.example.com:7802", refused.Message);
        Assert.Contains("carries no key list", refused.Message);
        Assert.Contains("dbdatakit signer replace-keys", refused.Message);
        // a signer whose keys have none signs nothing
        using var bare = _root.MakeAuthority(Now);
        bare.KeyList = null;
        Assert.Throws<InvalidOperationException>(() => PublishedPolicy.Sign(bare, 1, Now, TrustPolicy.Empty, [], null));
        // a management key needs the key list the peer holds
        Assert.Contains("holds no key list", Assert.Throws<ManagementKeyException>(() => ManagementKey.Verify(ManagementKey.Sign(_authority, "console-1", new byte[32], Now), _authority.Root, null, Now)).Message);
    }

    [Fact]
    public void A_proof_is_made_with_the_current_key_for_one_call_and_name_and_within_the_clock_tolerance()
    {
        using var runner = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"), Now);
        using var other = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r2"), Now);
        var own = runner.Name.ToString();
        var proof = runner.Prove(ProofCalls.Renew, "request", Now);
        Assert.Null(proof.Problem(runner.Certificate, ProofCalls.Renew, own, "request", Now.AddMinutes(1)));
        Assert.Contains("not signed with the key", proof.Problem(other.Certificate, ProofCalls.Renew, own, "request", Now));
        Assert.Contains("not signed with the key", proof.Problem(runner.Certificate, ProofCalls.Renew, own, "another request", Now));
        // the call and the name are signed: a proof for one is refused for another
        Assert.Contains("for another call or name", proof.Problem(runner.Certificate, ProofCalls.ManagementKey, own, "request", Now));
        Assert.Contains("for another call or name", proof.Problem(runner.Certificate, ProofCalls.Renew, other.Name.ToString(), "request", Now));
        Assert.Contains("for another call or name", runner.Prove(ProofCalls.Vault, "request", Now, "spiffe://suite.test/vault/work/m1").Problem(runner.Certificate, ProofCalls.Vault, "spiffe://suite.test/reconciler/work/m1", "request", Now));
        Assert.Contains("check the peer's clock", proof.Problem(runner.Certificate, ProofCalls.Renew, own, "request", Now.AddMinutes(10)));
    }

    [Fact]
    public void The_staleness_ceiling_is_at_most_a_certificates_life()
    {
        Assert.Equal(30, TrustPolicy.Read("schema: trust-policy/1\nstale_days: 30\n", "p.yaml").StaleDays);
        var problem = Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read("schema: trust-policy/1\nstale_days: 31\n", "p.yaml"));
        Assert.Contains("from 1 to 30", problem.Message);
        Assert.Contains("p.yaml", problem.Message);
    }

    private static IssuedCertificate Listed(SuiteCredential peer) => IssuedCertificate.Of(peer.Certificate, peer.Name);

    [Fact]
    public void A_call_to_another_peer_names_the_group_it_expects()
    {
        var peers = new SuitePeers(_authority.Root);
        Assert.Throws<ArgumentException>(() => peers.ValidateServer(SuiteExpectation.Of("gateway")));
        Assert.NotNull(peers.ValidateServer(SuiteExpectation.Exactly("gateway", "main")));
    }

    [Fact]
    public void A_policy_with_zones_refuses_a_rule_that_grants_outside_the_callers_zones_naming_its_line()
    {
        const string zones = """
            schema: trust-policy/1
            zones:
              - name: work
                groups: [runner/eu, proxy/windows]
                secrets: [connections/erp/*]
                vault: {nodes: [{machine: runner-1.example.com}]}
              - name: dmz
                groups: [gateway/edge]
                secrets: [connections/web/*]
                copy_to: [work]
                vault: {provider: azure-key-vault}
            rules:

            """;
        var policy = TrustPolicy.Read(zones + "  - caller: runner/eu\n    read_secrets: [connections/erp/login]\n  - caller: runner/eu\n    read_source: erp\n    proxy: proxy/windows\n", "p.yaml");
        Assert.Equal(["work", "dmz"], policy.Zones.Select(z => z.Name));
        Assert.Equal(["work"], policy.Zones[1].CopyTo);
        Assert.Empty(policy.Zones[0].CopyTo);
        Assert.True(policy.MayReadSecret(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"), "connections/erp/login"));

        Assert.Contains("line 13: the secret 'connections/web/login' is not held by a zone of runner/eu (work)",
            Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read(zones + "  - caller: runner/eu\n    read_secrets: [connections/web/login]\n", "p.yaml")).Message);
        Assert.Contains("name the caller's group",
            Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read(zones + "  - caller: runner\n    read_secrets: [connections/erp/login]\n", "p.yaml")).Message);
        Assert.Contains("the proxy proxy/other is not in a zone of runner/eu",
            Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read(zones + "  - caller: runner/eu\n    read_source: erp\n    proxy: proxy/other\n", "p.yaml")).Message);
        Assert.Contains("copies to 'nowhere'",
            Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read("schema: trust-policy/1\nzones:\n  - name: a\n    copy_to: [nowhere]\n    vault: {provider: azure-key-vault}\n", "p.yaml")).Message);
        // a published policy carries the zones and the ceiling to every peer
        var signed = PublishedPolicy.Verify(PublishedPolicy.Sign(_authority, 1, Now, policy with { StaleDays = 3 }, [], null), _authority.Root, "x", Now);
        Assert.Equal(["work", "dmz"], signed.Policy.Zones.Select(z => z.Name));
        Assert.Equal(3, signed.Policy.StaleDays);
        Assert.Equal(Now + PublishedPolicy.UpdateEvery, signed.NextUpdate);
    }

    [Fact]
    public void A_zone_names_its_vault_and_the_machines_of_its_OpenBao_nodes()
    {
        var policy = TrustPolicy.Read("""
            schema: trust-policy/1
            zones:
              - name: work
                groups: [runner/eu]
                vault:
                  provider: openbao
                  nodes:
                    - machine: Runner-1.example.com
                    - machine: runner-2.example.com
                    - machine: runner-3.example.com
                    - machine: 10.0.0.4
                      voter: false
              - name: office
                groups: [gateway/main]
                vault:
                  nodes:
                    - machine: console-1.example.com
              - name: cloud
                groups: [gateway/azure]
                vault: {provider: azure-key-vault}
            """, "p.yaml");
        var work = policy.Zones[0].Keeps;
        Assert.Equal(VaultKinds.OpenBao, work.Provider);
        Assert.Equal(["runner-1.example.com", "runner-2.example.com", "runner-3.example.com", "10.0.0.4"], work.Nodes.Select(n => n.Machine));
        Assert.Equal([true, true, true, false], work.Nodes.Select(n => n.Voter));
        // the console's machine holds a node only where the policy names it, as any other machine
        Assert.Equal("office", policy.VaultNodeOn("Console-1.example.com")!.Value.Zone.Name);
        Assert.Null(policy.VaultNodeOn("console-2.example.com"));
        Assert.Equal(VaultKinds.AzureKeyVault, policy.Zones[2].Keeps.Provider);
        Assert.False(policy.Zones[2].Keeps.RunBySuite);
        // a policy with no zones has one, main, which holds everything, with no node until the policy names its machine
        Assert.Equal([TrustPolicy.DefaultZone], TrustPolicy.Empty.ZonesOrDefault.Select(z => z.Name));
        Assert.Empty(TrustPolicy.Empty.ZonesOrDefault[0].Keeps.Nodes);
        Assert.Null(TrustPolicy.Empty.VaultNodeOn("console-1.example.com"));
        // the vault travels with the published policy
        var signed = PublishedPolicy.Verify(PublishedPolicy.Sign(_authority, 1, Now, policy, [], null), _authority.Root, "x", Now);
        Assert.Equal(work.Provider, signed.Policy.Zones[0].Keeps.Provider);
        Assert.Equal(work.Nodes, signed.Policy.Zones[0].Keeps.Nodes);
        Assert.Equal(["console-1.example.com"], signed.Policy.Zones[1].Keeps.Nodes.Select(n => n.Machine));

        static string Refused(string zones) =>
            Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read("schema: trust-policy/1\nzones:\n" + zones, "p.yaml")).Message;
        Assert.Contains("line 5: the zone 'a' has 2 voting nodes; a cluster has one, three or five",
            Refused("  - name: a\n    vault:\n      nodes:\n        - machine: m1\n        - machine: m2\n"));
        Assert.Contains("keeps its secrets in 'secret-store', which is not a vault the suite reads (openbao, hashicorp-vault, azure-key-vault)",
            Refused("  - name: a\n    vault: {provider: secret-store}\n"));
        Assert.Contains("only an openbao zone names the machines of its nodes",
            Refused("  - name: a\n    vault:\n      provider: hashicorp-vault\n      nodes:\n        - machine: m1\n"));
        // every OpenBao node's machine is named: a zone without a vault, or an openbao vault without nodes, is refused naming the zone
        Assert.Contains("line 3: the zone 'a' names no vault; name the machines of its OpenBao nodes under 'vault: nodes'",
            Refused("  - name: a\n"));
        Assert.Contains("line 5: the zone 'a' keeps its secrets in openbao and names no node",
            Refused("  - name: a\n    vault:\n      provider: openbao\n"));
        Assert.Contains("the machine 'm1' holds a vault node of the zones 'a' and 'b'; a machine holds one node",
            Refused("  - name: a\n    vault: {nodes: [{machine: m1}]}\n  - name: b\n    vault: {nodes: [{machine: M1}]}\n"));
        Assert.Contains("'fe80::1' is not a machine's name",
            Refused("  - name: a\n    vault: {nodes: [{machine: 'fe80::1'}]}\n"));
        Assert.Contains("the key 'seal' is not one of a zone's vault (provider, nodes)",
            Refused("  - name: a\n    vault: {seal: x}\n"));
    }

    [Fact]
    public void A_policy_with_no_zones_names_the_machine_of_its_one_zones_node_at_its_top_and_the_parts_carry_it()
    {
        var policy = TrustPolicy.Read("""
            schema: trust-policy/1
            vault:
              nodes:
                - machine: Console-1.example.com
            rules:
              - caller: runner
                read_secrets: [connections/erp/*]
            """, "p.yaml");
        Assert.Equal((TrustPolicy.DefaultZone, "console-1.example.com"), policy.VaultNodeOn("console-1.example.com") is { } placed ? (placed.Zone.Name, placed.Node.Machine) : default);
        Assert.Null(policy.VaultNodeOn("runner-1.example.com"));
        Assert.True(policy.ZonesOrDefault.Single().Keeps.IsFirst(new TrustVaultNode("console-1.example.com")));

        // the whole policy, the hosts' part, a group's part and the zone's reconciler's part carry it, so each host finds its node by its name
        foreach (var key in new[] { (string?)null, PolicyParts.Hosts, "runner/eu", "reconciler/main" })
        {
            var part = key is null ? policy : PolicyParts.For(key, policy, [], [], []).Policy;
            var signed = PublishedPolicy.Verify(PublishedPolicy.Sign(_authority, 1, Now, part, [], null, part: key), _authority.Root, "x", Now);
            Assert.Equal(TrustPolicy.DefaultZone, signed.Policy.VaultNodeOn("console-1.example.com")?.Zone.Name);
        }

        static string Refused(string text) => Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read("schema: trust-policy/1\n" + text, "p.yaml")).Message;
        Assert.Contains("line 2: 'vault' names the vault of the one zone 'main' of a policy that names no zones",
            Refused("vault: {nodes: [{machine: m1}]}\nzones:\n  - name: a\n    vault: {nodes: [{machine: m2}]}\n"));
        Assert.Contains("the zone 'main' keeps its secrets in openbao and names no node",
            Refused("vault: {provider: openbao}\n"));
        Assert.Contains("the machine 'm1' holds a vault node of the zone 'main' twice",
            Refused("vault: {nodes: [{machine: m1}, {machine: M1}, {machine: m3}]}\n"));
    }

    [Fact]
    public async Task The_keeper_renews_at_two_thirds_of_the_life_with_a_new_key_keeps_the_policy_and_is_refused_once_revoked()
    {
        var folder = NewFolder();
        var keys = new MemoryKeys();
        var clock = ClockAt(Now);
        var trust = new SuiteTrustFolder(folder, keys, clock);
        var key = SuiteCredential.NewKey();
        using (var first = _authority.Issue(SuiteCredential.Request(key), SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"), ["srv-1"], Now))
            await trust.KeepAsync(key, first, _authority.Issuing, _authority.Root);
        var console = new FakeConsole(_authority, clock);

        var links = new DbDataKit.Monitoring.LinkBook(clock);
        var keeper = new SuiteTrustKeeper(trust, () => new Uri("https://console:7802"), c => { console.Caller = X509CertificateLoader.LoadCertificate(c.Certificate.RawData); return console.Shared(); }, clock, links);
        await keeper.RunOnceAsync(default);
        Assert.Equal([TrustPaths.Policy], console.Calls);
        Assert.NotNull(trust.Policy());
        Assert.Null(keeper.Problem);
        var policyLink = links.All().Single(l => l.Link == "policy");
        Assert.Equal(Now, policyLink.LastSuccess);
        Assert.Equal(Now.AddDays(TrustPolicy.DefaultStaleDays), policyLink.Deadline);
        // within the hour the policy held is fresh enough: no call
        clock.Now = Now.AddMinutes(30);
        await keeper.RunOnceAsync(default);
        Assert.Single(console.Calls);
        clock.Now = Now.AddMinutes(61);
        await keeper.RunOnceAsync(default);
        Assert.Equal(2, console.Calls.Count);

        clock.Now = Now.AddDays(20);
        await keeper.RunOnceAsync(default);
        using var renewed = await trust.CredentialAsync();
        Assert.Equal(Now.AddDays(50).UtcDateTime, renewed!.Certificate.NotAfter.ToUniversalTime());
        Assert.Equal(["srv-1"], SuiteCertificates.AddressesOf(renewed.Certificate));
        Assert.NotEqual(key.ExportSubjectPublicKeyInfo(), renewed.Certificate.GetECDsaPublicKey()!.ExportSubjectPublicKeyInfo());

        // once the console revoked it, the renewal is refused and the peer keeps what it has
        console.Revoked.Add(new RevokedCertificate(renewed.Certificate.SerialNumber, renewed.Name.ToString(), Now.AddDays(200)));
        clock.Now = Now.AddDays(40);
        var refused = await Assert.ThrowsAsync<SuiteTrustException>(() => keeper.RunOnceAsync(default));
        Assert.True(refused.Refused);
        Assert.Contains("was revoked", refused.Message);
        Assert.Equal(refused.Message, keeper.Problem);
        var renewal = links.All().Single(l => l.Link == "renewal");
        Assert.Equal(DbDataKit.Monitoring.LinkFailure.Refused, renewal.Reason);
        Assert.Equal(Now.AddDays(40), renewal.FailingSince);
        Assert.Equal(Now.AddDays(50), renewal.Deadline);

        // a console out of reach: the renewal fails on the network, and Monitoring warns after an hour and errs a day before the certificate ends
        console.Unreachable = true;
        clock.Now = Now.AddDays(41);
        await Assert.ThrowsAsync<SuiteTrustException>(() => keeper.RunOnceAsync(default));
        var cut = links.All().Single(l => l.Link == "renewal");
        Assert.Equal(DbDataKit.Monitoring.LinkFailure.Network, cut.Reason);
        Assert.Equal(DbDataKit.Monitoring.Severity.Warning, cut.Evaluate(clock.Now.AddHours(2))!.Severity);
        Assert.Equal(DbDataKit.Monitoring.Severity.Error, cut.Evaluate(cut.Deadline!.Value.AddHours(-12))!.Severity);
    }

    [Fact]
    public async Task After_the_keys_are_replaced_the_keeper_reads_the_new_key_list_from_the_console_fetches_the_policy_and_renews_at_once()
    {
        var folder = NewFolder();
        var clock = ClockAt(Now);
        var trust = new SuiteTrustFolder(folder, new MemoryKeys(), clock);
        var key = SuiteCredential.NewKey();
        using (var first = _authority.Issue(SuiteCredential.Request(key), SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "r1"), ["srv-1"], Now))
            await trust.KeepAsync(key, first, _authority.Issuing, _authority.Root);
        var console = new FakeConsole(_authority, clock);
        var keeper = new SuiteTrustKeeper(trust, () => new Uri("https://console:7802"), c => { console.Caller = X509CertificateLoader.LoadCertificate(c.Certificate.RawData); return console.Shared(); }, clock);
        await keeper.RunOnceAsync(default);
        Assert.Equal(1, trust.Keys()!.Number);

        // `replace-keys` on the signer: the console signs with the new keys, and its key list is 2
        using var replaced = _root.MakeAuthority(Now, 2);
        console.Authority = replaced;
        console.Calls.Clear();
        clock.Now = Now.AddMinutes(5);
        await keeper.RunOnceAsync(default);
        Assert.Equal(2, trust.Keys()!.Number);
        // the policy held carries the replaced list, so it is fetched again within the hour; the certificate is renewed at once
        Assert.Equal([TrustPaths.Policy, TrustPaths.Renew], console.Calls);
        using var renewed = await trust.CredentialAsync();
        Assert.Equal(replaced.Issuing.RawData, renewed!.Issuing.RawData);
        // its chain and key list pass; the test's console publishes no list of issued certificates, which is checked after them
        Assert.Contains("is not on the console's published list", trust.Peers()!.Check(renewed.Certificate).Problem);
        Assert.Null(keeper.Problem);
    }

    [Fact]
    public async Task The_zone_s_part_is_refused_when_its_number_is_lower_than_the_policy_the_host_holds()
    {
        var clock = ClockAt(Now);
        var trust = new SuiteTrustFolder(NewFolder(), new MemoryKeys(), clock);
        var key = SuiteCredential.NewKey();
        using (var host = _authority.Issue(SuiteCredential.Request(key), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Host, null, "srv-1"), ["srv-1"], Now))
            await trust.KeepAsync(key, host, _authority.Issuing, _authority.Root);
        trust.KeepPolicy(PublishedPolicy.Sign(_authority, 5, Now, TrustPolicy.Empty, [], null, part: PolicyParts.Hosts), "from the console");
        using var reconciler = Issue(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, TrustPolicy.DefaultZone, "srv-1"));
        var answered = 4L;
        var keeper = new SuiteTrustKeeper(trust, () => new Uri("https://console:7802"), _ => new Answering(() =>
            new TrustAnswer(null, null, null, PublishedPolicy.Sign(_authority, answered, Now, TrustPolicy.Empty, [], null, part: $"{SuiteKinds.Reconciler}/{TrustPolicy.DefaultZone}"))), clock);

        // a console restored from a backup, or an old answer replayed, would take back revocations and rules the cluster holds
        var refused = await Assert.ThrowsAsync<SuiteTrustException>(() => keeper.ZonePartAsync(reconciler, default));
        Assert.Contains("the zone's part of policy number 4, older than number 5, which this host holds", refused.Message);

        answered = 5;
        Assert.Equal(5, (await keeper.ZonePartAsync(reconciler, default)).Sequence);
        answered = 6;
        Assert.Equal(6, (await keeper.ZonePartAsync(reconciler, default)).Sequence);
    }

    // a console that answers every call with the same trust answer
    private sealed class Answering(Func<TrustAnswer> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(answer()) });
    }

    private string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trust-" + Guid.NewGuid().ToString("N")[..8]);
        _folders.Add(folder);
        return folder;
    }

    private sealed class MemoryKeys : ISuiteKeyStore
    {
        public string? Pem { get; private set; }

        public Task<string?> ReadAsync(CancellationToken ct) => Task.FromResult(Pem);

        public Task WriteAsync(string pem, CancellationToken ct)
        {
            Pem = pem;
            return Task.CompletedTask;
        }
    }

    // the console's trust routes, as the console answers them: the key list to anyone, and for the others the caller's certificate checked as its TLS
    // handshake would be, a renewal issued for the same name, addresses and ceiling
    private sealed class FakeConsole(SuiteAuthority authority, TimeProvider clock) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        // the keys the console issues and signs with: a test that replaces them sets the new ones
        public SuiteAuthority Authority { get; set; } = authority;

        // the authority whose issued certificates the renewal route takes, as the console's takes those the signer issued, the replaced key's included
        private readonly SuiteAuthority _first = authority;

        public List<RevokedCertificate> Revoked { get; } = [];

        public X509Certificate2? Caller { get; set; }

        public bool Unreachable { get; set; }

        // the keeper disposes the handler it is given after each pass
        public HttpMessageHandler Shared() => new Undisposed(this);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (Unreachable) throw new HttpRequestException("Connection refused (console:7802)", new System.Net.Sockets.SocketException(111));
            var authority = Authority;
            if (path == TrustPaths.Keys) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(authority.KeyList!) };
            Calls.Add(path);
            var call = (await request.Content!.ReadFromJsonAsync<TrustCall>(cancellationToken))!;
            var now = clock.GetUtcNow();
            var check = new SuitePeers(authority.Root, () => [authority.Issuing, _first.Issuing], () => Revoked, clock).Check(Caller);
            if (!check.Ok) return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { error = check.Problem }) };
            var policy = PublishedPolicy.Sign(authority, 1, now, TrustPolicy.Empty, Revoked, null);
            if (path == TrustPaths.Policy) return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TrustAnswer(null, null, null, policy)) };
            using var issued = authority.Issue(Convert.FromBase64String(call.Request!), check.Peer!, SuiteCertificates.AddressesOf(Caller!), now);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new TrustAnswer(Convert.ToBase64String(issued.RawData), Convert.ToBase64String(authority.Issuing.RawData), Convert.ToBase64String(authority.Root.RawData), policy)),
            };
        }

        private sealed class Undisposed(FakeConsole console) : DelegatingHandler(console)
        {
            protected override void Dispose(bool disposing) { }
        }
    }

    [Fact]
    public void The_root_fingerprint_is_the_shared_one()
    {
        Assert.Equal(CertificateFingerprint.Of(_authority.Root), _authority.Fingerprint);
    }

    [Fact]
    public void The_policy_carries_the_joined_proxies_and_a_name_finds_one_of_them()
    {
        var folder = NewFolder();
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, SuiteTrustFolder.AuthorityFile), _authority.Root.ExportCertificatePem());
        var trust = new SuiteTrustFolder(folder, new FileSuiteKeys(Path.Combine(folder, "key.pem")), ClockAt(Now));
        JoinedProxy[] joined = [new("winsrv01", "proxy-x64-1", "windows", new Uri("https://winsrv01.example.com:7881")), new("winsrv01-x32", "proxy-x32-1", "windows", new Uri("https://winsrv01.example.com:7886"))];
        var kept = trust.KeepPolicy(PublishedPolicy.Sign(_authority, 1, Now, TrustPolicy.Empty, [], null, proxies: joined), "from the console");
        Assert.Equal(joined, kept.Proxies);
        Assert.Equal(joined, new SuiteTrustFolder(folder, new FileSuiteKeys(Path.Combine(folder, "key.pem")), ClockAt(Now)).Policy()!.Proxies);

        Assert.Equal(joined[1], JoinedProxy.Find(kept.Proxies, "WINSRV01-X32").Proxy);
        Assert.Equal(joined[0], JoinedProxy.Find(kept.Proxies, "proxy-x64-1").Proxy);
        Assert.Contains("winsrv01, winsrv01-x32", JoinedProxy.Find(kept.Proxies, "winsrv02").Problem);
        Assert.Contains("holds no policy", JoinedProxy.Find(null, "winsrv01").Problem);
        Assert.Contains("proxy-x64-2", JoinedProxy.Find([.. joined, joined[0] with { Instance = "proxy-x64-2" }], "winsrv01").Problem);
    }

    [Theory]
    [InlineData("https://0.0.0.0:7881", "https://winsrv01.example.com:7881/")]
    [InlineData("https://[::]:7881", "https://winsrv01.example.com:7881/")]
    [InlineData("https://10.0.0.5:7881", "https://10.0.0.5:7881/")]
    [InlineData("http://0.0.0.0:7881", null)]
    [InlineData("not an address", null)]
    public void A_proxys_flight_address_takes_the_host_the_console_calls_it_at_when_it_listens_on_every_address(string listen, string? expected)
    {
        Assert.Equal(expected, JoinedProxy.FlightAddress(new Uri("https://winsrv01.example.com:7880"), listen)?.AbsoluteUri);
    }
}
