using System.Security.Cryptography;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Trust;

/// <summary>A certificate the console revoked: its serial (upper-case hex, as a certificate's <c>SerialNumber</c> gives it), the peer it named, and its end, after which it leaves the list.</summary>
public sealed record RevokedCertificate(string Serial, string Name, DateTimeOffset Until);

/// <summary>Which peers a listener or a client takes: the kinds, and the groups (any group when null). Null in a check takes any peer of the suite.</summary>
/// <param name="Kinds">The kinds taken.</param>
/// <param name="Groups">The groups taken; null for any.</param>
/// <param name="Instance">The one instance taken; null for any instance of those kinds and groups.</param>
public sealed record SuiteExpectation(IReadOnlyList<string> Kinds, IReadOnlyList<string>? Groups = null, string? Instance = null)
{
    public static SuiteExpectation Of(params string[] kinds) => new(kinds);

    /// <summary>
    /// Exactly one kind and the group its name carries (<see cref="SuiteKinds.NameGroup"/>): what an outbound call names. A kind named without a group (the
    /// console, a host, a Workspace) takes the empty group whatever group is given; a grouped kind given none takes its default group.
    /// </summary>
    public static SuiteExpectation Exactly(string kind, string? group) => new([kind], [SuiteKinds.NameGroup(kind, group) ?? ""]);

    /// <summary>Exactly one peer: its kind, its group and its instance, for a call to a server named by the console's list of joined servers.</summary>
    public static SuiteExpectation Exactly(SuiteName peer)
    {
        ArgumentNullException.ThrowIfNull(peer);
        return new([peer.Kind], [peer.Group ?? ""], peer.Instance);
    }

    public string Describe() => string.Join(" or ", Kinds) + (Groups is { Count: > 0 } g ? " of group " + string.Join(" or ", g) : "") + (Instance is { } i ? ", instance " + i : "");
}

/// <summary>What a check of a peer found: the peer it is, or why it is refused.</summary>
public sealed record SuitePeerCheck(SuiteName? Peer, string? Problem)
{
    public bool Ok => Peer is not null && Problem is null;
}

