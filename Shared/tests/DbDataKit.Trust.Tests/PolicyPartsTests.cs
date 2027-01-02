namespace DbDataKit.Trust.Tests;

public sealed class PolicyPartsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private readonly SuiteRoot _root = SuiteRoot.Create("console-test", Now.AddDays(-1), LocalSuiteIssuer.TestDomain);
    private readonly SuiteAuthority _authority;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ddk-parts-" + Guid.NewGuid().ToString("N")[..8]);

    public PolicyPartsTests() => _authority = _root.MakeAuthority(Now.AddDays(-1));

    public void Dispose()
    {
        _authority.Dispose();
        _root.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    // two zones: work (runner/eu, gateway/main, proxy/windows) and dmz (gateway/dmz), with a ceiling of its own for gateway/dmz
    private const string Policy = """
        schema: trust-policy/1
        stale_days: 7
        groups:
          gateway/dmz:
            stale_days: 2
        zones:
          - name: work
            groups: [runner/eu, gateway/main, proxy/windows]
            secrets: [connections/erp/*]
            vault: {nodes: [{machine: work-1.example.com}]}
          - name: dmz
            groups: [gateway/dmz]
            secrets: [connections/web/*]
            vault:
              nodes:
                - machine: dmz-1.example.com
        rules:
          - caller: runner/eu
            call: gateway/main
          - caller: runner/eu
            read_source: erp
            proxy: proxy/windows
          - caller: runner/eu
            read_secrets: [connections/erp/*]
          - caller: gateway/dmz
            read_secrets: [connections/web/*]
        """;

    // a fingerprint of the right shape for a listed certificate the tests never present
    private static string Print(string serial) => string.Concat(Enumerable.Repeat(serial, 32));

    private static readonly IssuedCertificate[] Issued =
    [
        new("01", SuiteKinds.Console, null, Print("01")), new("02", SuiteKinds.Runner, "eu", Print("02")), new("03", SuiteKinds.Gateway, "main", Print("03")), new("04", SuiteKinds.Proxy, "windows", Print("04")),
        new("05", SuiteKinds.Gateway, "dmz", Print("05")), new("06", SuiteKinds.Host, null, Print("06")), new("07", SuiteKinds.Vault, "work", Print("07")), new("08", SuiteKinds.Vault, "dmz", Print("08")),
    ];

    private static readonly RevokedCertificate[] Revoked =
        [new("11", "spiffe://suite.test/gateway/dmz/gw-old", Now.AddDays(10)), new("12", "spiffe://suite.test/runner/eu/r-old", Now.AddDays(10))];

    private static readonly JoinedProxy[] Proxies = [new("windows", "p-1", "windows", new Uri("https://proxy-1.example.com:7810"))];

    [Fact]
    public void A_peer_of_a_zone_is_sent_no_rule_certificate_or_secret_name_of_another_zone()
    {
        var policy = TrustPolicy.Read(Policy, "trust-policy.yaml");
        var runner = PolicyParts.For("runner/eu", policy, Revoked, Issued, Proxies);
        Assert.Equal(["work"], runner.Policy.Zones.Select(z => z.Name));
        Assert.Equal(3, runner.Policy.Rules.Count);
        Assert.DoesNotContain(runner.Policy.Rules, r => r.Caller.Group == "dmz");
        Assert.DoesNotContain("connections/web/*", runner.Policy.Zones.SelectMany(z => z.Secrets));
        Assert.Equal(["01", "02", "03", "04", "06", "07"], runner.Certificates.Select(c => c.Serial));
        Assert.Equal(["12"], runner.Revoked.Select(r => r.Serial));
        Assert.Equal(Proxies, runner.Proxies);
        Assert.Equal(7, runner.Policy.StaleDays);
        Assert.Empty(runner.Policy.GroupStaleDays);

        var dmz = PolicyParts.For("gateway/dmz", policy, Revoked, Issued, Proxies);
        Assert.Equal(["dmz"], dmz.Policy.Zones.Select(z => z.Name));
        Assert.Equal(["connections/web/*"], dmz.Policy.Rules.Single().ReadSecrets);
        Assert.Equal(["01", "05", "06", "08"], dmz.Certificates.Select(c => c.Serial));
        Assert.Equal(["11"], dmz.Revoked.Select(r => r.Serial));
        Assert.Empty(dmz.Proxies);
        // the group's own ceiling
        Assert.Equal(2, dmz.Policy.StaleDays);

        // the hosts' part: each zone's name and vault, which tell a host the nodes it runs, and no group, secret or rule
        var hosts = PolicyParts.For(PolicyParts.Hosts, policy, Revoked, Issued, Proxies);
        Assert.Equal(["work", "dmz"], hosts.Policy.Zones.Select(z => z.Name));
        Assert.All(hosts.Policy.Zones, z => Assert.True(z.Groups.Count == 0 && z.Secrets.Count == 0));
        Assert.Equal("dmz-1.example.com", hosts.Policy.VaultNodeOn("dmz-1.example.com")!.Value.Node.Machine);
        Assert.Empty(hosts.Policy.Rules);
        Assert.Equal(["01", "06", "07", "08"], hosts.Certificates.Select(c => c.Serial));

        // signed, the part says whom it is for and reads back as it was cut
        var signed = PublishedPolicy.Verify(PublishedPolicy.Sign(_authority, 5, Now, dmz.Policy, dmz.Revoked, [], dmz.Certificates, dmz.Proxies, "gateway/dmz"), _authority.Root, "the test", Now);
        Assert.Equal("gateway/dmz", signed.For);
        Assert.Equal(Now + TimeSpan.FromDays(2), signed.ExpiresAt);
        Assert.Equal(["dmz"], signed.Policy.Zones.Select(z => z.Name));
        var whole = PublishedPolicy.Verify(PublishedPolicy.Sign(_authority, 5, Now, policy, Revoked, [], Issued, Proxies), _authority.Root, "the test", Now);
        Assert.Null(whole.For);
        Assert.Equal(2, whole.Policy.StaleDaysOf(new PeerSelector(SuiteKinds.Gateway, "dmz")));
        Assert.Equal(7, whole.Policy.StaleDaysOf(new PeerSelector(SuiteKinds.Runner, "eu")));

        // a policy without zones holds one zone with everything: a group's part keeps it all, with the group's own ceiling
        var flat = TrustPolicy.Read("schema: trust-policy/1\ngroups:\n  runner/eu:\n    stale_days: 3\nrules:\n  - caller: runner\n    call: gateway\n", "trust-policy.yaml");
        var flatPart = PolicyParts.For("runner/eu", flat, Revoked, Issued, Proxies);
        Assert.Equal(Issued, flatPart.Certificates);
        Assert.Equal(3, flatPart.Policy.StaleDays);
    }

    [Fact]
    public void A_zone_s_reconciler_is_sent_its_zone_the_rules_that_read_its_secrets_and_the_certificates_of_its_nodes_and_no_other_zone()
    {
        var read = TrustPolicy.Read(Policy, "trust-policy.yaml");
        // a rule of a group of the zone that also names a secret of another zone keeps only the zone's own
        var policy = read with { Rules = [.. read.Rules, new TrustRule(new PeerSelector(SuiteKinds.Gateway, "main"), ReadSecrets: ["connections/erp/login", "connections/web/x"])] };
        Assert.Equal("reconciler/work", PolicyParts.KeyOf(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, "work", "m1.example.com")));
        var issued = Issued.Append(new IssuedCertificate("09", SuiteKinds.Reconciler, "work", Print("09"))).Append(new IssuedCertificate("10", SuiteKinds.Reconciler, "dmz", Print("10"))).ToArray();
        var work = PolicyParts.For("reconciler/work", policy, Revoked, issued, Proxies);
        Assert.Equal(["work"], work.Policy.Zones.Select(z => z.Name));
        Assert.Equal(["runner/eu", "gateway/main", "proxy/windows"], work.Policy.Zones.Single().Groups.Select(g => g.ToString()));
        Assert.Equal([["connections/erp/*"], ["connections/erp/login"]], work.Policy.Rules.Select(r => r.ReadSecrets!.ToArray()));
        Assert.All(work.Policy.Rules, r => Assert.NotNull(r.ReadSecrets));
        Assert.Equal(["01", "06", "07", "09"], work.Certificates.Select(c => c.Serial));
        // the revoked certificates of the groups that read the zone's secrets, for the vault's own revocation list; none of another zone
        Assert.Equal(["12"], work.Revoked.Select(r => r.Serial));
        Assert.Empty(work.Proxies);

        var dmz = PolicyParts.For("reconciler/dmz", policy, Revoked, issued, Proxies);
        Assert.Equal([["connections/web/*"]], dmz.Policy.Rules.Select(r => r.ReadSecrets!.ToArray()));
        Assert.Equal(["01", "06", "08", "10"], dmz.Certificates.Select(c => c.Serial));
        Assert.Equal(["11"], dmz.Revoked.Select(r => r.Serial));

        // a policy that names no zones has one, main, which holds every secret every rule reads
        var flat = TrustPolicy.Read("schema: trust-policy/1\nrules:\n  - caller: gateway\n    read_secrets: [db/*]\n  - caller: runner\n    call: gateway\n", "trust-policy.yaml");
        var main = PolicyParts.For($"reconciler/{TrustPolicy.DefaultZone}", flat, Revoked, issued, Proxies);
        Assert.Empty(main.Policy.Zones);
        Assert.Equal(["gateway"], main.Policy.Rules.Select(r => r.Caller.ToString()));
        // a rule on every group of a kind brings every group's revoked certificates; a group that reads nothing brings none
        Assert.Equal(["11"], main.Revoked.Select(r => r.Serial));
        // a zone the policy does not name gets no rule
        Assert.Empty(PolicyParts.For("reconciler/gone", policy, Revoked, issued, Proxies).Policy.Rules);
    }

    [Fact]
    public void A_proxy_is_sent_the_rules_that_read_through_any_proxy_only_for_callers_of_its_zones()
    {
        // a published policy carries rules as the console holds them; a rule that reads a source through any proxy reaches only a proxy its caller
        // shares a zone with
        var read = TrustPolicy.Read(Policy, "trust-policy.yaml");
        var policy = read with
        {
            Rules = [.. read.Rules, new TrustRule(new PeerSelector(SuiteKinds.Runner, "eu"), ReadSource: "erp-any"),
                new TrustRule(new PeerSelector(SuiteKinds.Gateway, "dmz"), ReadSource: "web-any")],
        };
        var proxy = PolicyParts.For("proxy/windows", policy, Revoked, Issued, Proxies);
        Assert.Equal(["erp", "erp-any"], proxy.Policy.Rules.Select(r => r.ReadSource));
        Assert.DoesNotContain(proxy.Certificates, c => c.Group == "dmz");
        Assert.DoesNotContain(proxy.Revoked, r => r.Serial == "11");
    }

    [Fact]
    public void A_call_rule_that_crosses_zones_brings_the_named_groups_certificates()
    {
        // call rules are not held to zones: a rule that lets every Runner call gateway/dmz gives gateway/dmz's part the certificates of every Runner group
        var policy = TrustPolicy.Read(Policy + "\n  - caller: runner\n    call: gateway/dmz\n", "trust-policy.yaml");
        var dmz = PolicyParts.For("gateway/dmz", policy, Revoked, Issued, Proxies);
        Assert.Contains(dmz.Policy.Rules, r => r.Call == new PeerSelector(SuiteKinds.Gateway, "dmz"));
        Assert.Contains(dmz.Certificates, c => c.Serial == "02");
        Assert.DoesNotContain(dmz.Policy.Zones, z => z.Name == "work");
    }

    [Fact]
    public async Task A_peer_takes_the_whole_policy_or_its_own_part_and_refuses_another_group_s()
    {
        var folder = new SuiteTrustFolder(_folder, new FileSuiteKeys(Path.Combine(_folder, "key.pem")));
        var key = SuiteCredential.NewKey();
        using var certificate = _authority.Issue(SuiteCredential.Request(key), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Gateway, "main", "gw-1"), ["gw-1.example.com"], Now);
        await folder.KeepAsync(key, certificate, _authority.Issuing, _authority.Root);
        var policy = TrustPolicy.Read(Policy, "trust-policy.yaml");
        string Part(string part, long number) =>
            PolicyParts.For(part, policy, Revoked, Issued, Proxies) is var p ? PublishedPolicy.Sign(_authority, number, Now, p.Policy, p.Revoked, [], p.Certificates, p.Proxies, part) : "";

        Assert.Contains("is the part for gateway/dmz; this peer is gateway/main", Assert.Throws<PublishedPolicyException>(() => folder.KeepPolicy(Part("gateway/dmz", 3), "pushed by the console")).Message);
        Assert.Equal("gateway/main", folder.KeepPolicy(Part("gateway/main", 3), "pushed by the console").For);
        Assert.Null(folder.KeepPolicy(PublishedPolicy.Sign(_authority, 4, Now, policy, Revoked, [], Issued, Proxies), "pushed by the console").For);
    }

    [Theory]
    [InlineData("groups:\n  runner:\n    stale_days: 2\n", "names no group")]
    [InlineData("groups:\n  runner/eu:\n    stale_days: 31\n", "from 1 to 30")]
    [InlineData("groups:\n  runner/eu:\n    keep: 2\n", "not a setting of a group")]
    [InlineData("groups: [runner/eu]\n", "maps each group")]
    public void A_group_s_ceiling_out_of_its_bounds_is_refused_naming_its_line(string groups, string words)
    {
        var refused = Assert.Throws<TrustPolicyException>(() => TrustPolicy.Read("schema: trust-policy/1\n" + groups, "trust-policy.yaml"));
        Assert.Contains(words, refused.Message);
        Assert.Contains("line ", refused.Message);
    }

    [Fact]
    public void A_signed_policy_s_staleness_ceiling_past_the_longest_one_is_read_as_the_default()
    {
        PublishedPolicy Signed(int days) => PublishedPolicy.Verify(
            PublishedPolicy.Sign(_authority, 5, Now, TrustPolicy.Empty with { StaleDays = days }, [], [], [], []), _authority.Root, "the test", Now);
        Assert.Equal(TrustPolicy.MaxStaleDays, Signed(TrustPolicy.MaxStaleDays).Policy.StaleDays);
        Assert.Equal(TrustPolicy.DefaultStaleDays, Signed(TrustPolicy.MaxStaleDays + 1).Policy.StaleDays);
    }

    [Fact]
    public void The_policy_example_of_the_trust_page_is_one_the_console_accepts()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "docs", "suite-trust.md"))) folder = folder.Parent;
        var page = File.ReadAllText(Path.Combine(folder!.FullName, "docs", "suite-trust.md")).Replace("\r\n", "\n");
        var example = page.Split("```").Single(block => block.Contains("\nschema: trust-policy/1\n", StringComparison.Ordinal) && block.Contains("read_secrets:", StringComparison.Ordinal));
        var policy = TrustPolicy.Read(example[(example.IndexOf('\n') + 1)..], TrustPolicy.FileName);
        Assert.Contains(policy.Rules, r => r.ReadSecrets is not null);
    }
}
