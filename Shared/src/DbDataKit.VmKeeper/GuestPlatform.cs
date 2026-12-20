namespace DbDataKit.VmKeeper;

/// <summary>
/// What the guest's Ignition configuration needs to know of the virtualization it runs on: the device paths of the data disk and the seed disk,
/// whether Ignition itself can make the data disk's file system (it can only when the device path exists while Ignition runs, before the system's own
/// udev rules), and the files the platform adds (udev rules that name its disks, the network's settings, kernel modules).
/// Design: docs/vm-keeper.md#the-disks
/// </summary>
/// <param name="DataDevice">The data disk in the guest.</param>
/// <param name="SeedDevice">The seed disk in the guest.</param>
/// <param name="IgnitionFormatsData">Whether Ignition makes the data disk's file system; otherwise a unit of the keeper's makes it before the mount.</param>
/// <param name="Files">The files the platform adds to the guest's system.</param>
/// <param name="ChannelFrom">
/// The keeper's address when the channel runs over TCP on the keeper's network, the only address the guest takes its connections from; none for vsock.
/// </param>
public sealed record GuestPlatform(string DataDevice, string SeedDevice, bool IgnitionFormatsData, IReadOnlyList<GuestFile> Files, string? ChannelFrom = null)
{
    /// <summary>
    /// QEMU's virtio disks, which the guest names by the serial number each carries (<c>/dev/disk/by-id/virtio-&lt;serial&gt;</c>) from the start of the
    /// boot, so Ignition makes the data disk's file system; QEMU's user network needs no settings.
    /// </summary>
    public static GuestPlatform Virtio { get; } =
        new(GuestLayout.Device(GuestLayout.DataSerial), GuestLayout.Device(GuestLayout.SeedSerial), IgnitionFormatsData: true, []);
}

/// <summary>A file the platform adds to the guest's system disk, written by Ignition at each first boot.</summary>
public sealed record GuestFile(string Path, string Contents, int Mode = 0x1A4);
