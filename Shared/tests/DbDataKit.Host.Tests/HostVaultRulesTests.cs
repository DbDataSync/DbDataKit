using DbDataKit.Trust;

namespace DbDataKit.Host.Tests;

/// <summary>The OpenBao rules a zone's reconciler writes from the zone's part of the signed policy (<see cref="HostVaultRules"/>).</summary>
public sealed class HostVaultRulesTests : IDisposable
{
    private readonly LocalSuiteIssuer suite = new();

    public void Dispose() => suite.Dispose();

    private PublishedPolicy Part(string text, string zone = "work")
    {
        var key = $"{SuiteKinds.Reconciler}/{zone}";
        var part = PolicyParts.For(key, TrustPolicy.Read(text, TrustPolicy.FileName), [], [], []);
        var now = DateTimeOffset.UtcNow;
        return PublishedPolicy.Verify(PublishedPolicy.Sign(suite.Authority, 1, now, part.Policy, part.Revoked, [], part.Certificates, part.Proxies, key), suite.Authority.Root, "the test", now);
    }

    private const string Zones = """
        schema: trust-policy/1
        zones:
          - name: work
            groups: [runner/eu, gateway/main]
            secrets: [connections/erp/*, db/orders]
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
    public void Each_reading_group_of_the_zone_gets_a_policy_that_reads_its_paths_and_a_role_that_takes_its_certificates_under_the_root()
    {
        var rules = HostVaultRules.From(Part(Zones), "work", suite.RootPem, "secret", out var skipped);
        Assert.Empty(skipped);
        Assert.Equal(["dbdatakit-read-gateway-main", "dbdatakit-read-runner-eu"], rules.Policies.Keys);
        Assert.Equal(rules.Policies.Keys, rules.Roles.Keys);
        var runner = rules.Policies["dbdatakit-read-runner-eu"];
        Assert.Contains("path \"secret/data/connections/erp/*\" {\n  capabilities = [\"read\"]\n}", runner);
        Assert.Contains("path \"secret/data/db/orders\" {", runner);
        Assert.DoesNotContain("connections/web", runner);
        Assert.DoesNotContain("connections/erp", rules.Policies["dbdatakit-read-gateway-main"]);
        var role = rules.Roles["dbdatakit-read-runner-eu"];
        Assert.Equal("dbdatakit:runner:eu:*", (string?)role["allowed_uri_sans"]);
        Assert.Equal(suite.RootPem, (string?)role["certificate"]);
        Assert.Equal("dbdatakit-read-runner-eu", (string?)role["token_policies"]);
        Assert.True((bool?)role["token_no_default_policy"]);
        Assert.Equal(HostVaultSetUp.SignInTtl, (string?)role["token_max_ttl"]);

        // another zone's rules are another reconciler's
        var dmz = HostVaultRules.From(Part(Zones, "dmz"), "dmz", suite.RootPem, "secret", out _);
        Assert.Equal(["dbdatakit-read-gateway-dmz"], dmz.Policies.Keys);
        Assert.Throws<ArgumentException>(() => HostVaultRules.From(Part(Zones, "dmz"), "work", suite.RootPem, "secret", out _));
    }

    [Fact]
    public void A_rule_for_every_group_of_a_kind_takes_every_group_s_certificates_and_a_path_that_could_change_the_policy_s_text_is_left_out()
    {
        var part = Part("schema: trust-policy/1\nrules:\n  - caller: gateway\n    read_secrets: [db/*, 'a\"b', x/../y, '*']\n", TrustPolicy.DefaultZone);
        var rules = HostVaultRules.From(part, TrustPolicy.DefaultZone, suite.RootPem, "secret", out var skipped);
        Assert.Equal("dbdatakit:gateway:*", (string?)rules.Roles["dbdatakit-read-gateway"]["allowed_uri_sans"]);
        Assert.Contains("path \"secret/data/db/*\"", rules.Policies["dbdatakit-read-gateway"]);
        Assert.Contains("path \"secret/data/*\"", rules.Policies["dbdatakit-read-gateway"]);
        Assert.Equal(["a\"b (for gateway)", "x/../y (for gateway)"], skipped);
        Assert.DoesNotContain("\"b", rules.Policies["dbdatakit-read-gateway"]);
    }
}
