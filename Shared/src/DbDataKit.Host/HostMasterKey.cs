using System.Security.Cryptography;
using System.Text;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Secrets.Windows;

namespace DbDataKit.Host;

/// <summary>
/// The host service's master key and the key it derives from it for each service. The master key is a key ring of its own
/// (<see cref="KeyRing"/>, in <see cref="HostSettings.KeyFolder"/>): on Linux a file only root can read in a folder only root can open, on Windows
/// under DPAPI for the machine. The host makes it at its first start. Each service's key is HKDF-SHA256 of the active master key with the service's
/// name, so a service's key is the same at every start and on every host that holds the same master key, and no service's key tells anything of
/// another's. The export and import are the secret store's key backup (<see cref="SecretKeyBackup"/>, <c>secret-key/1</c>): the master key sealed
/// under a passphrase, which a host that is restored imports before its services start.
/// Design: docs/host-service.md#the-key-of-each-service
/// </summary>
public sealed class HostMasterKey
{
    /// <summary>The DPAPI entropy of the master key on Windows.</summary>
    public static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("DbDataKitHost");

    private readonly KeyRing ring;

    /// <param name="folder">The folder of the master key (<see cref="HostSettings.KeyFolder"/>).</param>
    public HostMasterKey(string folder)
    {
        ring = new KeyRing(folder, OperatingSystem.IsWindows() ? new DpapiKeyProtector(DpapiEntropy) : null);
    }

    /// <summary>The folder that holds the master key.</summary>
    public string Folder => ring.DirectoryPath;

    /// <summary>Makes the master key when the host has none, and checks that only the host's account can reach it; throws <see cref="KeyPermissionException"/> otherwise.</summary>
    public void Ensure()
    {
        ring.EnsureActiveKey();
        ring.VerifyAll();
    }

    /// <summary>The key of <paramref name="service"/> (<c>runner</c>), 32 bytes; the caller clears it after use.</summary>
    public byte[] ServiceKey(string service)
    {
        var master = ring.GetKey(ring.ActiveKeyId);
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, master, KeyRing.KeyLength, salt: [], info: Encoding.UTF8.GetBytes("dbdatakit host service key:" + service));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(master);
        }
    }

    /// <summary>Writes the master key to <paramref name="path"/>, sealed under <paramref name="passphrase"/> (<c>secret-key/1</c>).</summary>
    public int Export(string path, SecretValue passphrase) => SecretKeyBackup.Backup(ring, path, passphrase);

    /// <summary>
    /// Reads a master key another host exported and makes it the one the services' keys are derived from. The master key the host had stays in its folder,
    /// so an import can be undone by importing that one's export.
    /// </summary>
    public Task<SecretKeyRestoreResult> ImportAsync(string path, SecretValue passphrase, CancellationToken cancel) =>
        SecretKeyBackup.RestoreAsync(ring, path, passphrase, activate: true, cancel);
}