/// <summary>
/// The one check of a peer's certificate that every listener and client of a call between peers uses: the certificate chains to the suite's root and to
/// nothing else, is valid now, may be used for client and server, names one peer of the root's trust domain, is not on the revocation list, and is of a kind and group the caller
/// takes. A listener hands <see cref="ValidateClient"/> to Kestrel's <c>ClientCertificateValidation</c>; a client hands <see cref="ValidateServer"/> to
/// <see cref="SslClientAuthenticationOptions.RemoteCertificateValidationCallback"/>. The host name a client asked for is not checked: the suite name is.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
/// <param name="root">The suite's root.</param>
/// <param name="issuing">The issuing keys' certificates the peer knows (from its join, its renewal and its published policy); a peer's certificate
/// chains through one of them or through one its TLS handshake sent.</param>
/// <param name="revoked">The revocation list as the peer holds it now (from its published policy); read at each check.</param>
/// <param name="clock">The time a certificate's validity is checked at.</param>
/// <param name="issued">The certificates the console published as issued (from the peer's policy); a peer's certificate must be on it, with its
/// fingerprint, serial, kind and group. Null, or a function that returns null (no policy held yet), checks no list.</param>
/// <param name="expired">Why the peer's policy is past its staleness ceiling, or null while it is not: a listener then refuses every peer but the console.</param>
/// <param name="keys">The key list the peer holds (<see cref="SuiteKeyList"/>), or null while it holds none: every peer's certificate, the console's
/// included, must chain through the issuing key it names, so a certificate made with an issuing key that was replaced is refused even when its serial
/// was copied from the list of issued certificates.</param>
public sealed class SuitePeers(X509Certificate2 root, Func<IReadOnlyCollection<X509Certificate2>>? issuing = null, Func<IReadOnlyCollection<RevokedCertificate>>? revoked = null,
    TimeProvider? clock = null, Func<IReadOnlyCollection<IssuedCertificate>?>? issued = null, Func<string?>? expired = null,
    Func<SuiteKeyList?>? keys = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly string? _domain = SuiteCertificates.TrustDomainOf(root);

    /// <summary>The suite's root this check trusts.</summary>
    public X509Certificate2 Root => root;

    /// <summary>Checks <paramref name="peer"/>; <paramref name="expect"/> null takes any peer.</summary>
    public SuitePeerCheck Check(X509Certificate2? peer, SuiteExpectation? expect = null, IEnumerable<X509Certificate2>? sent = null)
    {
        if (peer is null) return new(null, "it presented no certificate");
        var now = _clock.GetUtcNow();
        if (Chain(peer, root, [.. issuing?.Invoke() ?? [], .. sent ?? []], now, length: 3, out var through) is { } chainProblem) return new(null, chainProblem);
        if (!SuiteCertificates.ForClientAndServer(peer)) return new(null, "its certificate is not for client and server use");
        if (SuiteCertificates.ReadName(peer, out var nameProblem) is not { } name) return new(null, nameProblem);
        if (name.Domain != _domain)
            return new(null, $"its certificate names {name}, of the trust domain {name.Domain}, and this suite's root is of the trust domain {_domain ?? "(none)"}");
        // the console's certificate too: a peer that holds an older list reads the newer one from the console's listener for peers, where the root's
        // signature proves it, before it calls the console (SuiteTrustKeeper)
        if (keys is not null)
        {
            SuiteKeyList? held;
            try { held = keys(); }
            // recovery: a key list that does not read refuses the peer, with the message every check that needs the list gives
            catch (SuiteKeyListException ex) { return new(name, ex.Message); }
            if (held is null) return new(name, SuiteKeyList.NoneHeld);
            if (!held.ListsIssuing(through!)) return new(name, $"the certificate of {name} was issued by the issuing key {DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(through!)[..16]}, which {held.Describe()} does not name: the key was replaced, and the peer renews its certificate at its next check");
        }
        var serial = peer.SerialNumber;
        if ((revoked?.Invoke() ?? []).Any(r => string.Equals(r.Serial, serial, StringComparison.OrdinalIgnoreCase)))
            return new(name, $"the certificate of {name} was revoked (the console forgot that peer)");
        if (issued?.Invoke() is { } list && !IssuedCertificate.Lists(list, peer, name))
            return new(name, $"the certificate of {name} (serial {serial}, sha256:{DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(peer)}) is not on the console's published list of issued certificates");
        if (expect is not null && (!expect.Kinds.Contains(name.Kind) || (expect.Groups is { } groups && !groups.Contains(name.Group ?? "")) || (expect.Instance is { } instance && name.Instance != instance)))
            return new(name, $"{name} is not a peer this end takes ({expect.Describe()})");
        return new(name, null);
    }

    /// <summary>
    /// Checks a caller of this peer's listener: <see cref="Check"/>, and while this peer's policy is past its staleness ceiling, every caller but the
    /// console is refused, so a peer cut off from the console stops honouring rules that may have been removed.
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
    /// which names its kinds and its groups (<see cref="SuiteExpectation.Exactly(string, string?)"/>); an expectation of any group is refused, so no call trusts a server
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
    /// The TLS options of a client that calls another peer with <paramref name="credential"/> and takes only a server of <paramref name="expect"/>. The
    /// certificate goes with its chain, so the server needs only the root.
    /// </summary>
    public SslClientAuthenticationOptions ClientOptions(SuiteCredential credential, SuiteExpectation expect, Action<SuitePeerCheck>? observe = null) => new()
    {
        ClientCertificateContext = credential.ServerContext(),
        RemoteCertificateValidationCallback = ValidateServer(expect, observe),
    };

    /// <summary>
    /// Null when <paramref name="peer"/>, a peer's certificate, chains to <paramref name="root"/> through one of <paramref name="extra"/> and is valid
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
    /// certificates in all (3: a peer's, through an issuing key's; 2: one the root signed itself), with every certificate valid then; otherwise why not.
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
/// A joining peer's check of the console it joins, by the root's fingerprint the join command names. TLS never sends a root (the platform trims a
/// self-signed certificate from the chain a listener sends), so the peer first reads the root from the console's listener for peers
/// (<see cref="RootPath"/>), takes it only when its fingerprint is the one named, and then checks every call's chain against it. Reading the root
/// sends nothing: the root is public, and its fingerprint is what proves it.
/// Design: docs/suite-trust.md#joining
/// </summary>
public static class SuiteRootPin
{
    /// <summary>The route of the console's listener for peers that answers the suite's root certificate, PEM, to anyone.</summary>
    public const string RootPath = "/api/v1/trust/root";

    /// <summary>The root the handshake's certificates hold with <paramref name="fingerprint"/>, when the server's certificate chains to it; otherwise null.</summary>
    public static X509Certificate2? Find(X509Certificate2 server, X509Chain? chain, string fingerprint, DateTimeOffset now)
    {
        var sent = SuitePeers.Sent(chain).Append(server).ToList();
        var root = sent.FirstOrDefault(c => DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(c) == fingerprint && c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData));
        return root is not null && SuitePeers.Chain(server, root, sent, now, length: 3) is null ? root : null;
    }

    /// <summary>
    /// Reads the suite's root from the console at <paramref name="console"/> through <paramref name="handler"/> (one that takes any server, made by
    /// <see cref="Reader"/>, so the root can be read before it is known), and returns it when its SHA-256 is <paramref name="fingerprint"/>. Throws
    /// <see cref="SuiteRootException"/> naming the fingerprint it found otherwise; the network's own errors (<see cref="System.Net.Http.HttpRequestException"/>,
    /// <see cref="TaskCanceledException"/>) pass through.
    /// </summary>
    public static async Task<X509Certificate2> FetchAsync(Uri console, string fingerprint, System.Net.Http.HttpMessageHandler handler, TimeSpan timeout, CancellationToken ct)
    {
        using var http = new System.Net.Http.HttpClient(handler, disposeHandler: false) { Timeout = timeout };
        using var response = await http.GetAsync(new Uri(console, RootPath), ct);
        if (!response.IsSuccessStatusCode)
            throw new SuiteRootException($"answered {(int)response.StatusCode} for the suite's root at {RootPath}, so it is not a console's listener for peers", null);
        var text = await response.Content.ReadAsStringAsync(ct);
        X509Certificate2 root;
        try { root = X509Certificate2.CreateFromPem(text.Length > 16384 ? text[..16384] : text); }
        catch (CryptographicException ex) { throw new SuiteRootException("answered something that is not a certificate for the suite's root", null, ex); }
        var found = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(root);
        if (found != fingerprint || !root.SubjectName.RawData.AsSpan().SequenceEqual(root.IssuerName.RawData))
        {
            root.Dispose();
            throw new SuiteRootException($"gave the suite's root sha256:{found}, which is not the root the command named", found);
        }
        return root;
    }

    /// <summary>The handler that reads the root: it takes any server, since the root's own fingerprint proves what it reads, and it sends nothing else.</summary>
    public static System.Net.Http.SocketsHttpHandler Reader() => new()
    {
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null },
    };

    /// <summary>
    /// An HTTP handler that takes only a server whose certificate chains to <paramref name="root"/>, and tells <paramref name="observe"/> the
    /// fingerprint of the certificate it was shown when it does not.
    /// </summary>
    public static System.Net.Http.SocketsHttpHandler Socket(X509Certificate2 root, Action<string>? observe = null, TimeProvider? clock = null) => Socket(root, null, observe, clock);

    /// <summary>As the other overload, taking only a peer of <paramref name="kind"/> (any kind when null): what a person's command line expects of the server it names.</summary>
    public static System.Net.Http.SocketsHttpHandler Socket(X509Certificate2 root, string? kind, Action<string>? observe = null, TimeProvider? clock = null) => new()
    {
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, chain, _) =>
            {
                if (certificate is null) return false;
                var server = certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                var good = SuitePeers.Chain(server, root, SuitePeers.Sent(chain).Append(root), (clock ?? TimeProvider.System).GetUtcNow(), length: 3) is null
                    && (kind is null || SuiteCertificates.NameOf(server)?.Kind == kind);
                if (!good) observe?.Invoke(DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(server));
                return good;
            },
        },
    };
}

/// <summary>The suite's root a console gave is not the one a join command named, or could not be read; <see cref="Found"/> is the fingerprint it gave.</summary>
public sealed class SuiteRootException(string message, string? found, Exception? inner = null) : Exception(message, inner)
{
    public string? Found { get; } = found;
}
