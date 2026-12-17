using System.Security.Cryptography;
using System.Text;
using DbDataKit.Security.Acl;

namespace DbDataKit.Secrets.Store;

/// <summary>
/// The data keys of a secret store, one file per key in a directory only the service can reach: <c>keys/&lt;id&gt;.key</c>, and <c>keys/active</c> naming the one new values use. A key file is
/// <c>DBKEY</c>, a format byte, the kind of <see cref="IKeyProtector"/> that wrote it, and what that protector returned. Every read checks the permissions first and refuses a file or
/// directory others can read (<see cref="KeyPermissionException"/>); files are written restricted before any content is in them, and replaced atomically.
/// </summary>
public sealed class KeyRing : IKeySource
{
    public const int KeyLength = 32;

    private static readonly byte[] Magic = "DBKEY"u8.ToArray();
    private const byte Format = 1;
    private const UnixFileMode GroupAndOther = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly string _directory;
    private readonly IKeyProtector _protector;
    private readonly string[] _identities;

    /// <param name="directory">The key directory (for example <c>&lt;data&gt;/secrets/keys</c>).</param>
    /// <param name="protector">How a key is kept at rest.</param>
    /// <param name="windowsIdentities">Who may reach the files on Windows (default: the current user, SYSTEM, Administrators and the accounts of the services that run on the data directory); ignored elsewhere.</param>
    public KeyRing(string directory, IKeyProtector? protector = null, IEnumerable<string>? windowsIdentities = null)
    {
        _directory = Path.GetFullPath(directory);
        _protector = protector ?? new RestrictedFileKeyProtector();
        _identities = (windowsIdentities ?? AclHelper.DefaultIdentities(Path.GetFullPath(Path.Combine(directory, "..", "..")))).ToArray();
    }

    public string DirectoryPath => _directory;

    public string ActiveKeyId =>
        ReadActive() ?? throw new InvalidOperationException($"The key ring '{_directory}' has no active key; create one first.");

    /// <summary>True when the ring has at least one key.</summary>
    public bool HasKeys => KeyIds().Count > 0;

    public IReadOnlyList<string> KeyIds()
    {
        if (!System.IO.Directory.Exists(_directory)) return [];
        return System.IO.Directory.EnumerateFiles(_directory, "*.key").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Makes sure the ring has an active key, creating its first one when it has none. Safe to call from several threads and processes at
    /// once on a fresh directory (a server and the workers it starts, all opening the store for the first time): they take turns on a lock
    /// file beside the key directory, so exactly one key is made and every caller ends up with the same active key. A ring that has keys
    /// but no <c>active</c> file (an interrupted first start) gets its first key activated rather than a new one.
    /// </summary>
    public void EnsureActiveKey()
    {
        if (ReadActive() is not null) return;
        EnsureDirectory();
        using var gate = AcquireCreationLock();
        if (ReadActive() is not null) return;
        var ids = KeyIds();
        if (ids.Count == 0) CreateKey(activate: true);
        else Activate(ids[0]);
    }

    // Beside the key directory, not in it: VerifyAll checks every file in the directory, and this one holds nothing.
    private FileStream AcquireCreationLock()
    {
        var path = _directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".lock";
        for (var attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) when (attempt < 400) { Thread.Sleep(25); }
            catch (IOException ex) { throw new InvalidOperationException($"Could not lock the key ring '{_directory}' to create its first key: another process is holding '{path}'.", ex); }
        }
    }

