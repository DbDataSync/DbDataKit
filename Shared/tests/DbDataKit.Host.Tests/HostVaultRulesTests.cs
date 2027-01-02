using DbDataKit.Trust;

namespace DbDataKit.Host.Tests;

/// <summary>The OpenBao rules a zone's reconciler writes from the zone's part of the signed policy (<see cref="HostVaultRules"/>).</summary>
public sealed class HostVaultRulesTests : IDisposable
{
    private readonly LocalSuiteIssuer suite = new();

    public void Dispose() => suite.Dispose();

    private PublishedPolicy Part(string text, string zone = "work", IReadOnlyList<RevokedCertificate>? revoked = null)
    {
        var key = $"{SuiteKinds.Reconciler}/{zone}";
        var part = PolicyParts.For(key, TrustPolicy.Read(text, TrustPolicy.FileName), revoked ?? [], [], []);
        var now = DateTimeOffset.UtcNow;
        return PublishedPolicy.Verify(PublishedPolicy.Sign(suite.Authority, 1, now, part.Policy, part.Revoked, [], part.Certificates, part.Proxies, key), suite.Authority.Root, "the test", now);
    }

    private const string Zones = """
        schema: trust-policy/1
        zones:
          - name: work
            groups: [runner/eu, gateway/main]
            secrets: [connections/erp/*, db/orders]
            vault: {nodes: [{machine: work-1.example.com}]}
          - name: dmz
            groups: [gateway/dmz]
            secrets: [connections/web/*]
            vault:
              nodes:
                - machine: dmz-1.example.com
        rules:
          - caller: runner/eu
            read_secrets: [connections/erp/*]
          - caller: runner/eu
            read_secrets: [db/orders]
          - caller: gateway/main
            read_secrets: [db/orders]
          - caller: gateway/dmz
            read_secrets: [connections/web/*]
        """;

    [Fact]
    public void Each_reading_group_of_the_zone_gets_a_policy_that_reads_its_paths_and_a_role_that_takes_its_certificates_made_with_the_listed_issuing_key()
    {
        var rules = HostVaultRules.From(Part(Zones), DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "work", "secret", out var skipped);
        Assert.Empty(skipped);
        Assert.Equal(["dbdatakit-read-gateway-main", "dbdatakit-read-runner-eu"], rules.Policies.Keys);
        Assert.Equal(rules.Policies.Keys, rules.Roles.Keys);
        var runner = rules.Policies["dbdatakit-read-runner-eu"];
        Assert.Contains("path \"secret/data/connections/erp/*\" {\n  capabilities = [\"read\"]\n}", runner);
        Assert.Contains("path \"secret/data/db/orders\" {", runner);
        Assert.DoesNotContain("connections/web", runner);
        Assert.DoesNotContain("connections/erp", rules.Policies["dbdatakit-read-gateway-main"]);
        var role = rules.Roles["dbdatakit-read-runner-eu"];
        Assert.Equal("spiffe://suite.test/runner/eu/*", (string?)role["allowed_uri_sans"]);
        // the role takes certificates made with the issuing key the key list names, not every one the root signed
        var issuing = suite.Authority.Issuing.ExportCertificatePem() + "\n";
        Assert.Equal(issuing, (string?)role["certificate"]);
        // the cluster's own roles are written with the same issuing key, the reconciler's last
        Assert.Equal([TrustZoneVault.NodesRole, TrustZoneVault.ReconcilerRole], rules.ClusterRoles.Keys.Order(StringComparer.Ordinal));
        Assert.All(rules.ClusterRoles.Values, r => Assert.Equal(issuing, (string?)r["certificate"]));
        Assert.Equal("spiffe://suite.test/reconciler/work/*", (string?)rules.ClusterRoles[TrustZoneVault.ReconcilerRole]["allowed_uri_sans"]);
        Assert.Equal("dbdatakit-read-runner-eu", (string?)role["token_policies"]);
        Assert.True((bool?)role["token_no_default_policy"]);
        Assert.Equal(HostVaultSetUp.SignInTtl, (string?)role["token_max_ttl"]);

        // another zone's rules are another reconciler's
        var dmz = HostVaultRules.From(Part(Zones, "dmz"), DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "dmz", "secret", out _);
        Assert.Equal(["dbdatakit-read-gateway-dmz"], dmz.Policies.Keys);
        Assert.Throws<ArgumentException>(() => HostVaultRules.From(Part(Zones, "dmz"), DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "work", "secret", out _));
    }

