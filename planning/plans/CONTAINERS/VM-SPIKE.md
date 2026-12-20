# CONTAINERS: the VM spike

What the spike of a Linux VM for Windows found: the suite's Linux host service, unchanged, in a VM that boots a vendor's container operating
system from its published image. CTRHOST-27 ran it on Linux with KVM and QEMU in place of Hyper-V; CTRHOST-28 ran it on Windows with Hyper-V. How the keeper works is in [docs/vm-keeper.md](../../../docs/vm-keeper.md).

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

Fedora CoreOS is the system on both platforms (the owner's answer to CTRHOST-P58; `docs/vm-keeper.md`, "The operating system images"):

- its kernel has Hyper-V sockets (`CONFIG_HYPERV_VSOCKETS=m`), so the channel is vsock in the guest under QEMU and under Hyper-V;
- Microsoft's UEFI certificate authority signs Fedora's shim, so the Hyper-V VM boots with Secure Boot on;
- one system is tested and shipped on Linux and on Windows, with SELinux enforcing in the guest.

Flatcar was the first choice on Linux (a third of the image's size, fewer changes, faster upgrades). On Hyper-V it booted, its TPM worked and
the services joined, but the channel never answered: Flatcar's kernel is built without Hyper-V sockets
(`# CONFIG_HYPERV_VSOCKETS is not set` in `flatcar_production_image_kernel_config.txt` of stable 4757.2.6, beta 4890.1.0 and alpha 4917.0.0),
and its loader is not signed by Microsoft's UEFI certificate authority, so Secure Boot had to be off. Its pins and its cases are gone from the
keeper.

## The channel

The keeper's commands reach the host in the VM over vsock port 7870 with a key of 32 random bytes that the keeper writes into the VM's folder
(mode 0600) and into the guest through Ignition. The key is needed because any local user of a Linux machine can open a vsock connection to a
VM (`docs/vm-keeper.md`, "The channel"). The guest side is the same on Hyper-V: a Hyper-V socket to the service id of port 7870
(`00001ebe-facb-11e6-bd58-64006a7986d3`) arrives in a Linux guest as vsock on that port.

## What was proved on Windows

The CI job `vm-hyperv` of the console's workflow (`DbDataHost/tests/check-vm.ps1`) runs on GitHub's `windows-2025` runner, which has the Hyper-V
role on with no install or restart. It runs check-vm.sh's checks through the keeper's Windows build, and also checks that:

- the VM is a Generation 2 VM with Secure Boot on and the template `MicrosoftUEFICertificateAuthority`, and the guest's firmware reports Secure
  Boot on;
- the VM has a virtual TPM, and the host inside starts with `master_key: tpm`, its master key sealed to that TPM;
- Hyper-V starts the VM again when Windows boots (`AutomaticStartAction` is `StartIfRunning`);
- the console answers at the guest's address on the keeper's switch.

On the runner (2 virtual CPUs and 6 GiB for the VM), in seconds:

| System | Fetch the images | Boot to the channel | Services joined after it | Sandboxed task | Upgrade to the channel | Rollback to the channel |
| --- | --- | --- | --- | --- | --- | --- |
| Fedora CoreOS 45.20261118.3.1 on Hyper-V | 66 | 82 | 4 | 8 | 171 | 163 |

The fetch is of the two pinned VHDX downloads (1.08 GB each) without the Actions cache. The job took about 10 minutes to the end of the check.

What each part needed on Hyper-V:

- **The image.** Fedora CoreOS's `hyperv` image is a VHDX in a zip, used as the parent of a differencing VHDX as it is downloaded; no
  conversion.
- **Ignition.** Ignition's Hyper-V platform reads the configuration from the VM's key-value pairs. A value holds at most 2048 bytes, so the
  keeper gzips the configuration into a small one that replaces itself and cuts it into parts of 900 characters (`ignition.config.<n>`). An
  upgraded system disk reads them again at its first boot.
- **The disks.** The seed is a fixed VHD (the tar archive and the format's footer of 512 bytes); the guest names the data and seed disks by their
  SCSI location with a udev rule; the data disk is formatted by a unit of the keeper's, since its name only exists after that rule.
- **The channel.** `AF_HYPERV` to the VM's id and the service id of port 7870, registered under `GuestCommunicationServices`; .NET's
  `ConnectAsync` cannot connect it (it binds first, which a Hyper-V socket refuses), so the keeper connects with the blocking call on a pool
  thread. In the guest, `hv_sock` is loaded at boot and the VMware and virtio vsock transports are blocked, since the first transport loaded
  takes the guest-to-host side.
- **Networking.** An internal switch `dbdatakit` with the machine at `10.78.70.1/24`, a Windows NAT behind it, a static address per VM from its
  folder in a NetworkManager connection, and a NAT mapping per published port. Windows NAT does not forward the loopback address, so the
  machine reaches the guest at its address.
- **Start at boot.** Hyper-V's own automatic start and stop; no Windows service of the keeper runs at boot.
- **The master key.** The host's `master_key: tpm` on the VM's virtual TPM, whose state Hyper-V protects with the machine's local guardian
  (the owner's answer to CTRHOST-P56). The host's systemd unit had hidden `/dev/tpmrm0` from the host with `PrivateDevices=yes`; the unit
  now binds it in, on every Linux machine.

Not checked yet, since a GitHub runner cannot do them; they need a Windows machine of the lab:

- that the VM comes back after a real restart of Windows, with nobody signed in (the runner is not restarted);
- whether the client's address arrives at the console and the Gateway through a NAT mapping from another machine (the runner has no second
  machine on its network).
