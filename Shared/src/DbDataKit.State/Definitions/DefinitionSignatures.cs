namespace DbDataKit.State;

/// <summary>What a signature check found: <see cref="Unsigned"/> (no signature), <see cref="Verified"/> or <see cref="Invalid"/> (there is one and it does not hold, or its key is not one the suite's policy names, or one the signer replaced).</summary>
public enum SignatureState
{
    Unsigned,
    Verified,
    Invalid,
}

/// <summary>The outcome of <see cref="IVersionSignatureVerifier.Verify"/>: the state, who signed it when it verified (the publisher's key id), and a sentence for a refusal.</summary>
public sealed record SignatureVerdict(SignatureState State, string? Signer = null, string? Message = null)
{
    public string Word => State.ToString().ToLowerInvariant();
}

/// <summary>A version an instance refused to prepare because of its signature (plan 30 PB03); the message names the kind, the name, the version and what is wrong.</summary>
public sealed class VersionSignatureRefusedException(string message) : Exception(message);

/// <summary>What a signature covers (plan 30 section 6.2): the manifest, every artifact's path and SHA-256 and, when the publisher sent one, the build record (<see cref="Build"/>), plus the signature text the publisher sent, if any.</summary>
public sealed record VersionSignatureRequest(string Kind, string Name, string Manifest, IReadOnlyList<ArtifactRef> Artifacts, string? Signature, string? Build = null);

/// <summary>The seam every publisher of a group calls (plan 30 PB03): the shared publish API and the runner's. The default, <see cref="NoSignatureVerifier"/>, finds every version unsigned; the policy's verifier (<c>DbDataKit.State.Api</c>) checks Ed25519 against the publisher keys the suite's policy names.</summary>
public interface IVersionSignatureVerifier
{
    SignatureVerdict Verify(VersionSignatureRequest request);
}

/// <summary>The default verifier: nothing is checked, so every version is recorded as unsigned.</summary>
public sealed class NoSignatureVerifier : IVersionSignatureVerifier
{
    public SignatureVerdict Verify(VersionSignatureRequest request) => new(SignatureState.Unsigned);
}
