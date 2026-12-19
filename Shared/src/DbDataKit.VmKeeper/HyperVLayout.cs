using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.VmKeeper;

/// <summary>
/// The names, addresses and Ignition delivery of the keeper's VMs on Hyper-V (<see cref="HyperVVirtualMachines"/>), worked out from the VM's folder
/// alone, so they are the same at each start and on any machine.
/// Design: docs/vm-keeper.md#hyper-v-on-windows
/// </summary>
public static class HyperVLayout
{
    /// <summary>The internal switch the keeper's VMs are on, its NAT and the host's address on it.</summary>
    public const string SwitchName = "dbdatakit";

    /// <summary>The first three parts of the keeper's network, <c>10.78.70.0/24</c>; the host is <c>.1</c>, each VM an address from its folder.</summary>
    public const string NetworkPrefix = "10.78.70";

    /// <summary>The host's address on the keeper's network, the VMs' gateway.</summary>
    public const string HostAddress = NetworkPrefix + ".1";

    /// <summary>The note on each VM the keeper defines, followed by its address: the keeper refuses a second VM with an address taken.</summary>
    public const string AddressNote = "dbdatakit-vm address=";

    /// <summary>The key of the VM's key-value pairs that Ignition's Hyper-V platform reads, in parts <c>ignition.config.0</c>, <c>.1</c>, ...</summary>
    public const string IgnitionKey = "ignition.config";

    /// <summary>
    /// Hyper-V's Secure Boot template "Microsoft UEFI Certificate Authority", which trusts boot loaders that authority signs, as Linux systems' shim is.
    /// </summary>
    public const string SecureBootTemplate = "272e7447-90a4-4563-a4b9-8e4ab00526ce";

    /// <summary>The longest value of one key-value pair the keeper writes; Hyper-V takes values of up to 2048 bytes.</summary>
    public const int IgnitionChunk = 900;

    /// <summary>The guest's side of the platform: its disks by SCSI location, its address, gateway and DNS servers, and the Hyper-V socket's module.</summary>
    public static GuestPlatform GuestOf(VirtualMachine machine, IReadOnlyList<string> dnsServers) => new(
        DataDevice: "/dev/disk/dbdatakit/data",
        SeedDevice: "/dev/disk/dbdatakit/seed",
        IgnitionFormatsData: false,
        Files:
        [
            // Hyper-V's disks carry no serial the keeper sets: the guest names them by the SCSI location the keeper attaches them at
            new GuestFile("/etc/udev/rules.d/90-dbdatakit-disks.rules", """
                SUBSYSTEM=="block", ENV{DEVTYPE}=="disk", ENV{ID_PATH}=="*-lun-1", SYMLINK+="disk/dbdatakit/data"
                SUBSYSTEM=="block", ENV{DEVTYPE}=="disk", ENV{ID_PATH}=="*-lun-2", SYMLINK+="disk/dbdatakit/seed"
                SUBSYSTEM=="block", ENV{DEVTYPE}=="disk", KERNELS=="*:0:0:1", SYMLINK+="disk/dbdatakit/data"
                SUBSYSTEM=="block", ENV{DEVTYPE}=="disk", KERNELS=="*:0:0:2", SYMLINK+="disk/dbdatakit/seed"

                """),
            // the network's settings for NetworkManager, which manages Fedora CoreOS's network
            new GuestFile("/etc/NetworkManager/system-connections/dbdatakit.nmconnection", $"""
                [connection]
                id=dbdatakit
                type=ethernet

                [ethernet]
                mac-address={Mac(machine, separator: ":")}

                [ipv4]
                method=manual
                address1={AddressOf(machine)}/24,{HostAddress}
                dns={string.Concat(dnsServers.Select(d => d + ";"))}

                [ipv6]
                method=link-local

                """, Mode: 0x180),
            // Fedora CoreOS's Hyper-V image writes nothing to the first serial port, which is the console the keeper gives Hyper-V's pipe; the
            // journal is written there, so the pipe shows the guest's boot and shutdown
            new GuestFile("/etc/systemd/journald.conf.d/dbdatakit-console.conf", "[Journal]\nForwardToConsole=yes\nTTYPath=/dev/ttyS0\nMaxLevelConsole=info\n"),
            new GuestFile("/etc/modules-load.d/dbdatakit.conf", "hv_sock\n"),
            // Linux takes one transport from the guest to its host: the first vsock socket would load VMware's by the address family's alias
            new GuestFile("/etc/modprobe.d/dbdatakit-vsock.conf", "blacklist vmw_vsock_vmci_transport\nblacklist vmw_vsock_virtio_transport\n"),
        ]);

    /// <summary>The VM's address on the keeper's network, from its folder.</summary>
    public static string AddressOf(VirtualMachine machine) => $"{NetworkPrefix}.{10 + machine.ContextId % 240}";

    /// <summary>The VM's MAC address, from its folder, in Hyper-V's own range <c>00:15:5D</c>.</summary>
    public static string Mac(VirtualMachine machine, string separator = "")
    {
        var hash = SHA256.HashData(BitConverter.GetBytes(machine.ContextId));
        return string.Join(separator, new[] { (byte)0x00, (byte)0x15, (byte)0x5D, hash[0], hash[1], hash[2] }.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
    }

    /// <summary>The name of the VM in Hyper-V: the keeper's name and its folder's id, so two folders never take the same VM.</summary>
    public static string ElementName(VirtualMachine machine) => $"dbdatakit-{machine.Name}-{machine.ContextId.ToString("x8", CultureInfo.InvariantCulture)}";

    /// <summary>The Hyper-V socket service id of a vsock port: the port in the first part of the template Linux guests use.</summary>
    public static Guid ServiceId(uint port) => Guid.Parse($"{port:x8}-facb-11e6-bd58-64006a7986d3");

    /// <summary>
    /// The values of the VM's key-value pairs that carry <paramref name="ignition"/>: a configuration that replaces itself with the keeper's, gzipped,
    /// cut in parts of <see cref="IgnitionChunk"/> characters.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> IgnitionPairs(string ignition)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(Encoding.UTF8.GetBytes(ignition));
        var wrapper = new JsonObject
        {
            ["ignition"] = new JsonObject
            {
                ["version"] = Ignition.SpecVersion,
                ["config"] = new JsonObject
                {
                    ["replace"] = new JsonObject { ["source"] = "data:;base64," + Convert.ToBase64String(buffer.ToArray()), ["compression"] = "gzip" },
                },
            },
        }.ToJsonString();
        var pairs = new List<KeyValuePair<string, string>>();
        for (var i = 0; i * IgnitionChunk < wrapper.Length; i++)
            pairs.Add(new($"{IgnitionKey}.{i}", wrapper.Substring(i * IgnitionChunk, Math.Min(IgnitionChunk, wrapper.Length - i * IgnitionChunk))));
        return pairs;
    }

    /// <summary>The named pipe the VM's serial console is on: <c>\\.\pipe\&lt;Hyper-V's name of the VM&gt;-console</c>.</summary>
    public static string ConsolePipe(VirtualMachine machine) => $@"\\.\pipe\{ElementName(machine)}-console";
}
