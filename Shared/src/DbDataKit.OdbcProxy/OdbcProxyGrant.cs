using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DbDataKit.Web.Trust;

namespace DbDataKit.OdbcProxy;

/// <summary>
/// The credential a caller holds to read one source of one proxy: the console signs it for a group (a Runner group, a Gateway group) and a source, and
/// binds it to the fingerprint of the caller's own certificate, which the caller presents in the TLS handshake of every call. The console never holds
/// that certificate's private key, so it cannot use a credential it signed; the proxy refuses a credential presented over a connection whose client
/// certificate is another.
/// <para>
/// Form: <c>base64url(header).base64url(claims).base64url(signature)</c>, the header <c>{"alg":"EdDSA","typ":"dbdata-odbc-proxy-grant","kid":&lt;fingerprint&gt;}</c>,
/// the claims <c>iss</c> (the console), <c>aud</c> (the proxy's instance id), <c>grp</c> (the group), <c>src</c> (the source), <c>cnf</c> (the
/// fingerprint of the caller's certificate: SHA-256 of the certificate, lower-case hex), <c>jti</c>, <c>iat</c> and <c>exp</c> (seconds), and <c>v</c>
/// (<see cref="OdbcProxyProtocol.Version"/>).
/// </para>
/// Design: docs/odbc-proxy.md#the-callers-credential
/// </summary>
public static class OdbcProxyGrant
{
    public const string Type = "dbdata-odbc-proxy-grant";

    /// <summary>The longest a credential may live from issue to expiry, whatever its console wrote.</summary>
    public const int MaximumLifetimeDays = 366;

    /// <summary>A credential longer than this is refused unread.</summary>
    public const int MaximumLength = 4096;

    /// <summary>The clock difference between a console and a proxy that is forgiven.</summary>
    public const int SkewSeconds = ConsoleTokenValidator.SkewSeconds;

    /// <summary>The fingerprint a credential binds a certificate by.</summary>
    public static string Fingerprint(X509Certificate certificate) => PairingProof.CertificateFingerprint(certificate);

    internal static string Encode(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);

    internal static byte[]? Decode(string text)
    {
        if (text.Length == 0 || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return null;
        try { return Base64Url.DecodeFromChars(text); }
        catch (FormatException) { return null; }
    }
}

/// <summary>What a console asks a credential to say.</summary>
/// <param name="Proxy">The proxy's instance id: a credential is good at one proxy.</param>
/// <param name="Group">The group that reads (its instance id), recorded with every read.</param>
/// <param name="Source">The source the group may read.</param>
/// <param name="HolderFingerprint">The fingerprint of the group's certificate (<see cref="OdbcProxyGrant.Fingerprint"/>).</param>
public sealed record OdbcProxyGrantRequest(string Proxy, string Group, string Source, string HolderFingerprint);

/// <summary>Signs credentials with a console's key; the console keeps this, the proxy never sees the key.</summary>
public sealed class OdbcProxyGrantIssuer(string consoleId, ConsoleSigningKey key, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string Issue(OdbcProxyGrantRequest request, TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Proxy);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Group);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.HolderFingerprint);
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromDays(OdbcProxyGrant.MaximumLifetimeDays))
            throw new ArgumentOutOfRangeException(nameof(lifetime), $"A credential of the ODBC proxy lives up to {OdbcProxyGrant.MaximumLifetimeDays} days.");

        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        var claims = new Dictionary<string, object?>
        {
            ["iss"] = consoleId,
            ["aud"] = request.Proxy,
            ["grp"] = request.Group,
            ["src"] = request.Source,
            ["cnf"] = request.HolderFingerprint.ToLowerInvariant(),
            ["jti"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            ["iat"] = now,
            ["exp"] = now + (long)lifetime.TotalSeconds,
            ["v"] = OdbcProxyProtocol.Version,
        };
        var header = new Dictionary<string, object?> { ["alg"] = "EdDSA", ["typ"] = OdbcProxyGrant.Type, ["kid"] = key.Fingerprint };
        var signingInput = OdbcProxyGrant.Encode(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + OdbcProxyGrant.Encode(JsonSerializer.SerializeToUtf8Bytes(claims));
        return signingInput + "." + OdbcProxyGrant.Encode(key.Sign(Encoding.ASCII.GetBytes(signingInput)));
    }
}

/// <summary>Why a credential was refused; the detail is for the proxy's log, the caller is told only the rule.</summary>
public enum OdbcProxyGrantFailure
{
    None,
    Missing,
    Malformed,
    UnsupportedAlgorithm,
    WrongType,
    UnknownIssuer,
    NotAConsole,
    BadSignature,
    MissingClaim,
    WrongVersion,
    WrongProxy,
    WrongSource,
    WrongHolder,
    Expired,
    NotYetValid,
    LifetimeTooLong,
}

/// <summary>A credential that passed every check: which console signed it, for which group and source.</summary>
public sealed record OdbcProxyCaller(string ConsoleId, string Group, string Source, string GrantId, DateTimeOffset ExpiresAt);

public sealed record OdbcProxyGrantResult(OdbcProxyCaller? Caller, OdbcProxyGrantFailure Failure, string? Detail)
{
    public bool Ok => Caller is not null;

    public static OdbcProxyGrantResult Refused(OdbcProxyGrantFailure failure, string detail) => new(null, failure, detail);
}

