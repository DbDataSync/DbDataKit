using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Trust;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace DbDataKit.Web.Trust;

/// <summary>
/// What a server's listener presents and takes: its suite certificate with the issuing key's and the root's, once it holds one, and before that the
/// certificate it served before it joined; a client certificate is asked for, not required, and one that is presented must chain to the suite's root,
/// so a trusted suite peer is known by its certificate and a person's command line still connects without one.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
/// <param name="folder">The server's trust folder.</param>
/// <param name="before">What it serves before it holds a suite certificate.</param>
/// <param name="clock">The clock certificates are checked at.</param>
public sealed class SuiteListener(SuiteTrustFolder folder, Func<X509Certificate2?> before, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private (string Fingerprint, SslStreamCertificateContext Context)? _served;

    /// <summary>The server's trust folder.</summary>
    public SuiteTrustFolder Folder => folder;

    /// <summary>The TLS options of the next connection.</summary>
    public async ValueTask<SslServerAuthenticationOptions> OptionsAsync(CancellationToken ct)
    {
        return new SslServerAuthenticationOptions
        {
            ServerCertificateContext = await ContextAsync(ct).ConfigureAwait(false),
            ClientCertificateRequired = true,
            // a caller with no certificate is a person's command line or a health check, which the routes decide on; a certificate that is presented
            // must chain to the suite's root through an issuing key this server knows. Whether it is revoked, listed and allowed is each route's check
            RemoteCertificateValidationCallback = (_, certificate, chain, _) => certificate is null
                || (folder.Root() is { } root && SuitePeers.ChainProblem(certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()), root,
                    [.. folder.Issuing(), .. SuitePeers.SentBy(chain)], _clock.GetUtcNow()) is null),
        };
    }

    private async ValueTask<SslStreamCertificateContext> ContextAsync(CancellationToken ct)
    {
        var current = folder.Certificate() is { } held ? CertificateFingerprint.Of(held) : "";
        if (current.Length == 0)
            return SslStreamCertificateContext.Create(before() ?? throw new InvalidOperationException("The server has no certificate to serve yet."), null, offline: true);
        if (_served is { } served && served.Fingerprint == current) return served.Context;
        using var credential = await folder.CredentialAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The server's suite certificate is kept without its key.");
        var context = credential.ServerContext();
        _served = (current, context);
        return context;
    }
}

/// <summary>How a server's listener serves with its suite certificate.</summary>
public static class SuiteListeners
{
    /// <summary>The listener presents the server's suite certificate (<see cref="SuiteListener"/>), at each handshake the one it holds then.</summary>
    public static ListenOptions UseSuiteHttps(this ListenOptions listen, SuiteListener suite) =>
        listen.UseHttps(new TlsHandshakeCallbackOptions { OnConnection = context => suite.OptionsAsync(context.CancellationToken) });

    /// <summary>As <see cref="UseSuiteHttps(ListenOptions, SuiteListener)"/>, serving <paramref name="before"/> until the server holds a suite certificate.</summary>
    public static ListenOptions UseSuiteHttps(this ListenOptions listen, SuiteTrustFolder folder, ServedCertificate before) =>
        listen.UseSuiteHttps(new SuiteListener(folder, () => before.Current));
}

/// <summary>
/// Who called, by the suite certificate the caller's TLS handshake presented: the check of <see cref="SuitePeers.CheckCaller"/>, made once per request.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
public static class SuiteCallers
{
    private const string ItemKey = "dbdatakit.suite.caller";

    /// <summary>The check of the caller's certificate; null when the caller presented none.</summary>
    public static SuitePeerCheck? SuiteCaller(this HttpContext context, SuiteTrustFolder folder)
    {
        if (context.Items.TryGetValue(ItemKey, out var kept)) return kept as SuitePeerCheck;
        var certificate = context.Connection.ClientCertificate;
        var check = certificate is null ? null : folder.Peers()?.CheckCaller(certificate) ?? new SuitePeerCheck(null, "this server holds no suite root yet");
        context.Items[ItemKey] = check;
        return check;
    }
}

/// <summary>An area of a server that trusted suite peers other than the console may call, and the role such a call has there.</summary>
/// <param name="Area">The area as the policy names it in a rule's <c>areas</c> (<c>data</c>, <c>lineage</c>).</param>
/// <param name="Role">What the caller may do in the area: the role its call is given.</param>
public sealed record PeerArea(string Area, ServerRole Role);

/// <summary>What <see cref="SuiteAccess.Decide"/> answered: a refusal (its status and why), a peer's call the policy allows, or a console's call whose token is checked next.</summary>
public sealed record SuiteAccessResult(int Status, string? Problem, ValidatedToken? Peer)
{
    public bool Refused => Problem is not null;
}

/// <summary>
/// Who may call a server's management API, by the suite certificate of the connection. The console calls with its token, which is taken only from the
/// console's own certificate, so a token taken from the console cannot be spent from another connection. Any other trusted suite peer calls without a
/// token: its call is allowed only in an area the server names for the path (<see cref="PeerArea"/>) and only when the published policy lets the peer's
/// kind and group call this server's kind and group in that area. A caller with no certificate, or one that is refused, is refused.
/// <code>
/// rules:
///   - caller: runner/eu
///     call: gateway/main
///     areas: [data, lineage]    # a Runner of group eu tells the Gateways of group main of changed data and reads their lineage
/// </code>
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
/// <param name="folder">The server's trust folder: its root, its certificate and its policy.</param>
/// <param name="areas">The area of a request's path that peers may call, or null for a path only the console calls.</param>
/// <param name="clock">The time a policy's age is judged by.</param>
public sealed class SuiteAccess(SuiteTrustFolder folder, Func<HttpContext, PeerArea?>? areas = null, TimeProvider? clock = null)
{
    public SuiteTrustFolder Folder => folder;

