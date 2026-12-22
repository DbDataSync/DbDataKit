using DbDataKit.Host;

namespace DbDataKit.VmKeeper;

/// <summary>
/// Where things are inside the VM: the disks the keeper attaches (by the serial number each carries), the folders of the data disk and the places
/// they are mounted, and the channel's port and key. The Linux host inside keeps its usual paths (<c>/opt/dbdatakit</c>, <c>/etc/dbdatakit</c>), which
/// are folders of the data disk, so an image swap keeps them.
/// Design: docs/vm-keeper.md#the-disks
/// </summary>
public static class GuestLayout
{
    /// <summary>The serial number of the data disk, which the guest sees as <c>/dev/disk/by-id/virtio-dbdatakit-data</c>.</summary>
    public const string DataSerial = "dbdatakit-data";

    /// <summary>The serial number of the seed disk, read only, which carries the host's release, its first settings and the images to load.</summary>
    public const string SeedSerial = "dbdatakit-seed";

    /// <summary>The label of the data disk's file system.</summary>
    public const string DataLabel = "dbdatakit-data";

    /// <summary>Where the data disk is mounted.</summary>
    public const string DataMount = "/var/lib/dbdatakit";

    /// <summary>Where the install puts the host's program (as <c>install.sh --system</c> does).</summary>
    public const string ProgramFolder = "/opt/dbdatakit";

    /// <summary>The host's program in its release zip and in <see cref="ProgramFolder"/>.</summary>
    public const string ProgramFile = "dbdatakit"; // retired-name-ok: the host service's program, not the console's old one

    /// <summary>The host's program inside the VM.</summary>
    public const string Program = ProgramFolder + "/" + ProgramFile;

    /// <summary>
    /// The folders of the data disk and where each is mounted: the container platform's containers and volumes, its images (in containerd's store
    /// when Docker uses it, as Docker 29 on Fedora CoreOS does), the host's settings, host folders and master key, and its program.
    /// </summary>
    public static readonly IReadOnlyList<(string Folder, string MountedAt)> Binds =
    [
        ("docker", "/var/lib/docker"),
        ("containerd", "/var/lib/containerd"),
        ("etc", HostSettingsFile.DefaultFolders),
        ("opt", ProgramFolder),
    ];

    /// <summary>The guest's device path of a disk with the serial number <paramref name="serial"/>.</summary>
    public static string Device(string serial) => "/dev/disk/by-id/virtio-" + serial;

    /// <summary>The vsock port the channel listens on in the guest (on Hyper-V, the service id <c>00001ebe-facb-11e6-bd58-64006a7986d3</c>).</summary>
    public const uint ChannelPort = 7870;

    /// <summary>The folder of the keeper's files in the guest's own system disk, which Ignition writes at each first boot.</summary>
    public const string KeeperFolder = HostChannel.KeeperFolder;

    /// <summary>The channel's key in the guest, readable by root only.</summary>
    public const string ChannelKeyFile = KeeperFolder + "/channel.key";

    /// <summary>The script that installs the seed disk's release.</summary>
    public const string SeedScript = KeeperFolder + "/seed";

    /// <summary>The script that makes the data disk's file system where Ignition cannot (<see cref="Ignition.FormatUnit"/>).</summary>
    public const string FormatScript = KeeperFolder + "/format";

    /// <summary>The release the seed disk last installed, on the data disk.</summary>
    public const string SeedVersionFile = DataMount + "/seed-version";

    /// <summary>Written once the data disk's folders have their SELinux labels, on a system that enforces SELinux.</summary>
    public const string LabelsDoneFile = DataMount + "/selinux-labelled";

    /// <summary>
    /// The seed's own folder on the data disk: the id of the last seed applied (<c>applied</c>), how it ended (<c>outcome</c>) and its output
    /// (<c>log</c>), the program of before an upgrade (<c>previous/</c>), and the mark a rollback leaves for the next boot (<c>restore</c>).
    /// Design: docs/vm-keeper.md#the-seed-disk
    /// </summary>
    public const string SeedFolder = DataMount + "/seed";

    /// <summary>While this file is there, the host service does not start: the seed writes it for one boot when the keeper asks to hold it back.</summary>
    public const string HoldFile = "/run/dbdatakit-vm/hold";

    /// <summary>The record of the way back an upgrade keeps in the VM, in the host's default folders.</summary>
    public const string WayBackRecord = HostSettingsFile.DefaultFolders + "/" + HostSettings.RollbackFolderName + "/" + HostSettings.WayBackRecordName;
}
