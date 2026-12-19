using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Host;

namespace DbDataKit.VmKeeper;

/// <summary>
/// The Ignition configuration the keeper writes for a VM. Ignition applies it at each first boot of a system disk, the first start and each upgrade,
/// since an upgrade boots a fresh copy of the vendor's image: it makes the data disk's file system when the disk is new and keeps it otherwise, mounts
/// its folders where the container platform and the Linux host keep their files, turns off the system's own updates, and sets up the units that install
/// the seed disk's release, run the host service and serve the keeper's channel. The Linux host's own unit is the one <c>dbdatakit service unit</c>
/// prints (<see cref="HostInstall.Unit"/>), with a drop-in that orders it after the seed.
/// Design: docs/vm-keeper.md#what-ignition-sets-up
/// </summary>
public static class Ignition
{
    /// <summary>The Ignition specification the configuration is written in, which Flatcar's and Fedora CoreOS's Ignition both read.</summary>
    public const string SpecVersion = "3.3.0";

    /// <summary>The unit that makes the data disk's folders before they are mounted.</summary>
    public const string FoldersUnit = "dbdatakit-folders.service";

    /// <summary>The unit that runs the guest side of the channel.</summary>
    public const string ChannelUnit = "dbdatakit-channel.service";

    /// <summary>The unit that makes the data disk's file system where Ignition cannot see the disk (<see cref="GuestPlatform.IgnitionFormatsData"/>).</summary>
    public const string FormatUnit = "dbdatakit-format.service";

    /// <summary>The unit that gives the data disk's folders their SELinux labels, on a system that enforces SELinux.</summary>
    public const string LabelsUnit = "dbdatakit-labels.service";

    private const int ModeOwnerOnly = 0x180;   // 0600
    private const int ModeExecutable = 0x1ED;  // 0755

