using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Certificates;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Secrets;
using DbDataKit.Security.Acl;

namespace DbDataGateway.Server.Tls;

/// <summary>
/// Supplies the Gateway's own TLS certificate: a configured PFX, a certificate from the store, or a self-signed certificate that is generated on first
/// start, saved next to the service's data and reused until it nears expiry. The self-signed one covers the machine's names, localhost and the loopback addresses; the names of the
/// host-name list are covered by the public certificates (<see cref="PublicCertificates"/>), so a change of the list never replaces the certificate a console pinned.
/// The generated PFX is encrypted with a random password kept in the Gateway's own secret store (<see cref="StoredPfxPassword"/>), restricted to the
/// service identities, and rotated before it expires. A password file an earlier version kept beside the PFX (<c>.pwd</c>) is moved into the store and deleted.
/// Design: docs/install.md#the-servers-own-certificate
/// </summary>
public static class CertificateProvider
{
    public const string SelfSignedFileName = "dbdatagateway-selfsigned.pfx";
    /// <summary>The suffix of the file beside the PFX that held its password before the password moved into the secret store.</summary>
    public const string PasswordFileSuffix = ".pwd";
    public const int RenewBeforeDays = 30;

    public static X509Certificate2? Load(GatewayOptions options, string dataDirectory, ILogger logger, TimeProvider? time = null, string? serviceName = null, SecretsRuntime? secrets = null, GroupCertificate? group = null)
    {
        var tls = options.Tls;
        // The password may be a secret reference; resolve it for this load only (the options snapshot is not changed).
        if (secrets is not null && !string.IsNullOrEmpty(tls.CertificatePassword))
            tls = new TlsOptions
            {
                Mode = tls.Mode, CertificatePath = tls.CertificatePath, SelfSignedValidityDays = tls.SelfSignedValidityDays,
                CertificatePassword = secrets.ResolveSecret("Gateway:Tls:CertificatePassword", tls.CertificatePassword),
            };
        switch (tls.Mode)
        {
            case TlsMode.None:
                logger.LogWarning("TLS is disabled; credentials and data travel unencrypted.");
                return null;

            case TlsMode.File:
                if (string.IsNullOrWhiteSpace(tls.CertificatePath))
                    throw new InvalidOperationException("Gateway:Tls:CertificatePath is required when Gateway:Tls:Mode is File.");
                return LoadPfx(tls.CertificatePath, tls.CertificatePassword);

            case TlsMode.Store:
                return LoadFromStore(tls);

            default:
                // an instance of a group serves the group's certificate, so a console paired through any of them trusts all of them (plan 20 O04)
                return group is { Enabled: true }
                    ? group.Choose(() => LoadOrCreateSelfSigned(options, tls, dataDirectory, logger, time, serviceName ?? GatewayHost.ServiceName), certificate => NeedsRotation(certificate, time))
                    : LoadOrCreateSelfSigned(options, tls, dataDirectory, logger, time, serviceName ?? GatewayHost.ServiceName);
        }
    }

    /// <summary>The certificate named by <c>Gateway:Tls:CertificateThumbprint</c> or <c>CertificateSubject</c> in the certificate store (shared provider, Store mode).</summary>
    public static X509Certificate2 LoadFromStore(TlsOptions tls)
    {
        var options = new CertificateOptions
        {
            Mode = DbDataKit.Hosting.Certificates.CertificateMode.Store,
            Thumbprint = string.IsNullOrWhiteSpace(tls.CertificateThumbprint) ? null : tls.CertificateThumbprint,
            SubjectName = string.IsNullOrWhiteSpace(tls.CertificateSubject) ? null : tls.CertificateSubject,
            StoreLocation = tls.StoreLocation == StoreLocationOption.CurrentUser ? StoreLocation.CurrentUser : StoreLocation.LocalMachine,
        };
        var provider = new DbDataKit.Hosting.Certificates.CertificateProvider(new DelegateSecretSource((_, _) => ""));
        return provider.LoadAsync(options).GetAwaiter().GetResult();
    }

    /// <summary>Everything the shared certificate provider and the <c>cert</c> command need for the self-signed mode.</summary>
    public sealed record SelfSignedSetup(CertificateOptions Options, ICertificateSecretSource Secrets, DbDataKit.Hosting.Certificates.CertificateProvider Provider, string PfxPath, bool PasswordConfigured);

