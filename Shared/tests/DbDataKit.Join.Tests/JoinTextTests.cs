using System.Text;
using DbDataKit.Web.Trust;

namespace DbDataKit.Join.Tests;

public sealed class JoinTokenTextTests
{
    [Fact]
    public void A_token_is_26_characters_of_128_random_bits_read_back_whatever_its_case_spaces_and_dashes()
    {
        var token = JoinTokenText.New();

        Assert.Equal(26, token.Length);
        Assert.Equal(token, JoinTokenText.Normalize(token.ToUpperInvariant()));
        Assert.Equal(token, JoinTokenText.Normalize(string.Join('-', token.Chunk(5).Select(c => new string(c)))));
        Assert.Equal(token, JoinTokenText.Normalize(" " + string.Join(' ', token.Chunk(4).Select(c => new string(c))) + "\n"));
        Assert.NotEqual(token, JoinTokenText.New());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaa1")]   // 1 is not in the alphabet
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaab")]   // the last two bits must be zero
    public void Text_that_is_not_a_token_has_no_key_and_no_verifier(string? text)
    {
        Assert.Null(JoinTokenText.Normalize(text));
        Assert.Null(JoinTokenText.KeyFor(text));
        Assert.Null(JoinTokenText.VerifierFor(text));
    }

    [Fact]
    public void The_key_made_from_a_token_is_the_same_each_time_and_its_public_half_checks_what_it_signs()
    {
        var token = JoinTokenText.New();
        var key = JoinTokenText.KeyFor(token)!;
        var message = Encoding.UTF8.GetBytes("a join");

        Assert.Equal(key.PublicKey, JoinTokenText.KeyFor(token.ToUpperInvariant())!.PublicKey);
        Assert.True(ConsoleSigningKey.Verify(key.PublicKey, message, key.Sign(message)));
        Assert.False(ConsoleSigningKey.Verify(JoinTokenText.KeyFor(JoinTokenText.New())!.PublicKey, message, key.Sign(message)));
        Assert.DoesNotContain(token, JoinTokenText.VerifierFor(token)!, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class SigningKeyTests
{
    [Fact]
    public void A_key_from_one_seed_signs_what_its_public_half_checks_and_nothing_else()
    {
        var key = ConsoleSigningKey.FromSeed(new byte[ConsoleSigningKey.SeedLength]);
        var signature = key.Sign("one"u8);

        Assert.True(ConsoleSigningKey.Verify(key.PublicKey, "one"u8, signature));
        Assert.False(ConsoleSigningKey.Verify(key.PublicKey, "two"u8, signature));
        Assert.False(ConsoleSigningKey.Verify(ConsoleSigningKey.Generate().PublicKey, "one"u8, signature));
        Assert.Equal(key.PublicKey, ConsoleSigningKey.FromSeed(new byte[ConsoleSigningKey.SeedLength]).PublicKey);
        Assert.Equal(16, key.Fingerprint.Length);
    }
}

public sealed class ThumbprintAndAddressTests
{
    [Theory]
    [InlineData("sha256:" + "AB12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12", "ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12")]
    [InlineData("ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12", null)]
    [InlineData("sha256:ab12", null)]
    [InlineData("sha1:ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12", null)]
    [InlineData(null, null)]
    public void A_thumbprint_is_sha256_and_64_hex_digits(string? text, string? expected) => Assert.Equal(expected, Thumbprints.Parse(text));

    [Fact]
    public void A_thumbprint_is_written_back_with_its_prefix_in_lower_case() =>
        Assert.Equal("sha256:" + new string('a', 64), Thumbprints.Format(new string('A', 64)));

    [Theory]
    [InlineData("https://console.example.com:7800", null)]
    [InlineData("https://console.example.com:7800/", null)]
    [InlineData("http://console.example.com:7800", "must start with https://")]
    [InlineData("https://console.example.com:7800/join", "a scheme, a host and a port only")]
    [InlineData("https://ada@console.example.com:7800", "a scheme, a host and a port only")]
    [InlineData("console.example.com", "missing or not an absolute address")]
    [InlineData(null, "missing or not an absolute address")]
    public void A_join_names_an_https_address_with_a_host_and_a_port_only(string? address, string? says)
    {
        var problem = JoinAddresses.Problem(address);
        if (says is null) Assert.Null(problem);
        else Assert.Contains(says, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_machine_s_proofs_cover_the_console_they_were_made_for()
    {
        var request = new HostJoinRequest("k", null, "runner-1", "p", [new HostJoinService("runner", "eu"), new HostJoinService("gateway", null)]);
        var token = new HostTokenRequest("p", "runner", "eu", null, "2026-12-19T10:00:00.0000000+00:00", null);

        Assert.NotEqual(HostJoinProof.Join("aa", request), HostJoinProof.Join("bb", request));
        Assert.NotEqual(HostJoinProof.Join("aa", request), HostJoinProof.Join("aa", request with { Services = [new HostJoinService("runner", "eu")] }));
        Assert.NotEqual(HostJoinProof.Token("aa", token), HostJoinProof.Token("bb", token));
        Assert.NotEqual(HostJoinProof.Token("aa", token), HostJoinProof.Token("aa", token with { Service = "workspace" }));
    }
}

public sealed class JoinRequestFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("join-request").FullName;
    private const string Thumbprint = "sha256:ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12";

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string PathOf() => Path.Combine(_dir, JoinRequestFile.FileName);

    [Fact]
    public void A_request_is_written_for_its_owner_only_and_read_back()
    {
        var token = JoinTokenText.New();
        var request = JoinRequestFile.From("https://console:7800", Thumbprint, token.ToUpperInvariant(), "https://runner:7841");

        request.Write(PathOf());

        Assert.Equal(request, JoinRequestFile.Read(PathOf()));
        Assert.Contains("schema: join-request/2", File.ReadAllText(PathOf()), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PathOf()));
        JoinRequestFile.Delete(PathOf());
        Assert.Null(JoinRequestFile.Read(PathOf()));
    }

    [Theory]
    [InlineData("schema: join-request/1\nconsole: https://console:7800\nconsole_thumbprint: " + Thumbprint + "\ntoken: x\n", "is join-request/1; this program reads join-request/2")]
    [InlineData("console: https://console:7800\n", "has no 'schema'")]
    [InlineData("schema: join-request/2\nconsole: https://console:7802\nsuite_root: " + Thumbprint + "\ntoken: x\ngroup: sales\n", "has the key 'group'")]
    [InlineData("schema: join-request/2\nconsole: https://console:7802\nsuite_root: " + Thumbprint + "\n", "has no 'token'")]
    [InlineData("schema: join-request/2\nconsole: http://console:7802\nsuite_root: " + Thumbprint + "\ntoken: x\n", "must start with https://")]
    public void A_file_that_cannot_be_used_is_refused_naming_it(string text, string says)
    {
        File.WriteAllText(PathOf(), text);

        var refused = Assert.Throws<JoinRequestFileException>(() => JoinRequestFile.Read(PathOf()));

        Assert.Contains(PathOf(), refused.Message, StringComparison.Ordinal);
        Assert.Contains(says, refused.Message, StringComparison.Ordinal);
    }
}
