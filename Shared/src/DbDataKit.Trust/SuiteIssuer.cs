using System.Security.Cryptography.X509Certificates;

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

    /// <summary>The suite's root certificate, PEM, which the console's listener for members gives anyone (<see cref="SuiteRootPin.RootPath"/>).</summary>
    string RootPem { get; }

    /// <summary>The SHA-256 of the certificate the console presents on its own listener.</summary>
    string? ConsoleThumbprint { get; }

    Task<SuiteIssued> IssueAsync(byte[] request, SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling, CancellationToken ct);
}

/// <summary>
/// An issuer over an authority held in this process, which issues every request and publishes the empty policy with the certificates it issued: for
/// the tests of a program that joins, which need a console's authority and not its state.
/// </summary>
public sealed class LocalSuiteIssuer : ISuiteIssuer, IDisposable
{
    private readonly SuiteRoot _root;
    private readonly List<IssuedCertificate> _issued = [];
    private readonly TimeProvider _clock;
    private long _sequence;

    public LocalSuiteIssuer(string? consoleThumbprint = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _root = SuiteRoot.Create("local", _clock.GetUtcNow());
        Authority = _root.MakeAuthority(_clock.GetUtcNow());
        ConsoleThumbprint = consoleThumbprint;
    }

    /// <summary>The authority it issues with.</summary>
    public SuiteAuthority Authority { get; }

    public string RootFingerprint => Authority.Fingerprint;

    public string RootPem => Authority.Root.ExportCertificatePem();

    public string? ConsoleThumbprint { get; set; }

    public Task<SuiteIssued> IssueAsync(byte[] request, SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        using var certificate = Authority.Issue(request, name, addresses, ceiling, now);
        string policy;
        lock (_issued)
        {
            _issued.Add(new IssuedCertificate(certificate.SerialNumber, name.Kind, name.Group));
            policy = PublishedPolicy.Sign(Authority, ++_sequence, now, TrustPolicy.Empty, [], null, [.. _issued]);
        }
        return Task.FromResult(new SuiteIssued(Convert.ToBase64String(certificate.RawData), Convert.ToBase64String(Authority.Issuing.RawData),
            Convert.ToBase64String(Authority.Root.RawData), policy));
    }

    /// <summary>
    /// A member's credential issued here for <paramref name="name"/> at <paramref name="addresses"/>, with a new key, listed in the next policy this
    /// issuer publishes: what a test's console presents on its listener for members.
    /// </summary>
    public SuiteCredential Member(SuiteName name, params string[] addresses)
    {
        var key = SuiteCredential.NewKey();
        using var certificate = Authority.Issue(SuiteCredential.Request(key), name, addresses, [], _clock.GetUtcNow());
        lock (_issued) _issued.Add(new IssuedCertificate(certificate.SerialNumber, name.Kind, name.Group));
        return new SuiteCredential(key, certificate, Authority.Issuing, Authority.Root);
    }

    public void Dispose()
    {
        Authority.Dispose();
        _root.Dispose();
    }
}
