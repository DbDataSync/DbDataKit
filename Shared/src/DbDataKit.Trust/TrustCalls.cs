using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust;

/// <summary>The console's routes a part calls with its suite certificate.</summary>
public static class TrustPaths
{
    /// <summary>A new certificate for a new key, in place of the one the part presents.</summary>
    public const string Renew = "/api/v1/trust/renew";

    /// <summary>The newest trust bundle.</summary>
    public const string Bundle = "/api/v1/trust/bundle";
}

/// <summary>
/// A part's call to the console, which carries its own proof: the part's current certificate, the time, a new key's certificate request for a renewal,
/// and a signature over all of it with the part's current key. The proof stands where the console's own TLS is ended in front of it (the host's front on
/// Windows), so a renewal works on every install.
/// </summary>
/// <param name="Certificate">The part's current certificate, base64 DER.</param>
/// <param name="Time">When the call was made (ISO 8601); the console takes a call made within <see cref="TrustCallProof.MaxSkew"/> of its clock.</param>
/// <param name="Request">For a renewal, the new key's PKCS#10 request, base64 DER; null otherwise.</param>
/// <param name="Signature">The base64 signature of <see cref="TrustCallProof.Text"/> with the part's current key.</param>
public sealed record TrustCall(string? Certificate, string? Time, string? Request, string? Signature);

/// <summary>The console's answer: a renewed certificate and the root it chains to (for a renewal), and the signed trust bundle.</summary>
/// <param name="Certificate">The new certificate, base64 DER; null for a bundle call.</param>
/// <param name="Authority">The suite's root, base64 DER.</param>
/// <param name="Bundle">The trust bundle, as <see cref="TrustBundle.Sign"/> made it.</param>
public sealed record TrustAnswer(string? Certificate, string? Authority, string? Bundle);

/// <summary>What a part's call signs.</summary>
public static class TrustCallProof
{
    public const string Version = "dbdatakit-trust-v1";

    /// <summary>How far a call's time may be from the console's clock.</summary>
    public static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(5);

    /// <summary>The text signed for a call to <paramref name="path"/>: it names the authority's root, so a call made for one suite is refused by another.</summary>
    public static byte[] Text(string path, string authorityFingerprint, string time, string? request) =>
        Encoding.UTF8.GetBytes(string.Join('\n', Version, path, authorityFingerprint, time,
            request is null ? "" : Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(request)))));

    /// <summary>A call to <paramref name="path"/> signed with <paramref name="credential"/>.</summary>
    public static TrustCall Make(SuiteCredential credential, string path, DateTimeOffset now, byte[]? request)
    {
        var time = now.ToString("O", CultureInfo.InvariantCulture);
        var text = request is null ? null : Convert.ToBase64String(request);
        return new TrustCall(Convert.ToBase64String(credential.Certificate.RawData), time, text,
            Convert.ToBase64String(credential.Sign(Text(path, CertificateFingerprint.Of(credential.Root), time, text))));
    }
}

/// <summary>A call to the console about the part's certificate that did not succeed; <see cref="Refused"/> when the console answered no.</summary>
public sealed class SuiteTrustException(string message, bool refused, Exception? inner = null) : Exception(message, inner)
{
    public bool Refused { get; } = refused;
}

/// <summary>
/// The part's half of keeping its trust: it renews its certificate from <see cref="SuiteCredential.RenewBefore"/> before its end, with a new key, and
/// fetches the newest trust bundle, both from the console it joined. <see cref="RunOnceAsync"/> is one pass; the part's host runs it at the start and
/// every <see cref="Interval"/>.
/// Design: docs/suite-trust.md#renewal
/// </summary>
/// <param name="folder">The part's trust folder.</param>
/// <param name="console">The console's address and the HTTP handler a call to it goes through; null while the part has joined none.</param>
/// <param name="clock">The clock.</param>
public sealed class SuiteTrustKeeper(SuiteTrustFolder folder, Func<(Uri Console, HttpMessageHandler Handler)?> console, TimeProvider? clock = null)
{
    /// <summary>How often a part fetches the bundle and checks whether its certificate is due.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>What the last pass found: null when it finished, else why not.</summary>
    public string? Problem { get; private set; }

