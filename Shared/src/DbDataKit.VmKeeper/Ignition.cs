using DbDataKit.Hosting.Startup;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Host;
using DbDataKit.Sandbox;

namespace DbDataKit.VmKeeper;

/// <summary>
/// The Ignition configuration the keeper writes for a VM. Ignition applies it at each first boot of a system disk, the first start and each upgrade,
/// since an upgrade boots a fresh copy of the vendor's image: it makes the data disk's file system when the disk is new and keeps it otherwise, mounts
/// its folders where the container platform and the Linux host keep their files, turns off the system's own updates, starts Docker at each boot and
/// sets up the unit that applies the seed disk. The host service runs in its own container, which Docker's restart policy starts at each boot, and
/// serves the keeper's channel itself; no unit of the system runs it.
/// Design: docs/vm-keeper.md#what-ignition-sets-up
/// </summary>
public static class Ignition
{
    /// <summary>The Ignition specification the configuration is written in, which Fedora CoreOS's Ignition reads.</summary>
    public const string SpecVersion = "3.3.0";

    /// <summary>The unit that makes the data disk's folders before they are mounted.</summary>
    public const string FoldersUnit = "dbdatakit-folders.service";

    /// <summary>The unit that makes the data disk's file system where Ignition cannot see the disk (<see cref="GuestPlatform.IgnitionFormatsData"/>).</summary>
    public const string FormatUnit = "dbdatakit-format.service";

    /// <summary>The unit that gives the data disk's folders their SELinux labels, on a system that enforces SELinux.</summary>
    public const string LabelsUnit = "dbdatakit-labels.service";

