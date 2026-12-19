# CONTAINERS: the VM spike

What the spike of a Linux VM for Windows found: the suite's Linux host service, unchanged, in a VM that boots a vendor's container operating
system from its published image. CTRHOST-27 ran it on Linux with KVM and QEMU in place of Hyper-V; CTRHOST-28 runs the Windows pass and adds its
findings here. How the keeper works is in [docs/vm-keeper.md](../../../docs/vm-keeper.md).

## What was proved on Linux

The CI job `vm` of the console's workflow (`.github/workflows/dbdatakit-ci.yml`, `DbDataHost/tests/check-vm.sh`) runs on a GitHub Linux runner
with KVM, one leg per system. Each leg makes the VM with `dbdatakit vm create`, boots it, and checks that:

- the Linux host inside starts the console, the Gateway and the Runner from images on the seed disk, on its own PostgreSQL state container, and
  joins the Gateway and the Runner to the console (the console lists both as ready, and answers on the port the keeper forwards);
- the Runner runs a task of a sample package in the sandbox (the task fails unless it runs as the account 65534 with no network);
- `dbdatakit vm upgrade` boots the next pinned release of the system with the same data disk, and the services come back joined with no new join
  request, the Runner lists its earlier run and runs the task again;
- `dbdatakit vm rollback` boots the first release again, with the same checks.

Both legs passed on the pull request's run of 2026-12-19, Flatcar 4757.2.5 to 4757.2.6 and Fedora CoreOS 45.20261118.3.1 to 45.20261201.3.2.

## Sizes

| | Flatcar Container Linux (stable) | Fedora CoreOS (stable) |
| --- | --- | --- |
| The vendor's QEMU image | `flatcar_production_qemu_image.img`, 588 to 592 MB, used as it is downloaded | `fedora-coreos-<version>-qemu.x86_64.qcow2.xz`, 890 MB to download, 2.03 to 2.04 GB unpacked |
| What a VM adds on top | the system overlay (tens of MB after the first boot), the data disk, the seed disk | the same |
| Docker | 28, as a system extension, images in Docker's own store | 29 (moby), images in containerd's store |

The seed disk holds the host's release zip and the archive of the images the check loads (the console, the Gateway, the Runner, the runtime and
PostgreSQL), so its size is mostly the images'.

## Times

On the GitHub Linux runner with KVM (2 virtual CPUs and 6 GiB for the VM), in seconds:

| System | Boot to the channel | Services joined after it | Sandboxed task | Upgrade to the channel | Rollback to the channel |
| --- | --- | --- | --- | --- | --- |
| Flatcar 4757.2.5 | 96 | 19 | 10 | 120 | 112 |
| Fedora CoreOS 45.20261118.3.1 | 43 | 16 | 7 | 156 | 143 |

"Boot to the channel" is from `vm start` to the first answer of `dbdatakit vm run`; the first boot includes Ignition, the data disk's file
system, and the seed loading the five images. "Upgrade" and "rollback" are from the command to the first answer on the new system: a clean
shutdown of the guest, a new overlay, and a first boot that runs Ignition again; the images and the program are on the data disk and are not loaded
again. Each leg took 15 to 17 minutes in all, within its limit of 20.

