using System.Security.Cryptography;
using System.Text;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Secrets.Windows;

namespace DbDataKit.Host;

/// <summary>
/// The host service's master key and the key it derives from it for each service. The master key is a key ring of its own
/// (<see cref="KeyRing"/>, in <see cref="HostSettings.KeyFolder"/>): on Linux a file only root can read in a folder only root can open, or with
/// <c>master_key: tpm</c> that file sealed to the machine's TPM by systemd-creds (<see cref="SystemdCredsKeyProtector"/>); on Windows under DPAPI
/// for the machine. The host makes it at its first start, and when the setting changed it writes the key again under the protection the setting
/// names. Each service's key is HKDF-SHA256 of the active master key with the service's name, so a service's key is the same at every start and on
/// every host that holds the same master key, and no service's key tells anything of another's. The export and import are the secret store's key
/// backup (<see cref="SecretKeyBackup"/>, <c>secret-key/1</c>): the master key, unsealed, then sealed under a passphrase, which a host that is
/// restored imports before its services start. A rotation (<see cref="BeginRotation"/>) adds a new master key beside the one in use and keeps a
/// record of it in <see cref="RotationFile"/>, so it can stop anywhere and go on: each service is given the key of the master key its key ring is
/// wrapped with now and, as the other key, the key of the other one, until every service's ring is written again under the new one.
/// Design: docs/host-service.md#the-key-of-each-service
/// </summary>
public sealed partial class HostMasterKey
{
    /// <summary>The DPAPI entropy of the master key on Windows.</summary>
    public static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("DbDataKitHost");

    /// <summary>The name of the credential systemd-creds seals the master key in, which it checks when it opens it.</summary>
    public const string CredentialName = "dbdatakit-host-master-key";

    private readonly KeyRing ring;
    private readonly HostKeyProtection protection;
    private readonly SystemdCredsKeyProtector? sealer;
    private readonly IKeyProtector? previous;
    private readonly string source;
    private readonly object gate = new();
    private readonly Dictionary<string, byte[]> opened = new(StringComparer.Ordinal);

    /// <param name="folder">The folder of the master key (<see cref="HostSettings.KeyFolder"/>).</param>
    public HostMasterKey(string folder) : this(folder, HostKeyProtection.File, HostSettingsFile.DefaultPath)
    {
    }

    /// <param name="folder">The folder of the master key (<see cref="HostSettings.KeyFolder"/>).</param>
    /// <param name="protection">How the key is kept, the settings' <c>master_key</c>.</param>
    /// <param name="source">The settings file, named when the setting cannot be used.</param>
    /// <param name="credsProgram">The systemd-creds program; a test gives a fake one.</param>
    public HostMasterKey(string folder, HostKeyProtection protection, string source, string credsProgram = SystemdCredsKeyProtector.DefaultProgram)
    {
        this.protection = protection;
        this.source = source;
        if (OperatingSystem.IsWindows())
        {
            if (protection == HostKeyProtection.Tpm)
                throw new HostSettingsException($"{source}: `master_key` is {HostKeyProtections.Tpm}, which seals the key with systemd-creds on Linux; on Windows the host keeps its master key under DPAPI for the machine. Remove the line.");
            ring = new KeyRing(folder, new DpapiKeyProtector(DpapiEntropy));
            return;
        }
        var creds = new SystemdCredsKeyProtector(CredentialName, credsProgram);
        sealer = protection == HostKeyProtection.Tpm ? creds : null;
        ring = new KeyRing(folder, sealer);
        // the protection the setting does not name: a key written under it before the setting changed is written again under the one it names
        previous = protection == HostKeyProtection.Tpm ? new RestrictedFileKeyProtector() : creds;
    }

    /// <summary>The master key of the host's settings, kept as their <c>master_key</c> says.</summary>
    public static HostMasterKey For(HostSettings settings, string source) => new(settings.KeyFolder, settings.MasterKey, source);

    /// <summary>The folder that holds the master key.</summary>
    public string Folder => ring.DirectoryPath;

