using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust;

/// <summary>The console's routes a part calls about its trust, on the console's listener for parts.</summary>
public static class TrustPaths
{
    /// <summary>A new certificate for the caller's name, over mutual TLS with its current one.</summary>
    public const string Renew = "/api/v1/trust/renew";

    /// <summary>The newest published policy, over mutual TLS with the caller's certificate.</summary>
    public const string Policy = "/api/v1/trust/policy";

    /// <summary>A server's route the console pushes a new policy to: the policy is signed, so the route takes it from anyone and keeps only a good one.</summary>
    public const string Push = "/api/v1/trust/policy";
}

/// <summary>A part's call about its trust.</summary>
/// <param name="Request">For a renewal: a PKCS#10 request (base64 DER) for the part's new key.</param>
/// <param name="Held">The number of the published policy the part holds; null when it holds none. A console that sees a number above its own was
/// restored from a backup.</param>
public sealed record TrustCall(string? Request, long? Held);

/// <summary>The console's answer: a renewed certificate with the issuing key's certificate and the root (for a renewal), and the published policy.</summary>
/// <param name="Certificate">The new certificate, base64 DER; null for a policy call.</param>
/// <param name="Issuing">The issuing key's certificate it was issued under, base64 DER.</param>
/// <param name="Authority">The suite's root, base64 DER.</param>
/// <param name="Policy">The published policy, as <see cref="PublishedPolicy.Sign"/> made it; null while the console has none to give.</param>
public sealed record TrustAnswer(string? Certificate, string? Issuing, string? Authority, string? Policy);

/// <summary>A call to the console about the part's certificate that did not succeed; <see cref="Refused"/> when the console answered no.</summary>
public sealed class SuiteTrustException(string message, bool refused, Exception? inner = null) : Exception(message, inner)
{
    public bool Refused { get; } = refused;
}

/// <summary>
/// The part's half of keeping its trust: it renews its certificate two thirds of the way through its life, with a new key, and fetches the newest
/// published policy, both from the console it joined, over mutual TLS with its certificate. <see cref="RunOnceAsync"/> is one pass; the part's host
/// runs it at the start and every <see cref="Interval"/>.
/// Design: docs/suite-trust.md#renewal
/// </summary>
/// <param name="folder">The part's trust folder.</param>
/// <param name="console">The console's listener for parts; null while the part has joined none.</param>
/// <param name="handler">The HTTP handler a call goes through, made for the part's credential; null: one that presents the credential and takes only
/// the suite's console (<see cref="Handler"/>).</param>
/// <param name="clock">The clock.</param>
public sealed class SuiteTrustKeeper(SuiteTrustFolder folder, Func<Uri?> console, Func<SuiteCredential, HttpMessageHandler>? handler = null, TimeProvider? clock = null)
{
    /// <summary>How often a part fetches the policy and checks whether its certificate is due.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>What the last pass found: null when it finished with a current policy, else why not.</summary>
    public string? Problem { get; private set; }

    /// <summary>A handler that presents <paramref name="credential"/> and takes only a console of the suite whose root the part holds.</summary>
    public HttpMessageHandler Handler(SuiteCredential credential) => new SocketsHttpHandler
    {
        SslOptions = (folder.Peers() ?? throw new InvalidDataException("This part holds no suite root.")).ClientOptions(credential, SuiteExpectation.Exactly(SuiteKinds.Console, null)),
    };

    /// <summary>One pass: renews when due or when its issuing key was replaced, else fetches the policy. Nothing when the part has no certificate or no console.</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var credential = await folder.CredentialAsync(ct);
            if (credential is null || console() is not { } target) return;
            using var through = (handler ?? Handler)(credential);
            if (credential.RenewalDue(_clock.GetUtcNow())) await RenewAsync(credential, target, through, ct);
            else
            {
                await FetchPolicyAsync(target, through, ct);
                // issued by a key the console replaced: peers refuse it once their policy no longer lists that key, so it is renewed at once
                if (folder.Listed() is { } listed && !listed.Any(k => k.RawData.AsSpan().SequenceEqual(credential.Issuing.RawData)))
                    await RenewAsync(credential, target, through, ct);
            }
            Problem = folder.PolicyProblem();
        }
        catch (Exception ex) when (ex is SuiteTrustException or PublishedPolicyException or InvalidDataException or IOException)
        {
            Problem = ex.Message;
            throw;
        }
    }

    private async Task RenewAsync(SuiteCredential credential, Uri console, HttpMessageHandler through, CancellationToken ct)
    {
        using var key = SuiteCredential.NewKey();
        var answer = await PostAsync(console, through, TrustPaths.Renew, new TrustCall(Convert.ToBase64String(SuiteCredential.Request(key)), Held()), ct);
        X509Certificate2 issued, issuing, root;
        try
        {
            issued = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Certificate ?? ""));
            issuing = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Issuing ?? ""));
            root = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Authority ?? ""));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new SuiteTrustException($"{Text(console)} answered the renewal with something that is not a certificate.", refused: false, ex);
        }
        using (issued)
        using (issuing)
        using (root)
        {
            if (CertificateFingerprint.Of(root) != CertificateFingerprint.Of(credential.Root))
                throw new SuiteTrustException($"{Text(console)} renewed the certificate under another root than this part's; join the part to the console again.", refused: false);
            if (!new SuitePeers(root, () => [issuing], clock: _clock).Check(issued).Ok || SuiteCertificates.NameOf(issued) != credential.Name)
                throw new SuiteTrustException($"{Text(console)} answered the renewal with a certificate that is not this part's.", refused: false);
            await folder.KeepAsync(key, issued, issuing, root, ct);
        }
        if (answer.Policy is { } policy) folder.KeepPolicy(policy, $"from {Text(console)}");
    }

    private async Task FetchPolicyAsync(Uri console, HttpMessageHandler through, CancellationToken ct)
    {
        var answer = await PostAsync(console, through, TrustPaths.Policy, new TrustCall(null, Held()), ct);
        if (answer.Policy is { } policy) folder.KeepPolicy(policy, $"from {Text(console)}");
    }

    private long? Held()
    {
        try { return folder.Policy()?.Sequence; }
        catch (PublishedPolicyException) { return null; }
    }

    private static async Task<TrustAnswer> PostAsync(Uri console, HttpMessageHandler through, string path, TrustCall call, CancellationToken ct)
    {
        using var http = new HttpClient(through, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        HttpResponseMessage response;
        try { response = await http.PostAsJsonAsync(new Uri(console, path), call, Json, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new SuiteTrustException($"{Text(console)} could not be reached: {ex.Message}", refused: false, ex);
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string? said = null;
                try { said = (await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct)).GetProperty("error").GetString(); }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or KeyNotFoundException or InvalidOperationException) { /* the status says enough */ }
                throw new SuiteTrustException($"{Text(console)} refused: {said ?? $"it answered {(int)response.StatusCode}"}", refused: true);
            }
            try { return await response.Content.ReadFromJsonAsync<TrustAnswer>(Json, ct) ?? throw new JsonException("empty"); }
            catch (JsonException ex) { throw new SuiteTrustException($"{Text(console)} answered with something that is not a trust answer.", refused: false, ex); }
        }
    }

    private static string Text(Uri console) => "The console at " + console.GetLeftPart(UriPartial.Authority);
}
