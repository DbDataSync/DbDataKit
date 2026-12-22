using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Trust;

/// <summary>A certificate the console revoked: its serial (upper-case hex, as a certificate's <c>SerialNumber</c> gives it), the member it named, and its end, after which it leaves the list.</summary>
public sealed record RevokedCertificate(string Serial, string Name, DateTimeOffset Until);

/// <summary>Which members a listener or a client takes: the kinds, and the groups (any group when null). Null in a check takes any member of the suite.</summary>
/// <param name="Kinds">The kinds taken.</param>
/// <param name="Groups">The groups taken; null for any.</param>
public sealed record SuiteExpectation(IReadOnlyList<string> Kinds, IReadOnlyList<string>? Groups = null)
{
    public static SuiteExpectation Of(params string[] kinds) => new(kinds);

    /// <summary>Exactly one kind and one group (the empty group for a member that has none, such as the console or a host): what an outbound call names.</summary>
    public static SuiteExpectation Exactly(string kind, string? group) => new([kind], [group ?? ""]);

    public string Describe() => string.Join(" or ", Kinds) + (Groups is { Count: > 0 } g ? " of group " + string.Join(" or ", g) : "");
}

/// <summary>What a check of a peer found: the member it is, or why it is refused.</summary>
public sealed record SuitePeerCheck(SuiteName? Peer, string? Problem)
{
    public bool Ok => Peer is not null && Problem is null;
}