Without KVM (QEMU's TCG emulation, in a cloud session) Flatcar booted to its login in about 2.5 minutes and Fedora CoreOS to its channel in about
4.5 minutes; an upgrade of Fedora CoreOS took about 2 minutes of shutdown alone. TCG is for trying the keeper, not for running the suite.

## What each system needed

Both: Ignition 3.3.0 through QEMU's firmware configuration (`opt/org.flatcar-linux/config`, `opt/com.coreos/config`); the system's own
updates masked (`update-engine` and `locksmithd`, `zincati`), since the keeper upgrades by a new image; the data disk mounted by a unit of the
keeper's, not by Ignition; the host's program built without ICU (`InvariantGlobalization`), since neither system has the library and the host is
one program for every Linux machine.

Flatcar needed:

- the seed script run as `/bin/bash <script>`: `/etc` is mounted `noexec`;
- image ids taken from the saved archive's config digest, since its Docker keeps images in its own store (`docs/vm-keeper.md`, "The seed disk").

Fedora CoreOS needed more:

- `/opt` is a link to `/var/opt`, so the program's folder is mounted at `/var/opt/dbdatakit`;
- SELinux is enforcing. The data disk's folders get their labels from a unit of their own (`restorecon`, once, before Docker and the seed), the
  seed labels the program after it installs it, and the host mounts each service's folder with `Z` and the relay folder with `z`. That last
  change is in the host for every Linux machine, so the host now also runs on Fedora and Red Hat Enterprise Linux with SELinux enforcing;
- Ignition relabels every file under a path it mounts, which at each upgrade took the labels off the program and Docker's files; the data disk is
  therefore formatted by Ignition but mounted by the keeper's unit;
- systemd may not listen on a vsock socket under its policy, so the guest's listener is the host program itself (`dbdatakit channel listen`) on
  both systems;
- Docker 29 keeps images in containerd's store, so `/var/lib/containerd` is on the data disk too, or the images are lost at each upgrade.

## Which system

Flatcar is the system (the owner agreed; `docs/vm-keeper.md`, "The operating system images"), and CI boots only Flatcar:

- its image is a third of Fedora CoreOS's on disk (590 MB against 2 GB), which matters for a Windows installer that ships or downloads it;
- it needed two small changes where Fedora CoreOS needed five, and its SELinux is not enforcing, so the labels unit and the relabelling at upgrade
  do not exist there;
- Microsoft is its main maintainer, it publishes images for Hyper-V and Azure, and it has an LTS channel beside stable;
- its upgrade and rollback were faster on the runner (120 and 112 s against 156 and 143 s); its first boot was slower (96 s against 43 s).

Fedora CoreOS's case is its enforcing SELinux, a second wall between the containers and the guest, and its newer Docker. Both work today; the
keeper's code for each is small, and the second one can stay supported at the cost of a second CI leg.

## The channel

The keeper's commands reach the host in the VM over vsock port 7870 with a key of 32 random bytes that the keeper writes into the VM's folder
(mode 0600) and into the guest through Ignition. The key is needed because any local user of a Linux machine can open a vsock connection to a
VM (`docs/vm-keeper.md`, "The channel"). The guest side is the same on Hyper-V: a Hyper-V socket to the service id of port 7870
(`00001ebe-facb-11e6-bd58-64006a7986d3`) arrives in a Linux guest as vsock on that port.

## What CTRHOST-28 must check on Windows

- **The image.** Each vendor's image for Hyper-V, pinned by version and hash, used as the parent of a differencing disk; whether it needs
  converting first (a VHD to a VHDX for a Generation 2 VM).
- **Ignition on Hyper-V.** There is no firmware configuration: Ignition's Hyper-V platform reads the configuration from the KVP data exchange.
  Check that each system's Hyper-V image reads it there, how the keeper writes it before the first boot and its size limit (the configuration is
  a few KB), and that it is read again on the first boot of an upgraded disk.
- **The seed and data disks** as VHDX: the seed is a raw tar on the disk, so a fixed-size VHDX written byte for byte; the data disk's serial
  number, which the guest finds by `/dev/disk/by-id/virtio-<serial>` under QEMU, is a SCSI disk under Hyper-V, so the guest names the disks
  another way (by-path, or a file system label for the data disk).
- **The channel.** `AF_HYPERV` from the Windows program to the VM's id and the service id above, the service id registered under
  `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Virtualization\GuestCommunicationServices`, and who on the Windows machine may open it (the key
  stays needed whatever the answer).
- **Networking.** Windows NAT for outbound, a NAT mapping per published port, and whether the client's address arrives at the console and the
  Gateway through it.
- **Start at boot.** The VM started by the Windows service with nobody signed in, and stopped cleanly at shutdown.
- **The master key** under DPAPI, handed to the Linux host at boot instead of the file the host keeps on Linux.
- **CI.** Whether GitHub's Windows runners can turn on the Hyper-V role (nested virtualization); if not, the checks run in the lab and are
  recorded here by hand.
