using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host;

/// <summary>
/// The key of the host's suite certificate, with that certificate, as the host keeps it: <c>suite/key.json</c> in its key folder, wrapped under its
/// master key (<see cref="HostKeyWrap"/>), so no readable private key is on the disk and, with <c>master_key: tpm</c>, a copy of the disk opens
/// nothing. A plain key file, <c>suite/key.pem</c>, is refused (<see cref="PlainKeyProblem"/>).
/// Design: docs/host-service.md#the-hosts-suite-key
/// </summary>
/// <param name="keyFolder">The host's key folder (<see cref="HostSettings.KeyFolder"/>).</param>
/// <param name="master">The host's master key, asked for when the suite key is first read or written.</param>
public sealed class HostSuiteKeys(string keyFolder, Func<HostMasterKey> master) : DbDataKit.Trust.ISuiteKeyStore
{
    /// <summary>The name the suite key's wrapping key is derived under from the master key, and its name in a rotation of the master key.</summary>
    public const string KeyPurpose = "suite-key";

    /// <summary>The version of <c>suite/key.json</c>.</summary>
    public const int FileVersion = 1;

    private readonly Lazy<HostMasterKey> master = new(master);

    private string Folder => System.IO.Path.Combine(keyFolder, HostFolderNames.SuiteFolder);

    /// <summary>The file of the wrapped key.</summary>
    public string Path => System.IO.Path.Combine(Folder, HostFolderNames.SuiteKeyFile);

    /// <summary>
    /// Why the host cannot run with what <paramref name="keyFolder"/> holds: a suite key in a plain file, which the message names with what to do; null
    /// when there is none.
    /// </summary>
    public static string? PlainKeyProblem(string keyFolder)
    {
        var folder = System.IO.Path.Combine(keyFolder, HostFolderNames.SuiteFolder);
        var plain = System.IO.Path.Combine(folder, HostFolderNames.PlainSuiteKeyFile);
        if (!File.Exists(plain)) return null;
        return $"{plain} is a suite key in a plain file, which this host does not use: it keeps the key wrapped under its master key. Join again: delete {plain} and " +
            $"{System.IO.Path.Combine(folder, DbDataKit.Trust.SuiteTrustFolder.CertificateFile)}. The host of the console's machine then joins its console by itself; on another machine, " +
            "forget the machine on the console and run the join command it prints.";
    }

    public async Task<string?> ReadAsync(CancellationToken ct)
    {
        if (PlainKeyProblem(keyFolder) is { } problem) throw new InvalidDataException(problem);
        if (!File.Exists(Path)) return null;
        var plain = new HostKeyWrap(master.Value, KeyPurpose).Unwrap(Read(await File.ReadAllTextAsync(Path, ct)))
            ?? throw new InvalidDataException($"{Path} is wrapped under a master key this host does not hold: import the master key it was made under (`dbdatakit key import`), or delete it and " +
                $"{System.IO.Path.Combine(Folder, DbDataKit.Trust.SuiteTrustFolder.CertificateFile)} and join again.");
        try { return Encoding.ASCII.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public Task WriteAsync(string pem, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // a host that has not started yet has no master key to wrap under
        master.Value.Ensure();
        var plain = Encoding.ASCII.GetBytes(pem);
        try { Write(new HostKeyWrap(master.Value, KeyPurpose).Wrap(plain)); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        return Task.CompletedTask;
    }

    /// <summary>
    /// The rotation's step for the suite key: wraps it again under the new master key's key, so it opens once the old master key is deleted. Calls
    /// <paramref name="rewrapped"/> once it is under the new key, or when the host holds none; returns null, or why it was not.
    /// </summary>
    public async Task<string?> RewrapAsync(Action rewrapped, CancellationToken cancel)
    {
        if (File.Exists(Path))
        {
            string wrapped;
            try { wrapped = Read(await File.ReadAllTextAsync(Path, cancel)); }
            // recovery: the rewrap stops at a file it cannot read and answers which one and why
            catch (InvalidDataException e) { return e.Message; }
            if (new HostKeyWrap(master.Value, KeyPurpose).Rewrap(wrapped) is not { } again)
                return $"{Path} opens under neither the old nor the new master key; delete it and {System.IO.Path.Combine(Folder, DbDataKit.Trust.SuiteTrustFolder.CertificateFile)} and join again";
            if (again != wrapped) Write(again);
        }
        rewrapped();
        return null;
    }

    private void Write(string wrapped) => HostKeyWrap.WriteFile(Path, JsonSerializer.Serialize(new Kept(FileVersion, wrapped), Json));

    private string Read(string text)
    {
        Kept? kept;
        try { kept = JsonSerializer.Deserialize<Kept>(text, Json); }
        catch (JsonException e) { throw new InvalidDataException($"{Path} is not the host's wrapped suite key: {e.Message}", e); }
        if (kept?.Version != FileVersion) throw new InvalidDataException($"{Path} is of version {kept?.Version.ToString() ?? "none"}, and this host reads version {FileVersion}; join again.");
        return kept.Wrapped ?? throw new InvalidDataException($"{Path} holds no wrapped key.");
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private sealed record Kept(int? Version, string? Wrapped);
}
