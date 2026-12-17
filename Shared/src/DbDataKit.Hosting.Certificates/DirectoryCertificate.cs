using System.Security.Cryptography.X509Certificates;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Hosting.Certificates;

/// <summary>
/// The self-signed certificate a server that has nothing else keeps in its own directory: <c>tls.pfx</c> (and the public <c>tls.cer</c>), readable only
/// by the server's account, with its password in the server's own secret store under <see cref="DbDataKit.Secrets.CertificateSecrets.Server"/>.
/// Made on first use and read after. A client pins its fingerprint when it pairs, so nothing else about the certificate needs to be trusted.
/// Design: docs/install.md#the-servers-own-certificate
/// </summary>
public static class DirectoryCertificate
{
    public const string PfxFileName = "tls.pfx";

    /// <summary>The file beside the PFX that held its password in plain text before the password moved into the secret store; moved and deleted when found.</summary>
    public const string PasswordFileName = "tls-pfx-password";

    /// <summary>The options, password source and provider of the certificate in <paramref name="directory"/>, for loading it and for the <c>cert</c> command.</summary>
    /// <param name="directory">The server's volume, where <c>tls.pfx</c> is kept.</param>
    /// <param name="openStore">Opens the server's own secret store (the one in the same volume).</param>
    /// <param name="log">Told when a password file of an earlier version is moved into the store.</param>
    public static (CertificateOptions Options, StoredPfxPassword Secrets, CertificateProvider Provider) Setup(string directory, Func<EncryptedFileSecretStore> openStore, Action<string>? log = null)
    {
        var secrets = new StoredPfxPassword(openStore, Path.Combine(directory, PasswordFileName), log: log);
        var options = new CertificateOptions { Mode = CertificateMode.SelfSigned, Path = Path.Combine(directory, PfxFileName), PasswordSecretName = DbDataKit.Secrets.CertificateSecrets.Server.ToString() };
        return (options, secrets, new CertificateProvider(secrets, restrictFileAccess: Restrict));
    }

    /// <summary>
    /// Loads the certificate in <paramref name="directory"/>, making it (and its password in the store) when there is none. With <paramref name="renewWhenDue"/>
    /// false a certificate that is due is kept: the server's start leaves the renewal to <see cref="ManagementCertificate.Upkeep"/> or to its console.
    /// </summary>
    public static X509Certificate2 Load(string directory, Func<EncryptedFileSecretStore> openStore, Action<string>? log = null, bool renewWhenDue = true)
    {
        Directory.CreateDirectory(directory);
        var (options, _, provider) = Setup(directory, openStore, log);
        return provider.Load(options, renewWhenDue);
    }

    /// <summary>
    /// The management certificate of the server whose volume is <paramref name="directory"/>, serving <paramref name="current"/> (the one its start loaded),
    /// so a console can renew it in place.
    /// </summary>
    public static ManagementCertificate Manage(string directory, Func<EncryptedFileSecretStore> openStore, X509Certificate2 current, Action<string>? log = null, TimeProvider? time = null)
    {
        var (options, secrets, _) = Setup(directory, openStore, log);
        return new ManagementCertificate(options, new CertificateProvider(secrets, time: time, restrictFileAccess: Restrict), time: time, log: log, current: current);
    }

    private static void Restrict(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
