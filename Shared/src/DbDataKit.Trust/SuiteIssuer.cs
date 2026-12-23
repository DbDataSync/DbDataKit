using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Trust;

/// <summary>A certificate the console issued at a join, with the issuing key's certificate, the root and the published policy, each base64 (the policy as signed).</summary>
public sealed record SuiteIssued(string Certificate, string Issuing, string Authority, string? Policy);

/// <summary>
/// The console's suite authority as a join sees it: the fingerprint of the root a joining peer pinned, and a certificate for the peer once its token is
/// spent. Throws <see cref="SuiteIssueException"/> for a request it does not issue for.
/// </summary>
public interface ISuiteIssuer
{
    /// <summary>The SHA-256 of the suite's root certificate.</summary>
    string RootFingerprint { get; }

    /// <summary>The suite's root certificate, PEM, which the console's listener for peers gives anyone (<see cref="SuiteRootPin.RootPath"/>).</summary>
    string RootPem { get; }

    /// <summary>The SHA-256 of the certificate the console presents on its own listener.</summary>
    string? ConsoleThumbprint { get; }

    Task<SuiteIssued> IssueAsync(byte[] request, SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling, CancellationToken ct);
}

/// <summary>
/// An issuer over an authority held in this process, which issues every request and publishes the empty policy with the certificates it issued: for
/// the tests of a program that joins, which need a console's authority and not its state.
/// </summary>
public sealed class LocalSuiteIssuer : ISuiteIssuer, IDisposable
{
    private readonly SuiteRoot _root;
    private readonly List<IssuedCertificate> _issued = [];
    private readonly TimeProvider _clock;
    private long _sequence;

    public LocalSuiteIssuer(string? consoleThumbprint = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _root = SuiteRoot.Create("local", _clock.GetUtcNow());
        Authority = _root.MakeAuthority(_clock.GetUtcNow());
        ConsoleThumbprint = consoleThumbprint;
    }

    /// <summary>The authority it issues with.</summary>
    public SuiteAuthority Authority { get; }

    public string RootFingerprint => Authority.Fingerprint;

    public string RootPem => Authority.Root.ExportCertificatePem();

    public string? ConsoleThumbprint { get; set; }

    public Task<SuiteIssued> IssueAsync(byte[] request, SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        using var certificate = Authority.Issue(request, name, addresses, ceiling, now);
        lock (_issued) _issued.Add(new IssuedCertificate(certificate.SerialNumber, name.Kind, name.Group));
        var policy = Policy();
        return Task.FromResult(new SuiteIssued(Convert.ToBase64String(certificate.RawData), Convert.ToBase64String(Authority.Issuing.RawData),
            Convert.ToBase64String(Authority.Root.RawData), policy));
    }

    /// <summary>The console's token key (base64url Ed25519) the policies this issuer publishes carry; null for none.</summary>
    public string? ConsoleKey { get; set; }

    /// <summary>The rules the policies this issuer publishes carry.</summary>
    public TrustPolicy Rules { get; set; } = TrustPolicy.Empty;

    /// <summary>The certificates this issuer revoked, which the policies it publishes list.</summary>
    public List<RevokedCertificate> Revoked { get; } = [];

    /// <summary>The ODBC proxies the policies it publishes list, as a console lists the proxies that joined it.</summary>
    public IReadOnlyList<JoinedProxy> Proxies { get; set; } = [];

    /// <summary>A newly signed policy: <see cref="Rules"/>, <see cref="ConsoleKey"/>, the revocations, every certificate issued so far and <see cref="Proxies"/>, under the next number.</summary>
    public string Policy()
    {
        lock (_issued) return PublishedPolicy.Sign(Authority, ++_sequence, _clock.GetUtcNow(), Rules, [.. Revoked], ConsoleKey, [.. _issued], Proxies);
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
        using var certificate = Authority.Issue(SuiteCredential.Request(key), name, addresses, ceiling, _clock.GetUtcNow());
        lock (_issued) _issued.Add(new IssuedCertificate(certificate.SerialNumber, name.Kind, name.Group));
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
            using var certificate = Authority.Issue(SuiteCredential.Request(key), name, addresses, ceiling, _clock.GetUtcNow());
            lock (_issued) _issued.Add(new IssuedCertificate(certificate.SerialNumber, name.Kind, name.Group));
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
        _root.Dispose();
    }
}
