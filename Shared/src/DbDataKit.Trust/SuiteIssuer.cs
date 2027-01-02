using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Trust;

/// <summary>A certificate the console issued at a join, with the issuing key's certificate, the root and the published policy, each base64 (the policy as signed).</summary>
public sealed record SuiteIssued(string Certificate, string Issuing, string Authority, string? Policy);

/// <summary>
/// A join token as the signer records it when the console makes it: the public key the join's proof is checked with, the product it joins, its group
/// (null for none), the role names of its ceiling and when it stops working; a machine's token (product <c>host</c>) also names the machine it joins,
/// which the host's certificate names, spelled as the token spells it; a host that joins under another name is refused. The token's value never leaves the console's answer to the person.
/// </summary>
public sealed record SuiteToken(string Verifier, string Product, string? Group, IReadOnlyList<string> Ceiling, DateTimeOffset ExpiresAt, string? Machine = null);

/// <summary>
/// What a join hands the signer to issue a certificate: the name, addresses and ceiling the console expects, the certificate request, and the join as
/// the peer sent it (<see cref="Evidence"/>, the JSON of a server's or a host's join request, of the kind <see cref="EvidenceKind"/>), which the signer
/// checks against the token it recorded. An issuer that keeps no tokens issues for the name and addresses, and names the ceiling in the policies it
/// publishes.
/// </summary>
public sealed record SuiteJoinClaim(SuiteName Name, IReadOnlyList<string> Addresses, IReadOnlyList<string> Ceiling, byte[] Request, string EvidenceKind, string Evidence)
{
    /// <summary>The evidence of a server's join: the JSON of its join request.</summary>
    public const string ServerJoin = "join";

    /// <summary>The evidence of a machine's join by its host service: the JSON of the host's join request.</summary>
    public const string HostJoin = "host-join";
}

/// <summary>
/// The suite's authority as a join sees it: the fingerprint of the root a joining peer pinned, the tokens the console makes, and a certificate for the
/// peer once its token is spent. Throws <see cref="SuiteIssueException"/> for a request it does not issue for.
/// </summary>
public interface ISuiteIssuer
{
    /// <summary>The SHA-256 of the suite's root certificate.</summary>
    string RootFingerprint { get; }

    /// <summary>The suite's trust domain, which the root carries: every name a join is issued for is in it.</summary>
    string TrustDomain { get; }

    /// <summary>The suite's root certificate, PEM, which the console's listener for peers gives anyone (<see cref="SuiteRootPin.RootPath"/>).</summary>
    string RootPem { get; }

    /// <summary>The SHA-256 of the certificate the console presents on its own listener.</summary>
    string? ConsoleThumbprint { get; }

    /// <summary>Records a join token the console made, so a join that spends it can be issued a certificate.</summary>
    Task RecordTokenAsync(SuiteToken token, CancellationToken ct);

    /// <summary>Ends a token the console cancelled.</summary>
    Task CancelTokenAsync(string verifier, CancellationToken ct);

    Task<SuiteIssued> IssueAsync(SuiteJoinClaim claim, CancellationToken ct);
}

/// <summary>
/// An issuer over an authority held in this process, which issues every request and keeps no tokens, and publishes the empty policy with the certificates it issued: for
/// the tests of a program that joins, which need a console's authority and not its state.
/// </summary>
public sealed class LocalSuiteIssuer : ISuiteIssuer, IDisposable
{
    private readonly SuiteRoot _root;
    private readonly List<IssuedCertificate> _issued = [];
    private readonly TimeProvider _clock;
    private readonly List<SuiteAuthority> _replaced = [];
    private long _sequence;
    private long _keyList = 1;
    private IReadOnlyList<PolicyPublisher> _publishers = [];

    /// <summary>The trust domain of the roots a test's issuer makes, unless it names another.</summary>
    public const string TestDomain = "suite.test";

