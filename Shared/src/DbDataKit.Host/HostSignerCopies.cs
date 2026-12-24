using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Signer;

namespace DbDataKit.Host;

/// <summary>
/// The daily copy of the signer's records: on the machine that runs the signer, the host writes <c>signer-records-&lt;date&gt;.sealed</c> to the folder
/// its settings name (<c>signer: {backup_directory: ...}</c>) once a day, sealed under a key derived from the host's master key, and keeps the newest
/// <see cref="Kept"/>. The state backup does not hold the records, and without them every server and machine joins again; a copy and the master key
/// bring them back (<c>dbdatakit signer restore</c>). The rotation of the master key seals each copy again under the new key.
/// Design: docs/host-service.md#copies-of-the-signers-records
/// </summary>
/// <param name="settings">The host's settings: its folders and its <c>signer</c> section.</param>
/// <param name="master">The host's master key.</param>
/// <param name="clock">The day each copy is named by.</param>
public sealed class HostSignerCopies(HostSettings settings, HostMasterKey master, TimeProvider? clock = null)
{
    /// <summary>The format of a copy.</summary>
    public const string Schema = "signer-records-copy/1";

    /// <summary>What the key the copies are sealed with is derived for, and the copies' name in a rotation of the master key.</summary>
    public const string KeyPurpose = "signer-copies";

    /// <summary>How many copies the folder keeps, the newest.</summary>
    public const int Kept = 14;

    private const string Prefix = "signer-records-";
    private const string Extension = ".sealed";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>The folder of the copies, or null when the settings name none.</summary>
    public string? Folder => settings.Signer?.BackupDirectory;

    /// <summary>The signer's records file in its host folder.</summary>
    public string RecordsPath => Path.Combine(HostSigner.FolderOf(settings), SignerService.RecordsFolder, SignerRecords.FileName);

    /// <summary>The copy of <paramref name="day"/>'s name.</summary>
    public static string FileNameOf(DateOnly day) => Prefix + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + Extension;

    /// <summary>The copies in the folder, oldest first; none when the settings name no folder or it is not there.</summary>
    public IReadOnlyList<string> Copies() =>
        Folder is { } folder && Directory.Exists(folder)
            ? [.. Directory.EnumerateFiles(folder, Prefix + "*" + Extension).Where(f => DayOf(f) is not null).Order(StringComparer.Ordinal)]
            : [];

    /// <summary>The day a copy's file name says, or null for a file not named as a copy.</summary>
    public static DateOnly? DayOf(string path)
    {
        var name = Path.GetFileName(path);
        if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(Extension, StringComparison.Ordinal)) return null;
        return DateOnly.TryParseExact(name[Prefix.Length..^Extension.Length], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
    }

    /// <summary>
    /// Why the host cannot write copies now, or null when it can: no folder is named, or the folder is not the machine's as the host sees it (a host
    /// in its container made before the setting was added does not mount it).
    /// </summary>
    public string? Problem(string? mountInfo = null)
    {
        if (Folder is not { } folder) return $"nothing copies the signer's records: name a folder of the machine in the host's settings, `signer: {{backup_directory: /backup/signer}}`";
        if (HostContainerSelf.NotOnTheMachine(Path.Combine(folder, FileNameOf(Today)), mountInfo) is not null)
            return $"the host's container does not mount {folder}, which `signer.backup_directory` names: make the container again with `dbdatakit container handover --image <the host image it runs>`";
        return null;
    }

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <summary>
    /// Writes today's copy when the folder has none yet and the signer has records, and keeps the newest <see cref="Kept"/>; returns the copy written,
    /// or null when none was due. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the folder cannot be written.
    /// </summary>
    public string? MakeIfDue(string? mountInfo = null)
    {
        if (Problem(mountInfo) is not null || !File.Exists(RecordsPath)) return null;
        var folder = Folder!;
        var path = Path.Combine(folder, FileNameOf(Today));
        if (File.Exists(path)) return null;
        // the signer replaces its records file whole on each change, so one read is a whole file
        var records = File.ReadAllBytes(RecordsPath);
        Directory.CreateDirectory(folder);
        Write(path, Seal(records, master.ServiceKey(KeyPurpose)));
        foreach (var old in Copies().SkipLast(Kept)) File.Delete(old);
        return path;
    }

