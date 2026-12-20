namespace DbDataKit.VmKeeper;

/// <summary>
/// The virtualization the keeper drives, one implementation per platform: KVM with QEMU on Linux (<see cref="QemuVirtualMachines"/>), and Hyper-V on
/// Windows. The keeper decides which disks a VM has and when it is upgraded; the platform only makes disks, starts and stops a machine, says whether it
/// runs, and opens the channel to it.
/// Design: docs/vm-keeper.md#the-virtualization
/// </summary>
public interface IVirtualMachines
{
    /// <summary>The platform's name, as status prints it (<c>qemu-kvm</c>, <c>hyperv</c>).</summary>
    string Platform { get; }

    /// <summary>The vendors' platform whose images it boots (<see cref="OsImagePlatforms"/>).</summary>
    string ImagePlatform { get; }

    /// <summary>The extension of the disks it makes (<c>qcow2</c>, <c>vhdx</c>).</summary>
    string DiskExtension { get; }

    /// <summary>
    /// The seed disk the platform attaches for the archive <paramref name="archive"/> the keeper wrote (<see cref="SeedDisk"/>): the archive itself where
    /// the platform attaches a raw file, a disk file of the platform's format beside it otherwise.
    /// </summary>
    string SeedDiskOf(string archive);

    /// <summary>Makes the seed disk <see cref="SeedDiskOf"/> names from the archive, which it may take over.</summary>
    void MakeSeedDisk(string archive);

    /// <summary>How the guest of <paramref name="machine"/> finds its disks and reaches the network on this platform, for its Ignition configuration.</summary>
    GuestPlatform Guest(VirtualMachine machine);

    /// <summary>
    /// The address this machine reaches the guest of <paramref name="machine"/> at, when the platform gives it one of its own; null where the guest is
    /// reached only through the ports forwarded to it.
    /// </summary>
    string? Address(VirtualMachine machine);

    /// <summary>Where the guest's serial console of <paramref name="machine"/> can be read: a file the platform writes, or a named pipe it serves.</summary>
    string Console(VirtualMachine machine);

    /// <summary>Makes an empty disk of <paramref name="sizeGib"/> GiB at <paramref name="path"/>, which takes space only as the guest writes it.</summary>
    Task CreateDiskAsync(string path, int sizeGib, CancellationToken ct);

    /// <summary>
    /// Makes the disk <paramref name="path"/> whose blocks start as those of <paramref name="baseImage"/>, which it reads and never writes: the guest's
    /// writes stay in the new disk, so the vendor's image stays as published and serves the next VM or the way back.
    /// </summary>
    Task CreateOverlayAsync(string baseImage, string path, CancellationToken ct);

    /// <summary>Starts <paramref name="machine"/>; it keeps running when the keeper's process ends.</summary>
    Task StartAsync(VirtualMachine machine, CancellationToken ct);

    /// <summary>
    /// Asks the guest of <paramref name="machine"/> to shut down (QEMU's ACPI power button, Hyper-V's shutdown service). A guest that cannot be asked
    /// is left to the keeper's wait, which shows whether it went.
    /// </summary>
    Task RequestShutdownAsync(VirtualMachine machine, CancellationToken ct);

    /// <summary>
    /// Whether the platform sees that the guest of <paramref name="machine"/>, which is not off yet, has shut down: QEMU says the guest powered off or
    /// panicked, or Hyper-V has lost the guest's heartbeat.
    /// </summary>
    Task<bool> GuestDownAsync(VirtualMachine machine, CancellationToken ct);

    /// <summary>Turns <paramref name="machine"/> off at once, as pulling its power would.</summary>
    Task TurnOffAsync(VirtualMachine machine, CancellationToken ct);

    /// <summary>Whether <paramref name="machine"/> runs.</summary>
    Task<bool> IsRunningAsync(VirtualMachine machine, CancellationToken ct);

    /// <summary>The connector to the guest's channel on <paramref name="port"/>.</summary>
    IGuestConnector Channel(VirtualMachine machine, uint port);
}

/// <summary>
/// One VM as the platform starts it: its name and folder, size, disks, the Ignition configuration and the firmware item it is read from, the vsock
/// context id the channel reaches it on, and the TCP ports of this machine forwarded to it.
/// </summary>
public sealed record VirtualMachine(
    string Name,
    string Folder,
    int Cpus,
    int MemoryMib,
    string SystemDisk,
    string DataDisk,
    string? SeedDisk,
    string IgnitionFile,
    string IgnitionFirmwareItem,
    uint ContextId,
    IReadOnlyList<PortForward> Ports);

/// <summary>A TCP port of this machine forwarded to a port of the guest.</summary>
public sealed record PortForward(string Address, int HostPort, int GuestPort)
{
    /// <summary>Reads <c>[address:]host[:guest]</c>; the address is 127.0.0.1 and the guest's port the host's unless given.</summary>
    public static PortForward Parse(string text)
    {
        var parts = text.Split(':');
        static int Port(string p, string text) => int.TryParse(p, out var n) && n is > 0 and < 65536 ? n : throw new VmKeeperException($"'{text}' is not a port to forward ([address:]port[:guest port]).");
        return parts.Length switch
        {
            1 => new PortForward("127.0.0.1", Port(parts[0], text), Port(parts[0], text)),
            2 when parts[0].Contains('.') => new PortForward(parts[0], Port(parts[1], text), Port(parts[1], text)),
            2 => new PortForward("127.0.0.1", Port(parts[0], text), Port(parts[1], text)),
            3 => new PortForward(parts[0], Port(parts[1], text), Port(parts[2], text)),
            _ => throw new VmKeeperException($"'{text}' is not a port to forward ([address:]port[:guest port])."),
        };
    }

    public override string ToString() => $"{Address}:{HostPort}:{GuestPort}";
}