    /// <param name="openStore">Opens the Gateway's secret store in the data directory, where the PFX's random password is kept; opened only when the password is needed.</param>
    /// <param name="hostNames">Names the self-signed certificate covers besides the machine's names, localhost and the loopback addresses.</param>
    /// <param name="passwordSecret">The secret the password is kept under (<see cref="DbDataKit.Secrets.CertificateSecrets.Server"/> unless the PFX is another one).</param>
    /// <param name="log">Told when a password file of an earlier version is moved into the store.</param>
    public static SelfSignedSetup CreateSetup(TlsOptions tls, string dataDirectory, string serviceName, Func<DbDataKit.Secrets.Store.EncryptedFileSecretStore> openStore, TimeProvider? time = null,
        IEnumerable<string>? hostNames = null, DbDataKit.Secrets.SecretName? passwordSecret = null, Action<string>? log = null)
    {
        string path = tls.CertificatePath ?? Path.Combine(dataDirectory, SelfSignedFileName);
        var identities = GatewayAcl.KeyFileIdentities(serviceName);

        // An explicitly configured password is honoured (the PFX of an existing deployment keeps loading); the
        // random password in the secret store is only used when none is configured.
        bool configured = !string.IsNullOrEmpty(tls.CertificatePassword);
        ICertificateSecretSource secrets = configured
            ? new DelegateSecretSource((_, _) => tls.CertificatePassword!)
            : new StoredPfxPassword(openStore, path + PasswordFileSuffix, file => new ProtectedPasswordFile(file, identities).TryRead(out var held) ? held : null, log);

        var options = new CertificateOptions
        {
            Mode = DbDataKit.Hosting.Certificates.CertificateMode.SelfSigned,
            Path = path,
            ValidityDays = tls.SelfSignedValidityDays,
            RenewBeforeDays = RenewBeforeDays,
            PasswordSecretName = (passwordSecret ?? DbDataKit.Secrets.CertificateSecrets.Server).ToString(),
        };
        foreach (var host in (hostNames ?? []).Where(h => !string.IsNullOrWhiteSpace(h))) options.AdditionalHostNames.Add(host.Trim());

        var provider = new DbDataKit.Hosting.Certificates.CertificateProvider(
            secrets, time: time, restrictFileAccess: file => AclHelper.Restrict(file, identities));
        return new SelfSignedSetup(options, secrets, provider, path, configured);
    }

    private static X509Certificate2 LoadOrCreateSelfSigned(GatewayOptions gateway, TlsOptions tls, string dataDirectory, ILogger logger, TimeProvider? time, string serviceName)
    {
        var setup = CreateSetup(tls, dataDirectory, serviceName, () => SecretsRuntime.OpenStore(gateway, dataDirectory), time, log: line => logger.LogInformation("{Moved}", line));
        var identities = GatewayAcl.KeyFileIdentities(serviceName);

        string? directory = Path.GetDirectoryName(Path.GetFullPath(setup.PfxPath));
        if (directory is not null && !Directory.Exists(directory))
            AclHelper.EnsureRestrictedDirectory(directory, identities);

        var before = File.Exists(setup.PfxPath) ? File.GetLastWriteTimeUtc(setup.PfxPath) : (DateTime?)null;
        var certificate = setup.Provider.LoadAsync(setup.Options).GetAwaiter().GetResult();
        if (before is null || File.GetLastWriteTimeUtc(setup.PfxPath) != before)
        {
            logger.LogInformation(
                "Generated self-signed certificate {Thumbprint}, valid until {NotAfter:u}. Clients can trust it by importing {CerPath}.",
                certificate.Thumbprint, certificate.NotAfter.ToUniversalTime(), Path.ChangeExtension(setup.PfxPath, ".cer"));
        }

        if (setup.PasswordConfigured)
            logger.LogWarning("Gateway:Tls:CertificatePassword protects the self-signed certificate; remove it to let the gateway keep a random password in its secret store instead.");
        return certificate;
    }

    /// <summary>When the self-signed certificate in use needs replacing at <paramref name="now"/>.</summary>
    public static bool NeedsRotation(X509Certificate2 certificate, TimeProvider? time = null) =>
        CertificateExpiry.Evaluate(certificate, (time ?? TimeProvider.System).GetUtcNow(), RenewBeforeDays).NeedsRotation;

    // Re-importing with an exportable, machine-independent key set avoids Windows SChannel "no credentials" failures
    // that affect ephemeral keys when used by a TLS server.
    private static X509Certificate2 LoadPfx(string path, string? password) =>
        X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.Exportable);
}
