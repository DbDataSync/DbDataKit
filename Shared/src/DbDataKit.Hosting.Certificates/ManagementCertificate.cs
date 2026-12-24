using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Hosting.Certificates;

/// <summary>The fingerprint a console and a server pin each other's certificate by: the SHA-256 of the certificate, 64 lower-case hex digits.</summary>
public static class CertificateFingerprint
{
    public static string Of(X509Certificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())).ToLowerInvariant();
    }
}

/// <summary>
/// The certificate a server presents on its management port, which a console pins, and how it is renewed: the one implementation every service uses.
/// <list type="bullet">
/// <item><see cref="Load"/> at the start: the certificate kept in the server's directory (or the file or certificate-store certificate the settings name),
/// made when there is none, and replaced there when it is due if the caller asks for that.</item>
/// <item><see cref="Upkeep"/>, on a timer: takes the group's certificate when another instance renewed it, picks up a file or store certificate that
/// was replaced, and renews a self-signed certificate that is due when the server renews its own.</item>
/// </list>
/// With a <see cref="ICertificateShare"/>, the instances of a group serve one certificate kept in the share.
/// Design: docs/install.md#the-servers-own-certificate
/// </summary>
public sealed class ManagementCertificate
{
    private readonly CertificateProvider _provider;
    private readonly ICertificateShare? _share;
    private readonly TimeProvider _time;
    private readonly Action<string>? _log;
    private readonly Lock _gate = new();

    public ManagementCertificate(CertificateOptions options, CertificateProvider provider, ICertificateShare? share = null, TimeProvider? time = null, Action<string>? log = null, X509Certificate2? current = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        (_share, _time, _log) = (share, time ?? TimeProvider.System, log);
        Served = new ServedCertificate(current);
    }

    public CertificateOptions Options { get; }

    /// <summary>What the listeners present; a renewal replaces it in place.</summary>
    public ServedCertificate Served { get; }

    public X509Certificate2? Current => Served.Current;

    /// <summary>Whether this server makes its certificate itself, so it can be renewed here: a self-signed one. A file or store certificate is renewed where it comes from.</summary>
    public bool Renewable => Options.Mode == CertificateMode.SelfSigned;

    private bool Shared => _share is { Enabled: true } && Renewable;

    /// <summary>Whether <paramref name="certificate"/> is inside its renewal window, past its end, or no longer covers the machine's names.</summary>
    public bool Due(X509Certificate2 certificate) =>
        CertificateExpiry.Evaluate(certificate, _time.GetUtcNow(), Options.RenewBeforeDays).NeedsRotation || (Renewable && !_provider.CoversNames(certificate, Options));

    /// <summary>Whether <paramref name="certificate"/> covers the names a certificate made now would have.</summary>
    public bool CoversNames(X509Certificate2 certificate) => !Renewable || _provider.CoversNames(certificate, Options);

    /// <summary>
    /// Loads the certificate and serves it. <paramref name="renewWhenDue"/>: when true, one that is due is replaced now; when false, it is served as it is,
    /// even past its end, and <see cref="Upkeep"/> renews it.
    /// </summary>
    public X509Certificate2 Load(bool renewWhenDue)
    {
        lock (_gate)
        {
            X509Certificate2 loaded;
            if (Shared)
            {
                var shared = _share!.Get();
                if (shared is not null && !(renewWhenDue && Due(shared))) loaded = shared;
                else
                {
                    var own = _provider.Load(Options, renewWhenDue);
                    if (shared is not null && own.Thumbprint == shared.Thumbprint) own = Make();
                    loaded = _share.Offer(own, shared);
                    if (loaded.Thumbprint != own.Thumbprint) _provider.Save(loaded, Options);
                }
            }
            else loaded = _provider.Load(Options, renewWhenDue);
            Served.Set(loaded);
            return loaded;
        }
    }

    /// <summary>
    /// The periodic check: loads the certificate when none is served yet, takes the group's certificate when another instance renewed it, picks up a
    /// replaced file or store certificate, and, when this server renews its own (<paramref name="renewItself"/>), renews a self-signed certificate that is
    /// due. True when the served certificate changed.
    /// </summary>
    public bool Upkeep(bool renewItself)
    {
        lock (_gate)
        {
            var current = Current;
            if (!Renewable)
            {
                var reloaded = _provider.Load(Options, renewWhenDue: false);
                if (current is not null && reloaded.Thumbprint == current.Thumbprint) return false;
                Served.Set(reloaded);
                _log?.Invoke($"Picked up the replaced certificate {reloaded.Thumbprint}, valid until {reloaded.NotAfter.ToUniversalTime():u}.");
                return true;
            }
            if (Shared && _share!.Get() is { } groups && groups.Thumbprint != current?.Thumbprint)
            {
                Keep(groups);
                _log?.Invoke($"Took the group's certificate {groups.Thumbprint}, valid until {groups.NotAfter.ToUniversalTime():u}.");
                return true;
            }
            if (current is null)
            {
                Load(renewItself);
                return true;
            }
            if (!renewItself || !Due(current)) return false;
            var made = Make();
            var served = Shared ? _share!.Offer(made, current) : made;
            Keep(served);
            _log?.Invoke($"Renewed the certificate: {current.Thumbprint} -> {served.Thumbprint}, valid until {served.NotAfter.ToUniversalTime():u}. Clients that pinned the old one must trust the new one.");
            return true;
        }
    }

    private X509Certificate2 Make() => _provider.CreateSelfSigned(Options);

    private void Keep(X509Certificate2 certificate)
    {
        _provider.Save(certificate, Options);
        Served.Set(certificate);
    }
}
