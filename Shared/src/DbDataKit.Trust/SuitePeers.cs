using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Trust;

/// <summary>A certificate the console revoked: its serial (upper-case hex, as a certificate's <c>SerialNumber</c> gives it), the part it named, and its end, after which it leaves the list.</summary>
public sealed record RevokedCertificate(string Serial, string Name, DateTimeOffset Until);

/// <summary>Which parts a listener or a client takes: the kinds, and the groups (any group when null). Null in a check takes any part of the suite.</summary>
/// <param name="Kinds">The kinds taken.</param>
/// <param name="Groups">The groups taken; null for any.</param>
public sealed record SuiteExpectation(IReadOnlyList<string> Kinds, IReadOnlyList<string>? Groups = null)
{
    public static SuiteExpectation Of(params string[] kinds) => new(kinds);

    public string Describe() => string.Join(" or ", Kinds) + (Groups is { Count: > 0 } g ? " of group " + string.Join(" or ", g) : "");
}

/// <summary>What a check of a peer found: the part it is, or why it is refused.</summary>
public sealed record SuitePeerCheck(SuiteName? Peer, string? Problem)
{
    public bool Ok => Peer is not null && Problem is null;
}

/// <summary>
/// The one check of a peer's certificate that every listener and client of a call between parts uses: the certificate chains to the suite's root and to
/// nothing else, is valid now, may be used for client and server, names one part, is not on the revocation list, and is of a kind and group the caller
/// takes. A listener hands <see cref="ValidateClient"/> to Kestrel's <c>ClientCertificateValidation</c>; a client hands <see cref="ValidateServer"/> to
/// <see cref="SslClientAuthenticationOptions.RemoteCertificateValidationCallback"/>. The host name a client asked for is not checked: the suite name is.
/// Design: docs/suite-trust.md#every-call-between-parts
/// </summary>
/// <param name="root">The suite's root.</param>
/// <param name="revoked">The revocation list as the part holds it now (from its trust bundle); read at each check.</param>
/// <param name="clock">The time a certificate's validity is checked at.</param>
public sealed class SuitePeers(X509Certificate2 root, Func<IReadOnlyCollection<RevokedCertificate>>? revoked = null, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The suite's root this check trusts.</summary>
    public X509Certificate2 Root => root;

    /// <summary>Checks <paramref name="peer"/>; <paramref name="expect"/> null takes any part.</summary>
    public SuitePeerCheck Check(X509Certificate2? peer, SuiteExpectation? expect = null)
    {
        if (peer is null) return new(null, "it presented no certificate");
        var now = _clock.GetUtcNow();
        using (var chain = new X509Chain())
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationTime = now.UtcDateTime;
            chain.ChainPolicy.VerificationTimeIgnored = false;
            if (!chain.Build(peer) || chain.ChainElements.Count != 2 || !chain.ChainElements[^1].Certificate.RawData.AsSpan().SequenceEqual(root.RawData))
            {
                var status = chain.ChainStatus.Select(s => s.Status).Where(s => s != X509ChainStatusFlags.NoError).ToList();
                return new(null, status.Contains(X509ChainStatusFlags.NotTimeValid)
                    ? $"its certificate is not valid at {now:u} (valid {peer.NotBefore.ToUniversalTime():u} to {peer.NotAfter.ToUniversalTime():u})"
                    : "its certificate was not issued by this suite's authority" + (status.Count > 0 ? $" ({string.Join(", ", status)})" : ""));
            }
        }
        if (!SuiteCertificates.ForClientAndServer(peer)) return new(null, "its certificate is not for client and server use");
        if (SuiteCertificates.NameOf(peer) is not { } name) return new(null, "its certificate names no part of the suite");
        var serial = peer.SerialNumber;
        if ((revoked?.Invoke() ?? []).Any(r => string.Equals(r.Serial, serial, StringComparison.OrdinalIgnoreCase)))
            return new(name, $"the certificate of {name} was revoked (the console forgot that part)");
        if (expect is not null && (!expect.Kinds.Contains(name.Kind) || (expect.Groups is { } groups && !groups.Contains(name.Group ?? ""))))
            return new(name, $"{name} is not a part this end takes ({expect.Describe()})");
        return new(name, null);
    }

    /// <summary>For Kestrel's <c>ClientCertificateValidation</c>: takes a client of <paramref name="expect"/>, whatever the platform's own chain said.</summary>
    public Func<X509Certificate2, X509Chain?, SslPolicyErrors, bool> ValidateClient(SuiteExpectation? expect = null, Action<SuitePeerCheck>? observe = null) =>
        (certificate, _, _) =>
        {
            var check = Check(certificate, expect);
            observe?.Invoke(check);
            return check.Ok;
        };

    /// <summary>For a client's <see cref="SslClientAuthenticationOptions.RemoteCertificateValidationCallback"/>: takes a server of <paramref name="expect"/>.</summary>
    public RemoteCertificateValidationCallback ValidateServer(SuiteExpectation? expect = null, Action<SuitePeerCheck>? observe = null) =>
        (_, certificate, _, _) =>
        {
            var check = Check(certificate is null ? null : certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()), expect);
            observe?.Invoke(check);
            return check.Ok;
        };

    /// <summary>
    /// The TLS options of a client that calls another part with <paramref name="credential"/> and takes only a server of <paramref name="expect"/>. The
    /// caller disposes the certificate in <see cref="SslClientAuthenticationOptions.ClientCertificates"/> with the connection's handler.
    /// </summary>
    public SslClientAuthenticationOptions ClientOptions(SuiteCredential credential, SuiteExpectation? expect = null, Action<SuitePeerCheck>? observe = null) => new()
    {
        ClientCertificates = [credential.WithKey()],
        RemoteCertificateValidationCallback = ValidateServer(expect, observe),
    };
}