    /// <summary>Makes a new random key and returns its id. It becomes the active key when the ring had none or when <paramref name="activate"/> says so.</summary>
    public string CreateKey(bool activate = false)
    {
        EnsureDirectory();
        var key = RandomNumberGenerator.GetBytes(KeyLength);
        try
        {
            var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
            var blob = _protector.Protect(key);
            var content = new byte[Magic.Length + 2 + blob.Length];
            Magic.CopyTo(content, 0);
            content[Magic.Length] = Format;
            content[Magic.Length + 1] = _protector.Kind;
            blob.CopyTo(content, Magic.Length + 2);
            WriteAtomically(KeyPath(id), content);
            if (activate || ReadActive() is null) Activate(id);
            return id;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>
    /// Stores a key that was made elsewhere (a restored backup, plan 22a GP21) under its own id, protected by this host's protector. A ring that already has the id is refused: a restore never replaces a key.
    /// It becomes the active key when <paramref name="activate"/> says so or the ring has none.
    /// </summary>
    public void AddKey(string id, ReadOnlySpan<byte> key, bool activate)
    {
        ValidateId(id);
        if (key.Length != KeyLength) throw new ArgumentException($"A key is {KeyLength * 8} bits.", nameof(key));
        EnsureDirectory();
        if (File.Exists(KeyPath(id))) throw new InvalidOperationException($"The key ring '{_directory}' already has the key '{id}'; a restore never replaces a key.");
        var blob = _protector.Protect(key);
        var content = new byte[Magic.Length + 2 + blob.Length];
        Magic.CopyTo(content, 0);
        content[Magic.Length] = Format;
        content[Magic.Length + 1] = _protector.Kind;
        blob.CopyTo(content, Magic.Length + 2);
        WriteAtomically(KeyPath(id), content);
        if (activate || ReadActive() is null) Activate(id);
    }

    /// <summary>The id of the active key, or null when the ring has none.</summary>
    public string? ActiveKeyIdOrNull => ReadActive();

    /// <summary>
    /// The active key as a report shows it, without opening it: its id, the kind of protector that wrote it (<see cref="KeyProtectorKinds"/>) and when it
    /// became the active key, which is when the ring was made or last rotated. Null when the ring has no active key, or the files cannot be read.
    /// </summary>
    public ActiveKeyInfo? DescribeActive()
    {
        try
        {
            if (ReadActive() is not { } id) return null;
            var path = KeyPath(id);
            if (!File.Exists(path)) return null;
            var content = ReadShared(path);
            byte? kind = content.Length >= Magic.Length + 2 && content.AsSpan(0, Magic.Length).SequenceEqual(Magic) ? content[Magic.Length + 1] : null;
            var since = new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(_directory, "active")), TimeSpan.Zero);
            return new ActiveKeyInfo(id, kind, since);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or KeyPermissionException)
        {
            return null;
        }
    }

    /// <summary>Makes <paramref name="id"/> the key new values are encrypted with.</summary>
    public void Activate(string id)
    {
        if (!File.Exists(KeyPath(id))) throw new KeyNotFoundException($"The key ring '{_directory}' has no key '{id}'.");
        EnsureDirectory();
        WriteAtomically(Path.Combine(_directory, "active"), Encoding.UTF8.GetBytes(id));
    }

