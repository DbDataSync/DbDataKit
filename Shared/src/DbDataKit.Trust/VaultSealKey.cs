using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.Trust;

/// <summary>
/// A cluster's seal key on its way from the signer to the cluster's first host, sealed for a key that host made for the request: the signer's
/// one-time P-256 key (<see cref="Sender"/>), and the seal key under AES-256-GCM with the key both sides derive from the two (ECDH, then HKDF-SHA256
/// over the zone's name), the zone as associated data. Only the host that holds the request's private key opens it; the console that carries it
/// cannot. Each field is base64.
/// Design: docs/vaults.md#the-seal-key
/// </summary>
public sealed record WrappedSealKey(string Zone, string Sender, string Nonce, string Tag, string Sealed);

/// <summary>
/// A host's request for its zone's seal key: the zone, the node (the machine's name) and the public key the answer is sealed for (base64
/// SubjectPublicKeyInfo of a P-256 key). Its text is what the host signs with its suite certificate's key, so a host of the cluster that answers it
/// knows the key is the requesting host's, whoever carried the request.
/// </summary>
public sealed record VaultSealRequest(string Zone, string Node, string Key)
{
    /// <summary>
    /// How long a request waits at the console for a host of the cluster, and how old a request a host of the cluster answers at most (by the time its
    /// proof carries, with the clock tolerance): the requesting host asks again at each of its looks, with a new proof.
    /// </summary>
    public static readonly TimeSpan Waits = TimeSpan.FromHours(1);

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>The request as the host signs it.</summary>
    public string Text() => System.Text.Json.JsonSerializer.Serialize(this, Json);

    /// <summary>The request <paramref name="text"/> says; throws <see cref="ArgumentException"/> when it is not one.</summary>
    public static VaultSealRequest Read(string? text)
    {
        try
        {
            var read = System.Text.Json.JsonSerializer.Deserialize<VaultSealRequest>(text ?? "", Json);
            if (read is not { Zone: { Length: > 0 }, Node: { Length: > 0 }, Key: { Length: > 0 } }) throw new ArgumentException("the seal key's request names no zone, node or key");
            return read;
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new ArgumentException("the seal key's request is not JSON of a zone, a node and a key: " + ex.Message, ex);
        }
    }
}

/// <summary>The console's answer to a request for the seal key: the key sealed for the request, or <see cref="Waiting"/> while a host of the cluster has not answered.</summary>
public sealed record SealAnswer(WrappedSealKey? Wrapped, bool Waiting);

/// <summary>A request for the seal key waiting at the console: its id, the requesting host's certificate (base64 DER), the request and the proof it signed it with (<see cref="ProofCalls.Seal"/>).</summary>
public sealed record SealAsked(string Id, string Certificate, string Request, PeerProof Proof);

/// <summary>The requests for a zone's seal key that wait for a host of its cluster.</summary>
public sealed record SealWaiting(IReadOnlyList<SealAsked> Asked);

/// <summary>
/// Whether a zone's cluster was set up by the host of its first node, as the signer recorded it, and the id of the cluster that host set up
/// (<paramref name="Cluster"/>, as OpenBao's <c>sys/seal-status</c> answers it); null for a set-up the signer recorded before it kept the id.
/// </summary>
public sealed record SealState(bool SetUp, string? Cluster = null);

/// <summary>
/// The report of a zone's set-up as the host of its first node signs it: the zone, and the id of the cluster it initialised. The signer keeps the id,
/// and every host of the zone compares its node's cluster with it before it writes the zone's rules.
/// Design: docs/vaults.md#a-node-that-lost-its-cluster
/// </summary>
public sealed record VaultSetUpReport(string Zone, string Cluster)
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>The report as the host signs it.</summary>
    public string Text() => System.Text.Json.JsonSerializer.Serialize(this, Json);

    /// <summary>The report <paramref name="text"/> says; throws <see cref="ArgumentException"/> when it is not one.</summary>
    public static VaultSetUpReport Read(string? text)
    {
        try
        {
            var read = System.Text.Json.JsonSerializer.Deserialize<VaultSetUpReport>(text ?? "", Json);
            if (read is not { Zone: { Length: > 0 }, Cluster: { Length: > 0 } })
                throw new ArgumentException("the report of a cluster's set-up names no zone or no cluster id; a host of an earlier release sends only the zone, so upgrade it");
            return read;
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new ArgumentException("the report of a cluster's set-up is not JSON of a zone and a cluster id; a host of an earlier release sends only the zone, so upgrade it: " + ex.Message, ex);
        }
    }
}