    /// <summary>One pass: renews when due, else fetches the bundle. Nothing when the part has no certificate or no console.</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var credential = await folder.CredentialAsync(ct);
            if (credential is null || console() is not { } target) return;
            var now = _clock.GetUtcNow();
            if (credential.RenewalDue(now)) await RenewAsync(credential, target, now, ct);
            else await FetchBundleAsync(credential, target, now, ct);
            Problem = null;
        }
        catch (Exception ex) when (ex is SuiteTrustException or TrustBundleException or InvalidDataException or IOException)
        {
            Problem = ex.Message;
            throw;
        }
    }

    private async Task RenewAsync(SuiteCredential credential, (Uri Console, HttpMessageHandler Handler) target, DateTimeOffset now, CancellationToken ct)
    {
        using var key = SuiteCredential.NewKey();
        var answer = await PostAsync(target, TrustPaths.Renew, TrustCallProof.Make(credential, TrustPaths.Renew, now, SuiteCredential.Request(key)), ct);
        X509Certificate2 issued, root;
        try
        {
            issued = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Certificate ?? ""));
            root = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Authority ?? ""));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new SuiteTrustException($"{Text(target.Console)} answered the renewal with something that is not a certificate.", refused: false, ex);
        }
        using (issued)
        using (root)
        {
            if (CertificateFingerprint.Of(root) != CertificateFingerprint.Of(credential.Root))
                throw new SuiteTrustException($"{Text(target.Console)} renewed the certificate under another authority than this part's; join the part to the console again.", refused: false);
            if (!new SuitePeers(root, clock: _clock).Check(issued).Ok || SuiteCertificates.NameOf(issued) != credential.Name)
                throw new SuiteTrustException($"{Text(target.Console)} answered the renewal with a certificate that is not this part's.", refused: false);
            await folder.KeepAsync(key, issued, root, ct);
        }
        if (answer.Bundle is { } bundle) folder.KeepBundle(bundle, $"from {Text(target.Console)}");
    }

    private async Task FetchBundleAsync(SuiteCredential credential, (Uri Console, HttpMessageHandler Handler) target, DateTimeOffset now, CancellationToken ct)
    {
        var answer = await PostAsync(target, TrustPaths.Bundle, TrustCallProof.Make(credential, TrustPaths.Bundle, now, null), ct);
        if (answer.Bundle is { } bundle) folder.KeepBundle(bundle, $"from {Text(target.Console)}");
    }

    private static async Task<TrustAnswer> PostAsync((Uri Console, HttpMessageHandler Handler) target, string path, TrustCall call, CancellationToken ct)
    {
        using var http = new HttpClient(target.Handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        HttpResponseMessage response;
        try { response = await http.PostAsJsonAsync(new Uri(target.Console, path), call, Json, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new SuiteTrustException($"{Text(target.Console)} could not be reached ({ex.GetType().Name}).", refused: false, ex);
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string? said = null;
                try { said = (await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct)).GetProperty("error").GetString(); }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or KeyNotFoundException or InvalidOperationException) { /* the status says enough */ }
                throw new SuiteTrustException($"{Text(target.Console)} refused: {said ?? $"it answered {(int)response.StatusCode}"}", refused: true);
            }
            try { return await response.Content.ReadFromJsonAsync<TrustAnswer>(Json, ct) ?? throw new JsonException("empty"); }
            catch (JsonException ex) { throw new SuiteTrustException($"{Text(target.Console)} answered with something that is not a trust answer.", refused: false, ex); }
        }
    }

    private static string Text(Uri console) => "The console at " + console.GetLeftPart(UriPartial.Authority);
}

/// <summary>A call the console took: the part and its current certificate, and a renewal's request (DER).</summary>
public sealed record TrustCaller(SuiteName Name, X509Certificate2 Certificate, byte[]? Request);

/// <summary>The console's check of a part's call: the certificate is a part's of this suite and not revoked, the time is near, the signature holds.</summary>
public static class TrustCallCheck
{
    /// <summary>The caller, or null with <paramref name="problem"/> saying why the call is refused.</summary>
    public static TrustCaller? Check(TrustCall call, string path, SuitePeers peers, DateTimeOffset now, out string? problem)
    {
        X509Certificate2 certificate;
        byte[] signature;
        byte[]? request;
        try
        {
            certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(call.Certificate ?? ""));
            signature = Convert.FromBase64String(call.Signature ?? "");
            request = call.Request is null ? null : Convert.FromBase64String(call.Request);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            problem = "the call's certificate, request or signature is not base64 of what it should be";
            return null;
        }
        if (!DateTimeOffset.TryParse(call.Time, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) || (time - now).Duration() > TrustCallProof.MaxSkew)
        {
            certificate.Dispose();
            problem = $"the call's time is missing or more than {TrustCallProof.MaxSkew.TotalMinutes:0} minutes from the console's clock ({now:u})";
            return null;
        }
        var check = peers.Check(certificate);
        if (!check.Ok)
        {
            certificate.Dispose();
            problem = check.Problem;
            return null;
        }
        if (!SuiteCredential.Verify(certificate, TrustCallProof.Text(path, CertificateFingerprint.Of(peers.Root), call.Time!, call.Request), signature))
        {
            certificate.Dispose();
            problem = $"the call is not signed with the key of {check.Peer}'s certificate";
            return null;
        }
        problem = null;
        return new TrustCaller(check.Peer!, certificate, request);
    }
}
