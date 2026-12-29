using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust;

/// <summary>A key list that is not used; the message names where it came from and what is wrong.</summary>
public sealed class SuiteKeyListException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The keys the suite uses now, signed by its root (<c>key-list/1</c>): a number, the issuing key's and the policy key's certificates by their SHA-256,
/// and the id of the publisher key. The root signs list 1 when the signer makes the suite's keys, and the next number each time a person replaces them
/// from the root's export (<c>replace-keys</c>). The console hands the list out with every policy; each peer keeps the highest number it has seen and
/// takes a policy, a management key, a version and a certificate only when the key that made it is on that list, so a key someone kept after it was
/// replaced signs nothing a peer takes. A list numbered below the one a peer holds is refused.
/// Design: docs/suite-trust.md#the-key-list
/// </summary>
/// <param name="Number">Its number: 1 at setup, one more at each replacement of the keys.</param>
/// <param name="Issued">When the root signed it.</param>
/// <param name="Authority">The SHA-256 of the suite's root, 64 lower-case hex digits.</param>
/// <param name="Issuing">The SHA-256 of the issuing key's certificate.</param>
/// <param name="Policy">The SHA-256 of the policy key's certificate.</param>
/// <param name="Publisher">The id of the publisher key, as a version's signature names it; null in a list that names none.</param>
/// <param name="Text">The signed text, as a peer keeps it and the policy carries it.</param>
public sealed record SuiteKeyList(long Number, DateTimeOffset Issued, string Authority, string Issuing, string Policy, string? Publisher, string Text)
{
    public const string Schema = "key-list/1";

    /// <summary>The name of the file a peer keeps the highest list it has seen in, in its folder <c>trust/</c>.</summary>
    public const string FileName = "key-list.json";

    /// <summary>The longest text a peer reads.</summary>
    public const int MaxText = 8192;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record Body(string? Schema, long Number, DateTimeOffset Issued, string? Authority, string? Issuing, string? Policy, string? Publisher);

    private sealed record Signed(string? KeyList, string? Signature);