    /// <summary>The decision for a request; <paramref name="hasToken"/> says whether it carried a token.</summary>
    public SuiteAccessResult Decide(HttpContext context, bool hasToken)
    {
        var check = context.SuiteCaller(folder);
        if (check is null) return new(StatusCodes.Status401Unauthorized, "the call presented no suite certificate", null);
        if (!check.Ok) return new(StatusCodes.Status401Unauthorized, $"the caller's certificate was refused: {check.Problem}", null);
        var peer = check.Peer!;
        if (peer.Kind == SuiteKinds.Console)
            return hasToken ? new(0, null, null) : new(StatusCodes.Status401Unauthorized, "the console's call carried no token", null);
        if (hasToken) return new(StatusCodes.Status401Unauthorized, $"{peer} is not the console, and only the console's calls carry a token", null);
        if (areas?.Invoke(context) is not { } area)
            return new(StatusCodes.Status403Forbidden, $"{peer} may not call {context.Request.Path}: only the console calls it", null);
        PublishedPolicy? policy;
        try { policy = folder.Policy(); }
        catch (PublishedPolicyException ex) { return new(StatusCodes.Status403Forbidden, ex.Message, null); }
        if (policy is null) return new(StatusCodes.Status403Forbidden, "this server holds no policy from the console, so it takes no call from a trusted suite peer", null);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (policy.Expired(now) is { } expired) return new(StatusCodes.Status403Forbidden, expired, null);
        using var own = folder.Certificate();
        if (own is null || SuiteCertificates.NameOf(own) is not { } self) return new(StatusCodes.Status403Forbidden, "this server holds no suite certificate", null);
        if (!policy.Policy.MayCall(peer, self, area.Area))
            return new(StatusCodes.Status403Forbidden, $"the policy does not let {peer.Kind} group {peer.Group ?? "(none)"} call the area {area.Area} of {self.Kind} group {self.Group ?? "(none)"}", null);
        var client = new TrustedTokenIssuer(peer.ToString(), peer.ToString(), [], area.Role, ClientKind.Server);
        return new(0, null, new ValidatedToken(client, peer.Instance, $"{peer.Kind} {peer.Instance}", false, area.Role, new Dictionary<string, ServerRole>(), "peer:" + peer.Instance, now, now));
    }
}

/// <summary>
/// The console a server takes tokens from: a token's key is the management key its header carries, which the policy key of the server's key list
/// signed for an hour and which names the token's issuer (<see cref="ManagementKey"/>), and the most the console may grant here is the role ceiling of
/// the join token this server joined with, which the signed policy it holds lists by its name (<see cref="PublishedPolicy.CeilingOf"/>). A server that
/// holds no root, no key list or no certificate takes no token, and one whose policy lists no ceiling for it takes none above no role.
/// Design: docs/suite-trust.md#the-consoles-management-key
/// </summary>
public sealed class PolicyConsoles(SuiteTrustFolder folder, TimeProvider? clock = null) : ITrustedTokenIssuers
{
    /// <summary>The name the console has in a server's audit and logs.</summary>
    public const string Name = "console";

    // the management key checked last, with the key list it was checked by: the console signs every token with the same key for 40 minutes, so its
    // signature and chain are checked once, and again when a newer key list arrives
    private sealed record Checked(string Text, long Keys, ManagementKey Key);

    private volatile Checked? _last;

    /// <summary>The console as the server knows it without a token: its ceiling here and no key, so nothing verifies with it.</summary>
    public TrustedTokenIssuer? Find(string clientId) => Ceiling() is { } ceiling ? new TrustedTokenIssuer(clientId, Name, [], ceiling) : null;

    public TrustedTokenIssuer? Find(string clientId, string? managementKey)
    {
        if (string.IsNullOrEmpty(managementKey) || Ceiling() is not { } ceiling) return null;
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        SuiteKeyList? keys;
        try { keys = folder.Keys(); }
        // recovery: a key list that does not read names no policy key, so the token is refused as one of an unknown issuer
        catch (SuiteKeyListException) { return null; }
        var key = _last is { } last && last.Text == managementKey && last.Keys == (keys?.Number ?? 0) ? last.Key : null;
        if (key is null)
        {
            using var root = folder.Root();
            if (root is null) return null;
            try { key = ManagementKey.Verify(managementKey, root, keys, now); }
            // recovery: a key the suite's signer did not sign with a listed policy key is no console's; the token is refused as one of an unknown issuer
            catch (ManagementKeyException) { return null; }
            _last = new Checked(managementKey, keys?.Number ?? 0, key);
        }
        if (key.NotAfter + SuiteClock.Tolerance < now || key.Console != clientId) return null;
        return new TrustedTokenIssuer(clientId, Name, key.PublicKey, ceiling);
    }

    // the server's own ceiling, as the signed policy it holds lists it by the name its certificate carries: none with no certificate, and empty (so no
    // token is taken) with no policy, one that does not read, or no entry for the name
    private ServerRole? Ceiling()
    {
        using var own = folder.Certificate();
        if (own is null || SuiteCertificates.NameOf(own) is not { } name) return null;
        PublishedPolicy? policy;
        try { policy = folder.Policy(); }
        // recovery: a policy that does not read lists no ceiling, so the server takes no token of the console until it holds one that does
        catch (PublishedPolicyException) { return ServerRole.None; }
        return policy is not null && ServerRoles.TryParse(policy.CeilingOf(name), out var ceiling) ? ceiling : ServerRole.None;
    }
}
