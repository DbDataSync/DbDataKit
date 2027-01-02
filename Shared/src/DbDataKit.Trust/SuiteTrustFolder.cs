using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DbDataKit.Secrets;

namespace DbDataKit.Trust;

/// <summary>
/// Where a peer keeps its key with its certificate: a secret of its own store. The key and the certificate are one value, so a renewal that stops half
/// way never leaves a key beside another key's certificate.
/// </summary>
public interface ISuiteKeyStore
{
    /// <summary>The key and certificate in PEM as <see cref="WriteAsync"/> wrote them; null when the peer has none.</summary>
    Task<string?> ReadAsync(CancellationToken ct);

    Task WriteAsync(string pem, CancellationToken ct);
}

/// <summary>A key store opened when it is first read or written, so a server can make its trust folder before its secret store is open.</summary>
public sealed class LazySuiteKeys(Func<ISuiteKeyStore> open) : ISuiteKeyStore
{
    private readonly Lazy<ISuiteKeyStore> _store = new(open);

    public Task<string?> ReadAsync(CancellationToken ct) => _store.Value.ReadAsync(ct);

    public Task WriteAsync(string pem, CancellationToken ct) => _store.Value.WriteAsync(pem, ct);
}

/// <summary>The key store of a peer that keeps its secrets in an <see cref="ISecretStore"/>: the secret <c>dbdatakit:server:trust:key</c>.</summary>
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
/// The key of a peer's certificate in a file of its own, readable by its owner alone: for a program that keeps its keys in a folder of files (the host
/// service's key folder) rather than a secret store.
/// </summary>
public sealed class FileSuiteKeys(string path) : ISuiteKeyStore
{
    public async Task<string?> ReadAsync(CancellationToken ct) => File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : null;