    [Fact]
    public void A_rule_for_every_group_of_a_kind_takes_every_group_s_certificates_and_a_path_that_could_change_the_policy_s_text_is_left_out()
    {
        var part = Part("schema: trust-policy/1\nrules:\n  - caller: gateway\n    read_secrets: [db/*, 'a\"b', x/../y, '*']\n", TrustPolicy.DefaultZone);
        var rules = HostVaultRules.From(part, DbDataKit.Trust.LocalSuiteIssuer.TestDomain, TrustPolicy.DefaultZone, "secret", out var skipped);
        Assert.Equal("spiffe://suite.test/gateway/*", (string?)rules.Roles["dbdatakit-read-gateway"]["allowed_uri_sans"]);
        Assert.Contains("path \"secret/data/db/*\"", rules.Policies["dbdatakit-read-gateway"]);
        Assert.Contains("path \"secret/data/*\"", rules.Policies["dbdatakit-read-gateway"]);
        Assert.Equal(["a\"b (for gateway)", "x/../y (for gateway)"], skipped);
        Assert.DoesNotContain("\"b", rules.Policies["dbdatakit-read-gateway"]);
    }

    [Fact]
    public void A_read_rule_of_a_caller_that_is_not_a_server_gets_no_role()
    {
        // the policy reader refuses such a rule, so the policy is built by hand, as a part signed before that check would carry it
        var policy = new TrustPolicy([
            new TrustRule(new PeerSelector(SuiteKinds.Console, null), ReadSecrets: ["*"]),
            new TrustRule(new PeerSelector(SuiteKinds.Host, null), ReadSecrets: ["db/*"]),
            new TrustRule(new PeerSelector(SuiteKinds.Runner, "eu"), ReadSecrets: ["db/orders"]),
        ]);
        var key = $"{SuiteKinds.Reconciler}/{TrustPolicy.DefaultZone}";
        var part = PolicyParts.For(key, policy, [], [], []);
        var now = DateTimeOffset.UtcNow;
        var signed = PublishedPolicy.Verify(PublishedPolicy.Sign(suite.Authority, 1, now, part.Policy, part.Revoked, [], part.Certificates, part.Proxies, key), suite.Authority.Root, "the test", now);
        var rules = HostVaultRules.From(signed, DbDataKit.Trust.LocalSuiteIssuer.TestDomain, TrustPolicy.DefaultZone, "secret", out var skipped);
        Assert.Equal(["dbdatakit-read-runner-eu"], rules.Policies.Keys);
        Assert.Equal(["dbdatakit-read-runner-eu"], rules.Roles.Keys);
        Assert.Equal(2, skipped.Count);
        Assert.Contains(skipped, s => s.StartsWith("the rule of console: a console reads no secrets", StringComparison.Ordinal));
        Assert.Contains(skipped, s => s.StartsWith("the rule of host: a host reads no secrets", StringComparison.Ordinal));
    }

    [Fact]
    public void The_revoked_serials_of_the_zone_s_part_become_the_sign_in_s_revocation_list()
    {
        var until = DateTimeOffset.UtcNow.AddDays(10);
        var revoked = new List<RevokedCertificate>
        {
            new("0a1b2c", "spiffe://suite.test/runner/eu/runner-1", until),
            new("FF00", "spiffe://suite.test/reconciler/work/srv-2", until),
            new("not-hex", "spiffe://suite.test/runner/eu/runner-2", until),
            // another zone's reconciler is not in this zone's part
            new("ABCD", "spiffe://suite.test/reconciler/dmz/dmz-1", until),
        };
        var rules = HostVaultRules.From(Part(Zones, revoked: revoked), DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "work", "secret", out var skipped);
        Assert.Equal(["0A1B2C", "FF00"], rules.Revoked);
        Assert.Equal(["the revoked serial not-hex (of spiffe://suite.test/runner/eu/runner-2)"], skipped);

        var pem = rules.RevocationList(7, DateTimeOffset.UtcNow);
        Assert.StartsWith("-----BEGIN X509 CRL-----", pem);
        var list = System.Security.Cryptography.X509Certificates.CertificateRevocationListBuilder.LoadPem(pem, out var number);
        Assert.Equal(7, (int)number);
        Assert.True(list.RemoveEntry(Convert.FromHexString("0A1B2C")));
        Assert.True(list.RemoveEntry(Convert.FromHexString("FF00")));
        Assert.False(list.RemoveEntry(Convert.FromHexString("ABCD")));

        // a part that revokes nothing writes an empty list, which takes back a revocation that ended
        var none = HostVaultRules.From(Part(Zones), DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "work", "secret", out _);
        Assert.Empty(none.Revoked);
        Assert.False(System.Security.Cryptography.X509Certificates.CertificateRevocationListBuilder.LoadPem(none.RevocationList(8, DateTimeOffset.UtcNow), out _)
            .RemoveEntry(Convert.FromHexString("0A1B2C")));
    }
}
