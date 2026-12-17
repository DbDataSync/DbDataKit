using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Hosting.Certificates;

/// <summary>Loads (or creates) the server certificate for the configured mode.</summary>
public sealed class CertificateProvider(
    ICertificateSecretSource secrets,
    ICertificateEnroller? enroller = null,
    TimeProvider? time = null,
    Action<string>? restrictFileAccess = null,
    Func<string, string?>? fqdnLookup = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<X509Certificate2> LoadAsync(CertificateOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Mode switch
        {
            CertificateMode.File => LoadFile(options),
            CertificateMode.Store => LoadStore(options),
            CertificateMode.Enroll => await EnrollAsync(options, cancellationToken).ConfigureAwait(false),
            CertificateMode.SelfSigned => LoadOrCreateSelfSigned(options, renewWhenDue: true),
            _ => throw new ArgumentOutOfRangeException(nameof(options)),
        };
    }

    /// <summary>
    /// The certificate of a mode that needs no enroller, made only when there is none. With <paramref name="renewWhenDue"/> false, a self-signed certificate
    /// that is due for renewal, or whose names no longer cover the machine's, is kept as it is: a server whose console renews its certificate leaves it to the console.
    /// </summary>
    public X509Certificate2 Load(CertificateOptions options, bool renewWhenDue)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Mode switch
        {
            CertificateMode.File => LoadFile(options),
            CertificateMode.Store => LoadStore(options),
            CertificateMode.SelfSigned => LoadOrCreateSelfSigned(options, renewWhenDue),
            _ => throw new NotSupportedException($"A {options.Mode} certificate is not loaded here."),
        };
    }

    private X509Certificate2 LoadFile(CertificateOptions o)
    {
        if (string.IsNullOrWhiteSpace(o.Path)) throw new InvalidOperationException("Certificate File mode needs a Path.");
        var ext = System.IO.Path.GetExtension(o.Path).ToLowerInvariant();
        // a file without a key file beside it is a PFX, whatever its extension; an exportable key set avoids Windows (SChannel) refusing an ephemeral key
        if (ext is ".pfx" or ".p12" || o.KeyPath is null)
        {
            var password = o.PasswordSecretName is null ? null : PfxPassword.Resolve(secrets, o.PasswordSecretName);
            return X509CertificateLoader.LoadPkcs12FromFile(o.Path, password, X509KeyStorageFlags.Exportable);
        }

        var password2 = o.PasswordSecretName is null ? null : PfxPassword.Resolve(secrets, o.PasswordSecretName);
        using var pem = password2 is null
            ? X509Certificate2.CreateFromPemFile(o.Path, o.KeyPath)
            : X509Certificate2.CreateFromEncryptedPemFile(o.Path, password2, o.KeyPath);
        // Windows (SChannel) needs the key in a persisted form; the round trip gives that on every OS.
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pfx, ""), "");
    }

    private static X509Certificate2 LoadStore(CertificateOptions o)
    {
        if (string.IsNullOrWhiteSpace(o.Thumbprint) && string.IsNullOrWhiteSpace(o.SubjectName))
        {
            throw new InvalidOperationException("Certificate Store mode needs a Thumbprint or SubjectName.");
        }

        using var store = new X509Store(o.StoreName, o.StoreLocation);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        // validOnly=false: chain trust is not our concern (self-signed/enterprise roots); dates are checked here.
        var matches = !string.IsNullOrWhiteSpace(o.Thumbprint)
            ? store.Certificates.Find(X509FindType.FindByThumbprint, NormalizeThumbprint(o.Thumbprint), validOnly: false)
            : store.Certificates.Find(X509FindType.FindBySubjectName, o.SubjectName!, validOnly: false);
        var now = DateTime.Now;
        var best = matches.Cast<X509Certificate2>()
            .Where(c => c.HasPrivateKey && c.NotBefore <= now && now < c.NotAfter)
            .OrderByDescending(c => c.NotAfter).FirstOrDefault()
            ?? throw new InvalidOperationException("No valid certificate with a private key matched in the store.");
        return best;
    }

    public static string NormalizeThumbprint(string t) =>
        new string(t.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();

    private async Task<X509Certificate2> EnrollAsync(CertificateOptions o, CancellationToken ct)
    {
        if (enroller is null) throw new NotSupportedException("Enroll mode needs an ICertificateEnroller supplied by the product.");
        var names = SelfSignedCertificateGenerator.Discover(o.AdditionalHostNames, _time, o.ValidityDays, fqdnLookup).DnsNames;
        return await enroller.EnrollAsync(new EnrollRequest(o.Template, o.CertificateAuthority, names), ct).ConfigureAwait(false);
    }

    private X509Certificate2 LoadOrCreateSelfSigned(CertificateOptions o, bool renewWhenDue)
    {
        if (string.IsNullOrWhiteSpace(o.Path)) throw new InvalidOperationException("SelfSigned mode needs a Path for the managed PFX.");
        var password = PasswordOf(o);
        var request = SelfSignedCertificateGenerator.Discover(o.AdditionalHostNames, _time, o.ValidityDays, fqdnLookup);

        if (File.Exists(o.Path))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(o.Path, password, X509KeyStorageFlags.Exportable);
                var status = CertificateExpiry.Evaluate(existing, _time.GetUtcNow(), o.RenewBeforeDays);
                if (!renewWhenDue || (!status.NeedsRotation && CoversNames(existing, request)))
                {
                    return existing;
                }

                existing.Dispose();
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                // Unreadable or password changed: replace it.
            }
        }

        var created = SelfSignedCertificateGenerator.Create(request);
        Persist(created, o, password);
        return created;
    }

    /// <summary>
    /// Replaces the managed self-signed certificate now, whatever its remaining validity (<c>cert renew</c>).
    /// The new PFX uses the stored password and goes through the same restrict-then-move write as automatic rotation.
    /// </summary>
    public X509Certificate2 RenewSelfSigned(CertificateOptions options)
    {
        var created = CreateSelfSigned(options);
        Save(created, options);
        return created;
    }

    /// <summary>A new self-signed certificate for the machine's names and the options' extra names, not written anywhere.</summary>
    public X509Certificate2 CreateSelfSigned(CertificateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Mode != CertificateMode.SelfSigned) throw new NotSupportedException("Only managed self-signed certificates can be renewed here.");
        if (string.IsNullOrWhiteSpace(options.Path)) throw new InvalidOperationException("SelfSigned mode needs a Path for the managed PFX.");
        return SelfSignedCertificateGenerator.Create(SelfSignedCertificateGenerator.Discover(options.AdditionalHostNames, _time, options.ValidityDays, fqdnLookup));
    }

    /// <summary>Whether the certificate's names cover the names a certificate made now would have (the machine's names change when it is renamed).</summary>
    public bool CoversNames(X509Certificate2 certificate, CertificateOptions options) =>
        CoversNames(certificate, SelfSignedCertificateGenerator.Discover(options.AdditionalHostNames, _time, options.ValidityDays, fqdnLookup));

    /// <summary>
    /// Writes <paramref name="certificate"/> with its key to <paramref name="path"/> (the options' PFX when null), encrypted with the stored password; the
    /// options' PFX also gets its public <c>.cer</c>.
    /// </summary>
    public void Save(X509Certificate2 certificate, CertificateOptions options, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(options);
        Persist(certificate, path ?? options.Path ?? throw new InvalidOperationException("SelfSigned mode needs a Path for the managed PFX."), PasswordOf(options),
            path is null || path == options.Path ? options.PublicCertificatePath ?? System.IO.Path.ChangeExtension(options.Path!, ".cer") : null);
    }

    /// <summary>The certificate saved at <paramref name="path"/> with the options' password; null when there is none or it cannot be opened.</summary>
    public X509Certificate2? LoadSaved(CertificateOptions options, string path)
    {
        if (!File.Exists(path)) return null;
        try { return X509CertificateLoader.LoadPkcs12FromFile(path, PasswordOf(options), X509KeyStorageFlags.Exportable); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    private string PasswordOf(CertificateOptions o) => PfxPassword.Resolve(secrets, o.PasswordSecretName ?? DbDataKit.Secrets.CertificateSecrets.Server.ToString());

    private static bool CoversNames(X509Certificate2 cert, SelfSignedRequest wanted)
    {
        var (dns, ips) = SelfSignedCertificateGenerator.ReadSans(cert);
        return wanted.DnsNames.All(dns.Contains) && wanted.IpAddresses.All(ips.Contains);
    }

    private void Persist(X509Certificate2 cert, CertificateOptions o, string password) =>
        Persist(cert, o.Path!, password, o.PublicCertificatePath ?? System.IO.Path.ChangeExtension(o.Path!, ".cer"));

    private void Persist(X509Certificate2 cert, string path, string password, string? cerPath)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);

        // Write to a temp file in the same directory, restrict it, then move into place.
        var temp = System.IO.Path.Combine(dir, $".{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(temp, cert.Export(X509ContentType.Pfx, password));
        restrictFileAccess?.Invoke(temp);
        File.Move(temp, path, overwrite: true);

        if (cerPath is not null) File.WriteAllBytes(cerPath, cert.Export(X509ContentType.Cert));
    }
}