    public LocalSuiteIssuer(string? consoleThumbprint = null, TimeProvider? clock = null, string trustDomain = TestDomain)
    {
        _clock = clock ?? TimeProvider.System;
        _root = SuiteRoot.Create("local", _clock.GetUtcNow(), trustDomain);
        Authority = _root.MakeAuthority(_clock.GetUtcNow());
        ConsoleThumbprint = consoleThumbprint;
    }

    /// <summary>The authority it issues with.</summary>
    public SuiteAuthority Authority { get; private set; }

    /// <summary>
    /// Makes a new issuing key and policy key with the root, as <c>dbdatakit signer replace-keys</c> does, and returns the authority they replace (still
    /// usable, so a test can sign with the old keys, and disposed with this issuer). Their key list is numbered one above the last.
    /// </summary>
    public SuiteAuthority ReplaceKeys()
    {
        var old = Authority;
        _replaced.Add(old);
        Authority = _root.MakeAuthority(_clock.GetUtcNow(), ++_keyList, Current);
        return old;
    }

    // the publisher key the key list names: the one publishers name that is not retired
    // the newest publisher key that is not retired: a test that adds a key to the list names the key it signs with
    private string? Current => _publishers.LastOrDefault(p => !p.Retired)?.KeyId;

    public string RootFingerprint => Authority.Fingerprint;

    /// <summary>The suite's trust domain, which the root carries.</summary>
    public string TrustDomain => Authority.TrustDomain;

    /// <summary>The name of a peer of this suite: <see cref="SuiteName.Of"/> in its trust domain.</summary>
    public SuiteName Name(string kind, string? group, string instance) => SuiteName.Of(TrustDomain, kind, group, instance);

    public string RootPem => Authority.Root.ExportCertificatePem();

    public string? ConsoleThumbprint { get; set; }

    public Task RecordTokenAsync(SuiteToken token, CancellationToken ct) => Task.CompletedTask;