    /// <summary>Whether <paramref name="issuing"/> is the issuing key this list names.</summary>
    public bool ListsIssuing(X509Certificate2 issuing) => string.Equals(CertificateFingerprint.Of(issuing), Issuing, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="policy"/> is the policy key this list names.</summary>
    public bool ListsPolicy(X509Certificate2 policy) => string.Equals(CertificateFingerprint.Of(policy), Policy, StringComparison.OrdinalIgnoreCase);

    /// <summary>The list in words, for a message: <c>key list 2 (issuing key 0a4d..., policy key e83f...)</c>.</summary>
    public string Describe() => $"key list {Number} (issuing key {Issuing[..16]}, policy key {Policy[..16]}{(Publisher is null ? "" : ", publisher key " + Publisher)})";

    /// <summary>
    /// The list numbered <paramref name="number"/> of <paramref name="issuing"/>, <paramref name="policy"/> and the publisher key <paramref name="publisher"/>,
    /// signed with the root's <paramref name="rootKey"/> at <paramref name="now"/>.
    /// </summary>
    internal static string Sign(ECDsa rootKey, X509Certificate2 root, long number, X509Certificate2 issuing, X509Certificate2 policy, string? publisher, DateTimeOffset now)
    {
        if (number < 1) throw new ArgumentOutOfRangeException(nameof(number), "A key list is numbered from 1.");
        var body = JsonSerializer.SerializeToUtf8Bytes(new Body(Schema, number, now, CertificateFingerprint.Of(root), CertificateFingerprint.Of(issuing),
            CertificateFingerprint.Of(policy), publisher), Json);
        return JsonSerializer.Serialize(new Signed(Convert.ToBase64String(body), Convert.ToBase64String(rootKey.SignData(body, HashAlgorithmName.SHA256))), Json);
    }

    /// <summary>
    /// The list in <paramref name="text"/>, checked against the suite's <paramref name="root"/>; throws <see cref="SuiteKeyListException"/> naming
    /// <paramref name="source"/> when the root did not sign it or it is not a list of this schema.
    /// </summary>
    public static SuiteKeyList Verify(string? text, X509Certificate2 root, string source)
    {
        if (string.IsNullOrEmpty(text)) throw new SuiteKeyListException($"The key list {source} is empty.");
        if (text.Length > MaxText) throw new SuiteKeyListException($"The key list {source} is longer than any the suite's root signs.");
        byte[] body, signature;
        try
        {
            var signed = JsonSerializer.Deserialize<Signed>(text, Json);
            body = Convert.FromBase64String(signed?.KeyList ?? throw new SuiteKeyListException($"The key list {source} has no 'key_list'."));
            signature = Convert.FromBase64String(signed.Signature ?? throw new SuiteKeyListException($"The key list {source} has no 'signature'."));
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new SuiteKeyListException($"The key list {source} is not a signed key list: {ex.Message}", ex);
        }
        using (var key = root.GetECDsaPublicKey())
            if (key is null || !key.VerifyData(body, signature, HashAlgorithmName.SHA256))
                throw new SuiteKeyListException($"The key list {source} is not signed by this suite's root ({CertificateFingerprint.Of(root)}), so it is not used.");
        Body? read;
        try { read = JsonSerializer.Deserialize<Body>(body, Json); }
        catch (JsonException ex) { throw new SuiteKeyListException($"The key list {source} is signed, but is not a key list: {ex.Message}", ex); }
        if (read?.Schema != Schema) throw new SuiteKeyListException($"The key list {source} is {read?.Schema ?? "of no schema"}; this program reads {Schema}.");
        if (read.Authority != CertificateFingerprint.Of(root)) throw new SuiteKeyListException($"The key list {source} names another suite's root ({read.Authority}).");
        if (read.Number < 1 || read.Issuing is not { Length: 64 } issuing || read.Policy is not { Length: 64 } policy)
            throw new SuiteKeyListException($"The key list {source} names no number, issuing key or policy key.");
        return new SuiteKeyList(read.Number, read.Issued, read.Authority, issuing, policy, read.Publisher, text);
    }

    /// <summary>
    /// Why a peer whose key list file at <paramref name="path"/> does not read refuses: one message for every check that needs the list (a policy, a
    /// management key, a peer's certificate), so the peer refuses all of them alike and says what to do.
    /// </summary>
    public static string Unreadable(string path, string problem) =>
        $"This peer's key list '{path}' does not read ({problem}), so it takes no policy, management key or peer certificate until it does. " +
        "Its next pass reads the list again from the console's listener for peers; deleting the file has the next policy write it again.";

    /// <summary>The message of a peer that holds no key list: it decides no check that needs one.</summary>
    public const string NoneHeld = "This peer holds no key list from the console's policy, so it takes no management key or peer certificate until it fetches a policy.";

    /// <summary>
    /// The number of a key list made at <paramref name="now"/> for keys that replace those of the list numbered <paramref name="replaced"/>: the time in
    /// seconds, and one above <paramref name="replaced"/> when that is higher. Keys restored from an older copy and replaced again get a number above
    /// any list made before, so no two lists share a number.
    /// </summary>
    public static long NumberAt(DateTimeOffset now, long? replaced) => Math.Max(now.ToUnixTimeSeconds(), (replaced ?? 0) + 1);

    /// <summary>
    /// The list a peer decides by when it holds <paramref name="held"/> and is offered <paramref name="offered"/>: the higher of the two. Throws
    /// <see cref="SuiteKeyListException"/> naming <paramref name="source"/> when the offered list is numbered below the one held, so a key list from
    /// before a replacement of the keys is never taken again, and when it has the held list's number and names other keys, which the signer never
    /// signs (<see cref="NumberAt"/>): one of the two came from keys restored from a copy, and a person decides which.
    /// </summary>
    public static SuiteKeyList Newest(SuiteKeyList? held, SuiteKeyList offered, string source)
    {
        if (held is null || offered.Number > held.Number) return offered;
        if (offered.Number < held.Number)
            throw new SuiteKeyListException($"The key list {source} is number {offered.Number}, older than key list {held.Number} this peer holds; the keys it names were replaced, so it is not used.");
        if (!offered.SameKeys(held))
            throw new SuiteKeyListException($"The key list {source} is {offered.Describe()}, and this peer holds {held.Describe()}: two lists of one number name different keys, " +
                "so the newer is not used. Run `dbdatakit signer replace-keys` on the signer's machine, which makes a list with a higher number.");
        return held;
    }

    // the same keys: a list signed again with the same number and keys (the root's signature differs each time) is the same list
    private bool SameKeys(SuiteKeyList other) =>
        Issuing == other.Issuing && Policy == other.Policy && Publisher == other.Publisher && Authority == other.Authority;
}