    /// <summary>
    /// The records a copy holds, as the signer's records file has them: opened under the host's master key, or, while a rotation runs, the other one.
    /// Throws <see cref="InvalidDataException"/> naming <paramref name="source"/> when it is not a copy or this host's master key does not open it.
    /// </summary>
    public string Open(string text, string source)
    {
        var sealedBytes = Read(text, source);
        foreach (var key in new[] { master.ServiceKey(KeyPurpose), master.OtherServiceKey(KeyPurpose) })
        {
            if (key is null) continue;
            try
            {
                if (TryOpen(sealedBytes, key) is { } plain) return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
        throw new InvalidDataException($"{source} is sealed under a master key this host does not hold: import the master key it was made under (`dbdatakit key import`), then restore it again.");
    }

    /// <summary>
    /// The rotation's part: seals each copy again under the new master key's key, so the copies still open once the old master key is deleted. Calls
    /// <paramref name="rewrapped"/> once every copy is under the new key; returns null, or why a copy was not.
    /// </summary>
    public Task<string?> RewrapAsync(Action rewrapped, CancellationToken cancel)
    {
        var (to, from) = master.RewrapKeys(KeyPurpose);
        try
        {
            foreach (var copy in Copies())
            {
                cancel.ThrowIfCancellationRequested();
                byte[] sealedBytes;
                try { sealedBytes = Read(File.ReadAllText(copy), copy); }
                // recovery: the rewrap stops at a copy it cannot read and answers which one and why
                catch (InvalidDataException e) { return Task.FromResult<string?>(e.Message); }
                // a copy an earlier run already sealed again opens with the new key
                if (TryOpen(sealedBytes, to) is not null) continue;
                if ((from is null ? null : TryOpen(sealedBytes, from)) is not { } plain)
                    return Task.FromResult<string?>($"{copy} opens under neither the old nor the new master key; move it out of {Folder} or restore the master key it was made under");
                Write(copy, Seal(plain, (byte[])to.Clone()));
            }
            rewrapped();
            return Task.FromResult<string?>(null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(to);
            if (from is not null) CryptographicOperations.ZeroMemory(from);
        }
    }

    // the copy's text: its format, when it was made and the records sealed with AES-GCM (nonce, tag, then the sealed bytes, in base64)
    private string Seal(byte[] plain, byte[] key)
    {
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var sealedBytes = new byte[plain.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, sealedBytes, tag, Encoding.UTF8.GetBytes(Schema));
            return new JsonObject
            {
                ["schema"] = Schema,
                ["made_at"] = clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
                ["sealed"] = Convert.ToBase64String([.. nonce, .. tag, .. sealedBytes]),
            }.ToJsonString(Json) + "\n";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] Read(string text, string source)
    {
        JsonObject? copy;
        try { copy = JsonNode.Parse(text) as JsonObject; }
        catch (JsonException e) { throw new InvalidDataException($"{source} is not a copy of the signer's records ({Schema}): {e.Message}", e); }
        var schema = copy?["schema"] is JsonValue s && s.TryGetValue<string>(out var named) ? named : null;
        if (schema != Schema)
            throw new InvalidDataException($"{source} is {(schema is null ? "of no schema" : "of the schema " + schema)}, not a copy of the signer's records ({Schema}): name a signer-records-<date>.sealed file the host kept.");
        try { return Convert.FromBase64String(copy!["sealed"]?.GetValue<string>() ?? ""); }
        catch (Exception e) when (e is FormatException or InvalidOperationException) { throw new InvalidDataException($"{source} holds no sealed records: {e.Message}", e); }
    }

    private static byte[]? TryOpen(byte[] sealedBytes, byte[] key)
    {
        if (sealedBytes.Length < 28) return null;
        try
        {
            var plain = new byte[sealedBytes.Length - 28];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(sealedBytes.AsSpan(0, 12), sealedBytes.AsSpan(28), sealedBytes.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(Schema));
            return plain;
        }
        // recovery: a key that does not open the copy answers null, and the caller tries the other key
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
    }

    // written beside its place, readable by root alone, and moved over it, so a stop never leaves half a copy
    private static void Write(string path, string text)
    {
        var temporary = path + "." + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)) + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