    public byte[] GetKey(string id)
    {
        ValidateId(id);
        var path = KeyPath(id);
        if (!File.Exists(path)) throw new KeyNotFoundException($"The key ring '{_directory}' has no key '{id}'.");
        VerifyPermissions(_directory);
        VerifyPermissions(path);
        var content = ReadShared(path);
        if (content.Length < Magic.Length + 2 || !content.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException($"'{path}' is not a secret key file.");
        if (content[Magic.Length] != Format) throw new InvalidDataException($"'{path}' is key file format {content[Magic.Length]}; this build reads format {Format}.");
        if (content[Magic.Length + 1] != _protector.Kind)
            throw new InvalidDataException($"'{path}' was written by key protection kind {content[Magic.Length + 1]}, but this host uses {_protector.Description} (kind {_protector.Kind}). A key file made on another machine or by another protection cannot be read here. " + SecretKeyBackup.RekeyHint);
        var key = _protector.Unprotect(content.AsSpan(Magic.Length + 2));
        if (key.Length != KeyLength) { CryptographicOperations.ZeroMemory(key); throw new InvalidDataException($"'{path}' does not hold a {KeyLength * 8}-bit key."); }
        return key;
    }

    /// <summary>
    /// Writes each key that <paramref name="previous"/> protected again with this ring's protector, so a ring whose protection changed (the host's
    /// master key sealed to the TPM, or no longer) keeps its keys. Keys of any other kind are left as they are. Returns how many were written.
    /// </summary>
    public int Reprotect(IKeyProtector previous)
    {
        if (previous.Kind == _protector.Kind || !System.IO.Directory.Exists(_directory)) return 0;
        VerifyPermissions(_directory);
        var written = 0;
        foreach (var id in KeyIds())
        {
            var path = KeyPath(id);
            VerifyPermissions(path);
            var content = ReadShared(path);
            if (content.Length < Magic.Length + 2 || !content.AsSpan(0, Magic.Length).SequenceEqual(Magic) || content[Magic.Length] != Format
                || content[Magic.Length + 1] != previous.Kind) continue;
            var key = previous.Unprotect(content.AsSpan(Magic.Length + 2));
            try
            {
                if (key.Length != KeyLength) throw new InvalidDataException($"'{path}' does not hold a {KeyLength * 8}-bit key.");
                var blob = _protector.Protect(key);
                var again = new byte[Magic.Length + 2 + blob.Length];
                Magic.CopyTo(again, 0);
                again[Magic.Length] = Format;
                again[Magic.Length + 1] = _protector.Kind;
                blob.CopyTo(again, Magic.Length + 2);
                WriteAtomically(path, again);
                written++;
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        return written;
    }

    /// <summary>
    /// Writes every key file of this ring's protection kind again with the protector as it is now, each file replaced atomically. After the host's
    /// master key was rotated, the host's protector opens a file wrapped with either master key's key and wraps with the new one, so this leaves every
    /// file under the new one; run again after a stop, it does the rest. Keys of another kind are left as they are. Returns how many were written.
    /// Design: docs/host-service.md#rotating-the-master-key
    /// </summary>
    public int Rewrap()
    {
        if (!System.IO.Directory.Exists(_directory)) return 0;
        VerifyPermissions(_directory);
        var written = 0;
        foreach (var id in KeyIds())
        {
            var path = KeyPath(id);
            VerifyPermissions(path);
            var content = ReadShared(path);
            if (content.Length < Magic.Length + 2 || !content.AsSpan(0, Magic.Length).SequenceEqual(Magic) || content[Magic.Length] != Format
                || content[Magic.Length + 1] != _protector.Kind) continue;
            var key = _protector.Unprotect(content.AsSpan(Magic.Length + 2));
            try
            {
                if (key.Length != KeyLength) throw new InvalidDataException($"'{path}' does not hold a {KeyLength * 8}-bit key.");
                var blob = _protector.Protect(key);
                var again = new byte[Magic.Length + 2 + blob.Length];
                content.AsSpan(0, Magic.Length + 2).CopyTo(again);
                blob.CopyTo(again, Magic.Length + 2);
                WriteAtomically(path, again);
                written++;
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        return written;
    }

    /// <summary>Removes a key. The active key cannot be removed.</summary>
    public void DeleteKey(string id)
    {
        ValidateId(id);
        if (string.Equals(ReadActive(), id, StringComparison.Ordinal)) throw new InvalidOperationException("The active key cannot be deleted; activate another one first.");
        var path = KeyPath(id);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Checks the directory and every key file for permissions others could read through, without changing anything. Throws <see cref="KeyPermissionException"/>.</summary>
    public void VerifyAll()
    {
        if (!System.IO.Directory.Exists(_directory)) return;
        VerifyPermissions(_directory);
        foreach (var file in System.IO.Directory.EnumerateFiles(_directory)) VerifyPermissions(file);
    }

    private string KeyPath(string id) => Path.Combine(_directory, id + ".key");

    private string? ReadActive()
    {
        var path = Path.Combine(_directory, "active");
        if (!File.Exists(path)) return null;
        VerifyPermissions(path);
        var id = Encoding.UTF8.GetString(ReadShared(path)).Trim();
        return id.Length == 0 ? null : id;
    }

    private static void ValidateId(string id)
    {
        if (id.Length == 0 || id.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new ArgumentException($"'{id}' is not a key id (letters, digits, '-' and '_').", nameof(id));
    }

    private void EnsureDirectory()
    {
        // Setting the access list of a directory propagates to the files in it, and a thread that opens the ring while another one is making its first key must not see a key file in the middle of that: the access list is
        // set when the directory is new or has drifted, not at every open
        if (!System.IO.Directory.Exists(_directory) || !AclHelper.Verify(_directory, _identities).InSync)
            AclHelper.EnsureRestrictedDirectory(_directory, _identities);
        VerifyPermissions(_directory);
    }

    /// <summary>Reads a file another opener may be replacing at this moment: opened with every sharing mode (a replacement is a move over it, which Windows refuses while a reader holds it without <c>Delete</c>), and tried again for a moment when it is still in use.</summary>
    private static byte[] ReadShared(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            }
            catch (IOException) when (attempt < 100 && File.Exists(path)) { Thread.Sleep(20); }
        }
    }

    /// <summary>Publishes the finished temp file over the destination in one move; a reader that holds the destination at that instant is waited for, a moment at a time.</summary>
    private static void MoveOver(string temp, string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { File.Move(temp, path, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 100) { Thread.Sleep(20); }
        }
    }

    private void WriteAtomically(string path, byte[] content)
    {
        var temp = path + "." + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant() + ".tmp";
        try
        {
            AclHelper.WriteAllBytesRestricted(temp, content, _identities);
            MoveOver(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private void VerifyPermissions(string path)
    {
        var isDirectory = System.IO.Directory.Exists(path);
        var fix = isDirectory
            ? $"Run: chmod 700 '{path}' (and keep the key files 600), and make sure the service user owns it."
            : $"Run: chmod 600 '{path}', and make sure the service user owns it.";
        if (OperatingSystem.IsWindows())
        {
            var report = AclHelper.Verify(path, _identities);
            if (!report.InSync)
                throw new KeyPermissionException(path, "has an access list that lets others in (" + string.Join("; ", report.Drift.Select(d => d.Description)) + ")",
                    "Restrict it to the service account, SYSTEM and Administrators. This command runs as " + AclHelper.DescribeCurrentUser() + " and accepts " + AclHelper.DescribeIdentities(_identities) +
                    ": a service account it calls unexpected is not registered on this folder, or its registration could not be read.");
            return;
        }
        var mode = File.GetUnixFileMode(path);
        if ((mode & GroupAndOther) != 0)
            throw new KeyPermissionException(path, $"is readable or writable by others (mode {Convert.ToString((int)mode, 8)})", fix);
        if (UnixOwnership.IsOwnedByCurrentUser(path) == false)
            throw KeyPermissionException.OwnedByAnother(path, _directory, UnixOwnership.OwnerName(path), UnixOwnership.CurrentUserName());
    }
}

/// <summary>The active key of a ring as a report shows it: its id, the kind of protector that wrote it, and when it became the active key.</summary>
public sealed record ActiveKeyInfo(string Id, byte? ProtectorKind, DateTimeOffset ActiveSince)
{
    /// <summary>How the key is kept, in words, or null for a kind this build does not know.</summary>
    public string? Protection => KeyProtectorKinds.Describe(ProtectorKind);
}

/// <summary>The kinds of <see cref="IKeyProtector"/>, as a key file records them, and how each keeps a key, in words.</summary>
public static class KeyProtectorKinds
{
    public const byte RestrictedFile = RestrictedFileKeyProtector.KindValue;
    public const byte DpapiMachine = 2;
    public const byte DpapiUser = 3;
    public const byte Host = HostKeyProtector.KindValue;
    public const byte SystemdCreds = SystemdCredsKeyProtector.KindValue;

    /// <summary>How the kind keeps a key, or null for a kind this build does not know.</summary>
    public static string? Describe(byte? kind) => kind switch
    {
        RestrictedFile => "a file only the service's account can read",
        DpapiMachine => "DPAPI for the machine",
        DpapiUser => "DPAPI for the account",
        Host => "wrapped with the key the host derives from its master key",
        SystemdCreds => "sealed to the machine's TPM",
        _ => null,
    };
}
