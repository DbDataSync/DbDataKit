using System.Security.Cryptography.X509Certificates;
using DbDataKit.Trust;

namespace DbDataKit.Secrets.Vault;

/// <summary>
/// What a trusted suite peer signs in to a vault with, and how it knows it reached the right one: its own suite certificate, offered to OpenBao's and
/// HashiCorp Vault's certificate sign-in, and its check of an <c>openbao</c> node's certificate, which must be a suite certificate of the kind
/// <c>vault</c> whose group is the connection's DbDataKit security zone. The peer also stops reading secrets while its policy is past the staleness
/// ceiling, so a peer cut off from the console cannot keep reading a secret a newer policy took away.
/// Design: docs/vaults.md#openbao-and-hashicorp-vault
/// </summary>
public sealed class VaultPeerTrust
{
    private readonly Func<CancellationToken, Task<SuiteCredential?>> _credential;
    private readonly Func<SuitePeers?> _peers;
    private readonly Func<string?> _expired;
    private readonly Func<string, string, bool?> _grants;
    private readonly Action<Action> _subscribe, _unsubscribe;

    /// <param name="credential">The peer's credential, read at each new client so a renewed certificate is used; null before its first certificate.</param>
    /// <param name="peers">The peer's check of other peers (its root, issuing keys, revocations and published list); null before its first certificate.</param>
    /// <param name="expired">Why the peer's policy is past its staleness ceiling, or null while it is not.</param>
    /// <param name="grants">Whether the peer's policy lets it read a path from a zone's vault; null where that cannot be told.</param>
    /// <param name="subscribe">Adds a call made when the peer keeps a newer policy; Null where the policy does not change.</param>
    /// <param name="unsubscribe">Takes a call <paramref name="subscribe"/> added away.</param>
    public VaultPeerTrust(Func<CancellationToken, Task<SuiteCredential?>> credential, Func<SuitePeers?> peers, Func<string?>? expired = null,
        Func<string, string, bool?>? grants = null, Action<Action>? subscribe = null, Action<Action>? unsubscribe = null)
    {
        _grants = grants ?? ((_, _) => null);
        _subscribe = subscribe ?? (_ => { });
        _unsubscribe = unsubscribe ?? (_ => { });
        _credential = credential;
        _peers = peers;
        _expired = expired ?? (() => null);
    }

    /// <summary>The trust of a service from its trust folder: its certificate and key, its check of peers and its policy's age.</summary>
    public static VaultPeerTrust Of(SuiteTrustFolder folder) => new(folder.CredentialAsync, folder.Peers, folder.Expired,
        (zone, path) => Grants(folder, zone, path), changed => folder.PolicyKept += changed, changed => folder.PolicyKept -= changed);

    /// <summary>A trust from a credential and a check held in memory (a test, a program that holds them already).</summary>
    public static VaultPeerTrust Of(SuiteCredential credential, SuitePeers peers, Func<string?>? expired = null,
        Func<string, string, bool?>? grants = null) =>
        new(_ => Task.FromResult<SuiteCredential?>(Copy(credential)), () => peers, expired, grants);

    /// <summary>
    /// Whether the peer's policy lets it read <paramref name="path"/> from the vault of <paramref name="zone"/>; null when it holds no certificate or
    /// no policy that reads, so that cannot be told.
    /// </summary>
    public bool? Grants(string zone, string path) => _grants(zone, path);

    /// <summary>Calls <paramref name="changed"/> whenever the peer keeps a newer policy, until the answer is disposed.</summary>
    public IDisposable WhenPolicyChanges(Action changed)
    {
        _subscribe(changed);
        return new Subscription(() => _unsubscribe(changed));
    }

    private sealed class Subscription(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    private static bool? Grants(SuiteTrustFolder folder, string zone, string path)
    {
        using var certificate = folder.Certificate();
        if (certificate is null || SuiteCertificates.NameOf(certificate) is not { } name) return null;
        try { return folder.Policy()?.Policy.MayReadSecretFrom(name, zone, path); }
        // recovery: a policy that does not read says nothing about a grant; the peer's expiry check refuses its reads
        catch (PublishedPolicyException) { return null; }
    }

    /// <summary>
    /// The peer's certificate with its key and the issuing certificate it was issued under, which a client presents together; null when it holds none
    /// yet. The caller disposes both.
    /// </summary>
    public async Task<(X509Certificate2 Certificate, X509Certificate2 Issuing)?> CertificateAsync(CancellationToken ct)
    {
        using var credential = await _credential(ct).ConfigureAwait(false);
        return credential is null ? null : (credential.WithKey(), X509CertificateLoader.LoadCertificate(credential.Issuing.RawData));
    }

    /// <summary>Why <paramref name="node"/> (with the certificates it sent, <paramref name="sent"/>) is not a vault node of <paramref name="zone"/>; null when it is.</summary>
    public string? NodeProblem(X509Certificate2 node, IEnumerable<X509Certificate2> sent, string zone)
    {
        if (_peers() is not { } peers) return "this service holds no suite certificate yet, so it cannot check a vault node's";
        return peers.Check(node, SuiteExpectation.Exactly(SuiteKinds.Vault, zone), sent).Problem;
    }

    /// <summary>Why the peer reads no secret now (its policy is past the staleness ceiling); null while it may.</summary>
    public string? Expired() => _expired();

    private static SuiteCredential Copy(SuiteCredential credential)
    {
        var key = System.Security.Cryptography.ECDsa.Create();
        key.ImportFromPem(credential.KeyPem());
        return new SuiteCredential(key, credential.Certificate, credential.Issuing, credential.Root);
    }
}
