using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.Secrets.Store;

/// <summary>
/// What the host service's Windows front tells a service about one request it forwarded: the client's address and port as the front saw them, the
/// name the client asked for, and, after a Windows sign-in at the front, the person's account.
/// </summary>
/// <param name="Client">The client's IP address, as text.</param>
/// <param name="ClientPort">The client's port.</param>
/// <param name="Host">The host name and port the client asked for (its <c>Host</c> header at the front).</param>
/// <param name="Account">The person's Windows account after a sign-in at the front; null for a request that carried none.</param>
/// <param name="Issued">When the front made the header, in milliseconds since 1970 (UTC).</param>
public sealed record FrontClaims(
    [property: JsonPropertyName("client")] string Client,
    [property: JsonPropertyName("port")] int ClientPort,
    [property: JsonPropertyName("host")] string Host,
    [property: JsonPropertyName("account")] FrontAccount? Account,
    [property: JsonPropertyName("issued")] long Issued);

/// <summary>A person's Windows account as the front's Windows sign-in found it.</summary>
/// <param name="Sid">The account's SID.</param>
/// <param name="Name">The account's name, <c>DOMAIN\name</c>.</param>
/// <param name="Upn">Its user principal name, which the domain issued; null for an account that has none (a local account).</param>
/// <param name="Groups">Its groups: their SIDs, and the <c>DOMAIN\group</c> names Windows gave them.</param>
public sealed record FrontAccount(
    [property: JsonPropertyName("sid")] string Sid,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("upn")] string? Upn,
    [property: JsonPropertyName("groups")] IReadOnlyList<string> Groups);

/// <summary>
/// The header the host service's Windows front adds to each request it forwards to a service's container, signed with a key derived from that
/// service's key. The front removes any header of the name a client sent and adds its own: <c>v1.&lt;claims&gt;.&lt;mac&gt;</c>, the claims as
/// base64url JSON and the mac HMAC-SHA256 over <c>v1.&lt;claims&gt;</c>. A service believes the claims only when the mac checks with its own key and
/// the header is at most <see cref="MaxAge"/> old, so a request that reaches the container's port without the front (from another container, or a
/// program on the machine) is told apart from one the front forwarded.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
public static class HostFrontHeader
{
    /// <summary>The header's name.</summary>
    public const string Name = "X-DbDataKit-Front";

    /// <summary>
    /// The header a service answers a 401 with when it needs the person's Windows sign-in, which the front turns into its own Negotiate challenge
    /// and never passes on to the client.
    /// </summary>
    public const string ChallengeName = "X-DbDataKit-Front-Challenge";

    /// <summary>The value of <see cref="ChallengeName"/>: the person's Windows account.</summary>
    public const string ChallengeWindows = "windows";

    /// <summary>The oldest a header may be, and how far ahead of a service's clock it may be.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(2);

    /// <summary>The refusal of a header that is not signed with any of the keys it was checked with.</summary>
    public const string NotSigned = "the front's header is not signed with this service's key";

    private const string Version = "v1";

    private static readonly byte[] Info = Encoding.UTF8.GetBytes("dbdatakit front header");

    /// <summary>
    /// The key the front signs a service's header with: HKDF-SHA256 of the service's key (the one the host derives for it and gives its container),
    /// so the header's key is never the key that wraps the service's key ring.
    /// </summary>
    public static byte[] KeyFrom(byte[] serviceKey) => HKDF.DeriveKey(HashAlgorithmName.SHA256, serviceKey, 32, salt: [], info: Info);

    /// <summary>The header's value for <paramref name="claims"/>, signed with <paramref name="key"/>.</summary>
    public static string Sign(FrontClaims claims, byte[] key)
    {
        var payload = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims));
        var mac = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(Version + "." + payload));
        return Version + "." + payload + "." + Base64Url.EncodeToString(mac);
    }

    /// <summary>
    /// The claims of a header signed with one of <paramref name="keys"/> and made within <see cref="MaxAge"/> of <paramref name="now"/>, or null and
    /// why not in <paramref name="refusal"/>.
    /// </summary>
    public static FrontClaims? Verify(string? value, IReadOnlyList<byte[]> keys, DateTimeOffset now, out string? refusal)
    {
        refusal = null;
        if (string.IsNullOrEmpty(value))
        {
            refusal = "the request carries no header of the front";
            return null;
        }
        var parts = value.Split('.');
        if (parts.Length != 3 || parts[0] != Version)
        {
            refusal = $"the front's header is not of version {Version}";
            return null;
        }
        byte[] mac, payload;
        try
        {
            mac = Base64Url.DecodeFromChars(parts[2]);
            payload = Base64Url.DecodeFromChars(parts[1]);
        }
        catch (FormatException)
        {
            refusal = "the front's header is not base64url";
            return null;
        }
        var signed = Encoding.ASCII.GetBytes(Version + "." + parts[1]);
        if (!keys.Any(key => CryptographicOperations.FixedTimeEquals(mac, HMACSHA256.HashData(key, signed))))
        {
            refusal = NotSigned;
            return null;
        }
        FrontClaims? claims;
        try
        {
            claims = JsonSerializer.Deserialize<FrontClaims>(payload);
        }
        catch (JsonException e)
        {
            refusal = "the front's header does not hold its claims: " + e.Message;
            return null;
        }
        if (claims is null || string.IsNullOrEmpty(claims.Client))
        {
            refusal = "the front's header names no client";
            return null;
        }
        var age = now - DateTimeOffset.FromUnixTimeMilliseconds(claims.Issued);
        if (age > MaxAge || age < -MaxAge)
        {
            refusal = $"the front's header was made {age.TotalSeconds:0} seconds ago, and a service takes one made within {MaxAge.TotalSeconds:0} seconds";
            return null;
        }
        return claims;
    }
}

/// <summary>
/// A request the front forwarded, as a service found it once its header checked: what the front said about the client and, after a Windows sign-in
/// at the front, the person. A service's pipeline sets it as a feature of the request (<c>HttpContext.Features</c>); the identity home's Windows
/// sign-in reads it.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
public sealed record HostFrontRequest(FrontClaims Claims);
