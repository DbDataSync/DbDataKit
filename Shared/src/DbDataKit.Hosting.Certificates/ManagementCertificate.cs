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

/// <summary>A switch to a staged certificate that did not happen; the certificate served before is still served.</summary>
public sealed class CertificateSwitchException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>
/// The certificate a server presents on its management port, which a console pins, and how it is renewed: the one implementation every service uses.
/// <list type="bullet">
/// <item><see cref="Load"/> at the start: the certificate kept in the server's directory (or the file or certificate-store certificate the settings name),
/// made when there is none. A server that renews its own certificate replaces it there when it is due; a server whose console renews it keeps it.</item>
/// <item><see cref="Stage"/>, then <see cref="Switch"/>: the console's renewal. The next certificate is made and kept beside the current one
/// (<see cref="NextPath"/>) without being served, the console adds its fingerprint to its trust list, and the switch serves it from the next connection on.
/// A switch that fails leaves the current certificate served.</item>
/// <item><see cref="Upkeep"/>, on a timer: takes the group's certificate when another instance switched it, picks up a file or store certificate that
/// was replaced, and renews a self-signed certificate that is due when the server renews its own.</item>
/// </list>
/// With a <see cref="ICertificateShare"/>, the instances of a group serve one certificate kept in the share, and the staged one is kept there too, so a
/// console's switch sent to any instance finds it.
/// Design: docs/install.md#the-servers-own-certificate
/// </summary>
public sealed class ManagementCertificate
{
    /// <summary>The file beside the PFX that holds the next certificate between <see cref="Stage"/> and <see cref="Switch"/>.</summary>
    public const string NextSuffix = ".next.pfx";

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

    /// <summary>What the listeners present; a switch replaces it in place.</summary>
    public ServedCertificate Served { get; }

    public X509Certificate2? Current => Served.Current;

    /// <summary>Whether this server makes its certificate itself, so it can be renewed here: a self-signed one. A file or store certificate is renewed where it comes from.</summary>
    public bool Renewable => Options.Mode == CertificateMode.SelfSigned;

    /// <summary>Where the next certificate is kept until the switch.</summary>
    public string NextPath => Options.Path is { } path ? Path.ChangeExtension(path, null) + NextSuffix : throw new InvalidOperationException("The certificate has no path to keep the next one beside.");

    private bool Shared => _share is { Enabled: true } && Renewable;

    /// <summary>Whether <paramref name="certificate"/> is inside its renewal window, past its end, or no longer covers the machine's names.</summary>
    public bool Due(X509Certificate2 certificate) =>
        CertificateExpiry.Evaluate(certificate, _time.GetUtcNow(), Options.RenewBeforeDays).NeedsRotation || (Renewable && !_provider.CoversNames(certificate, Options));

    /// <summary>Whether <paramref name="certificate"/> covers the names a certificate made now would have.</summary>
    public bool CoversNames(X509Certificate2 certificate) => !Renewable || _provider.CoversNames(certificate, Options);

    /// <summary>
    /// Loads the certificate and serves it. <paramref name="renewWhenDue"/> is whether this server renews its own certificate: when it does, one that is due
    /// is replaced now; when its console renews it, it is kept as it is, even past its end, because the console still trusts it and renews it over that link.
    /// </summary>
    public X509Certificate2 Load(bool renewWhenDue)
    {
        lock (_gate)
        {
            X509Certificate2 loaded;
            if (Shared)
            {
                var shared = _share!.Get(CertificateSlot.Current);
                if (shared is not null && !(renewWhenDue && Due(shared))) loaded = shared;
                else
                {
                    var own = _provider.Load(Options, renewWhenDue);
                    if (shared is not null && own.Thumbprint == shared.Thumbprint) own = Make();
                    loaded = _share.Offer(CertificateSlot.Current, own, shared);
                    if (loaded.Thumbprint != own.Thumbprint) _provider.Save(loaded, Options);
                }
            }
            else loaded = _provider.Load(Options, renewWhenDue);
            Served.Set(loaded);
            return loaded;
        }
    }

    /// <summary>The certificate made for the next switch; null when none is waiting.</summary>
    public X509Certificate2? Staged
    {
        get
        {
            if (!Renewable) return null;
            return Shared ? _share!.Get(CertificateSlot.Next) : _provider.LoadSaved(Options, NextPath);
        }
    }

    /// <summary>
    /// Makes the next certificate and keeps it without serving it; asked again, it returns the same one until it is switched to, so a console that did not
    /// hear the answer asks again and gets the fingerprint it may already have listed.
    /// </summary>
    /// <exception cref="NotSupportedException">The certificate is not one this server makes.</exception>
    public X509Certificate2 Stage()
    {
        if (!Renewable) throw new NotSupportedException($"This server's certificate comes from {(Options.Mode == CertificateMode.Store ? "the certificate store" : "a file")}, which is renewed where it comes from.");
        lock (_gate)
        {
            var waiting = Staged;
            if (waiting is not null && waiting.Thumbprint != Current?.Thumbprint && !CertificateExpiry.Evaluate(waiting, _time.GetUtcNow(), Options.RenewBeforeDays).NeedsRotation) return waiting;
            var made = Make();
            if (Shared) return _share!.Offer(CertificateSlot.Next, made, waiting);
            _provider.Save(made, Options, NextPath);
            _log?.Invoke($"Made the next certificate {made.Thumbprint}, valid until {made.NotAfter.ToUniversalTime():u}; it is served once the console switches to it.");
            return made;
        }
    }

    /// <summary>
    /// Serves the staged certificate whose fingerprint is <paramref name="fingerprint"/> from the next connection on, and keeps it as the server's
    /// certificate. Switching to the certificate already served changes nothing.
    /// </summary>
    /// <exception cref="CertificateSwitchException">No certificate with that fingerprint is staged, or it could not be kept; the current one is still served.</exception>
    public X509Certificate2 Switch(string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        lock (_gate)
        {
            if (Current is { } current && CertificateFingerprint.Of(current) == fingerprint) return current;
            if (Shared && _share!.Get(CertificateSlot.Current) is { } groups && CertificateFingerprint.Of(groups) == fingerprint)
            {
                // another instance of the group switched already: serve what it switched to
                Keep(groups);
                return groups;
            }
            var staged = Staged ?? throw new CertificateSwitchException("No certificate is staged here; ask for the next one first.");
            if (CertificateFingerprint.Of(staged) != fingerprint)
                throw new CertificateSwitchException($"The staged certificate is {CertificateFingerprint.Of(staged)}, not {fingerprint}.");
            try
            {
                if (Shared)
                {
                    _share!.Put(CertificateSlot.Current, staged);
                    _share.Clear(CertificateSlot.Next);
                }
                Keep(staged);
                if (File.Exists(NextPath)) File.Delete(NextPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException)
            {
                throw new CertificateSwitchException($"The certificate {fingerprint} could not be kept ({ex.Message}); the one served before is still served.", ex);
            }
            _log?.Invoke($"Switched to the certificate {staged.Thumbprint}, valid until {staged.NotAfter.ToUniversalTime():u}.");
            return staged;
        }
    }

    /// <summary>
    /// The periodic check: loads the certificate when none is served yet, takes the group's certificate when another instance switched it, picks up a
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
            if (Shared && _share!.Get(CertificateSlot.Current) is { } groups && groups.Thumbprint != current?.Thumbprint)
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
            var served = Shared ? _share!.Offer(CertificateSlot.Current, made, current) : made;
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
