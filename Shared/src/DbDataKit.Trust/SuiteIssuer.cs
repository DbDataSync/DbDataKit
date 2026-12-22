namespace DbDataKit.Trust;

/// <summary>A certificate the console issued at a join, with the issuing key's certificate, the root and the published policy, each base64 (the policy as signed).</summary>
public sealed record SuiteIssued(string Certificate, string Issuing, string Authority, string? Policy);

/// <summary>
/// The console's suite authority as a join sees it: the fingerprint of the root a joining member pinned, and a certificate for the member once its token is
/// spent. Throws <see cref="SuiteIssueException"/> for a request it does not issue for.
/// </summary>
public interface ISuiteIssuer
{
    /// <summary>The SHA-256 of the suite's root certificate.</summary>
    string RootFingerprint { get; }

    /// <summary>The SHA-256 of the certificate the console presents on its own listener.</summary>
    string? ConsoleThumbprint { get; }

    Task<SuiteIssued> IssueAsync(byte[] request, SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling, CancellationToken ct);
}