    /// <summary>The unit that registers gVisor's <c>runsc</c>, kept on the data disk, with Docker before Docker starts, at each boot.</summary>
    public const string GvisorUnit = "dbdatakit-gvisor.service";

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
            units.Add(Unit(MountUnitName(path), $"""
                [Unit]
                Description=DbDataKit: {path} on the data disk
                Requires={FoldersUnit}
                After={FoldersUnit}
                Before=local-fs.target

                [Mount]
                What={GuestLayout.DataMount}/{folder}
                Where={path}
                Type=none
                Options=bind

                [Install]
                RequiredBy=local-fs.target
                """));
        }
        // Docker starts at each boot, not only when its socket is first used: its restart policy brings the host's container back
        units.Add(new JsonObject
        {
            ["name"] = "docker.service",
            ["enabled"] = true,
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
        // The data disk's file system is new to the system's policy: each file on it has the label of the disk's mount point, which systemd may not
        // run and Docker may not use for its layers. Once, the folders get the labels the policy gives their paths; what Docker and the host
        // write later is labelled by the policy as it is written.
        units.Add(Unit(LabelsUnit, $"""
            [Unit]
            Description=DbDataKit: the SELinux labels of the data disk's folders
            RequiresMountsFor={string.Join(' ', GuestLayout.Binds.Select(b => b.MountedAt))}
            Before=docker.service dbdatakit-seed.service
            ConditionPathExists=!{GuestLayout.LabelsDoneFile}

            [Service]
            Type=oneshot
            RemainAfterExit=yes
            ExecStart=/usr/sbin/restorecon -R {string.Join(' ', GuestLayout.Binds.Select(b => b.MountedAt + "/"))}
            ExecStart=/usr/bin/touch {GuestLayout.LabelsDoneFile}

            [Install]
            WantedBy=multi-user.target
            """));
        // Docker's settings are on the system disk, which an upgrade boots fresh: runsc is registered again at each boot, before Docker starts, so the
        // host's container, which Docker starts at once, finds it
        units.Add(Unit(GvisorUnit, $"""
            [Unit]
            Description=DbDataKit: registers gVisor's runsc, kept on the data disk, with Docker
            RequiresMountsFor={GuestLayout.DataMount}
            After={LabelsUnit}
            Before=docker.service
            ConditionPathExists={GuestLayout.GvisorFolder}/{GvisorFiles.SumsFile}

            [Service]
            Type=oneshot
            RemainAfterExit=yes
            ExecStart=/bin/bash {GuestLayout.GvisorScript}

            [Install]
            WantedBy=multi-user.target docker.service
            """));
        units.Add(Unit("dbdatakit-seed.service", $"""
            [Unit]
            Description=DbDataKit: installs the host service from the keeper's seed disk
            Requires=docker.service
            After=docker.service local-fs.target
            RequiresMountsFor={GuestLayout.DataMount} {HostSettingsFile.DefaultFolders}

            [Service]
            Type=oneshot
            RemainAfterExit=yes
            ExecStart=/bin/bash {GuestLayout.SeedScript}
            TimeoutStartSec=30min

            [Install]
            WantedBy=multi-user.target
            """));
        foreach (var unit in OsSystems.SelfUpdateUnits) units.Add(new JsonObject { ["name"] = unit, ["mask"] = true });

        var files = new JsonArray(
            File("/etc/hostname", Encoding.UTF8.GetBytes(name + "\n"), 0x1A4, overwrite: true),
            File(GuestLayout.ChannelKeyFile, Encoding.UTF8.GetBytes(Convert.ToBase64String(channelKey)), ModeOwnerOnly),
            // the unit runs the script with bash, so it needs no execute permission where it lies
            File(GuestLayout.SeedScript, Encoding.UTF8.GetBytes(SeedScript(guest.SeedDevice, guest.ChannelFrom)), ModeExecutable),
            File(GuestLayout.GvisorScript, Encoding.UTF8.GetBytes(GvisorScript()), ModeExecutable));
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
    /// The generation of the seed script this keeper writes into a VM's Ignition configuration. A VM keeps the script of the keeper that made it,
    /// since Ignition runs at the first boot of a system disk only, and the keeper upgrades the host's release only in a VM whose script is of this
    /// generation (<see cref="VmRecord.SeedScript"/>).
    /// </summary>
    public const int SeedGeneration = 3;

    // the names of the runtimes Docker has, for `docker info --format`
    private const string RuntimesTemplate = "{{range $name, $_ := .Runtimes}}{{$name}} {{end}}";

    /// <summary>
    /// The script <c>dbdatakit-seed.service</c> runs at each boot. It first puts the machine's <c>dbdatakit</c> command back, which it keeps on the data
    /// disk, since an upgrade boots a fresh system disk. Then it applies the seed disk once, by its id: it loads the images the seed carries and puts
    /// the release's files in <c>/etc/dbdatakit/releases/&lt;version&gt;/</c>. On a new VM it writes <c>/etc/dbdatakit/host.yaml</c> from the seed's
    /// settings, or from the release's <c>images.json</c> with <c>dbdatakit settings init</c> in a one-off container of the host image, adds the
    /// keeper's channel (<paramref name="channelFrom"/>, vsock when null) when the settings name none, adds the commits the seed lists to the settings'
    /// <c>trusted_release_commits</c> (<c>dbdatakit settings trust</c>), writes the machine's command
    /// (<c>dbdatakit container wrapper</c>), marks a machine that is to join a console elsewhere, when the seed says so, and creates the host's container (<c>dbdatakit container install</c>), which the platform then starts at
    /// each boot. Over an installed release it leaves the release for the host, which applies it at its start by an upgrade and a handover
    /// (<see cref="GuestSeed.Pending"/>). A seed whose release is the one the host runs changes nothing. The script writes how the seed ended and its
    /// own output into the seed's folder, where <c>dbdatakit seed show</c> reads them. A first argument names a folder the script takes as the root of
    /// every path, for its tests.
    /// Design: docs/vm-keeper.md#the-seed-disk
    /// </summary>
    public static string SeedScript(string seedDevice, string? channelFrom = null) => $$"""
        #!/bin/bash
        # Applies the keeper's seed disk (a tar archive) once: installs the host service from its image, or leaves a newer release for the host to
        # apply at its start. It writes how the seed ended in {{GuestLayout.SeedFolder}}.
        set -euo pipefail
        root=${1:-}
        seed=$root{{seedDevice}}
        state=$root{{GuestLayout.SeedFolder}}
        releases=$root{{GuestLayout.ReleasesFolder}}
        installed=$root{{GuestLayout.SeedVersionFile}}
        pending=$root{{GuestLayout.SeedPendingFile}}
        settings=$root{{HostSettingsFile.DefaultPath}}
        command=$state/command
        work=$root{{GuestLayout.DataMount}}/seed-work
        gvisor=$root{{GuestLayout.GvisorFolder}}
        mkdir -p "$state"

        # the machine's dbdatakit command is kept on the data disk and put back at each boot: an upgrade of the system boots a fresh system disk
        put_command() { install -D -m 0755 "$command" "$root{{GuestLayout.Command}}"; }
        if [[ -f $command ]]; then put_command; fi
        # a one-off container of the host image, with the host's folders, for the commands that write them before the host runs
        one_off() { docker run --rm --network host --security-opt {{HostContainerSpec.SelinuxOption}} --volume {{HostSettingsFile.DefaultFolders}}:{{HostSettingsFile.DefaultFolders}} "$image" "$@"; }
        # what the script says from here on goes to the journal and to the seed's log, which `dbdatakit seed show` prints
        teed=
        log_to_seed() { exec > >(tee "$state/log") 2>&1; teed=$!; }
        finish() { if [[ -n $teed ]]; then exec > /dev/null 2>&1; wait "$teed" || true; fi; }
        trap finish EXIT

        for _ in $(seq 1 30); do [[ -e $seed ]] && break; sleep 1; done
        [[ -e $seed ]] || { echo "no seed disk is attached; the host stays as it is"; exit 0; }
        rm -rf "$work"
        mkdir -p "$work"
        tar -x -C "$work" -f "$seed" --occurrence=1 version id action host-image
        version=$(cat "$work/version")
        id=$(cat "$work/id")
        action=$(cat "$work/action")
        image=$(cat "$work/host-image")
        if [[ -f $state/applied && $(cat "$state/applied") == "$id" ]]; then
          echo "the seed of release $version is applied already"
          rm -rf "$work"
          exit 0
        fi
        log_to_seed
        if [[ $action != {{SeedDisk.Install}} ]]; then
          echo "failed $(cat "$installed" 2> /dev/null || echo "$version")" > "$state/outcome"
          echo "the seed asks for '$action', which this script does not do; the host stays as it is"
          echo "$id" > "$state/applied"
          exit 0
        fi
        if [[ -f $installed && $(cat "$installed") == "$version" ]]; then
          echo "installed $version" > "$state/outcome"
          echo "the host runs release $version, the seed's"
          echo "$id" > "$state/applied"
          rm -rf "$work"
          exit 0
        fi
        tar -x -C "$work" -f "$seed"
        # the images first: a load that fails changes nothing, and an installed host runs on as it was
        for archive in "$work"/images/*.tar; do
          [[ -e $archive ]] || continue
          echo "loading the images of $(basename "$archive")"
          if ! docker load -i "$archive"; then
            echo "failed $(cat "$installed" 2> /dev/null || echo "$version")" > "$state/outcome"
            echo "an image archive of release $version did not load; the host stays as it is"
            echo "$id" > "$state/applied"
            rm -rf "$work"
            [[ -f $installed ]] && exit 0
            exit 1
          fi
        done
        # gVisor's archive on the seed is gVisor's own, compressed with bzip2, which the system's tar unpacks with the system's bzip2: only the files the
        # list names are taken out of it, checked against the list, and put on the data disk in place of those of before. runsc is then registered with
        # Docker, which reads it again without stopping a container; the host's container is created only once Docker lists the runtime, so the host
        # runs its sandboxed runs on it
        if [[ -f $work/{{GvisorFiles.Folder}}/{{GvisorFiles.SumsFile}} ]]; then
          mapfile -t files < <(cut -d ' ' -f 3- "$work/{{GvisorFiles.Folder}}/{{GvisorFiles.SumsFile}}")
          rm -rf "$gvisor.new" "$gvisor.old"
          mkdir -p "$gvisor.new"
          if ! tar -xjf "$work/{{GvisorFiles.Folder}}/{{GvisorFiles.ArchiveFile}}" -C "$gvisor.new" "${files[@]}" \
              || ! cp "$work/{{GvisorFiles.Folder}}/{{GvisorFiles.SumsFile}}" "$work/{{GvisorFiles.Folder}}/{{GvisorFiles.ArgsFile}}" "$gvisor.new/" \
              || ! (cd "$gvisor.new" && sha512sum -c --quiet {{GvisorFiles.SumsFile}}); then
            rm -rf "$gvisor.new"
            echo "failed $(cat "$installed" 2> /dev/null || echo "$version")" > "$state/outcome"
            echo "gVisor's files from the archive on the seed of release $version do not match their {{GvisorFiles.SumsFile}}; the host stays as it is"
            echo "$id" > "$state/applied"
            rm -rf "$work"
            [[ -f $installed ]] && exit 0
            exit 1
          fi
          echo "putting gVisor's files in {{GuestLayout.GvisorFolder}}"
          if [[ -d $gvisor ]]; then mv "$gvisor" "$gvisor.old"; fi
          mv "$gvisor.new" "$gvisor"
          rm -rf "$gvisor.old"
          bash "$root{{GuestLayout.GvisorScript}}" "$root"
          systemctl kill --kill-whom=main --signal=HUP docker.service
          for _ in $(seq 1 30); do docker info --format '{{RuntimesTemplate}}' | grep -qw {{SandboxLauncherSettings.GvisorRuntime}} && break; sleep 1; done
        fi
        echo "putting the files of release $version in {{GuestLayout.ReleasesFolder}}/$version"
        mkdir -p -m 0700 "$releases"
        rm -rf "${releases:?}/$version"
        mkdir -m 0700 "$releases/$version"
        cp "$work"/release/* "$releases/$version/"
        if [[ ! -f $settings ]]; then
          if [[ -f $work/host.yaml ]]; then
            install -D -m 0644 "$work/host.yaml" "$settings"
            echo "wrote {{HostSettingsFile.DefaultPath}} from the seed disk"
          else
            one_off settings init --images "{{GuestLayout.ReleasesFolder}}/$version/images.json" --settings {{HostSettingsFile.DefaultPath}}
          fi
          if ! grep -q '^{{HostSettingsFile.ChannelKey}}:' "$settings"; then
            printf '%s\n' '{{HostSettingsFile.ChannelKey}}:' {{(channelFrom is null ? $"'  listen: {HostChannel.Vsock}'" : $"'  listen: {HostChannel.Tcp}' '  from: {channelFrom}'")}} >> "$settings"
            echo "named the keeper's channel in {{HostSettingsFile.DefaultPath}}"
          fi
        fi
        # the commits the keeper was told to trust a release of go into the settings before the host checks the release against them
        if [[ -f $work/{{SeedDisk.TrustedCommitsFile}} ]]; then
          mapfile -t commits < "$work/{{SeedDisk.TrustedCommitsFile}}"
          one_off settings trust --settings {{HostSettingsFile.DefaultPath}} "${commits[@]}"
        fi
        one_off container wrapper --image "$image" --settings {{HostSettingsFile.DefaultPath}} > "$command.new"
        chmod 0755 "$command.new"
        mv "$command.new" "$command"
        put_command
        if [[ ! -f $installed ]]; then
          # a machine that is to join a console elsewhere: the host starts no service until the keeper has it join
          if [[ -f $work/{{HostFolderNames.JoinPendingFile}} ]]; then
            : > "$root{{HostSettingsFile.DefaultFolders}}/{{HostFolderNames.JoinPendingFile}}"
          fi
          echo "creating the host's container from $image"
          if ! "$command" container install --wait 0; then
            echo "failed $version" > "$state/outcome"
            echo "the host's container of release $version could not be created"
            exit 1
          fi
          echo "$version" > "$installed"
          echo "installed $version" > "$state/outcome"
          echo "release $version is installed: the host starts in its container"
        else
          echo "$version" > "$pending"
          echo "pending $version" > "$state/outcome"
          echo "the host applies release $version at its start, by an upgrade and a handover to $image"
        fi
        echo "$id" > "$state/applied"
        rm -rf "$work"

        """;

    /// <summary>
    /// The script <see cref="GvisorUnit"/> runs at each boot, and the seed once it has put gVisor's files on the data disk: it checks the files against
    /// their <c>SHA512SUMS</c>, gives them the SELinux type of the system's own container runtime where SELinux is on, and registers <c>runsc</c> in
    /// Docker's <c>daemon.json</c> as the runtime <c>runsc</c> with the options in <c>runtime-args</c>, as <c>install-gvisor.sh</c> does on Linux,
    /// with <c>--systemd-cgroup</c> on a system of cgroup v2, where Docker drives cgroups through systemd. Without the files it does nothing, and the
    /// host's runs run on <c>runc</c>. A first argument names a folder the script takes as the root of every path, for its tests.
    /// Design: docs/vm-keeper.md#gvisor
    /// </summary>
    public static string GvisorScript() => $$"""
        #!/bin/bash
        # Registers gVisor's runsc, kept on the data disk, with Docker as the runtime {{SandboxLauncherSettings.GvisorRuntime}}.
        set -euo pipefail
        root=${1:-}
        gvisor=$root{{GuestLayout.GvisorFolder}}
        if [[ ! -f $gvisor/{{GvisorFiles.SumsFile}} ]]; then echo "no gVisor on the data disk: the host runs its sandboxed runs on {{SandboxLauncherSettings.RuncRuntime}}"; exit 0; fi
        if ! (cd "$gvisor" && sha512sum -c --quiet {{GvisorFiles.SumsFile}}); then
          echo "gVisor's files in {{GuestLayout.GvisorFolder}} do not match their {{GvisorFiles.SumsFile}}: runsc is not registered" >&2
          exit 1
        fi
        if command -v selinuxenabled > /dev/null && selinuxenabled; then chcon -R -t container_runtime_exec_t "$gvisor"; fi
        read -ra args < "$gvisor/{{GvisorFiles.ArgsFile}}"
        if [[ -f $root/sys/fs/cgroup/cgroup.controllers ]]; then args+=(--systemd-cgroup); fi
        mkdir -p "$root/etc/docker"
        "$gvisor/runsc" install --config_file "$root/etc/docker/daemon.json" --runtime {{SandboxLauncherSettings.GvisorRuntime}} -- "${args[@]}"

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
