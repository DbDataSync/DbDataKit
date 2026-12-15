using System.Text;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.OdbcProxy.Tests;

/// <summary>The checks a credential goes through before a call reads anything.</summary>
public sealed class GrantTests
{
    private const string Proxy = "proxy-1", ConsoleId = "console-1";

    private readonly ConsoleSigningKey _key = ConsoleSigningKey.Generate();
    private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _holder = Certificates.Make("group");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));

    private OdbcProxyGrantValidator Validator(params PairedClient[] consoles) =>
        new(Proxy, new Consoles(consoles.Length > 0 ? consoles : [new PairedClient(ConsoleId, "console", _key.PublicKey, ServerRole.Admin)]), _clock);

    private string Grant(string source = "sales", TimeSpan? lifetime = null, ConsoleSigningKey? key = null, string proxy = Proxy) =>
        new OdbcProxyGrantIssuer(ConsoleId, key ?? _key, _clock).Issue(new OdbcProxyGrantRequest(proxy, "group-1", source, OdbcProxyGrant.Fingerprint(_holder)), lifetime ?? TimeSpan.FromDays(30));

    [Fact]
    public void A_credential_names_the_console_the_group_and_the_source()
    {
        var result = Validator().Validate(Grant(), "sales", _holder);

        Assert.True(result.Ok, result.Detail);
        Assert.Equal((ConsoleId, "group-1", "sales"), (result.Caller!.ConsoleId, result.Caller.Group, result.Caller.Source));
        Assert.Equal(_clock.GetUtcNow().AddDays(30), result.Caller.ExpiresAt);
    }

    [Fact]
    public void Each_wrong_part_is_refused_with_its_own_reason()
    {
        var validator = Validator();
        var other = Certificates.Make("other");
        Assert.Equal(OdbcProxyGrantFailure.Missing, validator.Validate(null, "sales", _holder).Failure);
        Assert.Equal(OdbcProxyGrantFailure.Missing, validator.Validate(Grant(), "sales", null).Failure);
        Assert.Equal(OdbcProxyGrantFailure.WrongSource, validator.Validate(Grant(), "hr", _holder).Failure);
        Assert.Equal(OdbcProxyGrantFailure.WrongHolder, validator.Validate(Grant(), "sales", other).Failure);
        Assert.Equal(OdbcProxyGrantFailure.WrongProxy, validator.Validate(Grant(proxy: "proxy-2"), "sales", _holder).Failure);
        Assert.Equal(OdbcProxyGrantFailure.BadSignature, validator.Validate(Grant(key: ConsoleSigningKey.Generate()), "sales", _holder).Failure);
        Assert.Equal(OdbcProxyGrantFailure.Malformed, validator.Validate("not.a-credential", "sales", _holder).Failure);
        Assert.Equal(OdbcProxyGrantFailure.UnknownIssuer, Validator(new PairedClient("console-2", "another", _key.PublicKey, ServerRole.Admin)).Validate(Grant(), "sales", _holder).Failure);
        Assert.Equal(OdbcProxyGrantFailure.NotAConsole,
            Validator(new PairedClient(ConsoleId, "a server", _key.PublicKey, ServerRole.Viewer, ClientKind.Server)).Validate(Grant(), "sales", _holder).Failure);
    }

    [Fact]
    public void A_changed_claim_breaks_the_signature()
    {
        var parts = Grant().Split('.');
        var claims = Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(parts[1])).Replace("\"sales\"", "\"hr\"", StringComparison.Ordinal);
        var forged = parts[0] + "." + System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims)) + "." + parts[2];

        Assert.Equal(OdbcProxyGrantFailure.BadSignature, Validator().Validate(forged, "hr", _holder).Failure);
    }

    [Fact]
    public void A_credential_is_good_from_its_issue_to_its_expiry()
    {
        var grant = Grant(lifetime: TimeSpan.FromDays(1));
        _clock.Advance(TimeSpan.FromHours(23));
        Assert.True(Validator().Validate(grant, "sales", _holder).Ok);
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(OdbcProxyGrantFailure.Expired, Validator().Validate(grant, "sales", _holder).Failure);
    }

    [Fact]
    public void A_console_cannot_sign_a_credential_that_lives_longer_than_the_maximum() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Grant(lifetime: TimeSpan.FromDays(OdbcProxyGrant.MaximumLifetimeDays + 1)));

    [Fact]
    public void A_consoles_token_is_not_a_credential()
    {
        var token = new ConsoleTokenIssuer(ConsoleId, _key, _clock).Issue(new ConsoleTokenRequest(Proxy, ConsoleId, "console", ServerRole.Admin, IsConsole: true));
        Assert.Equal(OdbcProxyGrantFailure.WrongType, Validator().Validate(token, "sales", _holder).Failure);
    }
}

public sealed class ParameterTests
{
    public static TheoryData<object?> Values => new TheoryData<object?>
    {
        null!, 42, 42L, 12.50m, 0.1d, true, "east", new DateOnly(2026, 12, 15), new DateTime(2026, 12, 15, 10, 30, 0, DateTimeKind.Utc), new byte[] { 1, 2, 3 },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void A_parameter_keeps_its_type_and_value_on_the_way(object? value)
    {
        var parameter = OdbcProxyParameter.From("p", value);
        var travelled = OdbcProxyProtocol.Deserialize<OdbcProxyParameter>(OdbcProxyProtocol.Serialize(parameter));
        Assert.Equal(value, travelled.ToValue());
        Assert.Contains(parameter.Type, OdbcProxyParameter.Types);
    }

    [Fact]
    public void A_value_of_another_type_or_text_that_is_not_its_type_is_refused()
    {
        Assert.Throws<ArgumentException>(() => OdbcProxyParameter.From("p", Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(() => new OdbcProxyParameter("p", OdbcProxyParameter.Int, "twelve").ToValue());
        Assert.Throws<InvalidDataException>(() => new OdbcProxyParameter("p", "money", "1").ToValue());
    }
}