/// <summary>
/// The one check of a peer's certificate that every listener and client of a call between members uses: the certificate chains to the suite's root and to
/// nothing else, is valid now, may be used for client and server, names one member, is not on the revocation list, and is of a kind and group the caller
/// takes. A listener hands <see cref="ValidateClient"/> to Kestrel's <c>ClientCertificateValidation</c>; a client hands <see cref="ValidateServer"/> to
/// <see cref="SslClientAuthenticationOptions.RemoteCertificateValidationCallback"/>. The host name a client asked for is not checked: the suite name is.
/// Design: docs/suite-trust.md#every-call-between-members
/// </summary>
/// <param name="root">The suite's root.</param>
/// <param name="issuing">The issuing keys' certificates the member knows (from its join, its renewal and its published policy); a peer's certificate
/// chains through one of them or through one its TLS handshake sent.</param>
/// <param name="revoked">The revocation list as the member holds it now (from its published policy); read at each check.</param>
/// <param name="clock">The time a certificate's validity is checked at.</param>
/// <param name="issued">The certificates the console published as issued (from the member's policy); a peer's certificate must be on it, with its kind and
/// group. Null, or a function that returns null (no policy held yet), checks no list.</param>
/// <param name="expired">Why the member's policy is past its staleness ceiling, or null while it is not: a listener then refuses every peer but the console.</param>
/// <param name="listed">The issuing keys the member's policy lists, or null while it holds none: a peer other than the console must chain through one of
/// them, so a certificate made with an issuing key the console replaced is refused even when its serial was copied from the list.</param>
public sealed class SuitePeers(X509Certificate2 root, Func<IReadOnlyCollection<X509Certificate2>>? issuing = null, Func<IReadOnlyCollection<RevokedCertificate>>? revoked = null,
    TimeProvider? clock = null, Func<IReadOnlyCollection<IssuedCertificate>?>? issued = null, Func<string?>? expired = null,
    Func<IReadOnlyCollection<X509Certificate2>?>? listed = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The suite's root this check trusts.</summary>
    public X509Certificate2 Root => root;

    /// <summary>Checks <paramref name="peer"/>; <paramref name="expect"/> null takes any member.</summary>
    public SuitePeerCheck Check(X509Certificate2? peer, SuiteExpectation? expect = null, IEnumerable<X509Certificate2>? sent = null)
    {
        if (peer is null) return new(null, "it presented no certificate");
        var now = _clock.GetUtcNow();
        if (Chain(peer, root, [.. issuing?.Invoke() ?? [], .. sent ?? []], now, length: 3, out var through) is { } chainProblem) return new(null, chainProblem);
        if (!SuiteCertificates.ForClientAndServer(peer)) return new(null, "its certificate is not for client and server use");
        if (SuiteCertificates.NameOf(peer) is not { } name) return new(null, "its certificate names no member of the suite");
        // the console is reached through any issuing key of the root: after it replaced its keys, a member fetches the policy that lists the new one from it
        if (name.Kind != SuiteKinds.Console && listed?.Invoke() is { } keys && !keys.Any(k => k.RawData.AsSpan().SequenceEqual(through!.RawData)))
            return new(name, $"the certificate of {name} was issued by a key the console no longer uses; the member renews it at its next check");
        var serial = peer.SerialNumber;
        if ((revoked?.Invoke() ?? []).Any(r => string.Equals(r.Serial, serial, StringComparison.OrdinalIgnoreCase)))
            return new(name, $"the certificate of {name} was revoked (the console forgot that member)");
        if (issued?.Invoke() is { } list && !list.Any(i => string.Equals(i.Serial, serial, StringComparison.OrdinalIgnoreCase) && i.Kind == name.Kind && (i.Group ?? "") == (name.Group ?? "")))
            return new(name, $"the certificate of {name} (serial {serial}) is not on the console's published list of issued certificates");
        if (expect is not null && (!expect.Kinds.Contains(name.Kind) || (expect.Groups is { } groups && !groups.Contains(name.Group ?? ""))))
            return new(name, $"{name} is not a member this end takes ({expect.Describe()})");
        return new(name, null);
    }

    /// <summary>
    /// Checks a caller of this member's listener: <see cref="Check"/>, and while this member's policy is past its staleness ceiling, every caller but the
    /// console is refused, so a member cut off from the console stops honouring rules that may have been removed.
    /// </summary>
    public SuitePeerCheck CheckCaller(X509Certificate2? peer, SuiteExpectation? expect = null, IEnumerable<X509Certificate2>? sent = null)
    {
        var check = Check(peer, expect, sent);
        if (check.Ok && check.Peer!.Kind != SuiteKinds.Console && expired?.Invoke() is { } why) return new(check.Peer, why);
        return check;
    }

    /// <summary>For Kestrel's <c>ClientCertificateValidation</c>: takes a client of <paramref name="expect"/>, whatever the platform's own chain said.</summary>
    public Func<X509Certificate2, X509Chain?, SslPolicyErrors, bool> ValidateClient(SuiteExpectation? expect = null, Action<SuitePeerCheck>? observe = null) =>
        (certificate, chain, _) =>
        {
            var check = CheckCaller(certificate, expect, Sent(chain));
            observe?.Invoke(check);
            return check.Ok;
        };

    /// <summary>
    /// For a client's <see cref="SslClientAuthenticationOptions.RemoteCertificateValidationCallback"/>: takes only a server of <paramref name="expect"/>,
    /// which names its kinds and its groups (<see cref="SuiteExpectation.Exactly"/>); an expectation of any group is refused, so no call trusts a server
    /// of the right kind in another group.
    /// </summary>
    public RemoteCertificateValidationCallback ValidateServer(SuiteExpectation expect, Action<SuitePeerCheck>? observe = null)
    {
        ArgumentNullException.ThrowIfNull(expect);
        if (expect.Groups is null) throw new ArgumentException($"A call names the group of the {string.Join(" or ", expect.Kinds)} it expects (SuiteExpectation.Exactly).", nameof(expect));
        return (_, certificate, chain, _) =>
        {
            var check = Check(certificate is null ? null : certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()), expect, Sent(chain));
            observe?.Invoke(check);
            return check.Ok;
        };
    }

    /// <summary>
    /// The TLS options of a client that calls another member with <paramref name="credential"/> and takes only a server of <paramref name="expect"/>. The
    /// certificate goes with its chain, so the server needs only the root.
    /// </summary>
    public SslClientAuthenticationOptions ClientOptions(SuiteCredential credential, SuiteExpectation expect, Action<SuitePeerCheck>? observe = null) => new()
    {
        ClientCertificateContext = credential.ServerContext(),
        RemoteCertificateValidationCallback = ValidateServer(expect, observe),
    };

    /// <summary>
    /// Null when <paramref name="peer"/>, a member's certificate, chains to <paramref name="root"/> through one of <paramref name="extra"/> and is valid
    /// at <paramref name="now"/>; otherwise why not. It says nothing of revocation, the list of issued certificates or the name: <see cref="Check"/> does.
    /// </summary>
    public static string? ChainProblem(X509Certificate2 peer, X509Certificate2 root, IEnumerable<X509Certificate2> extra, DateTimeOffset now) => Chain(peer, root, extra, now, length: 3);

    /// <summary>The certificates a TLS handshake's peer sent with its own, from the chain the platform handed over.</summary>
    public static IEnumerable<X509Certificate2> SentBy(X509Chain? chain) => Sent(chain);

    // the certificates the peer sent with its own, as the platform put them in the chain it handed over
    internal static IEnumerable<X509Certificate2> Sent(X509Chain? chain) =>
        chain is null ? [] : [.. chain.ChainPolicy.ExtraStore, .. chain.ChainElements.Select(e => e.Certificate)];

    /// <summary>
    /// Null when <paramref name="peer"/> chains to <paramref name="root"/> and to nothing else at <paramref name="now"/>, through <paramref name="length"/>
    /// certificates in all (3: a member's, through an issuing key's; 2: one the root signed itself), with every certificate valid then; otherwise why not.
    /// </summary>
    internal static string? Chain(X509Certificate2 peer, X509Certificate2 root, IEnumerable<X509Certificate2> extra, DateTimeOffset now, int length) =>
        Chain(peer, root, extra, now, length, out _);

    // the same, with the certificate the chain went through after the peer's (the issuing key's for a length of 3)
    internal static string? Chain(X509Certificate2 peer, X509Certificate2 root, IEnumerable<X509Certificate2> extra, DateTimeOffset now, int length, out X509Certificate2? through)
    {
        through = null;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        foreach (var each in extra) chain.ChainPolicy.ExtraStore.Add(each);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = now.UtcDateTime;
        chain.ChainPolicy.VerificationTimeIgnored = false;
        if (chain.Build(peer) && chain.ChainElements.Count == length && chain.ChainElements[^1].Certificate.RawData.AsSpan().SequenceEqual(root.RawData))
        {
            through = X509CertificateLoader.LoadCertificate(chain.ChainElements[1].Certificate.RawData);
            return null;
        }
        var status = chain.ChainStatus.Select(s => s.Status).Where(s => s != X509ChainStatusFlags.NoError).ToList();
        return status.Contains(X509ChainStatusFlags.NotTimeValid)
            ? $"its certificate is not valid at {now:u} (valid {peer.NotBefore.ToUniversalTime():u} to {peer.NotAfter.ToUniversalTime():u})"
            : "its certificate was not issued by this suite's authority" + (status.Count > 0 ? $" ({string.Join(", ", status)})" : "");
    }
}

