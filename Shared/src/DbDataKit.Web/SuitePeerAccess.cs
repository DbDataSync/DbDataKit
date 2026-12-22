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

    /// <summary>
    /// For <see cref="ManagementAuthentication.UseManagementAuthentication"/>: a console's token is taken only from a caller whose certificate is the
    /// console's; the answer is why not, or null.
    /// </summary>
    public static Func<HttpContext, string?> ConsoleOnly(SuiteTrustFolder folder) => context => context.SuiteCaller(folder) switch
    {
        null => "the call presented no suite certificate",
        { Ok: false } refused => $"the caller's certificate was refused: {refused.Problem}",
        { Peer.Kind: not SuiteKinds.Console } other => $"{other.Peer} is not the console",
        _ => null,
    };
}

/// <summary>
/// The console a server takes tokens from, as its policy says: the console's token key comes from the published policy, and the most the console may
/// grant here is the role ceiling of the join token this server joined with, which its own suite certificate carries. A server that holds no policy
/// or no certificate takes no token.
/// Design: docs/suite-trust.md#the-policy
/// </summary>
public sealed class PolicyConsoles(SuiteTrustFolder folder) : IPairedClients
{
    /// <summary>The name the console has in a server's audit and logs.</summary>
    public const string Name = "console";

    public PairedClient? Find(string clientId)
    {
        string? key;
        try { key = folder.Policy()?.ConsoleKey; }
        catch (PublishedPolicyException) { return null; }
        if (key is null || Base64Url.Decode(key) is not { Length: 32 } publicKey || folder.Certificate() is not { } own) return null;
        using (own)
            return ServerRoles.TryParse(SuiteCertificates.CeilingOf(own), out var ceiling) ? new PairedClient(clientId, Name, publicKey, ceiling) : null;
    }
}
