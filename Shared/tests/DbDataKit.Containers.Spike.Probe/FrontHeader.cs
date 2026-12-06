using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// What the Windows front tells the container about a request: the client's address and port as HTTP.sys saw them, and after a Windows sign-in
/// the person (their user principal name, or <c>DOMAIN\name</c> when the account has none), their account SID and group SIDs.
/// </summary>
public sealed record FrontClaims(
    [property: JsonPropertyName("c")] string Client,
    [property: JsonPropertyName("p")] int ClientPort,
    [property: JsonPropertyName("u")] string? User,
    [property: JsonPropertyName("a")] string? AuthenticationType,
    [property: JsonPropertyName("s")] string[] Sids,
    [property: JsonPropertyName("t")] long IssuedUnixMs,
    [property: JsonPropertyName("h")] string Host);

/// <summary>
/// The front's signed header. The front removes any header of this name a client sent and adds its own: <c>v1.&lt;claims&gt;.&lt;mac&gt;</c>, the
/// claims as base64url JSON and the mac an HMAC-SHA256 over <c>v1.&lt;claims&gt;</c> with a key the front and the container share. The container
/// trusts the claims only when the mac matches and the header is recent, so a request that reaches the container's port without the front (from
/// another container, or from the host's loopback) is told apart from one the front forwarded.
/// </summary>
public static class FrontHeader
{
    public const string Name = "X-DbDataKit-Front";

    private const string Version = "v1";

    public static string Sign(FrontClaims claims, byte[] key)
    {
        var payload = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims));
        var mac = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(Version + "." + payload));
        return Version + "." + payload + "." + Base64Url.EncodeToString(mac);
    }

    /// <summary>The claims of a header that is signed with <paramref name="key"/> and at most <paramref name="maxAge"/> old, or why it is not.</summary>
    public static (FrontClaims? Claims, string? Refusal) Verify(string? value, byte[] key, DateTimeOffset now, TimeSpan maxAge)
    {
        if (string.IsNullOrEmpty(value)) return (null, "no header");
        var parts = value.Split('.');
        if (parts.Length != 3 || parts[0] != Version) return (null, "not a v1 header");
        byte[] mac;
        byte[] payload;
        try
        {
            mac = Base64Url.DecodeFromChars(parts[2]);
            payload = Base64Url.DecodeFromChars(parts[1]);
        }
        catch (FormatException)
        {
            return (null, "not base64url");
        }
        var expected = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(Version + "." + parts[1]));
        if (!CryptographicOperations.FixedTimeEquals(mac, expected)) return (null, "the signature does not match");
        FrontClaims? claims;
        try
        {
            claims = JsonSerializer.Deserialize<FrontClaims>(payload);
        }
        catch (JsonException e)
        {
            return (null, "the claims are not JSON: " + e.Message);
        }
        if (claims is null) return (null, "no claims");
        var age = now - DateTimeOffset.FromUnixTimeMilliseconds(claims.IssuedUnixMs);
        if (age > maxAge || age < -maxAge) return (null, $"the header is {age.TotalSeconds:0} seconds old");
        return (claims, null);
    }
}