    public async Task WriteAsync(string pem, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".new";
        await File.WriteAllTextAsync(temporary, "", ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await File.WriteAllTextAsync(temporary, pem, ct);
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>
/// A peer's suite trust on its own machine: its key and certificate in its key store, and in the folder <c>trust/</c> of its volume the suite's root
/// (<c>authority.pem</c>), the issuing key's certificate (<c>issuing.pem</c>), a copy of its own certificate (<c>certificate.pem</c>, for other programs
/// on the machine to read), the newest published policy it was given (<c>policy.json</c>), the highest key list it has seen (<c>key-list.json</c>,
/// <see cref="SuiteKeyList"/>) and every revocation it has seen and that has not ended (<c>revoked.json</c>). A revocation stays until the certificate
/// ends, even when a later policy no longer lists it: a console restored from a backup cannot admit again a peer this peer saw revoked. The key list
/// only rises: a policy or a list numbered below it is refused, so keys that were replaced sign nothing this peer takes.
/// Design: docs/suite-trust.md#on-each-trusted-suite-peer
/// </summary>
/// <param name="folder">The folder <c>trust/</c> of the peer's volume.</param>
/// <param name="keys">Where the peer keeps its key and certificate.</param>
/// <param name="clock">The clock a policy and the revocations are checked at.</param>
public sealed class SuiteTrustFolder(string folder, ISuiteKeyStore keys, TimeProvider? clock = null)
{
    public const string FolderName = "trust";
    public const string AuthorityFile = "authority.pem";
    public const string IssuingFile = "issuing.pem";
    public const string CertificateFile = "certificate.pem";
    public const string RevokedFile = "revoked.json";

    /// <summary>The console's listener for peers this peer joined, which it renews and fetches the policy at.</summary>
    public const string ConsoleFile = "console.txt";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private PublishedPolicy? _policy;
    private (DateTime Policy, long Length, DateTime Root, DateTime Keys)? _policyStamp;
    private SuiteKeyList? _keys;
    private (DateTime Keys, long Length, DateTime Root)? _keysStamp;

    /// <summary>The folder of a peer whose volume is <paramref name="volume"/>.</summary>
    public static string In(string volume) => Path.Combine(volume, FolderName);

    public string Folder => folder;

    public string PolicyPath => Path.Combine(folder, PublishedPolicy.FileName);

    /// <summary>Where the peer keeps the highest key list it has seen.</summary>
    public string KeysPath => Path.Combine(folder, SuiteKeyList.FileName);

    /// <summary>The suite's root the peer keeps; null before its first certificate.</summary>
    public X509Certificate2? Root() => ReadCertificate(AuthorityFile);

    /// <summary>The suite's trust domain, which the root the peer keeps carries; null before its first certificate.</summary>
    public string? TrustDomain()
    {
        using var root = Root();
        return root is null ? null : SuiteCertificates.TrustDomainOf(root);
    }

    /// <summary>The issuing keys' certificates the peer knows: the one its certificate came with, and those its policy lists.</summary>
    public IReadOnlyCollection<X509Certificate2> Issuing()
    {
        var list = new List<X509Certificate2>();
        if (ReadCertificate(IssuingFile) is { } own) list.Add(own);
        try { list.AddRange(Policy()?.Issuing ?? []); }
        catch (PublishedPolicyException) { /* a policy that does not read adds none */ }
        return list;
    }

    private X509Certificate2? ReadCertificate(string name)
    {
        var path = Path.Combine(folder, name);
        return File.Exists(path) ? X509Certificate2.CreateFromPem(File.ReadAllText(path)) : null;
    }

    /// <summary>The peer's own certificate, without its key; null before its first. The caller disposes it.</summary>
    public X509Certificate2? Certificate() => ReadCertificate(CertificateFile);

    /// <summary>The peer's credential; null before its first certificate. Throws <see cref="InvalidDataException"/> when what is kept cannot be read.</summary>
    public async Task<SuiteCredential?> CredentialAsync(CancellationToken ct = default)
    {
        if (await keys.ReadAsync(ct) is not { } pem || Root() is not { } root || ReadCertificate(IssuingFile) is not { } issuing) return null;
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            using var certificate = X509Certificate2.CreateFromPem(pem);
            return new SuiteCredential(key, certificate, issuing, root);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new InvalidDataException("This peer's suite key and certificate cannot be read from its store: " + ex.Message, ex);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Keeps a certificate the console issued for <paramref name="key"/>, with the issuing key's certificate and the root it chains to: the key store
    /// first, then the files. Throws <see cref="InvalidDataException"/> when the certificate is not the key's or does not chain to the root.
    /// </summary>
    public async Task KeepAsync(ECDsa key, X509Certificate2 certificate, X509Certificate2 issuing, X509Certificate2 root, CancellationToken ct = default)
    {
        SuiteCertificates.RequireKey(certificate, key, "The suite certificate does not belong to this peer's key.");
        if (SuitePeers.Chain(certificate, root, [issuing], _clock.GetUtcNow(), length: 3) is { } problem)
            throw new InvalidDataException("The suite certificate the console gave cannot be used: " + problem + ".");
        if (SuiteCertificates.NameOf(certificate) is null) throw new InvalidDataException("The suite certificate the console gave names no peer.");
        await keys.WriteAsync(key.ExportPkcs8PrivateKeyPem() + "\n" + certificate.ExportCertificatePem() + "\n", ct);
        Directory.CreateDirectory(folder);
        Write(AuthorityFile, root.ExportCertificatePem() + "\n");
        Write(IssuingFile, issuing.ExportCertificatePem() + "\n");
        Write(CertificateFile, certificate.ExportCertificatePem() + "\n");
    }

    /// <summary>The console's listener for peers this peer joined; null before its join.</summary>
    public Uri? Console()
    {
        var path = Path.Combine(folder, ConsoleFile);
        return File.Exists(path) && Uri.TryCreate(File.ReadAllText(path).Trim(), UriKind.Absolute, out var console) && console.Scheme == Uri.UriSchemeHttps ? console : null;
    }

    /// <summary>
    /// Keeps what the console at <paramref name="console"/> answered a join with: the certificate issued for <paramref name="key"/>, what it chains to,
    /// the published policy, and the console's address for the renewals.
    /// </summary>
    public async Task KeepIssuedAsync(ECDsa key, SuiteIssued issued, string source, Uri console, CancellationToken ct = default)
    {
        X509Certificate2 certificate, issuing, root;
        try
        {
            certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
            issuing = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Issuing));
            root = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Authority));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new InvalidDataException($"The suite certificate {source} is not base64 of a certificate.", ex);
        }
        using (certificate)
        using (issuing)
        using (root)
            await KeepAsync(key, certificate, issuing, root, ct);
        Write(ConsoleFile, console.GetLeftPart(UriPartial.Authority) + "\n");
        if (issued.Policy is { } policy) KeepPolicy(policy, source);
    }

    /// <summary>
    /// The policy the peer holds, checked against its root; null when it holds none. A file that fails the check throws <see cref="PublishedPolicyException"/>
    /// naming it. The policy read is kept while its file and the root's are unchanged, so a policy another object of the same folder wrote (a join, the
    /// keeper's fetch) is read at the next call, never hidden by a read made before it.
    /// </summary>
    public PublishedPolicy? Policy()
    {
        var stamp = PolicyStamp();
        lock (_gate)
            if (_policyStamp == stamp) return _policy;
        var read = Root() is { } root ? PublishedPolicy.ReadFile(PolicyPath, root, _clock.GetUtcNow(), KeysForPolicy()) : null;
        lock (_gate)
        {
            _policy = read;
            _policyStamp = stamp;
            return _policy;
        }
    }

