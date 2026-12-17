using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Certificates;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Secrets;
using DbDataKit.Security.Acl;

namespace DbDataGateway.Server.Tls;

/// <summary>
/// The Gateway's settings for its own certificate (<c>tls:</c>) turned into the shared management certificate every service uses
/// (<see cref="ManagementCertificate"/>): a configured PFX, a certificate from the store, or a self-signed certificate made at the first start and kept in
/// the volume. The self-signed one covers the machine's names, localhost and the loopback addresses; the names of the host-name list are covered by the
/// public certificates (<see cref="PublicCertificates"/>), so a change of the list never replaces the certificate a console trusts.
/// The self-signed PFX is encrypted with a random password kept in the Gateway's own secret store (<see cref="StoredPfxPassword"/>), its files restricted to
/// the service identities. A password file an earlier version kept beside the PFX (<c>.pwd</c>) is moved into the store and deleted.
/// The instances of a group share one certificate through <see cref="GroupCertificate"/>.
/// Design: docs/install.md#the-servers-own-certificate
/// </summary>
public static class GatewayTls
{
    public const string SelfSignedFileName = "dbdatagateway-selfsigned.pfx";

    /// <summary>The suffix of the file beside the PFX that held its password before the password moved into the secret store.</summary>
    public const string PasswordFileSuffix = ".pwd";

    /// <summary>The days before its end at which a certificate is renewed: the same for every service.</summary>
    public const int RenewBeforeDays = CertificateOptions.DefaultRenewBeforeDays;

    /// <summary>
    /// The Gateway's own certificate, not loaded yet; null when TLS is off (<c>tls.mode: None</c>). <paramref name="secrets"/> resolves a password given as a
    /// secret reference; <paramref name="group"/> is the group's share of the certificate.
    /// </summary>
    public static ManagementCertificate? Manage(GatewayOptions options, string dataDirectory, ILogger logger, TimeProvider? time = null, string? serviceName = null,
        SecretsRuntime? secrets = null, ICertificateShare? group = null)
    {
        var tls = options.Tls;
        var log = (string line) => logger.LogInformation("{Certificate}", line);
        switch (tls.Mode)
        {
            case TlsMode.None:
                logger.LogWarning("TLS is disabled; credentials and data travel unencrypted.");
                return null;

            case TlsMode.File:
                if (string.IsNullOrWhiteSpace(tls.CertificatePath))
                    throw new InvalidOperationException("Gateway:Tls:CertificatePath is required when Gateway:Tls:Mode is File.");
                // the password may be a secret reference, resolved when the file is read
                var password = string.IsNullOrEmpty(tls.CertificatePassword) ? null
                    : secrets is null ? tls.CertificatePassword : secrets.ResolveSecret("Gateway:Tls:CertificatePassword", tls.CertificatePassword);
                return new ManagementCertificate(
                    new CertificateOptions { Mode = CertificateMode.File, Path = tls.CertificatePath, PasswordSecretName = password is null ? null : "Gateway:Tls:CertificatePassword" },
                    new CertificateProvider(new DelegateSecretSource((_, _) => password ?? "")), time: time, log: log);

            case TlsMode.Store:
                return new ManagementCertificate(StoreOptions(tls), new CertificateProvider(new DelegateSecretSource((_, _) => "")), time: time, log: log);

            default:
                var name = serviceName ?? GatewayHost.ServiceName;
                var setup = CreateSetup(tls, dataDirectory, name, () => SecretsRuntime.OpenStore(options, dataDirectory), time, log: log);
                var directory = Path.GetDirectoryName(Path.GetFullPath(setup.PfxPath));
                if (directory is not null && !Directory.Exists(directory))
                    AclHelper.EnsureRestrictedDirectory(directory, GatewayAcl.KeyFileIdentities(name));
                if (setup.PasswordConfigured)
                    logger.LogWarning("Gateway:Tls:CertificatePassword protects the self-signed certificate; remove it to let the gateway keep a random password in its secret store instead.");
                return new ManagementCertificate(setup.Options, setup.Provider, group, time, log);
        }
    }

    /// <summary>
    /// Loads the Gateway's own certificate now and returns it; null when TLS is off. <paramref name="renewWhenDue"/> is whether a self-signed certificate that
    /// is due is replaced at once (a gateway that joined no console); a gateway whose console renews it keeps the one it has.
    /// </summary>
    public static X509Certificate2? Load(GatewayOptions options, string dataDirectory, ILogger logger, TimeProvider? time = null, string? serviceName = null,
        SecretsRuntime? secrets = null, ICertificateShare? group = null, bool renewWhenDue = true) =>
        Manage(options, dataDirectory, logger, time, serviceName, secrets, group)?.Load(renewWhenDue);

    /// <summary>The certificate named by <c>Gateway:Tls:CertificateThumbprint</c> or <c>CertificateSubject</c> in the certificate store.</summary>
    public static X509Certificate2 LoadFromStore(TlsOptions tls) =>
        new CertificateProvider(new DelegateSecretSource((_, _) => "")).Load(StoreOptions(tls), renewWhenDue: false);

    private static CertificateOptions StoreOptions(TlsOptions tls) => new()
    {
        Mode = CertificateMode.Store,
        Thumbprint = string.IsNullOrWhiteSpace(tls.CertificateThumbprint) ? null : tls.CertificateThumbprint,
        SubjectName = string.IsNullOrWhiteSpace(tls.CertificateSubject) ? null : tls.CertificateSubject,
        StoreLocation = tls.StoreLocation == StoreLocationOption.CurrentUser ? StoreLocation.CurrentUser : StoreLocation.LocalMachine,
    };

    /// <summary>Everything the shared certificate provider and the <c>cert</c> command need for the self-signed mode.</summary>
    public sealed record SelfSignedSetup(CertificateOptions Options, ICertificateSecretSource Secrets, CertificateProvider Provider, string PfxPath, bool PasswordConfigured);

    /// <param name="tls">The Gateway's <c>tls:</c> settings.</param>
    /// <param name="dataDirectory">The volume the PFX is kept in when <c>tls.certificatePath</c> names none.</param>
    /// <param name="serviceName">The service whose identities may read the key files.</param>
    /// <param name="openStore">Opens the Gateway's secret store in the data directory, where the PFX's random password is kept; opened only when the password is needed.</param>
    /// <param name="time">The clock the certificate's dates are taken from.</param>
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
            Mode = CertificateMode.SelfSigned,
            Path = path,
            PasswordSecretName = (passwordSecret ?? DbDataKit.Secrets.CertificateSecrets.Server).ToString(),
        };
        foreach (var host in (hostNames ?? []).Where(h => !string.IsNullOrWhiteSpace(h))) options.AdditionalHostNames.Add(host.Trim());

        var provider = new CertificateProvider(secrets, time: time, restrictFileAccess: file => AclHelper.Restrict(file, identities));
        return new SelfSignedSetup(options, secrets, provider, path, configured);
    }

    /// <summary>When a certificate in use needs replacing at the clock's time: inside its renewal window or past its end.</summary>
    public static bool NeedsRotation(X509Certificate2 certificate, TimeProvider? time = null) =>
        CertificateExpiry.Evaluate(certificate, (time ?? TimeProvider.System).GetUtcNow(), RenewBeforeDays).NeedsRotation;
}