    public Task CancelTokenAsync(string verifier, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Issues for the claim's name, addresses and ceiling; this issuer keeps no tokens, so the join's evidence is not looked at.</summary>
    public Task<SuiteIssued> IssueAsync(SuiteJoinClaim claim, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        using var certificate = Authority.Issue(claim.Request, claim.Name, claim.Addresses, now);
        lock (_issued)
        {
            _issued.Add(IssuedCertificate.Of(certificate, claim.Name));
            Ceiling(claim.Name, claim.Ceiling);
        }
        var policy = Policy();
        return Task.FromResult(new SuiteIssued(Convert.ToBase64String(certificate.RawData), Convert.ToBase64String(Authority.Issuing.RawData),
            Convert.ToBase64String(Authority.Root.RawData), policy));
    }

    /// <summary>
    /// The publisher keys the policies this issuer publishes name. Setting them has the root sign the key list again, numbered one above the last,
    /// naming the last one that is not retired, as the signer's key list names its current publisher key.
    /// </summary>
    public IReadOnlyList<PolicyPublisher> Publishers
    {
        get => _publishers;
        set
        {
            _publishers = value;
            Authority.KeyList = _root.SignKeyList(Authority, ++_keyList, Current, _clock.GetUtcNow());
        }
    }

    /// <summary>The console's management key <paramref name="publicKey"/> signed for an hour, as the signer signs it (<see cref="Trust.ManagementKey"/>).</summary>
    public string ManagementKey(string console, ReadOnlySpan<byte> publicKey) => Trust.ManagementKey.Sign(Authority, console, publicKey, _clock.GetUtcNow());

    /// <summary>The rules the policies this issuer publishes carry.</summary>
    public TrustPolicy Rules { get; set; } = TrustPolicy.Empty;

    /// <summary>The certificates this issuer revoked, which the policies it publishes list.</summary>
    public List<RevokedCertificate> Revoked { get; } = [];

    /// <summary>The ODBC proxies the policies it publishes list, as a console lists the proxies that joined it.</summary>
    public IReadOnlyList<JoinedProxy> Proxies { get; set; } = [];

    /// <summary>The role ceilings of the peers issued here, by name, which the policies it publishes list (<see cref="PublishedPolicy.Ceilings"/>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Ceilings
    {
        get { lock (_issued) return new Dictionary<string, IReadOnlyList<string>>(_ceilings, StringComparer.Ordinal); }
    }

    private readonly Dictionary<string, IReadOnlyList<string>> _ceilings = new(StringComparer.Ordinal);

    // the ceiling the next policy names for a peer; none for a peer with no roles
    private void Ceiling(SuiteName name, IReadOnlyList<string> roles)
    {
        if (roles.Count > 0) _ceilings[name.ToString()] = [.. roles];
        else _ceilings.Remove(name.ToString());
    }

    /// <summary>Sets the role ceiling the policies this issuer publishes name for <paramref name="name"/>, as a signer's records would.</summary>
    public void SetCeiling(SuiteName name, IReadOnlyList<string> roles)
    {
        lock (_issued) Ceiling(name, roles);
    }

    /// <summary>A newly signed policy: <see cref="Rules"/>, <see cref="Publishers"/>, the revocations, every certificate issued so far with its ceiling and <see cref="Proxies"/>, under the next number.</summary>
    public string Policy()
    {
        lock (_issued) return PublishedPolicy.Sign(Authority, ++_sequence, _clock.GetUtcNow(), Rules, [.. Revoked], Publishers, [.. _issued], Proxies, ceilings: _ceilings);
    }

    /// <summary>
    /// A peer's credential issued here for <paramref name="name"/> at <paramref name="addresses"/>, with a new key, listed in the next policy this
    /// issuer publishes: what a test's console presents on its listener for peers.
    /// </summary>
    public SuiteCredential Peer(SuiteName name, params string[] addresses) => Peer(name, addresses, []);

    /// <summary>As <see cref="Peer(SuiteName, string[])"/>, with the role ceiling a join token would have given it.</summary>
    public SuiteCredential Peer(SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling)
    {
        var key = SuiteCredential.NewKey();
        using var certificate = Authority.Issue(SuiteCredential.Request(key), name, addresses, _clock.GetUtcNow());
        lock (_issued)
        {
            _issued.Add(IssuedCertificate.Of(certificate, name));
            Ceiling(name, ceiling);
        }
        return new SuiteCredential(key, certificate, Authority.Issuing, Authority.Root);
    }

    /// <summary>
    /// Admits a peer as a join would: a certificate for <paramref name="name"/> kept in <paramref name="folder"/> with its key, and the policy
    /// signed after it, so the folder's peer can serve, call and take the console's tokens.
    /// </summary>
    public async Task AdmitAsync(SuiteTrustFolder folder, SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling, CancellationToken ct = default)
    {
        var key = SuiteCredential.NewKey();
        try
        {
            using var certificate = Authority.Issue(SuiteCredential.Request(key), name, addresses, _clock.GetUtcNow());
            lock (_issued)
            {
                _issued.Add(IssuedCertificate.Of(certificate, name));
                Ceiling(name, ceiling);
            }
            await folder.KeepAsync(key, certificate, Authority.Issuing, Authority.Root, ct).ConfigureAwait(false);
        }
        finally { key.Dispose(); }
        folder.KeepPolicy(Policy(), "the test's issuer");
    }

    /// <summary>Signs a new policy and keeps it in each of <paramref name="folders"/>, as the console's push does.</summary>
    public void Publish(params SuiteTrustFolder[] folders)
    {
        var policy = Policy();
        foreach (var folder in folders) folder.KeepPolicy(policy, "the test's issuer");
    }

    public void Dispose()
    {
        Authority.Dispose();
        foreach (var old in _replaced) old.Dispose();
        _root.Dispose();
    }
}
