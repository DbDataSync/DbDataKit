using System.Security.Cryptography;
using DbDataKit.Secrets.Store;
using Xunit;

namespace DbDataKit.Secrets.Store.Tests;

/// <summary>The Windows front's signed header: what a service believes of it, and what it does not.</summary>
public sealed class HostFrontHeaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly byte[] ServiceKey = RandomNumberGenerator.GetBytes(32);

    private static FrontClaims Claims(DateTimeOffset issued, FrontAccount? account = null) =>
        new("10.1.2.3", 51234, "suite.example.com:7820", account, issued.ToUnixTimeMilliseconds());

    [Fact]
    public void A_header_signed_with_the_services_key_gives_back_the_client_and_the_person()
    {
        var key = HostFrontHeader.KeyFrom(ServiceKey);
        var account = new FrontAccount("S-1-5-21-1-2-3-1001", @"CORP\ada", "ada@corp.example", ["S-1-5-21-1-2-3-513", @"CORP\Domain Users"]);
        var claims = HostFrontHeader.Verify(HostFrontHeader.Sign(Claims(Now, account), key), [key], Now.AddSeconds(3), out var refusal);
        Assert.Null(refusal);
        Assert.Equal(("10.1.2.3", 51234, "suite.example.com:7820"), (claims!.Client, claims.ClientPort, claims.Host));
        Assert.Equal(account.Sid, claims.Account!.Sid);
        Assert.Equal(account.Groups, claims.Account.Groups);
    }

    [Fact]
    public void The_headers_key_is_derived_from_the_services_key_and_is_not_it()
    {
        var key = HostFrontHeader.KeyFrom(ServiceKey);
        Assert.NotEqual(ServiceKey, key);
        Assert.Equal(key, HostFrontHeader.KeyFrom(ServiceKey));
        Assert.NotEqual(key, HostFrontHeader.KeyFrom(RandomNumberGenerator.GetBytes(32)));
    }

    [Fact]
    public void A_header_of_another_key_a_changed_one_an_old_one_or_none_is_refused_saying_why()
    {
        var key = HostFrontHeader.KeyFrom(ServiceKey);
        var other = HostFrontHeader.KeyFrom(RandomNumberGenerator.GetBytes(32));
        var signed = HostFrontHeader.Sign(Claims(Now), key);

        Assert.Null(HostFrontHeader.Verify(signed, [other], Now, out var refusal));
        Assert.Equal(HostFrontHeader.NotSigned, refusal);

        // the client's address changed after the front signed: the mac no longer checks
        var parts = signed.Split('.');
        var changed = parts[0] + "." + System.Buffers.Text.Base64Url.EncodeToString(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Claims(Now) with { Client = "10.9.9.9" })) + "." + parts[2];
        Assert.Null(HostFrontHeader.Verify(changed, [key], Now, out refusal));
        Assert.Equal(HostFrontHeader.NotSigned, refusal);

        Assert.Null(HostFrontHeader.Verify(signed, [key], Now + HostFrontHeader.MaxAge + TimeSpan.FromSeconds(1), out refusal));
        Assert.Contains("seconds ago", refusal);
        Assert.Null(HostFrontHeader.Verify(HostFrontHeader.Sign(Claims(Now.AddMinutes(10)), key), [key], Now, out refusal));
        Assert.Contains("seconds ago", refusal);

        Assert.Null(HostFrontHeader.Verify(null, [key], Now, out refusal));
        Assert.Null(HostFrontHeader.Verify("v2.a.b", [key], Now, out refusal));
        Assert.Contains("version v1", refusal);
    }

    [Fact]
    public void While_the_master_key_is_rotated_a_header_of_either_key_is_believed()
    {
        var old = HostFrontHeader.KeyFrom(ServiceKey);
        var rotated = HostFrontHeader.KeyFrom(RandomNumberGenerator.GetBytes(32));
        Assert.NotNull(HostFrontHeader.Verify(HostFrontHeader.Sign(Claims(Now), old), [rotated, old], Now, out _));
        Assert.NotNull(HostFrontHeader.Verify(HostFrontHeader.Sign(Claims(Now), rotated), [rotated, old], Now, out _));
    }
}
