using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace DbDataKit.Trust.Tests;

// Peers are named in SPIFFE's form, spiffe://<trust domain>/<kind>/[<group>/]<instance>, and OpenBao's roles take them by glob.
public sealed class SuiteNameTests : IDisposable
{
    private const string Domain = LocalSuiteIssuer.TestDomain;
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private readonly SuiteRoot _root = SuiteRoot.Create("console-test", Now.AddDays(-1), Domain);
    private readonly SuiteAuthority _authority;

    public SuiteNameTests() => _authority = _root.MakeAuthority(Now);

    public void Dispose()
    {
        _authority.Dispose();
        _root.Dispose();
    }

    // one name of every kind: a group for the kinds that have one
    public static TheoryData<string> Kinds() => [.. SuiteKinds.All];

    private static SuiteName Sample(string kind, string domain = Domain) =>
        SuiteName.Of(domain, kind, SuiteKinds.Grouped(kind) ? "eu" : null, "node-1.example.com");

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_name_reads_back_whole_with_a_group_segment_only_for_a_grouped_kind(string kind)
    {
        var name = Sample(kind);
        var expected = SuiteKinds.Grouped(kind) ? $"spiffe://{Domain}/{kind}/eu/node-1.example.com" : $"spiffe://{Domain}/{kind}/node-1.example.com";
        Assert.Equal(expected, name.ToString());
        Assert.Equal(name, SuiteName.Parse(expected));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_name_with_one_segment_more_or_fewer_than_its_kind_has_is_refused_naming_the_count(string kind)
    {
        var grouped = SuiteKinds.Grouped(kind);
        var more = grouped ? $"spiffe://{Domain}/{kind}/eu/x/node-1" : $"spiffe://{Domain}/{kind}/eu/node-1";
        var fewer = grouped ? $"spiffe://{Domain}/{kind}/node-1" : $"spiffe://{Domain}/{kind}";
        Assert.Null(SuiteName.Read(more, out var problem));
        Assert.Contains($"a {kind}'s name has {(grouped ? 3 : 2)}", problem);
        Assert.Null(SuiteName.Parse(fewer));
    }

    [Theory]
    [InlineData("spiffe://suite.test/runner//r1")]
    [InlineData("spiffe://suite.test/runner/./r1")]
    [InlineData("spiffe://suite.test/runner/../r1")]
    [InlineData("spiffe://suite.test/runner/eu/")]
    [InlineData("spiffe://suite.test/runner/eu/.")]
    [InlineData("spiffe://suite.test/runner/eu/..")]
    [InlineData("spiffe://suite.test/workspace/..")]
    [InlineData("spiffe://suite.test/runner/e%2Fu/r1")]
    [InlineData("spiffe://suite.test/runner/e*/r1")]
    [InlineData("spiffe:///runner/eu/r1")]
    [InlineData("spiffe://Suite.Test/runner/eu/r1")]
    [InlineData("spiffe://suite.test/printer/eu/r1")]
    [InlineData("SPIFFE://suite.test/runner/eu/r1")]
    public void An_empty_dot_or_dot_dot_segment_a_character_outside_a_name_or_a_domain_in_capitals_is_refused(string text) =>
        Assert.Null(SuiteName.Parse(text));

    [Fact]
    public void A_name_of_an_earlier_release_is_refused_naming_it()
    {
        Assert.Null(SuiteName.Read("dbdatakit:runner:eu:runner-1", out var problem));
        Assert.Contains("'dbdatakit:runner:eu:runner-1' is a suite name of an earlier release", problem);
        using var old = SelfSigned("dbdatakit:runner:eu:runner-1");
        Assert.Null(SuiteCertificates.ReadName(old, out var why));
        Assert.Contains("dbdatakit:runner:eu:runner-1", why);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_uri_in_an_issued_certificate_is_the_names_text_byte_for_byte(string kind)
    {
        var name = Sample(kind);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = _authority.Issue(SuiteCredential.Request(key), name, ["node-1.example.com"], kind == SuiteKinds.Gateway ? ["admin"] : [], Now);
        var uris = UrisOf(certificate);
        Assert.Equal(name.ToString(), uris[0]);
        Assert.Equal(System.Text.Encoding.ASCII.GetBytes(name.ToString()), System.Text.Encoding.ASCII.GetBytes(uris[0]));
        Assert.Equal(name, SuiteCertificates.NameOf(certificate));
        // the root carries its trust domain with no trailing slash
        Assert.Equal([$"spiffe://{Domain}"], UrisOf(_authority.Root));
    }

    [Fact]
    public void A_certificate_with_two_names_or_a_uri_of_another_scheme_is_refused()
    {
        var name = Sample(SuiteKinds.Runner).ToString();
        using (var two = SelfSigned(name, Sample(SuiteKinds.Gateway).ToString()))
        {
            Assert.Null(SuiteCertificates.ReadName(two, out var problem));
            Assert.Contains("exactly one name", problem);
        }
        using (var other = SelfSigned(name, "https://evil.example/x"))
            Assert.Null(SuiteCertificates.ReadName(other, out _));
        using (var ceilings = SelfSigned(name, "dbdatakit-ceiling:admin", "dbdatakit-ceiling:viewer"))
            Assert.Null(SuiteCertificates.ReadName(ceilings, out _));
        using (var withCeiling = SelfSigned(name, "dbdatakit-ceiling:admin"))
        {
            Assert.Equal(name, SuiteCertificates.ReadName(withCeiling, out _)?.ToString());
            Assert.Equal(["admin"], SuiteCertificates.CeilingOf(withCeiling));
        }
    }

    [Fact]
    public void The_authority_refuses_a_name_of_another_trust_domain_and_a_peer_compares_the_domain_exactly()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<SuiteIssueException>(() => _authority.Issue(SuiteCredential.Request(key), Sample(SuiteKinds.Runner, "other.test"), [], [], Now));
        Assert.Throws<SuiteIssueException>(() => _authority.Issue(SuiteCredential.Request(key), Sample(SuiteKinds.Runner, "suite.test.evil"), [], [], Now));
        using var issued = _authority.Issue(SuiteCredential.Request(key), Sample(SuiteKinds.Runner), [], [], Now);
        Assert.True(new SuitePeers(_authority.Root, () => [_authority.Issuing], clock: new FixedClock(Now)).Check(issued).Ok);

        // a second suite's root, even one a vault once trusted, issues names its peers and OpenBao's roles do not take
        using var otherRoot = SuiteRoot.Create("console-other", Now.AddDays(-1), "other.test");
        using var other = otherRoot.MakeAuthority(Now);
        using var stranger = other.Issue(SuiteCredential.Request(key), Sample(SuiteKinds.Runner, "other.test"), [], [], Now);
        Assert.False(new SuitePeers(_authority.Root, () => [_authority.Issuing], clock: new FixedClock(Now)).Check(stranger).Ok);
        Assert.False(OpenBaoGlob(TrustZoneVault.AnyInstance(Domain, SuiteKinds.Runner, "eu"), Sample(SuiteKinds.Runner, "other.test").ToString()));
        Assert.False(OpenBaoGlob(TrustZoneVault.AnyInstance(Domain, SuiteKinds.Runner, "eu"), Sample(SuiteKinds.Runner, "suite.test.evil").ToString()));
    }

    [Fact]
    public void A_role_pattern_takes_the_names_of_its_own_kind_and_group_only_because_each_kind_has_a_fixed_number_of_segments()
    {
        var names = new List<string>();
        foreach (var kind in SuiteKinds.All)
            foreach (var group in SuiteKinds.Grouped(kind) ? new string?[] { "eu", "eu2", "e" } : [null])
                names.Add(SuiteName.Of(Domain, kind, group, "node-1").ToString());
        foreach (var kind in SuiteKinds.All)
            foreach (var group in SuiteKinds.Grouped(kind) ? new string?[] { "eu", null } : [null])
            {
                var pattern = TrustZoneVault.AnyInstance(Domain, kind, group);
                foreach (var name in names)
                {
                    var parsed = SuiteName.Parse(name)!;
                    var own = parsed.Kind == kind && (group is null || parsed.Group == group);
                    Assert.True(own == OpenBaoGlob(pattern, name), $"{pattern} {(own ? "does not take" : "takes")} {name}");
                }
            }

        // OpenBao's * also matches '/', so the pattern of a kind with no group would take a name with one segment more; no such name is issued
        var workspaces = TrustZoneVault.AnyInstance(Domain, SuiteKinds.Workspace, null);
        var longer = $"spiffe://{Domain}/workspace/eu/node-1";
        Assert.True(OpenBaoGlob(workspaces, longer));
        Assert.Null(SuiteName.Parse(longer));
        Assert.Throws<ArgumentException>(() => SuiteName.Of(Domain, SuiteKinds.Workspace, "eu", "node-1"));
        var runners = TrustZoneVault.AnyInstance(Domain, SuiteKinds.Runner, "eu");
        Assert.True(OpenBaoGlob(runners, $"spiffe://{Domain}/runner/eu/x/node-1"));
        Assert.Null(SuiteName.Parse($"spiffe://{Domain}/runner/eu/x/node-1"));
    }

    // OpenBao's allowed_uri_sans match: a glob where * matches any run of characters, '/' included
    private static bool OpenBaoGlob(string pattern, string value) =>
        Regex.IsMatch(value, "^" + string.Join(".*", pattern.Split('*').Select(Regex.Escape)) + "$");

    private static List<string> UrisOf(X509Certificate2 certificate)
    {
        var list = new List<string>();
        var extension = certificate.Extensions["2.5.29.17"]!;
        var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
        var uri = new Asn1Tag(TagClass.ContextSpecific, 6);
        while (reader.HasData)
            if (reader.PeekTag().HasSameClassAndValue(uri)) list.Add(reader.ReadCharacterString(UniversalTagNumber.IA5String, uri));
            else reader.ReadEncodedValue();
        return list;
    }

    // a certificate with the URIs given, written as given
    private static X509Certificate2 SelfSigned(params string[] uris)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=test", key, HashAlgorithmName.SHA256);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
            foreach (var uri in uris) writer.WriteCharacterString(UniversalTagNumber.IA5String, uri, new Asn1Tag(TagClass.ContextSpecific, 6));
        request.CertificateExtensions.Add(new X509Extension("2.5.29.17", writer.Encode(), false));
        return request.CreateSelfSigned(Now.AddDays(-1), Now.AddDays(1));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