    /// <summary>
    /// The configuration for a VM named <paramref name="name"/> of <paramref name="os"/>, with the channel's key <paramref name="channelKey"/> and an
    /// administrator's own Ignition configuration <paramref name="extra"/> (its SSH keys, a proxy, certificates), which Ignition merges in.
    /// </summary>
    public static string Write(string name, string os, byte[] channelKey, string? extra = null, GuestPlatform? guest = null)
    {
        OsSystems.Check(os);
        guest ??= GuestPlatform.Virtio;
        if (channelKey.Length < 32) throw new ArgumentException("The channel's key is at least 32 bytes.", nameof(channelKey));
        var ignition = new JsonObject { ["version"] = SpecVersion };
        if (extra is not null)
        {
            CheckExtra(extra);
            ignition["config"] = new JsonObject { ["merge"] = new JsonArray(new JsonObject { ["source"] = DataUrl(Encoding.UTF8.GetBytes(extra)) }) };
        }

        var units = new JsonArray();
        var formatUnit = "";
        if (!guest.IgnitionFormatsData)
        {
            // the platform names its disks by a udev rule of the system's own, which Ignition does not see yet: the file system is made here, once
            formatUnit = FormatUnit;
            units.Add(Unit(FormatUnit, $"""
                [Unit]
                Description=DbDataKit: the data disk's file system, made when the disk is new
                DefaultDependencies=no
                After=systemd-udev-trigger.service
                Before={MountUnitName(GuestLayout.DataMount)}

                [Service]
                Type=oneshot
                RemainAfterExit=yes
                ExecStart=/bin/bash {GuestLayout.FormatScript}

                [Install]
                RequiredBy={MountUnitName(GuestLayout.DataMount)}
                """));
        }
        units.Add(Unit(MountUnitName(GuestLayout.DataMount), $"""
                [Unit]
                Description=DbDataKit: the data disk
                Before=local-fs.target{(formatUnit.Length > 0 ? $"\nRequires={formatUnit}\nAfter={formatUnit}" : "")}

                [Mount]
                What=/dev/disk/by-label/{GuestLayout.DataLabel}
                Where={GuestLayout.DataMount}
                Type=ext4

                [Install]
                RequiredBy=local-fs.target
                """));
        units.Add(
            // the data disk's folders are made here, not by Ignition: Ignition gives every file under a path it mounts or writes the label of that path,
            // which on a system that enforces SELinux would take the labels of Docker's files and of the program away at each upgrade
            Unit(FoldersUnit, $"""
                [Unit]
                Description=DbDataKit: the folders of the data disk
                DefaultDependencies=no
                Requires={MountUnitName(GuestLayout.DataMount)}
                After={MountUnitName(GuestLayout.DataMount)}
                Before=local-fs.target

                [Service]
                Type=oneshot
                RemainAfterExit=yes
                ExecStart=/usr/bin/mkdir -p -m 0755 {string.Join(' ', GuestLayout.Binds.Select(b => $"{GuestLayout.DataMount}/{b.Folder}"))}

                [Install]
                RequiredBy=local-fs.target
                """));
        foreach (var (folder, path) in GuestLayout.Binds)
        {
            var mountedAt = OsSystems.RealPath(os, path);
            units.Add(Unit(MountUnitName(mountedAt), $"""
                [Unit]
                Description=DbDataKit: {path} on the data disk
                Requires={FoldersUnit}
                After={FoldersUnit}
                Before=local-fs.target

                [Mount]
                What={GuestLayout.DataMount}/{folder}
                Where={mountedAt}
                Type=none
                Options=bind

                [Install]
                RequiredBy=local-fs.target
                """));
        }
        units.Add(new JsonObject
        {
            ["name"] = "docker.service",
            ["dropins"] = new JsonArray(Dropin("""
                [Unit]
                RequiresMountsFor=/var/lib/docker /var/lib/containerd
                """)),
        });
        units.Add(new JsonObject
        {
            ["name"] = "containerd.service",
            ["dropins"] = new JsonArray(Dropin("""
                [Unit]
                RequiresMountsFor=/var/lib/containerd
                """)),
        });
        if (OsSystems.EnforcesSelinux(os))
        {
            // The data disk's file system is new to the system's policy: each file on it has the label of the disk's mount point, which systemd may not
            // run and Docker may not use for its layers. Once, the folders get the labels the policy gives their paths; what Docker and the host
            // write later is labelled by the policy as it is written.
            units.Add(Unit(LabelsUnit, $"""
                [Unit]
                Description=DbDataKit: the SELinux labels of the data disk's folders
                RequiresMountsFor={string.Join(' ', GuestLayout.Binds.Select(b => OsSystems.RealPath(os, b.MountedAt)))}
                Before=docker.service dbdatakit-seed.service {ChannelUnit}
                ConditionPathExists=!{GuestLayout.LabelsDoneFile}

                [Service]
                Type=oneshot
                RemainAfterExit=yes
                ExecStart=/usr/sbin/restorecon -R {string.Join(' ', GuestLayout.Binds.Select(b => OsSystems.RealPath(os, b.MountedAt) + "/"))}
                ExecStart=/usr/bin/touch {GuestLayout.LabelsDoneFile}

                [Install]
                WantedBy=multi-user.target
                """));
        }
        units.Add(Unit("dbdatakit-seed.service", $"""
            [Unit]
            Description=DbDataKit: installs the host service's release from the keeper's seed disk
            Requires=docker.service
            After=docker.service local-fs.target
            RequiresMountsFor={GuestLayout.DataMount} {OsSystems.RealPath(os, GuestLayout.ProgramFolder)} {HostSettingsFile.DefaultFolders}

            [Service]
            Type=oneshot
            RemainAfterExit=yes
            ExecStart=/bin/bash {GuestLayout.SeedScript}
            TimeoutStartSec=30min

            [Install]
            WantedBy=multi-user.target
            """));
        var host = Unit(HostInstall.UnitName + ".service", HostInstall.Unit(GuestLayout.Program, HostSettingsFile.DefaultPath, HostSettingsFile.DefaultFolders));
        host["dropins"] = new JsonArray(Dropin($"""
            [Unit]
            Requires=dbdatakit-seed.service
            After=dbdatakit-seed.service
            RequiresMountsFor={HostSettingsFile.DefaultFolders} {OsSystems.RealPath(os, GuestLayout.ProgramFolder)} /var/lib/docker
            ConditionPathExists={HostSettingsFile.DefaultPath}
            """));
        units.Add(host);
        // the host program listens on vsock itself: Fedora CoreOS's SELinux policy does not let systemd listen on a vsock socket
        units.Add(Unit(ChannelUnit, $"""
            [Unit]
            Description=DbDataKit: the keeper's channel to the host service
            RequiresMountsFor={OsSystems.RealPath(os, GuestLayout.ProgramFolder)}
            After=dbdatakit-seed.service

            [Service]
            ExecStart={GuestLayout.Program} channel listen
            Restart=always
            RestartSec=2

            [Install]
            WantedBy=multi-user.target
            """));
        foreach (var unit in OsSystems.SelfUpdateUnits(os)) units.Add(new JsonObject { ["name"] = unit, ["mask"] = true });

        var files = new JsonArray(
            File("/etc/hostname", Encoding.UTF8.GetBytes(name + "\n"), 0x1A4, overwrite: true),
            File(GuestLayout.ChannelKeyFile, Encoding.UTF8.GetBytes(Convert.ToBase64String(channelKey)), ModeOwnerOnly),
            // Flatcar mounts /etc noexec: the unit runs the script with bash
            File(GuestLayout.SeedScript, Encoding.UTF8.GetBytes(SeedScript(guest.SeedDevice)), ModeExecutable));
        if (!guest.IgnitionFormatsData) files.Add(File(GuestLayout.FormatScript, Encoding.UTF8.GetBytes(FormatScript(guest.DataDevice)), ModeExecutable));
        foreach (var file in guest.Files) files.Add(File(file.Path, Encoding.UTF8.GetBytes(file.Contents), file.Mode, overwrite: true));
        var storage = new JsonObject { ["files"] = files };
        if (guest.IgnitionFormatsData)
        {
            storage["filesystems"] = new JsonArray(new JsonObject
            {
                ["device"] = guest.DataDevice,
                ["format"] = "ext4",
                ["label"] = GuestLayout.DataLabel,
                // a disk that already has the file system keeps it and every file on it: an upgrade boots a new system disk on the same data
                ["wipeFilesystem"] = false,
            });
        }
        var config = new JsonObject
        {
            ["ignition"] = ignition,
            ["storage"] = storage,
            ["systemd"] = new JsonObject { ["units"] = units },
        };
        return config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// The script <c>dbdatakit-seed.service</c> runs at each boot. When the seed disk holds a release the data disk does not have yet, it puts the
    /// program and the release's files in <c>/opt/dbdatakit</c>, loads the images the seed carries, and writes <c>/etc/dbdatakit/host.yaml</c> from
    /// the seed's settings, or from the release's <c>images.json</c> with <c>dbdatakit settings init</c>, when there is none; a settings file that is
    /// there is kept, as a second install keeps it.
    /// </summary>
    public static string SeedScript(string seedDevice) => $$"""
        #!/bin/bash
        # Installs the host service's release from the keeper's seed disk (a tar archive): the program, the release's files, the images and the first settings.
        set -euo pipefail
        seed={{seedDevice}}
        for _ in $(seq 1 30); do [[ -e $seed ]] && break; sleep 1; done
        [[ -e $seed ]] || { echo "no seed disk is attached; the installed release stays"; exit 0; }
        work={{GuestLayout.DataMount}}/seed-work
        rm -rf "$work"
        mkdir -p "$work"
        tar -x -C "$work" -f "$seed" --occurrence=1 version
        version=$(cat "$work/version")
        if [[ -x {{GuestLayout.Program}} && -f {{GuestLayout.SeedVersionFile}} && $(cat {{GuestLayout.SeedVersionFile}}) == "$version" ]]; then
          echo "the seed's release $version is installed"
          rm -rf "$work"
          exit 0
        fi
        echo "installing release $version from the seed disk"
        tar -x -C "$work" -f "$seed"
        find {{GuestLayout.ProgramFolder}} -mindepth 1 -delete
        cp -a "$work/program/." {{GuestLayout.ProgramFolder}}/
        # the copies keep the labels of the work folder; on a system that enforces SELinux the program needs those of its own folder to run
        if command -v selinuxenabled > /dev/null && selinuxenabled; then restorecon -R {{GuestLayout.ProgramFolder}}/; fi
        for archive in "$work"/images/*.tar; do
          [[ -e $archive ]] || continue
          echo "loading the images of $(basename "$archive")"
          docker load -i "$archive"
        done
        if [[ ! -f {{HostSettingsFile.DefaultPath}} ]]; then
          if [[ -f $work/host.yaml ]]; then
            install -m 0644 "$work/host.yaml" {{HostSettingsFile.DefaultPath}}
            echo "wrote {{HostSettingsFile.DefaultPath}} from the seed disk"
          elif [[ -f {{GuestLayout.ProgramFolder}}/release/images.json ]]; then
            {{GuestLayout.Program}} settings init --images {{GuestLayout.ProgramFolder}}/release/images.json
          fi
        fi
        echo "$version" > {{GuestLayout.SeedVersionFile}}
        rm -rf "$work"
        echo "installed release $version"

        """;

    /// <summary>
    /// The script <see cref="FormatUnit"/> runs: waits for the data disk the platform's udev rule names, and makes its file system when it has none, so
    /// an upgrade's new system disk keeps the data disk as it is.
    /// </summary>
    public static string FormatScript(string dataDevice) => $$"""
        #!/bin/bash
        # Makes the file system of the keeper's data disk when the disk is new.
        set -euo pipefail
        for _ in $(seq 1 90); do [[ -e {{dataDevice}} ]] && break; sleep 1; done
        if [[ ! -e {{dataDevice}} ]]; then echo "no data disk at {{dataDevice}}" >&2; exit 1; fi
        if blkid {{dataDevice}} > /dev/null; then echo "the data disk has its file system"; exit 0; fi
        mkfs.ext4 -q -L {{GuestLayout.DataLabel}} {{dataDevice}}
        udevadm settle
        echo "made the data disk's file system"

        """;

    /// <summary>The name systemd gives the mount unit of <paramref name="path"/>: an absolute path of letters, digits and slashes.</summary>
    public static string MountUnitName(string path)
    {
        if (path.Length < 2 || path[0] != '/' || path.EndsWith('/') || path.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '/')))
            throw new ArgumentException($"'{path}' is not an absolute path of letters, digits and slashes.", nameof(path));
        return path[1..].Replace('/', '-') + ".mount";
    }

    // an administrator's configuration must be Ignition of the same major version, or Ignition stops the boot
    private static void CheckExtra(string extra)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(extra);
        }
        catch (JsonException e)
        {
            throw new VmKeeperException($"The added Ignition configuration is not JSON: {e.Message}", e);
        }
        var version = node?["ignition"]?["version"]?.GetValue<string>();
        if (version is null || !version.StartsWith("3.", StringComparison.Ordinal))
            throw new VmKeeperException($"The added Ignition configuration names the specification version {version ?? "(none)"}; the keeper merges a configuration of version 3.x only.");
    }

    private static JsonObject Unit(string name, string contents, bool enabled = true) =>
        new() { ["name"] = name, ["enabled"] = enabled, ["contents"] = contents.EndsWith('\n') ? contents : contents + "\n" };

    private static JsonObject Dropin(string contents) => new() { ["name"] = "10-dbdatakit-vm.conf", ["contents"] = contents + "\n" };

    private static JsonObject File(string path, byte[] contents, int mode, bool overwrite = false) => new()
    {
        ["path"] = path,
        ["mode"] = mode,
        ["overwrite"] = overwrite,
        ["contents"] = new JsonObject { ["source"] = DataUrl(contents) },
    };

    private static string DataUrl(byte[] contents) => "data:;base64," + Convert.ToBase64String(contents);
}
