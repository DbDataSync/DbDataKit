using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust;

/// <summary>A management key that is not used; the message says why.</summary>
public sealed class ManagementKeyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The key the console signs its tokens to the servers with, as the signer vouches for it (<c>management-key/1</c>): the console's id, the 32-byte
/// Ed25519 public key, and the hour it may be used in, signed with the suite's policy key. The console makes the key in memory and asks the signer to
/// sign it every 40 minutes; it never stores it. Each token carries the signed key in its header, and a server takes the token only when the key is
/// signed by the policy key its key list names, names the token's issuer, and is still in its hour. A copy of the console's volume therefore holds no key a server
/// takes, and a signer that cannot be reached stops the console's calls when the last key's hour ends.
/// Design: docs/suite-trust.md#the-consoles-management-key
/// </summary>
/// <param name="Console">The console's id, which its suite certificate names and its tokens' issuer is.</param>
/// <param name="PublicKey">The 32-byte Ed25519 public key the console's tokens are checked with.</param>
/// <param name="Issued">When the signer signed it.</param>
/// <param name="NotAfter">When it stops being taken.</param>
public sealed record ManagementKey(string Console, byte[] PublicKey, DateTimeOffset Issued, DateTimeOffset NotAfter)
{
    public const string Schema = "management-key/1";

    /// <summary>How long a management key is taken after the signer signed it.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>When the console asks the signer for its next key: two thirds through the hour, so a signer that is away for a while costs nothing.</summary>
    public static readonly TimeSpan RenewAfter = TimeSpan.FromMinutes(40);

    /// <summary>The longest text a server reads.</summary>
    public const int MaxText = 4096;

    private const int KeyLength = 32;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record Body(string? Schema, string? Console, string? Key, DateTimeOffset Issued, DateTimeOffset NotAfter);

    private sealed record Signed(string? Key, string? Signature, string? Signer);

    /// <summary>
    /// <paramref name="publicKey"/> of the console <paramref name="console"/> signed with <paramref name="authority"/>'s policy key for an hour from
    /// <paramref name="now"/>: one base64url word, which a token's header carries.
    /// </summary>
    public static string Sign(SuiteAuthority authority, string console, ReadOnlySpan<byte> publicKey, DateTimeOffset now)
    {
        if (publicKey.Length != KeyLength) throw new ArgumentException($"A management key is a {KeyLength}-byte Ed25519 public key.", nameof(publicKey));
        ArgumentException.ThrowIfNullOrEmpty(console);
        var body = JsonSerializer.SerializeToUtf8Bytes(new Body(Schema, console, Base64Url.EncodeToString(publicKey), now, now + Lifetime), Json);
        var signed = JsonSerializer.SerializeToUtf8Bytes(new Signed(Convert.ToBase64String(body), Convert.ToBase64String(authority.SignPolicy(body)),
            Convert.ToBase64String(authority.Policy.RawData)), Json);
        return Base64Url.EncodeToString(signed);
    }

    /// <summary>
    /// The management key in <paramref name="text"/>, checked against the suite's <paramref name="root"/> and the key list the server holds
    /// (<paramref name="keys"/>) at <paramref name="now"/>; throws <see cref="ManagementKeyException"/> when it is not one the listed policy key signed,
    /// the server holds no key list, or its hour is over or not begun.
    /// </summary>
    public static ManagementKey Verify(string? text, X509Certificate2 root, SuiteKeyList? keys, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(text)) throw new ManagementKeyException("the token carries no management key signed by the suite's signer");
        if (text.Length > MaxText) throw new ManagementKeyException("the management key is longer than any the signer signs");
        Signed? signed;
        byte[] body, signature;
        X509Certificate2 signer;
        try
        {
            signed = JsonSerializer.Deserialize<Signed>(Base64Url.DecodeFromChars(text), Json);
            body = Convert.FromBase64String(signed?.Key ?? throw new ManagementKeyException("the management key has no 'key'"));
            signature = Convert.FromBase64String(signed.Signature ?? throw new ManagementKeyException("the management key has no 'signature'"));
            signer = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(signed.Signer ?? throw new ManagementKeyException("the management key has no 'signer'")));
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException)
        {
            throw new ManagementKeyException("the management key is not base64url of a signed key: " + ex.Message, ex);
        }
        using (signer)
        {
            if (!PolicyKeySignature.Holds(body, signature, signer, root, now))
                throw new ManagementKeyException($"the management key is not signed by this suite's policy key (the suite's root is {CertificateFingerprint.Of(root)})");
            if (keys is null) throw new ManagementKeyException("this server holds no key list from the console's policy, so it takes no management key");
            if (!keys.ListsPolicy(signer))
                throw new ManagementKeyException($"the management key is signed by the policy key {CertificateFingerprint.Of(signer)[..16]}, which {keys.Describe()} does not name: the key was replaced");
        }
        Body? read;
        try { read = JsonSerializer.Deserialize<Body>(body, Json); }
        catch (JsonException ex) { throw new ManagementKeyException("the management key is signed, but is not a key: " + ex.Message, ex); }
        if (read?.Schema != Schema) throw new ManagementKeyException($"the management key is {read?.Schema ?? "of no schema"}; this program reads {Schema}");
        byte[]? key;
        try { key = read.Key is null ? null : Base64Url.DecodeFromChars(read.Key); }
        // recovery: a key that is not base64url is refused below, as one of the wrong length is
        catch (FormatException) { key = null; }
        if (key is not { Length: KeyLength } || string.IsNullOrEmpty(read.Console)) throw new ManagementKeyException("the management key names no console or no 32-byte key");
        if (read.NotAfter + SuiteClock.Tolerance < now) throw new ManagementKeyException($"the management key ended at {read.NotAfter:u}; the console asks the signer for a new one every 40 minutes");
        if (read.Issued - SuiteClock.Tolerance > now) throw new ManagementKeyException($"the management key begins at {read.Issued:u}, after this server's clock");
        return new ManagementKey(read.Console, key, read.Issued, read.NotAfter);
    }
}
