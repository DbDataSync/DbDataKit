using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust;

/// <summary>A trust bundle that is not used; the message names the file (or the answer) and what is wrong.</summary>
public sealed class TrustBundleException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// What the console publishes to every part (<c>trust-bundle/1</c>): the policy and the revocation list, with the time it was made and the authority's
/// fingerprint, signed with the authority's key. A part keeps the newest bundle it was given in <c>trust/bundle.json</c> and decides by it while the
/// console is down. It takes a bundle only when the suite's root it holds verifies the signature, and never one older than the one it holds.
/// Design: docs/suite-trust.md#the-trust-bundle
/// </summary>
/// <param name="Authority">The SHA-256 of the authority's root certificate.</param>
/// <param name="Issued">When the console made the bundle; a part refuses one older than the one it holds.</param>
/// <param name="Policy">The policy.</param>
/// <param name="Revoked">The certificates revoked and not yet ended.</param>
public sealed record TrustBundle(string Authority, DateTimeOffset Issued, TrustPolicy Policy, IReadOnlyList<RevokedCertificate> Revoked)
{
    public const string Schema = "trust-bundle/1";
    public const string FileName = "bundle.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record Body(string? Schema, string? Authority, DateTimeOffset Issued, PolicyBody? Policy, RevokedCertificate[]? Revoked);

    private sealed record PolicyBody(TrustRule[]? Rules);

    private sealed record Signed(string? Bundle, string? Signature);

    /// <summary>The bundle signed by <paramref name="authority"/>, as the console sends it and a part keeps it.</summary>
    public static string Sign(SuiteAuthority authority, DateTimeOffset issued, TrustPolicy policy, IReadOnlyList<RevokedCertificate> revoked)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new Body(Schema, authority.Fingerprint, issued, new PolicyBody([.. policy.Rules]), [.. revoked]), Json);
        return JsonSerializer.Serialize(new Signed(Convert.ToBase64String(body), Convert.ToBase64String(authority.Sign(body))), Json);
    }

    /// <summary>
    /// The bundle in <paramref name="text"/>, checked against <paramref name="root"/>; throws <see cref="TrustBundleException"/> naming
    /// <paramref name="source"/> (a file, or the console's answer) when it is not a bundle of this schema signed by this suite's authority.
    /// </summary>
    public static TrustBundle Verify(string text, X509Certificate2 root, string source)
    {
        Signed? signed;
        try { signed = JsonSerializer.Deserialize<Signed>(text, Json); }
        catch (JsonException ex) { throw new TrustBundleException($"The trust bundle {source} is not valid JSON: {ex.Message}", ex); }
        byte[] body, signature;
        try
        {
            body = Convert.FromBase64String(signed?.Bundle ?? throw new TrustBundleException($"The trust bundle {source} has no 'bundle'."));
            signature = Convert.FromBase64String(signed.Signature ?? throw new TrustBundleException($"The trust bundle {source} has no 'signature'; a policy is used only signed by the suite's authority."));
        }
        catch (FormatException ex) { throw new TrustBundleException($"The trust bundle {source} is not base64 where it should be.", ex); }
        if (!SuiteAuthority.Verify(root, body, signature))
            throw new TrustBundleException($"The trust bundle {source} is not signed by this suite's authority ({CertificateFingerprint.Of(root)}), so its policy and revocation list are not used.");
        Body? read;
        try { read = JsonSerializer.Deserialize<Body>(body, Json); }
        catch (JsonException ex) { throw new TrustBundleException($"The trust bundle {source} is signed, but its contents are not a bundle: {ex.Message}", ex); }
        if (read?.Schema != Schema) throw new TrustBundleException($"The trust bundle {source} is {read?.Schema ?? "of no schema"}; this program reads {Schema}.");
        return new TrustBundle(read.Authority ?? "", read.Issued, new TrustPolicy(read.Policy?.Rules ?? []), read.Revoked ?? []);
    }

    /// <summary>The bundle in the file at <paramref name="path"/>, checked as <see cref="Verify"/> does; null when there is none.</summary>
    public static TrustBundle? ReadFile(string path, X509Certificate2 root)
    {
        if (!File.Exists(path)) return null;
        string text;
        try { text = File.ReadAllText(path, Encoding.UTF8); }
        catch (IOException ex) { throw new TrustBundleException($"The trust bundle '{path}' cannot be read: {ex.Message}", ex); }
        return Verify(text, root, $"'{path}'");
    }
}