    // when the policy's file, the root's and the key list's were last written, and the policy's length: a missing file reads as the earliest time
    private (DateTime Policy, long Length, DateTime Root, DateTime Keys) PolicyStamp()
    {
        var policy = new FileInfo(PolicyPath);
        return (policy.Exists ? policy.LastWriteTimeUtc : DateTime.MinValue, policy.Exists ? policy.Length : -1, Written(AuthorityFile), Written(SuiteKeyList.FileName));
    }

    private DateTime Written(string name) => File.Exists(Path.Combine(folder, name)) ? File.GetLastWriteTimeUtc(Path.Combine(folder, name)) : DateTime.MinValue;

    /// <summary>
    /// The key list in force: the highest the peer has seen, checked against its root; null when it holds none. A file that fails the check throws
    /// <see cref="SuiteKeyListException"/> with <see cref="SuiteKeyList.Unreadable"/>, and every check that needs the list (<see cref="Policy"/>,
    /// <see cref="KeepPolicy"/>, <see cref="Peers"/>, a management key's) refuses with that message.
    /// </summary>
    public SuiteKeyList? Keys()
    {
        var file = new FileInfo(KeysPath);
        var stamp = (file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue, file.Exists ? file.Length : -1, Written(AuthorityFile));
        lock (_gate)
            if (_keysStamp == stamp) return _keys;
        SuiteKeyList? read = null;
        if (file.Exists && Root() is { } root)
        {
            try { read = SuiteKeyList.Verify(File.ReadAllText(KeysPath, Encoding.UTF8), root, "in this file"); }
            catch (Exception ex) when (ex is IOException or SuiteKeyListException)
            {
                throw new SuiteKeyListException(SuiteKeyList.Unreadable(KeysPath, ex.Message), ex);
            }
        }
        lock (_gate)
        {
            _keys = read;
            _keysStamp = stamp;
            return _keys;
        }
    }

    // the key list held, or none when its file does not read: only for taking a newer list signed by the root, which writes the file again
    private SuiteKeyList? HeldKeys()
    {
        try { return Keys(); }
        // recovery: a list the root signed is taken in place of a file that does not read; every other check refuses until it does
        catch (SuiteKeyListException) { return null; }
    }

    // the key list in force for a policy's check: a file that does not read refuses the policy with the same message as every other check
    private SuiteKeyList? KeysForPolicy()
    {
        try { return Keys(); }
        catch (SuiteKeyListException ex) { throw new PublishedPolicyException(ex.Message, ex); }
    }

    /// <summary>
    /// Keeps <paramref name="text"/> as the peer's key list when the suite's root signed it and it is numbered above the one held; returns the list the
    /// peer holds after it. Throws <see cref="SuiteKeyListException"/> naming <paramref name="source"/> when the root did not sign it or it is numbered
    /// below the one held.
    /// </summary>
    public SuiteKeyList KeepKeys(string text, string source)
    {
        var root = Root() ?? throw new SuiteKeyListException($"The key list {source} cannot be checked: this peer holds no suite root yet.");
        var held = HeldKeys();
        var newest = SuiteKeyList.Newest(held, SuiteKeyList.Verify(text, root, source), source);
        if (newest != held) KeepNewest(newest);
        return newest;
    }

    private void KeepNewest(SuiteKeyList keys)
    {
        Directory.CreateDirectory(folder);
        Write(SuiteKeyList.FileName, keys.Text);
        lock (_gate)
        {
            _keys = null;
            _keysStamp = null;
        }
    }

    /// <summary>Raised when <see cref="KeepPolicy"/> has kept a policy: what a service holds under the policy before it is looked at again.</summary>
    public event Action? PolicyKept;