/// <summary>
/// The check a joining member makes of the console before it holds the suite's root: the console's certificate must chain, through the certificates its
/// handshake sent, to a self-signed root whose SHA-256 is the fingerprint the join command named. A console that presents anything else is refused
/// before anything is sent.
/// Design: docs/suite-trust.md#joining
/// </summary>
public static class SuiteRootPin
{
    /// <summary>The root the handshake's certificates hold with <paramref name="fingerprint"/>, when the server's certificate chains to it; otherwise null.</summary>
    public static X509Certificate2? Find(X509Certificate2 server, X509Chain? chain, string fingerprint, DateTimeOffset now)
    {
        var sent = SuitePeers.Sent(chain).Append(server).ToList();
        var root = sent.FirstOrDefault(c => DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(c) == fingerprint && c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData));
        return root is not null && SuitePeers.Chain(server, root, sent, now, length: 3) is null ? root : null;
    }

    /// <summary>
    /// An HTTP handler that takes only a server whose certificate chains to the root with <paramref name="fingerprint"/>, and tells
    /// <paramref name="observe"/> the fingerprint of the root it found, or of the certificate it was shown when it found none.
    /// </summary>
    public static System.Net.Http.SocketsHttpHandler Socket(string fingerprint, Action<string>? observe = null, TimeProvider? clock = null) => new()
    {
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, chain, _) =>
            {
                if (certificate is null) return false;
                var server = certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                var root = Find(server, chain, fingerprint, (clock ?? TimeProvider.System).GetUtcNow());
                observe?.Invoke(root is null ? DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(server) : fingerprint);
                return root is not null;
            },
        },
    };
}