/// <summary>
/// What the proxy does with a credential on every call: parse it, check the algorithm is EdDSA and the type a credential's, find the console that
/// signed it among the proxy's paired consoles, check the signature against that console's key, then the version, the proxy, the source asked for,
/// the certificate the caller presented and the times. A console's own token to the proxy (<c>dbdata-console</c>) is not a credential and reads nothing.
/// </summary>
public sealed class OdbcProxyGrantValidator(string instanceId, IPairedClients consoles, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string InstanceId => instanceId;

    /// <param name="grant">The credential the call carried.</param>
    /// <param name="source">The source the call reads.</param>
    /// <param name="presented">The certificate the caller presented in the TLS handshake, or null when it presented none.</param>
    public OdbcProxyGrantResult Validate(string? grant, string source, X509Certificate? presented)
    {
        if (string.IsNullOrEmpty(grant)) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.Missing, "no credential");
        if (presented is null) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.Missing, "no client certificate");
        if (grant.Length > OdbcProxyGrant.MaximumLength) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.Malformed, "credential too long");
        var parts = grant.Split('.');
        if (parts.Length != 3) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.Malformed, "not three parts");
        var (headerBytes, claimBytes, signature) = (OdbcProxyGrant.Decode(parts[0]), OdbcProxyGrant.Decode(parts[1]), OdbcProxyGrant.Decode(parts[2]));
        if (headerBytes is null || claimBytes is null || signature is null) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.Malformed, "a part is not base64url");

        JsonDocument header, claims;
        try
        {
            header = JsonDocument.Parse(headerBytes);
        }
        catch (JsonException)
        {
            // A malformed credential is refused; the refusal, logged by the server, is the record.
            return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.Malformed, "the header is not JSON");
        }
        using (header)
        {
            try
            {
                claims = JsonDocument.Parse(claimBytes);
            }
            catch (JsonException)
            {
                // A malformed credential is refused; the refusal, logged by the server, is the record.
                return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.Malformed, "the claims are not JSON");
            }
            using (claims)
                return Check(header.RootElement, claims.RootElement, parts, signature, source, presented);
        }
    }

    private OdbcProxyGrantResult Check(JsonElement header, JsonElement root, string[] parts, byte[] signature, string source, X509Certificate presented)
    {
        if (header.ValueKind != JsonValueKind.Object || root.ValueKind != JsonValueKind.Object)
            return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.Malformed, "a part is not an object");
        var alg = Str(header, "alg");
        if (alg != "EdDSA") return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.UnsupportedAlgorithm, $"algorithm '{alg}'");
        var type = Str(header, "typ");
        if (type != OdbcProxyGrant.Type) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.WrongType, $"a '{type}', not a credential of the ODBC proxy");

        var issuer = Str(root, "iss");
        if (issuer is null) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.MissingClaim, "iss");
        var console = consoles.Find(issuer);
        if (console is null) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.UnknownIssuer, $"console '{issuer}' is not paired");
        if (console.Kind != ClientKind.Console) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.NotAConsole, $"'{issuer}' is a paired {console.Kind}, not a console");
        if (!ConsoleSigningKey.Verify(console.PublicKey, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature))
            return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.BadSignature, $"signature does not match the key of console '{issuer}'");

        // from here on the credential is genuinely the console's; the rest is whether it is good for this call
        var (audience, group, grantedSource, holder, jti) = (Str(root, "aud"), Str(root, "grp"), Str(root, "src"), Str(root, "cnf"), Str(root, "jti"));
        if (audience is null) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.MissingClaim, "aud");
        if (group is null) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.MissingClaim, "grp");
        if (grantedSource is null) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.MissingClaim, "src");
        if (holder is null) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.MissingClaim, "cnf");
        if (jti is null || jti.Length is < 8 or > 64) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.MissingClaim, "jti");
        if (!Seconds(root, "iat", out var issuedAt)) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.MissingClaim, "iat");
        if (!Seconds(root, "exp", out var expires)) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.MissingClaim, "exp");
        if (!root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != OdbcProxyProtocol.Version)
            return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.WrongVersion, $"not a credential of version {OdbcProxyProtocol.Version}");

        if (!string.Equals(audience, instanceId, StringComparison.Ordinal)) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.WrongProxy, $"credential is for '{audience}'");
        if (!string.Equals(grantedSource, source, StringComparison.Ordinal)) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.WrongSource, $"credential is for the source '{grantedSource}', the call reads '{source}'");
        var fingerprint = OdbcProxyGrant.Fingerprint(presented);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(holder), Encoding.ASCII.GetBytes(fingerprint)))
            return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.WrongHolder, $"credential is bound to the certificate {holder}, the caller presented {fingerprint}");

        var now = _clock.GetUtcNow();
        if (expires.AddSeconds(OdbcProxyGrant.SkewSeconds) <= now) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.Expired, $"expired at {expires:O}");
        if (issuedAt.AddSeconds(-OdbcProxyGrant.SkewSeconds) > now) return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.NotYetValid, $"issued at {issuedAt:O}");
        if (expires <= issuedAt || expires - issuedAt > TimeSpan.FromDays(OdbcProxyGrant.MaximumLifetimeDays))
            return OdbcProxyGrantResult.Refused(OdbcProxyGrantFailure.LifetimeTooLong, "lifetime beyond the maximum");

        return new OdbcProxyGrantResult(new OdbcProxyCaller(issuer, group, grantedSource, jti, expires), OdbcProxyGrantFailure.None, null);
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private static bool Seconds(JsonElement element, string name, out DateTimeOffset value)
    {
        value = default;
        if (!element.TryGetProperty(name, out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetInt64(out var seconds)) return false;
        try
        {
            value = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;   // a number no time can be: the claim is as good as missing
        }
    }
}
