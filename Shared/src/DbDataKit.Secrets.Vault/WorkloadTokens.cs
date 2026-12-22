using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Secrets.Vault;

/// <summary>Where a member gets the token the suite issues for it, to sign in to a vault that trusts the suite's issuer (workload identity federation).</summary>
public interface IWorkloadIdentity
{
    /// <summary>A short-lived token for this member, for the audience given.</summary>
    Task<string> TokenAsync(string audience, CancellationToken ct);
}

/// <summary>The fixed names of workload identity federation with Microsoft Entra ID.</summary>
public static class WorkloadTokens
{
    /// <summary>The audience Entra expects in a token it takes as a federated credential.</summary>
    public const string EntraAudience = "api://AzureADTokenExchange";

    /// <summary>The client assertion type of a JWT (RFC 7523).</summary>
    public const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    /// <summary>How long a token the issuer signs is good for: long enough for one exchange, short enough that a copied token is soon useless.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>The subject of a group's token: <c>dbdatakit:&lt;kind&gt;:&lt;group&gt;</c>, the value an administrator writes into the federated credential of the group's own Entra identity.</summary>
    public static string Subject(string kind, string group) => $"dbdatakit:{kind}:{group}";
}

/// <summary>
/// The suite's issuer of workload tokens: it signs a member's token with an RSA key (Entra takes RS256 only), and writes the two documents a
/// vault's identity service reads to check them: the OpenID discovery document and the key set. The documents are published at the issuer's
/// address, which the identity service must reach (Entra reaches it from the internet), so the issuer is an address of its own, such as a static
/// web site, and the console's own address stays private.
/// Design: docs/vaults.md#the-members-issuer
/// </summary>
public sealed class WorkloadTokenIssuer : IDisposable
{
    private readonly RSA _key;
    private readonly TimeProvider _time;

    /// <param name="issuer">The issuer's https address, written into every token as <c>iss</c>.</param>
    /// <param name="key">The signing key, kept in the issuing member's own store.</param>
    /// <param name="time">The clock the token times are read from.</param>
    public WorkloadTokenIssuer(Uri issuer, RSA key, TimeProvider? time = null)
    {
        if (issuer.Scheme != Uri.UriSchemeHttps || issuer.Query.Length > 1 || issuer.Fragment.Length > 1)
            throw new ArgumentException($"The issuer of workload tokens is an https address with no query or fragment, not '{issuer}'.", nameof(issuer));
        Issuer = issuer.ToString().TrimEnd('/');
        _key = key;
        _time = time ?? TimeProvider.System;
        KeyId = Base64Url.EncodeToString(SHA256.HashData(key.ExportRSAPublicKey()))[..16];
    }

    public string Issuer { get; }

    public string KeyId { get; }

    /// <summary>Makes a new signing key (3072 bits) as PKCS#8 bytes, for the issuing member's store.</summary>
    public static byte[] NewKey()
    {
        using var rsa = RSA.Create(3072);
        return rsa.ExportPkcs8PrivateKey();
    }

    /// <summary>Signs a token for <paramref name="subject"/> and <paramref name="audience"/>, good for <see cref="WorkloadTokens.Lifetime"/>.</summary>
    public string Issue(string subject, string audience)
    {
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        var header = new JsonObject { ["alg"] = "RS256", ["typ"] = "JWT", ["kid"] = KeyId };
        var claims = new JsonObject
        {
            ["iss"] = Issuer, ["sub"] = subject, ["aud"] = audience, ["iat"] = now, ["nbf"] = now,
            ["exp"] = now + (long)WorkloadTokens.Lifetime.TotalSeconds, ["jti"] = Guid.NewGuid().ToString("N"),
        };
        var input = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims));
        return input + "." + Base64Url.EncodeToString(_key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    /// <summary>The OpenID discovery document, published at <c>&lt;issuer&gt;/.well-known/openid-configuration</c>.</summary>
    public string Discovery() => new JsonObject
    {
        ["issuer"] = Issuer,
        ["jwks_uri"] = Issuer + "/openid/v1/jwks",
        ["response_types_supported"] = new JsonArray("id_token"),
        ["subject_types_supported"] = new JsonArray("public"),
        ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    /// <summary>The key set, published at <c>&lt;issuer&gt;/openid/v1/jwks</c>: the public half of the signing key.</summary>
    public string Jwks()
    {
        var p = _key.ExportParameters(includePrivateParameters: false);
        return new JsonObject
        {
            ["keys"] = new JsonArray(new JsonObject
            {
                ["kty"] = "RSA", ["use"] = "sig", ["alg"] = "RS256", ["kid"] = KeyId,
                ["n"] = Base64Url.EncodeToString(p.Modulus), ["e"] = Base64Url.EncodeToString(p.Exponent),
            }),
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Writes the two documents under <paramref name="folder"/> at the paths they are published at, for the administrator to upload.</summary>
    public void WriteDocuments(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, ".well-known"));
        Directory.CreateDirectory(Path.Combine(folder, "openid", "v1"));
        File.WriteAllText(Path.Combine(folder, ".well-known", "openid-configuration"), Discovery());
        File.WriteAllText(Path.Combine(folder, "openid", "v1", "jwks"), Jwks());
    }

    /// <summary>The issuer as this member's own <see cref="IWorkloadIdentity"/>: a token for <paramref name="subject"/>.</summary>
    public IWorkloadIdentity For(string subject) => new Own(this, subject);

    public void Dispose() => _key.Dispose();

    private sealed class Own(WorkloadTokenIssuer issuer, string subject) : IWorkloadIdentity
    {
        public Task<string> TokenAsync(string audience, CancellationToken ct) => Task.FromResult(issuer.Issue(subject, audience));
    }
}
