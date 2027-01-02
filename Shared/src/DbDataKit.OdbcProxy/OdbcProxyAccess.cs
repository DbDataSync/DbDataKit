using System.Security.Cryptography.X509Certificates;
using DbDataKit.Trust;

namespace DbDataKit.OdbcProxy;

/// <summary>
/// Who may read a source of the proxy: a trusted suite peer, known by the suite certificate its TLS handshake presents, whose kind and group the
/// console's published policy lets read that source (a <c>read_source</c> rule). A caller with no certificate, one that does not chain to the suite's
/// root, or a revoked one is refused before the policy is read; so is every caller while the proxy holds no policy or an expired one, and a caller
/// that is not a server (a console, a host, a vault node, a reconciler), whatever the policy says.
/// <code>
/// rules:
///   - caller: runner/eu
///     read_source: sage          # a Runner of group eu reads the source sage
///     proxy: proxy/plant-a       # of the proxies of group plant-a (any proxy when left out)
/// </code>
/// Design: docs/odbc-proxy.md#who-may-read-a-source
/// </summary>
/// <param name="folder">The proxy's trust folder: the suite's root, its own certificate and the policy.</param>
/// <param name="clock">The time certificates and the policy are judged at.</param>
public sealed class OdbcProxyAccess(SuiteTrustFolder folder, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The proxy's trust folder.</summary>
    public SuiteTrustFolder Folder => folder;

    /// <summary>The decision for a read of <paramref name="source"/> by the caller that presented <paramref name="presented"/>.</summary>
    public OdbcProxyAccessResult Decide(X509Certificate? presented, string source)
    {
        if (presented is null) return OdbcProxyAccessResult.Refused(OdbcProxyRules.NoCertificate, "the call presented no suite certificate");
        var check = folder.Peers()?.CheckCaller(presented as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(presented.GetRawCertData()));
        if (check is null) return OdbcProxyAccessResult.Refused(OdbcProxyRules.NotAllowed, "this proxy has not joined a console, so it holds no suite root");
        if (!check.Ok) return OdbcProxyAccessResult.Refused(OdbcProxyRules.NoCertificate, $"the caller's certificate was refused: {check.Problem}");
        var peer = check.Peer!;
        PublishedPolicy? policy;
        try { policy = folder.Policy(); }
        catch (PublishedPolicyException ex) { return OdbcProxyAccessResult.Refused(OdbcProxyRules.NotAllowed, ex.Message); }
        if (policy is null) return OdbcProxyAccessResult.Refused(OdbcProxyRules.NotAllowed, "this proxy holds no policy from the console, so it serves no source");
        if (policy.Expired(_clock.GetUtcNow()) is { } expired) return OdbcProxyAccessResult.Refused(OdbcProxyRules.NotAllowed, expired);
        using var own = folder.Certificate();
        if (own is null || SuiteCertificates.NameOf(own) is not { } self) return OdbcProxyAccessResult.Refused(OdbcProxyRules.NotAllowed, "this proxy holds no suite certificate");
        var caller = new OdbcProxyCaller(peer.ToString(), peer.Kind, peer.Group, peer.Instance, source);
        if (!SuiteKinds.IsServer(peer.Kind))
            return new OdbcProxyAccessResult(caller, OdbcProxyRules.NotAllowed, $"a {peer.Kind} reads no source; only {string.Join(", ", SuiteKinds.Servers)} do");
        return policy.Policy.MayReadSource(peer, self, source)
            ? new OdbcProxyAccessResult(caller, null, null)
            : new OdbcProxyAccessResult(caller, OdbcProxyRules.NotAllowed,
                $"the policy does not let {peer.Kind} group {peer.Group ?? "(none)"} read the source '{source}' of {self.Kind} group {self.Group ?? "(none)"}");
    }
}

/// <summary>A caller the proxy knows by its suite certificate, and the source it asked for.</summary>
/// <param name="Peer">Its suite name (<c>spiffe://suite.example.com/runner/eu/runner-4f2a</c>), recorded with every read.</param>
public sealed record OdbcProxyCaller(string Peer, string Kind, string? Group, string Instance, string Source);

/// <summary>What <see cref="OdbcProxyAccess.Decide"/> answered: the caller, and when refused the rule and why (the message the caller is told).</summary>
public sealed record OdbcProxyAccessResult(OdbcProxyCaller? Caller, string? Rule, string? Problem)
{
    public bool Ok => Rule is null;

    public static OdbcProxyAccessResult Refused(string rule, string problem) => new(null, rule, problem);
}