    /// <summary>
    /// Keeps <paramref name="text"/> as the peer's policy when it is signed by the suite's policy key and its number is not lower than the one the peer holds
    /// (the same number only when made later); returns the policy kept, or the one held when <paramref name="text"/> is that one again. Throws
    /// <see cref="PublishedPolicyException"/> naming <paramref name="source"/> otherwise.
    /// </summary>
    public PublishedPolicy KeepPolicy(string text, string source)
    {
        var root = Root() ?? throw new PublishedPolicyException($"The published policy {source} cannot be checked: this peer holds no suite root yet.");
        var keys = KeysForPolicy();
        var policy = PublishedPolicy.Verify(text, root, source, _clock.GetUtcNow(), keys);
        // a peer takes the whole policy or its own part, never another group's
        if (policy.For is { } part && Own() is { } own && PolicyParts.KeyOf(own) is { } mine && part != mine)
            throw new PublishedPolicyException($"The published policy {source} is the part for {part}; this peer is {mine} and takes only its own part.");
        PublishedPolicy? held;
        try { held = Policy(); }
        catch (PublishedPolicyException) { held = null; }
        if (held is not null && (policy.Sequence < held.Sequence || (policy.Sequence == held.Sequence && policy.Issued < held.Issued)))
            throw new PublishedPolicyException($"The published policy {source} is number {policy.Sequence} of {policy.Issued:u}, older than number {held.Sequence} of {held.Issued:u} this peer holds; it is not used.");
        if (policy.Keys is { } carried && (keys is null || carried.Number > keys.Number)) KeepNewest(carried);
        Directory.CreateDirectory(folder);
        Write(PublishedPolicy.FileName, text);
        AddRevoked(policy.Revoked);
        var stamp = PolicyStamp();
        lock (_gate)
        {
            _policy = policy;
            _policyStamp = stamp;
        }
        PolicyKept?.Invoke();
        return policy;
    }

    // the peer's own name, from the certificate it holds; null before its first
    private SuiteName? Own()
    {
        using var certificate = Certificate();
        return certificate is null ? null : SuiteCertificates.NameOf(certificate);
    }

    /// <summary>The revocations the peer holds now: those of its policy and those it saw before, until each certificate ends.</summary>
    public IReadOnlyCollection<RevokedCertificate> Revoked()
    {
        var now = _clock.GetUtcNow();
        var kept = ReadRevoked();
        try { kept.AddRange(Policy()?.Revoked ?? []); }
        catch (PublishedPolicyException) { /* a policy that does not read adds none; the kept list still holds */ }
        return [.. kept.Where(r => r.Until + SuiteClock.Tolerance > now).DistinctBy(r => r.Serial)];
    }

    /// <summary>The check of peers this peer makes, with its issuing keys, its key list and its revocation list; null before its first certificate.</summary>
    public SuitePeers? Peers()
    {
        if (Root() is not { } root) return null;
        var issuing = Issuing();
        return new SuitePeers(root, () => issuing, Revoked, _clock, Issued, Expired, Keys);
    }

    /// <summary>The certificates the console published as issued, from the peer's policy; null while it holds none that reads.</summary>
    public IReadOnlyCollection<IssuedCertificate>? Issued()
    {
        try { return Policy()?.Certificates; }
        catch (PublishedPolicyException) { return null; }
    }

    /// <summary>
    /// Why this peer refuses secret reads, proxy source reads and calls from peers now: its policy is past its next update by more than the policy's
    /// staleness ceiling (<see cref="TrustPolicy.StaleDays"/>). Null while it is not, and while it holds no policy (it refuses those then anyway).
    /// </summary>
    public string? Expired()
    {
        try { return Policy()?.Expired(_clock.GetUtcNow()); }
        catch (PublishedPolicyException ex) { return ex.Message; }
    }

    /// <summary>Why the peer's policy does not let it decide well now: none held, or older than a day; null when it is current.</summary>
    public string? PolicyProblem()
    {
        try
        {
            return Policy() switch
            {
                null => "this peer holds no policy from the console, so it refuses every call but joining, renewing and fetching the policy",
                var p when p.Expired(_clock.GetUtcNow()) is { } expired => expired,
                var p when p.Stale(_clock.GetUtcNow()) => $"this peer's policy (number {p.Sequence}) was made at {p.Issued:u}, more than a day ago: the console has not been reached since",
                _ => null,
            };
        }
        catch (PublishedPolicyException ex) { return ex.Message; }
    }

    private List<RevokedCertificate> ReadRevoked()
    {
        var path = Path.Combine(folder, RevokedFile);
        if (!File.Exists(path)) return [];
        try { return JsonSerializer.Deserialize<List<RevokedCertificate>>(File.ReadAllText(path), Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private void AddRevoked(IReadOnlyList<RevokedCertificate> added)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var all = ReadRevoked().Concat(added).Where(r => r.Until + SuiteClock.Tolerance > now).DistinctBy(r => r.Serial).ToList();
            Write(RevokedFile, JsonSerializer.Serialize(all, Json));
        }
    }

    private void Write(string name, string text)
    {
        var path = Path.Combine(folder, name);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }
}
