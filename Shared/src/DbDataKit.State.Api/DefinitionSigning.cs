using System.Security.Cryptography;
using System.Text;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.State.Api;

/// <summary>
/// Signs a version's message (<see cref="DefinitionSigning.Message"/>) and gives the signature text, <c>ed25519:&lt;key id&gt;:&lt;base64url&gt;</c>. The
/// console's is a call to the suite's signer, which holds the publisher key.
/// </summary>
public delegate Task<string> VersionSigner(byte[] message, CancellationToken ct);

/// <summary>
/// What a publisher signs and how (plan 30 decision 5): the message is <c>dbdatakit-definition/1</c>, the kind, the name, the SHA-256 of the manifest and the path and SHA-256 of each file in path order, one per line, so a changed manifest,
/// file, kind or name is a different message. A version deployed from a build carries the build's record (where it was built, the commit, what the build's checks found): its message is <c>dbdatakit-definition/2</c>, with the line
/// <c>build</c>, a tab and the SHA-256 of the record's text after the manifest's hash, so the record cannot be changed or moved to another version without breaking the signature. The signature text is
/// <c>ed25519:&lt;key id&gt;:&lt;base64url signature&gt;</c>; the key is an Ed25519 key (<see cref="ConsoleSigningKey"/>), the suite signer's publisher key for what the console deploys.
/// Design: docs/publishing.md#the-build-record
/// </summary>
public static class DefinitionSigning
{
    public const string Scheme = DbDataKit.Trust.VersionMessage.Scheme;

    public static byte[] Message(string kind, string name, string manifest, IEnumerable<ArtifactRef> artifacts, string? build = null)
    {
        var text = new StringBuilder((build is null ? DbDataKit.Trust.VersionMessage.Plain : DbDataKit.Trust.VersionMessage.WithBuild) + "\n").Append(kind).Append('\n').Append(name).Append('\n').Append(Sha256(manifest)).Append('\n');
        if (build is not null) text.Append("build\t").Append(Sha256(build)).Append('\n');
        foreach (var file in artifacts.OrderBy(a => a.Path, StringComparer.Ordinal)) text.Append(file.Path).Append('\t').Append(file.Sha256.ToLowerInvariant()).Append('\n');
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>The signature of the version, made by <paramref name="signer"/> over its message.</summary>
    public static Task<string> SignAsync(VersionSigner signer, string kind, string name, string manifest, IEnumerable<ArtifactRef> artifacts, string? build, CancellationToken ct) =>
        signer(Message(kind, name, manifest, artifacts, build), ct);

    /// <summary>The signature of the version with <paramref name="key"/>, in this process (what the signer does with its publisher key).</summary>
    public static string Sign(ConsoleSigningKey key, string kind, string name, string manifest, IEnumerable<ArtifactRef> artifacts, string? build = null) =>
        $"{Scheme}:{key.Fingerprint}:{Url.Encode(key.Sign(Message(kind, name, manifest, artifacts, build)))}";

    /// <summary>A signer that signs with <paramref name="key"/> in this process: the suite's signer does this with its publisher key, and tests with a key of their own.</summary>
    public static VersionSigner With(ConsoleSigningKey key) => (message, _) => Task.FromResult($"{Scheme}:{key.Fingerprint}:{Url.Encode(key.Sign(message))}");

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>
/// Verifies a version's signature against the publisher keys the suite's policy names (<see cref="IPublisherKeys"/>): the key must be one the policy
/// names, not one the signer replaced, and the signature must hold over the message. <paramref name="allowRetired"/> is for a version already stored (an
/// instance preparing it): a replaced key refuses new versions, and versions it signed stay.
/// Design: docs/publishing.md#who-signs-a-version
/// </summary>
public sealed class PolicyKeyVerifier(IPublisherKeys keys, bool allowRetired = false) : IVersionSignatureVerifier
{
    public SignatureVerdict Verify(VersionSignatureRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Signature)) return new SignatureVerdict(SignatureState.Unsigned);
        var parts = request.Signature.Split(':');
        if (parts.Length != 3 || parts[0] != DefinitionSigning.Scheme) return new SignatureVerdict(SignatureState.Invalid, null, $"the signature is not written ed25519:<key id>:<signature>");
        var key = keys.All().FirstOrDefault(k => k.KeyId == parts[1]);
        if (key is null) return new SignatureVerdict(SignatureState.Invalid, parts[1], $"the key {parts[1]} is not a publisher key the suite's policy names");
        if (key.Retired && !allowRetired) return new SignatureVerdict(SignatureState.Invalid, parts[1], $"the key {parts[1]} was replaced by the suite's signer at {key.RetiredAt:u} and signs no new version");
        var publicKey = Url.Decode(key.PublicKey);
        var signature = Url.Decode(parts[2]);
        if (publicKey is null || signature is null || !ConsoleSigningKey.Verify(publicKey, DefinitionSigning.Message(request.Kind, request.Name, request.Manifest, request.Artifacts, request.Build), signature))
            return new SignatureVerdict(SignatureState.Invalid, parts[1], $"the signature does not hold over the {request.Kind} '{request.Name}' (the manifest or a file changed after it was signed)");
        return new SignatureVerdict(SignatureState.Verified, parts[1]);
    }
}

/// <summary>
/// Where a group's signature settings are kept: for each kind, <c>required</c>, <c>optional</c> or nothing set, and whether the group is a test group. A
/// change names the caller who made it, for a store that records it in a person's name.
/// </summary>
public interface ISignatureSettings
{
    /// <summary><c>required</c>, <c>optional</c>, or null when nobody set the kind.</summary>
    string? Of(string kind);

    /// <summary>Whether the group is marked a test group.</summary>
    bool TestGroup { get; }

    void Set(string kind, bool required, DefinitionsCaller? caller);

    void SetTestGroup(bool test, DefinitionsCaller? caller);
}

/// <summary>
/// Whether a kind needs signed versions in a group: required for every kind unless an administrator set it off for the kind, or marked the group
/// <c>test</c>. The settings are read from <see cref="ISignatureSettings"/>, so every instance of a group reads the same.
/// </summary>
public sealed class SignaturePolicy(ISignatureSettings settings)
{
    public bool Required(string kind) => settings.Of(kind) switch { "required" => true, "optional" => false, _ => !IsTestGroup };

    /// <summary>True only when an administrator set the kind to <c>required</c> (not the default for a kind nobody set): what an instance holds a stored unsigned version to, because the per-kind routes that predate the shared API publish unsigned versions in a group that never asked for signatures.</summary>
    public bool RequiredByAdministrator(string kind) => settings.Of(kind) == "required";

    public bool IsTestGroup => settings.TestGroup;

    public void Set(string kind, bool required, DefinitionsCaller? caller = null) => settings.Set(kind, required, caller);

    public void MarkTestGroup(bool test, DefinitionsCaller? caller = null) => settings.SetTestGroup(test, caller);
}

/// <summary>Unpadded URL-safe base64, as the keys and signatures are written.</summary>
public static class Url
{
    public static string Encode(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[]? Decode(string text)
    {
        if (text.Length == 0 || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return null;
        var padded = text.Replace('-', '+').Replace('_', '/');
        padded = (padded.Length % 4) switch { 0 => padded, 2 => padded + "==", 3 => padded + "=", _ => null! };
        if (padded is null) return null;
        try { return Convert.FromBase64String(padded); }
        catch (FormatException) { return null; }
    }
}