/// <summary>A host of the cluster's answer to the waiting request <see cref="Id"/>.</summary>
public sealed record SealGiven(string Id, WrappedSealKey Wrapped);

/// <summary>Seals and opens a cluster's seal key (<see cref="WrappedSealKey"/>).</summary>
public static class VaultSealKey
{
    /// <summary>A seal key is 32 bytes (AES-256), as OpenBao's static seal takes it.</summary>
    public const int Length = 32;

    /// <summary>A key the receiving side makes for one request; its public half (SubjectPublicKeyInfo, DER) goes into the request.</summary>
    public static ECDiffieHellman NewRequestKey() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>
    /// The request's public key read from <paramref name="request"/> (base64 SubjectPublicKeyInfo of a P-256 key). Throws
    /// <see cref="ArgumentException"/> naming what is wrong.
    /// </summary>
    public static ECDiffieHellman ReadRequest(string? request)
    {
        var key = ECDiffieHellman.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(request ?? ""), out _);
            if (key.KeySize != 256) throw new ArgumentException($"the request's key is of {key.KeySize} bits; a seal key is sealed for a P-256 key");
            return key;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            key.Dispose();
            throw new ArgumentException("the request is not the base64 public key of a P-256 key: " + ex.Message, ex);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Seals <paramref name="sealKey"/> of <paramref name="zone"/> for the holder of <paramref name="recipient"/>'s private key.</summary>
    public static WrappedSealKey Wrap(ReadOnlySpan<byte> sealKey, string zone, ECDiffieHellman recipient)
    {
        if (sealKey.Length != Length) throw new ArgumentException($"A seal key is {Length} bytes.", nameof(sealKey));
        using var sender = NewRequestKey();
        var key = Derive(sender, recipient, zone);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var sealedBytes = new byte[sealKey.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, sealKey, sealedBytes, tag, Encoding.UTF8.GetBytes(zone));
            return new WrappedSealKey(zone, Convert.ToBase64String(sender.ExportSubjectPublicKeyInfo()), Convert.ToBase64String(nonce), Convert.ToBase64String(tag),
                Convert.ToBase64String(sealedBytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Opens <paramref name="wrapped"/> with the request's private key <paramref name="own"/>, for <paramref name="zone"/>. Throws
    /// <see cref="CryptographicException"/> when it was sealed for another key or another zone, or was changed on its way.
    /// </summary>
    public static byte[] Unwrap(WrappedSealKey wrapped, ECDiffieHellman own, string zone)
    {
        if (wrapped.Zone != zone) throw new CryptographicException($"the seal key is the zone '{wrapped.Zone}''s, and it was asked for the zone '{zone}'");
        using var sender = ECDiffieHellman.Create();
        byte[] nonce, tag, sealedBytes;
        try
        {
            sender.ImportSubjectPublicKeyInfo(Convert.FromBase64String(wrapped.Sender), out _);
            (nonce, tag, sealedBytes) = (Convert.FromBase64String(wrapped.Nonce), Convert.FromBase64String(wrapped.Tag), Convert.FromBase64String(wrapped.Sealed));
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("the sealed seal key is not base64: " + ex.Message, ex);
        }
        var key = Derive(own, sender, zone);
        try
        {
            var plain = new byte[sealedBytes.Length];
            using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, sealedBytes, tag, plain, Encoding.UTF8.GetBytes(zone));
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    // ECDH between the two keys, then HKDF-SHA256 with the zone's name as its info
    private static byte[] Derive(ECDiffieHellman own, ECDiffieHellman other, string zone)
    {
        var secret = own.DeriveRawSecretAgreement(other.PublicKey);
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, info: Encoding.UTF8.GetBytes("dbdatakit-seal-key/" + zone));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}
