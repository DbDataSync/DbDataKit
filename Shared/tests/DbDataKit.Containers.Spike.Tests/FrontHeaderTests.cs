using System.Security.Cryptography;
using DbDataKit.Containers.Spike;

namespace DbDataKit.Containers.Spike.Tests;

public class FrontHeaderTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static FrontClaims Claims(DateTimeOffset issued) =>
        new("192.0.2.10", 50123, "ana@example.com", "Kerberos", ["S-1-5-21-1-2-3-1104", "S-1-5-21-1-2-3-513"], issued.ToUnixTimeMilliseconds(), "front.example.com:18480");

    [Fact]
    public void A_header_the_front_signed_gives_back_its_claims()
    {
        var (claims, refusal) = FrontHeader.Verify(FrontHeader.Sign(Claims(Now), Key), Key, Now.AddSeconds(2), TimeSpan.FromSeconds(60));
        Assert.Null(refusal);
        Assert.Equal("192.0.2.10", claims!.Client);
        Assert.Equal("ana@example.com", claims.User);
        Assert.Equal(2, claims.Sids.Length);
    }

    [Fact]
    public void A_header_signed_with_another_key_is_refused()
    {
        var (claims, refusal) = FrontHeader.Verify(FrontHeader.Sign(Claims(Now), RandomNumberGenerator.GetBytes(32)), Key, Now, TimeSpan.FromSeconds(60));
        Assert.Null(claims);
        Assert.Equal("the signature does not match", refusal);
    }

    [Fact]
    public void A_header_whose_claims_were_changed_is_refused()
    {
        var parts = FrontHeader.Sign(Claims(Now), Key).Split('.');
        var other = FrontHeader.Sign(Claims(Now) with { User = "admin@example.com" }, Key).Split('.');
        var (claims, refusal) = FrontHeader.Verify($"{parts[0]}.{other[1]}.{parts[2]}", Key, Now, TimeSpan.FromSeconds(60));
        Assert.Null(claims);
        Assert.Equal("the signature does not match", refusal);
    }

    [Fact]
    public void An_old_header_is_refused_so_a_recorded_one_cannot_be_sent_again_later()
    {
        var (claims, refusal) = FrontHeader.Verify(FrontHeader.Sign(Claims(Now), Key), Key, Now.AddMinutes(5), TimeSpan.FromSeconds(60));
        Assert.Null(claims);
        Assert.Equal("the header is 300 seconds old", refusal);
    }

    [Theory]
    [InlineData(null, "no header")]
    [InlineData("", "no header")]
    [InlineData("v2.e30.AAAA", "not a v1 header")]
    [InlineData("v1.e30.AAAA", "the signature does not match")]
    [InlineData("v1.e30.!!!", "not base64url")]
    public void A_missing_or_malformed_header_is_refused_naming_why(string? value, string why)
    {
        var (claims, refusal) = FrontHeader.Verify(value, Key, Now, TimeSpan.FromSeconds(60));
        Assert.Null(claims);
        Assert.Equal(why, refusal);
    }
}
