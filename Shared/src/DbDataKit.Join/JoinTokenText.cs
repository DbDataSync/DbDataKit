using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.Web.Trust;

/// <summary>
/// A join token's text and the key made from it: 128 random bits written as 26 lower-case base32 characters. The token never leaves the machine it is
/// given to: a join carries a signature made with the Ed25519 key derived from it (<see cref="KeyFor"/>), and the console checks it with the public half
/// it kept (<see cref="VerifierFor"/>). The console's join tokens (<c>JoinTokens</c>) and a machine's join of the host service use the same text.
/// Design: docs/install.md#joining-the-console
/// </summary>
public static class JoinTokenText
{
    public const int TokenBytes = 16;

    /// <summary>The longest a join token lives.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(24);
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";
    private static readonly byte[] KeyContext = Encoding.ASCII.GetBytes("dbdata-join-v1-key");

    /// <summary>A new token's text, from <see cref="TokenBytes"/> random bytes.</summary>
    public static string New() => Encode(RandomNumberGenerator.GetBytes(TokenBytes));

    /// <summary>The token as written, or null when <paramref name="text"/> is not one; case, spaces and dashes are ignored.</summary>
    public static string? Normalize(string? text)
    {
        if (text is null) return null;
        var normal = new string(text.Where(c => c != '-' && !char.IsWhiteSpace(c)).Select(char.ToLowerInvariant).ToArray());
        return normal.Length == 26 && normal.All(Alphabet.Contains) && Decode(normal) is not null ? normal : null;
    }

    /// <summary>The key a join is signed with, made from the token; null when the text is not a token.</summary>
    public static ConsoleSigningKey? KeyFor(string? token)
    {
        if (Normalize(token) is not { } normal || Decode(normal) is not { } raw) return null;
        var seed = HKDF.DeriveKey(HashAlgorithmName.SHA256, raw, ConsoleSigningKey.SeedLength, salt: [], info: KeyContext);
        return ConsoleSigningKey.FromSeed(seed);
    }

    /// <summary>What the console keeps of a token: the base64url public half of <see cref="KeyFor"/>.</summary>
    public static string? VerifierFor(string? token) => KeyFor(token) is { } key ? Base64Url.Encode(key.PublicKey) : null;

    private static string Encode(byte[] bytes)
    {
        var text = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }

    private static byte[]? Decode(string text)
    {
        var bytes = new List<byte>(TokenBytes);
        int buffer = 0, bits = 0;
        foreach (var c in text)
        {
            buffer = (buffer << 5) | Alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
            buffer &= (1 << bits) - 1;
        }
        // 26 characters carry 130 bits: the last two must be zero, so each token has exactly one spelling
        return bytes.Count == TokenBytes && buffer == 0 ? [.. bytes] : null;
    }
}

/// <summary>The addresses a join names: the console's, and the one the console calls a server back at.</summary>
public static class JoinAddresses
{
    /// <summary>Null when <paramref name="address"/> is an https address with a host and no user, path, query or fragment; otherwise why not.</summary>
    public static string? Problem(string? address) =>
        address is null || address.Length > 300 || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ? "the address is missing or not an absolute address"
        : uri.Scheme != Uri.UriSchemeHttps ? "the address must start with https://"
        : uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 ? "the address is a scheme, a host and a port only"
        : null;
}

/// <summary>Connections to a server that present one certificate, which the other side pins by its SHA-256.</summary>
public static class PinnedConnections
{
    /// <summary>A socket handler that accepts only a certificate whose fingerprint is one of <paramref name="fingerprints"/> (any, when null) and tells <paramref name="observe"/> the fingerprint it saw.</summary>
    public static System.Net.Http.SocketsHttpHandler Socket(IReadOnlyCollection<string>? fingerprints, Action<string>? observe) => new()
    {
        SslOptions = new System.Net.Security.SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            {
                if (certificate is null) return false;
                var actual = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate);
                observe?.Invoke(actual);
                return fingerprints is null || fingerprints.Contains(actual, StringComparer.Ordinal);
            },
        },
    };
}
