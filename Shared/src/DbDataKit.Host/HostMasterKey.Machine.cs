using System.Security.Cryptography;
using DbDataKit.Secrets.Store;
using DbDataKit.Web.Trust;

namespace DbDataKit.Host;

public sealed partial class HostMasterKey
{
    /// <summary>The folder, under the master key's, of the machine's key: the key the host signs its requests to a console on another machine with.</summary>
    public const string MachineKeyFolder = DbDataKit.Hosting.Startup.HostFolderNames.MachineKeyFolder;

    /// <summary>
    /// The machine's Ed25519 key, the one a console on another machine knows this machine by once <c>dbdatakit join</c> spent its token. It is a key
    /// ring of its own beside the master key, under the same protection (a file only root reads, or sealed to the TPM), made at the first join and
    /// kept apart from the master key so a rotation of the master key does not change it. The seed is the ring's active key.
    /// Design: docs/host-service.md#joining-a-console-on-another-machine
    /// </summary>
    public ConsoleSigningKey MachineKey()
    {
        var machine = new KeyRing(Path.Combine(Folder, MachineKeyFolder), sealer);
        if (previous is not null) machine.Reprotect(previous);
        machine.EnsureActiveKey();
        machine.VerifyAll();
        var seed = machine.GetKey(machine.ActiveKeyId);
        try
        {
            return ConsoleSigningKey.FromSeed(seed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }
}
