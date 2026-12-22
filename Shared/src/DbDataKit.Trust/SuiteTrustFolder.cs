using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DbDataKit.Secrets;

namespace DbDataKit.Trust;

/// <summary>
/// Where a part keeps its key with its certificate: a secret of its own store. The key and the certificate are one value, so a renewal that stops half
/// way never leaves a key beside another key's certificate.
/// </summary>
public interface ISuiteKeyStore
{
    /// <summary>The key and certificate in PEM as <see cref="WriteAsync"/> wrote them; null when the part has none.</summary>
    Task<string?> ReadAsync(CancellationToken ct);

    Task WriteAsync(string pem, CancellationToken ct);
}

/// <summary>The key store of a part that keeps its secrets in an <see cref="ISecretStore"/>: the secret <c>dbdatakit:server:trust:key</c>.</summary>
public sealed class SecretStoreSuiteKeys(ISecretStore store, ISecretProvider provider) : ISuiteKeyStore
{
    public static readonly SecretName Name = new("server", "trust", "key");

    public async Task<string?> ReadAsync(CancellationToken ct)
    {
        using var value = await provider.TryResolveAsync(Name.ToRef(), ct);
        return value is null || value.IsEmpty ? null : value.RevealString();
    }

    public async Task WriteAsync(string pem, CancellationToken ct)
    {
        using var value = SecretValue.From(pem);
        await store.SetAsync(Name, value, ct);
    }
}

/// <summary>
/// A part's suite trust on its own machine: its key and certificate in its key store, and in the folder <c>trust/</c> of its volume the suite's root
/// (<c>authority.pem</c>), a copy of its certificate (<c>certificate.pem</c>, for other programs on the machine to read) and the newest trust bundle it
/// was given (<c>bundle.json</c>). A part that has not joined a console since it began issuing certificates has none of them.
/// Design: docs/suite-trust.md#on-each-part
/// </summary>
/// <param name="folder">The folder <c>trust/</c> of the part's volume.</param>
/// <param name="keys">Where the part keeps its key and certificate.</param>
public sealed class SuiteTrustFolder(string folder, ISuiteKeyStore keys)
{
    public const string FolderName = "trust";
    public const string AuthorityFile = "authority.pem";
    public const string CertificateFile = "certificate.pem";

    private readonly Lock _gate = new();
    private TrustBundle? _bundle;
    private bool _bundleRead;

    /// <summary>The folder of a part whose volume is <paramref name="volume"/>.</summary>
    public static string In(string volume) => Path.Combine(volume, FolderName);

    public string Folder => folder;

    public string BundlePath => Path.Combine(folder, TrustBundle.FileName);

    /// <summary>The suite's root the part keeps; null before its first certificate.</summary>
    public X509Certificate2? Root()
    {
        var path = Path.Combine(folder, AuthorityFile);
        return File.Exists(path) ? X509Certificate2.CreateFromPem(File.ReadAllText(path)) : null;
    }

    /// <summary>The part's credential; null before its first certificate. Throws <see cref="InvalidDataException"/> when what is kept cannot be read.</summary>
    public async Task<SuiteCredential?> CredentialAsync(CancellationToken ct = default)
    {
        if (await keys.ReadAsync(ct) is not { } pem || Root() is not { } root) return null;
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            using var certificate = X509Certificate2.CreateFromPem(pem);
            return new SuiteCredential(key, certificate, root);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new InvalidDataException("This part's suite key and certificate cannot be read from its store: " + ex.Message, ex);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Keeps a certificate the console issued for <paramref name="key"/>, with the root it was issued under: the key store first, then the files.</summary>
    public async Task KeepAsync(ECDsa key, X509Certificate2 certificate, X509Certificate2 root, CancellationToken ct = default)
    {
        using var check = new SuiteCredential(ECDsa.Create(key.ExportParameters(true)), certificate, root);
        await keys.WriteAsync(key.ExportPkcs8PrivateKeyPem() + "\n" + certificate.ExportCertificatePem() + "\n", ct);
        Directory.CreateDirectory(folder);
        Write(AuthorityFile, root.ExportCertificatePem() + "\n");
        Write(CertificateFile, certificate.ExportCertificatePem() + "\n");
    }

    /// <summary>The bundle the part holds, checked against its root; null when it holds none. A file that fails the check throws <see cref="TrustBundleException"/> naming it.</summary>
    public TrustBundle? Bundle()
    {
        lock (_gate)
        {
            if (_bundleRead) return _bundle;
        }
        var read = Root() is { } root ? TrustBundle.ReadFile(BundlePath, root) : null;
        lock (_gate)
        {
            _bundle = read;
            _bundleRead = true;
            return _bundle;
        }
    }

    /// <summary>
    /// Keeps <paramref name="text"/> as the part's bundle when it is signed by the root the part holds and not older than the bundle it holds; returns the
    /// bundle kept. Throws <see cref="TrustBundleException"/> when it is not signed by the authority or is older.
    /// </summary>
    public TrustBundle KeepBundle(string text, string source)
    {
        var root = Root() ?? throw new TrustBundleException($"The trust bundle {source} cannot be checked: this part holds no suite root yet.");
        var bundle = TrustBundle.Verify(text, root, source);
        TrustBundle? held;
        try { held = Bundle(); }
        catch (TrustBundleException) { held = null; }
        if (held is not null && bundle.Issued < held.Issued)
            throw new TrustBundleException($"The trust bundle {source} was made at {bundle.Issued:u}, before the one this part holds ({held.Issued:u}); it is not used.");
        Directory.CreateDirectory(folder);
        Write(TrustBundle.FileName, text);
        lock (_gate)
        {
            _bundle = bundle;
            _bundleRead = true;
        }
        return bundle;
    }

    /// <summary>The revocation list the part holds now; empty with no bundle or one that cannot be used.</summary>
    public IReadOnlyCollection<RevokedCertificate> Revoked()
    {
        try { return Bundle()?.Revoked ?? []; }
        catch (TrustBundleException) { return []; }
    }

    /// <summary>The check of peers this part makes, with the revocation list of its bundle; null before its first certificate.</summary>
    public SuitePeers? Peers(TimeProvider? clock = null) => Root() is { } root ? new SuitePeers(root, Revoked, clock) : null;

    private void Write(string name, string text)
    {
        var path = Path.Combine(folder, name);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }
}
