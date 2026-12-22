using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust.Tests;

public sealed class SuiteTrustTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private readonly SuiteAuthority _authority = SuiteAuthority.Create("console-test", Now.AddDays(-1));
    private readonly List<string> _folders = [];

    public void Dispose()
    {
        _authority.Dispose();
        foreach (var folder in _folders) if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    private SuiteCredential Issue(SuiteName name, DateTimeOffset? at = null, SuiteAuthority? by = null)
    {
        var key = SuiteCredential.NewKey();
        var authority = by ?? _authority;
        using var certificate = authority.Issue(SuiteCredential.Request(key), name, ["srv-1.example.com", "10.0.0.5"], at ?? Now);
        return new SuiteCredential(key, certificate, authority.Root);
    }

    private static Fixed ClockAt(DateTimeOffset at) => new(at);

    private sealed class Fixed(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_certificate_names_its_part_its_addresses_and_both_uses_and_lasts_90_days()
    {
        using var runner = Issue(SuiteName.Of("runner", "eu", "runner-4f2a"));
        Assert.Equal("dbdatakit:runner:eu:runner-4f2a", runner.Name.ToString());
        Assert.True(SuiteCertificates.ForClientAndServer(runner.Certificate));
        Assert.Equal(["srv-1.example.com", "10.0.0.5"], SuiteCertificates.AddressesOf(runner.Certificate));
        Assert.Equal(Now.AddDays(90).UtcDateTime, runner.Certificate.NotAfter.ToUniversalTime());
        Assert.False(runner.RenewalDue(Now.AddDays(59)));
        Assert.True(runner.RenewalDue(Now.AddDays(61)));
    }

    [Fact]
    public void A_name_without_a_group_and_an_instance_with_a_colon_read_back_whole()
    {
        var name = SuiteName.Of("workspace", null, "ws:1");
        Assert.Equal("dbdatakit:workspace::ws:1", name.ToString());
        Assert.Equal(name, SuiteName.Parse(name.ToString()));
        Assert.Null(SuiteName.Parse("dbdatakit:printer:x:y"));
        Assert.Equal("proxy", SuiteKinds.ForProduct("proxy-x32"));
    }

    [Fact]
    public void The_check_takes_a_part_of_the_suite_and_refuses_another_suites_a_revoked_one_and_one_of_another_kind()
    {
        using var gateway = Issue(SuiteName.Of("gateway", "main", "gateway-1"));
        using var other = SuiteAuthority.Create("console-other", Now.AddDays(-1));
        using var stranger = Issue(SuiteName.Of("gateway", "main", "gateway-1"), by: other);
        var revoked = new List<RevokedCertificate>();
        var peers = new SuitePeers(_authority.Root, () => revoked, ClockAt(Now));

        Assert.Equal(gateway.Name, peers.Check(gateway.Certificate, SuiteExpectation.Of("gateway")).Peer);
        Assert.Contains("not issued by this suite's authority", peers.Check(stranger.Certificate).Problem);
        Assert.Contains("is not a part this end takes (runner)", peers.Check(gateway.Certificate, SuiteExpectation.Of("runner")).Problem);
        Assert.Contains("not a part this end takes", peers.Check(gateway.Certificate, new SuiteExpectation(["gateway"], ["eu"])).Problem);
        Assert.Contains("not valid at", new SuitePeers(_authority.Root, clock: ClockAt(Now.AddDays(91))).Check(gateway.Certificate).Problem);

        revoked.Add(new RevokedCertificate(gateway.Certificate.SerialNumber, gateway.Name.ToString(), Now.AddDays(90)));
        Assert.Contains("was revoked", peers.Check(gateway.Certificate).Problem);
    }

    [Fact]
    public void The_authority_refuses_a_request_that_is_not_signed_by_its_key_or_not_P256()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=x", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequest();
        Assert.Contains("ECDSA P-256", Assert.Throws<SuiteIssueException>(() => _authority.Issue(request, SuiteName.Of("host", null, "h1"), [], Now)).Message);

        using var key = SuiteCredential.NewKey();
        var tampered = SuiteCredential.Request(key);
        tampered[^1] ^= 0x55;
        Assert.Throws<SuiteIssueException>(() => _authority.Issue(tampered, SuiteName.Of("host", null, "h1"), [], Now));
    }

    [Fact]
    public void The_authority_reads_back_as_it_was_stored()
    {
        using var again = SuiteAuthority.Load(_authority.Export());
        Assert.Equal(_authority.Fingerprint, again.Fingerprint);
        using var runner = Issue(SuiteName.Of("runner", null, "r1"), by: again);
        Assert.True(new SuitePeers(_authority.Root, clock: ClockAt(Now)).Check(runner.Certificate).Ok);
    }

    [Fact]
    public async Task Two_parts_accept_each_other_on_a_mutual_TLS_connection_and_refuse_a_revoked_peer_on_both_ends()
    {
        using var runner = Issue(SuiteName.Of("runner", "eu", "runner-1"), DateTimeOffset.UtcNow);
        using var gateway = Issue(SuiteName.Of("gateway", "main", "gateway-1"), DateTimeOffset.UtcNow);
        var revoked = new List<RevokedCertificate>();
        var peers = new SuitePeers(_authority.Root, () => revoked);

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
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        SuiteName? seenByClient = null, seenByServer = null;
        using var serverCertificate = service.WithKey();
        var serving = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            await using var tls = new SslStream(socket.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = serverCertificate,
                ClientCertificateRequired = true,
                RemoteCertificateValidationCallback = (_, c, chain, errors) => peers.ValidateClient(observe: k => seenByServer = k.Peer)((X509Certificate2)c!, chain, errors),
            });
            await tls.WriteAsync(new byte[] { 1 });
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        await using var stream = new SslStream(client.GetStream());
        var options = peers.ClientOptions(caller, SuiteExpectation.Of("gateway"), k => seenByClient = k.Peer);
        options.TargetHost = "suite";
        try
        {
            await stream.AuthenticateAsClientAsync(options);
            var buffer = new byte[1];
            await stream.ReadExactlyAsync(buffer);
            await serving;
        }
        finally
        {
            foreach (var c in options.ClientCertificates!) c.Dispose();
        }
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
        var runner = SuiteName.Of("runner", "eu", "r");
        var gateway = SuiteName.Of("gateway", "main", "g");
        var proxy = SuiteName.Of("proxy", "windows", "p");
        Assert.True(policy.MayCall(runner, gateway, "flight"));
        Assert.False(policy.MayCall(runner, gateway, "management"));
        Assert.False(policy.MayCall(SuiteName.Of("runner", "us", "r"), gateway, "flight"));
        Assert.True(policy.MayCall(SuiteName.Of("console", null, "c"), runner));
        Assert.True(policy.MayCall(runner, SuiteName.Of("console", null, "c")));
        Assert.True(policy.MayReadSource(runner, proxy, "erp"));
        Assert.False(policy.MayReadSource(runner, SuiteName.Of("proxy", "other", "p"), "erp"));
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

    [Fact]
    public async Task A_bundle_is_kept_only_signed_by_the_suites_authority_and_never_older_than_the_one_held()
    {
        var folder = NewFolder();
        var keys = new MemoryKeys();
        var trust = new SuiteTrustFolder(folder, keys);
        using var runner = Issue(SuiteName.Of("runner", "eu", "r1"));
        // a key that is not the certificate's is not kept
        using (var wrong = SuiteCredential.NewKey())
            await Assert.ThrowsAsync<InvalidDataException>(() => trust.KeepAsync(wrong, runner.Certificate, runner.Root));
        Assert.Null(keys.Pem);
        var policy = TrustPolicy.Read("schema: trust-policy/1\nrules:\n  - caller: runner\n    call: gateway\n", "p.yaml");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "authority.pem"), _authority.Root.ExportCertificatePem());

        var bundle = trust.KeepBundle(TrustBundle.Sign(_authority, Now, policy, []), "from the console");
        Assert.True(bundle.Policy.MayCall(runner.Name, SuiteName.Of("gateway", "x", "g")));
        Assert.Equal(_authority.Fingerprint, bundle.Authority);

        using var other = SuiteAuthority.Create("console-other", Now);
        var forged = TrustBundle.Sign(other, Now.AddMinutes(1), TrustPolicy.Empty, []);
        Assert.Contains("is not signed by this suite's authority", Assert.Throws<TrustBundleException>(() => trust.KeepBundle(forged, "from the console")).Message);
        Assert.Contains("before the one this part holds", Assert.Throws<TrustBundleException>(() => trust.KeepBundle(TrustBundle.Sign(_authority, Now.AddMinutes(-1), TrustPolicy.Empty, []), "from the console")).Message);

        // a file put in place by hand, unsigned or signed by another key, is refused naming the file
        File.WriteAllText(trust.BundlePath, forged);
        var refused = Assert.Throws<TrustBundleException>(() => new SuiteTrustFolder(folder, keys).Bundle());
        Assert.Contains(trust.BundlePath, refused.Message);
        File.WriteAllText(trust.BundlePath, "{\"bundle\":\"e30=\"}");
        Assert.Contains("has no 'signature'", Assert.Throws<TrustBundleException>(() => new SuiteTrustFolder(folder, keys).Bundle()).Message);
    }

    [Fact]
    public async Task The_keeper_renews_a_due_certificate_with_a_new_key_and_keeps_the_bundle()
    {
        var folder = NewFolder();
        var keys = new MemoryKeys();
        var trust = new SuiteTrustFolder(folder, keys);
        var clock = ClockAt(Now);
        var key = SuiteCredential.NewKey();
        using (var first = _authority.Issue(SuiteCredential.Request(key), SuiteName.Of("runner", "eu", "r1"), ["srv-1"], Now))
            await trust.KeepAsync(key, first, _authority.Root);
        var console = new FakeConsole(_authority, clock);

        var keeper = new SuiteTrustKeeper(trust, () => (new Uri("https://console:7800"), console), clock);
        await keeper.RunOnceAsync(default);
        Assert.Equal([TrustPaths.Bundle], console.Calls);
        Assert.NotNull(trust.Bundle());

        clock.Now = Now.AddDays(61);
        await keeper.RunOnceAsync(default);
        using var renewed = await trust.CredentialAsync();
        Assert.Equal(Now.AddDays(61 + 90).UtcDateTime, renewed!.Certificate.NotAfter.ToUniversalTime());
        Assert.Equal(["srv-1"], SuiteCertificates.AddressesOf(renewed.Certificate));
        Assert.NotEqual(key.ExportSubjectPublicKeyInfo(), renewed.Certificate.GetECDsaPublicKey()!.ExportSubjectPublicKeyInfo());

        // once the console revoked it, the renewal is refused and the part keeps what it has
        console.Revoked.Add(new RevokedCertificate(renewed.Certificate.SerialNumber, renewed.Name.ToString(), Now.AddDays(200)));
        clock.Now = Now.AddDays(61 + 61);
        var refused = await Assert.ThrowsAsync<SuiteTrustException>(() => keeper.RunOnceAsync(default));
        Assert.True(refused.Refused);
        Assert.Contains("was revoked", refused.Message);
        Assert.Equal(refused.Message, keeper.Problem);
    }

    [Fact]
    public void A_call_with_a_stale_time_or_another_key_is_refused()
    {
        using var runner = Issue(SuiteName.Of("runner", "eu", "r1"));
        using var other = Issue(SuiteName.Of("runner", "eu", "r2"));
        var peers = new SuitePeers(_authority.Root, clock: ClockAt(Now));
        var call = TrustCallProof.Make(runner, TrustPaths.Bundle, Now, null);
        Assert.Equal(runner.Name, TrustCallCheck.Check(call, TrustPaths.Bundle, peers, Now, out _)!.Name);
        Assert.Null(TrustCallCheck.Check(call, TrustPaths.Renew, peers, Now, out var wrongPath));
        Assert.Contains("is not signed with the key", wrongPath);
        Assert.Null(TrustCallCheck.Check(call, TrustPaths.Bundle, peers, Now.AddMinutes(6), out var stale));
        Assert.Contains("more than 5 minutes", stale);
        var forged = call with { Certificate = Convert.ToBase64String(other.Certificate.RawData) };
        Assert.Null(TrustCallCheck.Check(forged, TrustPaths.Bundle, peers, Now, out var forgedProblem));
        Assert.Contains("is not signed with the key of dbdatakit:runner:eu:r2", forgedProblem);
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

    // the console's two trust routes, as the console answers them: the call checked, a renewal issued for the same name and addresses
    private sealed class FakeConsole(SuiteAuthority authority, TimeProvider clock) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        public List<RevokedCertificate> Revoked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add(path);
            var call = (await request.Content!.ReadFromJsonAsync<TrustCall>(cancellationToken))!;
            var now = clock.GetUtcNow();
            var caller = TrustCallCheck.Check(call, path, new SuitePeers(authority.Root, () => Revoked, clock), now, out var problem);
            if (caller is null) return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { error = problem }) };
            var bundle = TrustBundle.Sign(authority, now, TrustPolicy.Empty, Revoked);
            if (path == TrustPaths.Bundle) return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TrustAnswer(null, null, bundle)) };
            using var issued = authority.Issue(caller.Request!, caller.Name, SuiteCertificates.AddressesOf(caller.Certificate), now);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new TrustAnswer(Convert.ToBase64String(issued.RawData), Convert.ToBase64String(authority.Root.RawData), bundle)),
            };
        }
    }

    [Fact]
    public void The_root_fingerprint_is_the_shared_one()
    {
        Assert.Equal(CertificateFingerprint.Of(_authority.Root), _authority.Fingerprint);
    }
}