    /// <summary>
    /// Checks that the protection the settings name can be used here: with <c>master_key: tpm</c>, that systemd-creds finds a TPM 2.0; throws
    /// <see cref="HostSettingsException"/>, naming the setting, otherwise.
    /// </summary>
    public void CheckProtection()
    {
        if (sealer is null) return;
        var (has, said) = sealer.HasTpm();
        if (!has)
            throw new HostSettingsException($"{source}: `master_key` is {HostKeyProtections.Tpm}, and this machine has no TPM 2.0 that systemd-creds can seal to (`systemd-creds has-tpm2`: {said}). " +
                $"Remove the line, or write `master_key: {HostKeyProtections.File}`, to keep the key in a file only root can read.");
    }

    /// <summary>
    /// Checks the protection, writes a key kept under the other protection again under this one, makes the master key when the host has none, and
    /// checks that only the host's account can reach it; throws <see cref="HostSettingsException"/> or <see cref="KeyPermissionException"/> otherwise.
    /// </summary>
    public void Ensure()
    {
        CheckProtection();
        if (previous is not null) ring.Reprotect(previous);
        ring.EnsureActiveKey();
        ring.VerifyAll();
    }

    /// <summary>
    /// The key of <paramref name="service"/> (<c>runner</c>), 32 bytes, that its key ring is wrapped with: derived from the active master key, or,
    /// while a rotation runs, from the new one once the service's ring was written again under it and from the old one until then. The caller clears
    /// it after use.
    /// </summary>
    public byte[] ServiceKey(string service)
    {
        var id = ReadRotation().Running is { } running ? (running.Rewrapped.Contains(service) ? running.To : running.From) : ring.ActiveKeyId;
        return Derive(id, service);
    }

    /// <summary>
    /// While a rotation runs, the key of <paramref name="service"/> derived from the master key that <see cref="ServiceKey"/> does not use, which
    /// opens what is still, or already, wrapped with that one; null when no rotation runs or that master key is gone.
    /// </summary>
    public byte[]? OtherServiceKey(string service)
    {
        if (ReadRotation().Running is not { } running) return null;
        var id = running.Rewrapped.Contains(service) ? running.From : running.To;
        return ring.KeyIds().Contains(id, StringComparer.Ordinal) ? Derive(id, service) : null;
    }

    private byte[] Derive(string id, string service)
    {
        var master = Master(id);
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, master, KeyRing.KeyLength, salt: [], info: Encoding.UTF8.GetBytes("dbdatakit host service key:" + service));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(master);
        }
    }

    /// <summary>Writes the master key to <paramref name="path"/>, unsealed and then sealed under <paramref name="passphrase"/> (<c>secret-key/1</c>).</summary>
    public int Export(string path, SecretValue passphrase) => SecretKeyBackup.Backup(ring, path, passphrase);

    /// <summary>
    /// Reads a master key another host exported and makes it the one the services' keys are derived from, kept under this host's protection. The
    /// master key the host had stays in its folder, so an import can be undone by importing that one's export.
    /// </summary>
    public async Task<SecretKeyRestoreResult> ImportAsync(string path, SecretValue passphrase, CancellationToken cancel)
    {
        if (ReadRotation().Running is { } running)
            throw new HostSettingsException($"A rotation of the master key from {running.From} to {running.To} has not finished ({Path.Combine(Folder, RotationFile)}); finish it with `dbdatakit key rotate`, then import.");
        var result = await SecretKeyBackup.RestoreAsync(ring, path, passphrase, activate: true, cancel);
        lock (gate) Forget();
        return result;
    }

    // a copy of the master key `id`. A sealed key is opened once and kept in this process's memory, so a container's request for its key does
    // not wait for the TPM
    private byte[] Master(string id)
    {
        if (sealer is null) return ring.GetKey(id);
        lock (gate)
        {
            if (!opened.TryGetValue(id, out var held))
            {
                held = ring.GetKey(id);
                opened[id] = held;
            }
            return (byte[])held.Clone();
        }
    }

    private void Forget()
    {
        foreach (var held in opened.Values) CryptographicOperations.ZeroMemory(held);
        opened.Clear();
    }
}
