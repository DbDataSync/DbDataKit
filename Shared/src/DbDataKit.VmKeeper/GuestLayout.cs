using DbDataKit.Host;
using DbDataKit.Hosting.Startup;

namespace DbDataKit.VmKeeper;

/// <summary>
/// Where things are inside the VM: the disks the keeper attaches (by the serial number each carries), the folders of the data disk and the places
/// they are mounted, and the channel's port and key. The host's container keeps its usual paths (<c>/etc/dbdatakit</c>), which are folders of the
/// data disk, so an image swap keeps them.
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
    public const string DataMount = SuiteServices.LinuxDataRoot;

    /// <summary>
    /// The folders of the data disk and where each is mounted: the container platform's containers and volumes, its images (in containerd's store
    /// when Docker uses it, as Docker 29 on Fedora CoreOS does), the host image among them, and the host's settings, host folders and master key.
    /// </summary>
    public static readonly IReadOnlyList<(string Folder, string MountedAt)> Binds =
    [
        ("docker", "/var/lib/docker"),
        ("containerd", "/var/lib/containerd"),
        ("etc", HostSettingsFile.DefaultFolders),
    ];

    /// <summary>The guest's device path of a disk with the serial number <paramref name="serial"/>.</summary>
    public static string Device(string serial) => "/dev/disk/by-id/virtio-" + serial;

    /// <summary>The vsock port the channel listens on in the guest (on Hyper-V, the service id <c>00001ebe-facb-11e6-bd58-64006a7986d3</c>).</summary>
    public const uint ChannelPort = 7870;

    /// <summary>The folder of the keeper's files in the guest's own system disk, which Ignition writes at each first boot.</summary>
    public const string KeeperFolder = HostChannel.KeeperFolder;

    /// <summary>The channel's key in the guest, readable by root only.</summary>
    public const string ChannelKeyFile = KeeperFolder + "/channel.key";

    /// <summary>The script that applies the seed disk.</summary>
    public const string SeedScript = KeeperFolder + "/seed";

    /// <summary>The script that registers gVisor's <c>runsc</c> with Docker (<see cref="Ignition.GvisorScript"/>).</summary>
    public const string GvisorScript = KeeperFolder + "/gvisor";

    /// <summary>
    /// gVisor's files on the data disk (<see cref="GvisorFiles"/>), which the seed puts there and Docker runs <c>runsc</c> from, so an upgrade of the
    /// system keeps them.
    /// Design: docs/vm-keeper.md#gvisor
    /// </summary>
    public const string GvisorFolder = DataMount + "/gvisor";

    /// <summary>The script that makes the data disk's file system where Ignition cannot (<see cref="Ignition.FormatUnit"/>).</summary>
    public const string FormatScript = KeeperFolder + "/format";

    /// <summary>Written once the data disk's folders have their SELinux labels, on a system that enforces SELinux.</summary>
    public const string LabelsDoneFile = DataMount + "/selinux-labelled";

    /// <summary>
    /// The seed's own folder, in the host's folders on the data disk, where the host's container reads and writes it too: the id of the last seed
    /// applied (<c>applied</c>), how it ended (<c>outcome</c>) and its output (<c>log</c>), the release the host runs (<c>version</c>) and the one a
    /// rollback goes back to (<c>previous</c>), and the release the host applies at its start (<c>pending</c>).
    /// Design: docs/vm-keeper.md#the-seed-disk
    /// </summary>
    public const string SeedFolder = HostSettingsFile.DefaultFolders + "/seed";

    /// <summary>The release of the host the seed installed or the host upgraded to, in <see cref="SeedFolder"/>.</summary>
    public const string SeedVersionFile = SeedFolder + "/version";

    /// <summary>Where the seed puts each release's files (<c>images.json</c>, <c>SHA256SUMS</c>, <c>release.sigstore.json</c>), a folder for each version.</summary>
    public const string ReleasesFolder = HostSettingsFile.DefaultFolders + "/releases";

    /// <summary>The release a newer seed left for the host to apply at its start by a handover, in <see cref="SeedFolder"/>.</summary>
    public const string SeedPendingFile = SeedFolder + "/pending";

    /// <summary>Where the seed puts the machine's <c>dbdatakit</c> command (<see cref="DbDataKit.Host.HostContainerSpec.Wrapper"/>) in the VM.</summary>
    public const string Command = "/usr/local/bin/dbdatakit";
}
