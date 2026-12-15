using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Secrets;
using DbDataKit.Security.Acl;

namespace DbDataGateway.Server.Tls;

/// <summary>
/// The certificate the public and Flight SQL listeners serve at each handshake, by the name the client asks for (SNI), from the group's host-name list:
/// <list type="bullet">
/// <item>a name on the list (or under a wildcard on it) whose entry has a certificate: that certificate;</item>
/// <item>any other name on the list, with a self-signed Gateway (<c>tls.mode: SelfSigned</c>): the public self-signed certificate, which covers every name on the list and is kept apart from the Gateway's own;</item>
/// <item>with a certificate from a file or the certificate store: the Gateway's own certificate, which the administrator makes valid for the names;</item>
/// <item>a name that is not on the list, an IP address, or no name: the Gateway's own certificate.</item>
/// </list>
/// The management listener never asks here: it serves the Gateway's own certificate, which the console pins when the Gateway joins, so a change to the list or to a name's certificate never changes what the console trusts.
/// A certificate that cannot be read is reported once and the next certificate in the order is served.
/// Design: docs/serving-layer.md#host-names
/// </summary>
public sealed class PublicCertificates(GatewayHostNames names, TlsCertificateHolder own, Func<GatewayOptions> options, SecretsRuntime secrets, ILogger log, GroupCertificate? group = null, TimeProvider? time = null)
{
    /// <summary>The file the public self-signed certificate is kept in, in the data directory, beside the Gateway's own.</summary>
    public const string SelfSignedFileName = "dbdatagateway-public-selfsigned.pfx";

    /// <summary>The secret that holds the password of the public self-signed certificate (<see cref="SelfSignedFileName"/>), beside the server's own in the Gateway's secret store.</summary>
    public static readonly DbDataKit.Secrets.SecretName PasswordSecret = new("server", "tls", "public-pfx-password");

    private readonly ConcurrentDictionary<string, X509Certificate2?> _loaded = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _reported = new(StringComparer.Ordinal);
    private readonly object _selfSignedGate = new();
    private (string Key, X509Certificate2 Certificate)? _selfSigned;

    /// <summary>The list in use.</summary>
    public GatewayHostNames Names => names;

    /// <summary>For <c>ServerCertificateSelector</c>: never throws, and serves the Gateway's own certificate when nothing better can be had.</summary>
    public X509Certificate2? Select(string? serverName)
    {
        try
        {
            var list = names.Current();
            if (list.EntryFor(serverName) is not { } entry) return own.Current;
            if (entry.Certificate is not null && OfEntry(entry) is { } given) return given;
            if (options().Tls.Mode == TlsMode.SelfSigned && SelfSigned(list) is { } made) return made;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report("select", $"The certificate for {serverName} could not be chosen, so the Gateway's own is served: {ex.Message}");
        }
        return own.Current;
    }

    /// <summary>The certificate an entry names, loaded once per secret reference and kept; null when it cannot be read (reported once).</summary>
    public X509Certificate2? OfEntry(HostNameEntry entry)
    {
        var key = $"{entry.Name}|{entry.Certificate}|{entry.CertificatePassword}";
        return _loaded.GetOrAdd(key, _ =>
        {
            try { return Load(entry); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Report(key, $"The certificate of {entry.Name} ({entry.Certificate}) cannot be used, so another is served for it: {ex.Message}");
                return null;
            }
        });
    }

    /// <summary>Reads the certificate an entry names from the Gateway's secrets. Fails naming the secret when it is missing or is not a PFX with a private key.</summary>
    public X509Certificate2 Load(HostNameEntry entry)
    {
        var pfx = secrets.ResolveSecret("Gateway:HostNames:Certificate", entry.Certificate!) ?? throw new InvalidOperationException($"the secret {entry.Certificate} is not set");
        var password = entry.CertificatePassword is { } p ? secrets.ResolveSecret("Gateway:HostNames:CertificatePassword", p) : null;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(pfx.Trim()); }
        catch (FormatException ex) { throw new InvalidOperationException($"the secret {entry.Certificate} is not a base64 PFX", ex); }
        var certificate = X509CertificateLoader.LoadPkcs12(bytes, password, X509KeyStorageFlags.Exportable);
        if (!certificate.HasPrivateKey) throw new InvalidOperationException($"the PFX in {entry.Certificate} holds no private key");
        return certificate;
    }

    /// <summary>
    /// The public self-signed certificate for <paramref name="list"/>: made when there is none, when it does not cover every name on the list, or when it is due for renewal. In a group it is kept in the state (encrypted with
    /// the group's key), so every instance serves the same one.
    /// </summary>
    public X509Certificate2? SelfSigned(HostNameList list)
    {
        if (list.Names.Count == 0) return null;
        var key = string.Join(",", list.Names.Select(n => n.Name).Order(StringComparer.Ordinal));
        var held = _selfSigned;
        if (held is { } h && h.Key == key && !CertificateProvider.NeedsRotation(h.Certificate, time)) return h.Certificate;
        lock (_selfSignedGate)
        {
            held = _selfSigned;
            if (held is { } again && again.Key == key && !CertificateProvider.NeedsRotation(again.Certificate, time)) return again.Certificate;
            var wanted = list.Names.Select(n => n.Name).ToList();
            bool Unfit(X509Certificate2 c) => CertificateProvider.NeedsRotation(c, time) || !wanted.All(n => HostNames.CertificateCovers(c, n));
            var current = options();
            X509Certificate2 Local() => LoadOrCreateLocal(current, wanted);
            var made = group is { Enabled: true } ? group.Choose(Local, Unfit) : Local();
            _selfSigned = (key, made);
            log.LogInformation("The public listener serves the self-signed certificate {Thumbprint} for {Names}, valid until {NotAfter:u}.", made.Thumbprint, key, made.NotAfter.ToUniversalTime());
            return made;
        }
    }

    private static X509Certificate2 LoadOrCreateLocal(GatewayOptions current, IReadOnlyList<string> wanted)
    {
        var dataDirectory = GatewayHost.ResolveDataDirectory(current);
        var tls = new TlsOptions { Mode = TlsMode.SelfSigned, CertificatePath = Path.Combine(dataDirectory, SelfSignedFileName), SelfSignedValidityDays = current.Tls.SelfSignedValidityDays };
        var setup = CertificateProvider.CreateSetup(tls, dataDirectory, GatewayHost.ServiceName, () => SecretsRuntime.OpenStore(current, dataDirectory), null, wanted, PasswordSecret);
        var directory = Path.GetDirectoryName(Path.GetFullPath(setup.PfxPath));
        if (directory is not null && !Directory.Exists(directory)) AclHelper.EnsureRestrictedDirectory(directory, GatewayAcl.KeyFileIdentities(GatewayHost.ServiceName));
        return setup.Provider.LoadAsync(setup.Options).GetAwaiter().GetResult();
    }

    private void Report(string key, string message)
    {
        if (_reported.TryAdd(key + "|" + message, true)) log.LogWarning("{Problem}", message);
    }
}
