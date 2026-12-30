# The VM keeper

The VM keeper runs the suite's Linux host service in a virtual machine of its own. The VM boots a container operating system that its vendor
publishes and patches, and the Linux host service (`dbdatakit`, [host-service.md](host-service.md)) runs inside it as it runs on any Linux machine.
The keeper makes the VM's disks, starts and stops it, upgrades its operating system and rolls it back, and passes the host's commands into it.

The keeper is `dbdatakit vm`, a command of the host's own program, and the library `DbDataKit.VmKeeper` (`Shared/src/DbDataKit.VmKeeper`). It runs
on Linux with KVM and QEMU, and on Windows with Hyper-V. Both use the same Ignition configuration, the same seed disk and the same channel, with a
class of each platform's own for the virtualization ([The virtualization](#the-virtualization)).

A machine can run the suite this way when its administrator wants the services' containers kept apart from the machine's own system, or when the
machine's system cannot run the host service itself. On a Linux machine that runs Docker or Podman, the host service installed directly
([host-service.md](host-service.md#install-it-on-linux)) needs no VM.

On Windows, the host service runs the keeper's VM itself: the Windows service `DbDataKit` makes the VM at its install, starts it with Windows,
passes the host's commands into it and shuts it down when it stops ([host-service.md](host-service.md#on-windows-in-the-vm-keepers-vm)). Its VM
is in `C:\ProgramData\DbDataKit\vm`, where `dbdatakit vm ... --folder C:\ProgramData\DbDataKit\vm` reaches it too.

## The operating system images

The keeper's system is Fedora CoreOS, from the stable stream (`fedora-coreos` in its commands). The same system runs under QEMU and under Hyper-V,
so one system is tested and shipped. It is the system because:

- Microsoft's UEFI certificate authority signs its boot loader (Fedora's shim), so the VM boots with Secure Boot on under Hyper-V
  ([Secure Boot](#secure-boot));
- it enforces SELinux in the guest, a second wall between the containers and the system.

Flatcar Container Linux is not used. Its kernel is built without Hyper-V sockets (`CONFIG_HYPERV_VSOCKETS` is not set on its stable, beta or
alpha channel), which the keeper's channel needed under Hyper-V before it ran over TCP there ([The channel](#the-channel)).

Each image is pinned by its version, its platform and the SHA-256 of the file in `Shared/src/DbDataKit.VmKeeper/os-images.json`, which is built
into the program. For a compressed download the file also pins the SHA-256 of the download.

| Platform | The vendor's image | Size |
| --- | --- | --- |
| QEMU (`qemu`) | `fedora-coreos-<version>-qemu.x86_64.qcow2.xz` | about 890 MB to download, 2 GB unpacked |
| Hyper-V (`hyperv`) | `fedora-coreos-<version>-hyperv.x86_64.vhdx.zip` | about 1.1 GB to download, a VHDX of 2.2 GB unpacked |

`dbdatakit vm create` and `dbdatakit vm upgrade` take the image as a file and refuse one whose hash differs from the pin, or a version that is not
pinned:

```
fedora-coreos 45.1 is not a pinned image for qemu; the pinned ones are 45.20261118.3.1, 45.20261201.3.2.
```

`DbDataHost/tests/fetch_os_image.py` downloads a pinned image, checks it, unpacks it and prints the file's path. The platform is `qemu` unless
`hyperv` is given:

```
$ python3 -I DbDataHost/tests/fetch_os_image.py fedora-coreos 45.20261118.3.1 ~/os-images
/home/ana/os-images/fedora-coreos-45.20261118.3.1-qemu.img
> python -I DbDataHost\tests\fetch_os_image.py fedora-coreos 45.20261118.3.1 C:\os-images hyperv
C:\os-images\fedora-coreos-45.20261118.3.1-hyperv.vhdx
```

The keeper copies the image into the VM's `images/` folder, read only, and never writes to it. Each system disk is an overlay on it (a qcow2
overlay under QEMU, a differencing VHDX under Hyper-V), so the image stays as the vendor published it.

## The disks

A VM has three disks. The files are qcow2 under QEMU and VHDX under Hyper-V:

- The system disk: `system-<version>.qcow2` or `.vhdx`, an overlay on the vendor's image. Everything the system writes outside the data disk goes
  here and is dropped at the next upgrade.
- The data disk: `data.qcow2` or `data.vhdx`, 40 GiB unless `--data-gib` says otherwise. It holds an ext4 file system labelled `dbdatakit-data`,
  made at the first boot and kept through every upgrade and rollback. The guest mounts it at `/var/lib/dbdatakit`.
- The seed disk: `seed.img` under QEMU, `seed.vhd` under Hyper-V, read only, with the host's release and the images to load
  ([The seed disk](#the-seed-disk)).

The guest finds its data and seed disks by a name each platform gives them:

- Under QEMU, by their serial numbers: `/dev/disk/by-id/virtio-dbdatakit-data` and `/dev/disk/by-id/virtio-dbdatakit-seed`.
- Under Hyper-V, whose disks carry no serial the keeper sets, by their SCSI locations: the keeper attaches the system disk at location 0, the data
  disk at 1 and the seed disk at 2, and a udev rule of the Ignition configuration names them `/dev/disk/dbdatakit/data` and
  `/dev/disk/dbdatakit/seed`.

Three folders of the data disk are mounted where the host and Docker keep their files, so the whole state of the services is on the data disk:

| Folder of the data disk | Mounted at | What it holds |
| --- | --- | --- |
| `docker` | `/var/lib/docker` | the containers and the volumes, the state container's database among them, and the images when Docker keeps them itself |
| `containerd` | `/var/lib/containerd` | the images when Docker keeps them in containerd's store, as Docker 29 on Fedora CoreOS does |
| `etc` | `/etc/dbdatakit` | `host.yaml`, the host folder of each service, the host's master key, the releases' files in `releases/`, the seed's record in `seed/` and the machine's `dbdatakit` command |

The data disk also holds gVisor's files in `/var/lib/dbdatakit/gvisor`, which Docker runs the sandboxed runs with ([gVisor](#gvisor)).

The VM's folder holds the disks, the record `vm.json`, the channel's key and the Ignition configuration; under QEMU also the serial console's
output, `console.log`, and under Hyper-V the VM's own configuration files. The keeper makes the folder readable by its owner only (on Windows by
the Administrators and SYSTEM), and writes the key and the Ignition configuration with mode 0600.

## What Ignition sets up

The keeper writes an Ignition configuration (spec 3.3.0) and hands it to the guest:

- Under QEMU, through the firmware configuration, under the name Fedora CoreOS's Ignition reads: `opt/com.coreos/config`.
- Under Hyper-V, in the VM's key-value pairs, where Ignition's Hyper-V platform reads it: the configuration, gzipped and wrapped in a small one
  that replaces itself with it, cut into parts of 900 characters named `ignition.config.0`, `ignition.config.1` and so on.

Ignition runs at the first boot of each new system disk, so after an upgrade it sets the new system up again in the same way.

The configuration:

- names the VM's host name;
- under Hyper-V, writes the udev rule that names the disks and a NetworkManager connection with the network's settings (the VM's address, the
  gateway and the machine's DNS servers);
- makes the data disk's file system if it has none: under QEMU Ignition makes it, and under Hyper-V `dbdatakit-format.service` does, before the
  disk is mounted, since the disk's name comes from a udev rule Ignition writes into the new system. A unit of its own mounts it, makes its three
  folders and mounts them. Ignition itself never
  mounts the data disk, since Ignition gives every file under a path it mounts the label of that path, which would take away the SELinux
  labels of Docker's files at each upgrade;
- adds `dbdatakit-labels.service`, which gives the three folders the labels the system's policy
  gives their paths, once, before Docker and the seed start (the file `/var/lib/dbdatakit/selinux-labelled` records that it ran);
- writes the channel's key to `/etc/dbdatakit-vm/channel.key` (mode 0600), the seed script to `/etc/dbdatakit-vm/seed` and the script that
  registers gVisor to `/etc/dbdatakit-vm/gvisor`;
- enables `docker.service`, so Docker starts at each boot and starts the host's container by its restart policy;
- adds `dbdatakit-gvisor.service`, which registers gVisor's `runsc` with Docker at each boot, before Docker starts, when the data disk has
  gVisor's files ([gVisor](#gvisor));
- adds `dbdatakit-seed.service`, which puts the machine's `dbdatakit` command back and applies the seed disk ([The seed disk](#the-seed-disk)).

No unit of the host is written: the host runs in its container of the host image, which the seed installs, and serves the keeper's channel itself
([The channel](#the-channel)).
- masks the system's own updates (`zincati`), since the keeper upgrades the system by
  giving it a new image.

`--ignition <file>` merges an administrator's own Ignition configuration into the keeper's, for example an SSH key for the vendor's user `core`:

```json
{"ignition":{"version":"3.3.0"},"passwd":{"users":[{"name":"core","sshAuthorizedKeys":["ssh-ed25519 AAAA... ana@example.com"]}]}}
```

A configuration of another Ignition version than 3.x is refused when the VM is made.

## The seed disk

The seed disk is a tar archive written straight to the disk, padded to whole MiB, which the guest reads with `tar -f` on the seed disk's name
([The disks](#the-disks)). Under Hyper-V the keeper turns the archive into a fixed VHD by adding the format's footer of 512 bytes after it, so the
guest reads the same bytes.
It holds, in this order:

- `version`: the host's release version;
- `id`: a random id the keeper gives each seed disk it writes, so the guest applies a seed once;
- `action`: `install`;
- `host-image`: the host image the release's `images.json` names;
- `release/`: the files `--release-file` names: `images.json`, `SHA256SUMS` and `release.sigstore.json`;
- `host.yaml`: the settings `--host-settings` names, when given;
- `join-pending`: an empty entry, when the machine is to join a console on another machine ([below](#a-machine-that-joins-a-console));
- `trusted-commits`: the commits `--trust-release-commit` names, one a line, when given;
- `gvisor/`: gVisor's own archive of the pinned release, `gvisor.tar.bz2`, with `SHA512SUMS` and `runtime-args`, when the keeper is given the
  archive ([gVisor](#gvisor));
- `images/`: the image archives `--load-images` names, each made with `docker save`. They hold the host image and the services' images.

The seed carries images, settings and gVisor, and no program of the suite: the release's zip names its version, and the VM runs the host from its
image.

At each boot `dbdatakit-seed.service` first puts the machine's command `/usr/local/bin/dbdatakit` back from the data disk, since an upgrade of the
system boots a fresh system disk. Then it reads `version`, `id`, `action` and `host-image`. When `/etc/dbdatakit/seed/applied` holds the seed's
id, the seed was applied at an earlier boot and the service stops there. Otherwise it applies the seed:

- On a new VM: it loads each image archive with `docker load`, puts gVisor's files on the data disk and registers `runsc` with Docker
  ([gVisor](#gvisor)), puts the release's files in `/etc/dbdatakit/releases/<version>/`, writes
  `/etc/dbdatakit/host.yaml` from the seed (or with `dbdatakit settings init --images` from the release's `images.json` when the seed has none,
  in a one-off container of the host image), adds the keeper's channel to the settings, adds the seed's `trusted-commits` to
  `trusted_release_commits` of that file (`dbdatakit settings trust`), writes the machine's `dbdatakit` command
  (`dbdatakit container wrapper`), marks the host as having a join to make when the seed has `join-pending`, and creates the host's container (`dbdatakit container install --wait 0`). Docker starts that container at
  each boot from then on.
- The release installed already: nothing changes.
- Another release over an installed one: it loads the image archives first, puts gVisor's files from the seed in place of those of before and
  registers them (a seed without gVisor leaves the VM's gVisor as it is), puts the release's files in place and adds the seed's `trusted-commits` to the settings, then leaves the release for the host, which applies it at its start ([Upgrading the host's release](#upgrading-the-hosts-release)).

The service writes what it did into `/etc/dbdatakit/seed/`: `outcome` (such as `installed 0.9.0`, `pending 0.9.1` or `upgraded 0.9.1`), `log`
(its own output, and the host's when it applies a release) and `applied`. `dbdatakit seed show` in the VM prints them. An upgrade of the system
installs nothing again, since the images, the settings, the host's container and the seed's record are on the data disk.

The images the services run are named in `host.yaml` by their digests or ids, as on any machine. A digest (`<image>@sha256:<digest>`) names the
same image everywhere. An id depends on where Docker keeps its images: Fedora CoreOS's Docker keeps them in containerd's store, which names an
image by the digest of its manifest or index. An id copied from `docker image inspect --format '{{.Id}}' <image>` on a machine whose Docker uses
its own store is the digest of the image's config, which the VM does not know. Take the digest the archive's `index.json` names for the image's
tag instead:

```
$ tar -xOf images.tar index.json | jq -r '.manifests[] | select(.annotations."io.containerd.image.name" == "docker.io/library/dbdatakit-console:dev") | .digest'
sha256:5b0e1c7d9a3f...
```

That digest is the image's id in the VM. A `host.yaml` that names an id the VM does not hold stops that service, and the host's
journal says `The host does not pull sha256:...`.

### gVisor

The keeper's VM runs the host's sandboxed runs on gVisor ([host-service.md](host-service.md#gvisor)), which puts gVisor's own kernel between a run
and the VM's kernel. The keeper installs gVisor in the VM from gVisor's own archive of the release `gvisor.pin` pins
([sandbox.md](sandbox.md#gvisor)). The suite's release does not carry gVisor: the host's zips and the release's files hold none of it.

The keeper is given the archive:

- On Windows, installed with Scoop: the Scoop package lists gVisor's own address with the pinned sha512, beside the suite's two zips, so Scoop
  downloads `gvisor.tar.bz2` from gVisor and checks it before it puts it beside the program. `dbdatakit service install` and `dbdatakit upgrade
  --release` take it from there when they are given no `--gvisor`.
- With `--gvisor <archive>` on `dbdatakit vm create`, `dbdatakit service install` and `dbdatakit upgrade --release`.
- Not at all: a new VM runs its runs on `runc`, and the host warns at its start, saying to give the keeper the archive with `--gvisor` on the next
  `upgrade --release`. An upgrade without an archive keeps the VM's gVisor as it is.

The keeper is built with `gvisor.pin`, the same pin `install-gvisor.sh` reads on Linux. It checks the archive's sha512 against the pin before it
changes anything, and refuses another archive:

```
PS> dbdatakit service install --gvisor .\gvisor.tar.bz2
C:\Users\ana\gvisor.tar.bz2 has the sha512 3f1c..., not the c87d... of gVisor 20261116 that gvisor.pin pins
(https://storage.googleapis.com/gvisor/releases/release/20261116/x86_64/gvisor.tar.bz2); nothing was changed.
```

It puts the archive on the seed disk in `gvisor/`, with two files it writes from the pin:

- `SHA512SUMS`: the files of the archive the VM keeps, each with its sha512: `runsc`, and `gvisor-bin/` with the helpers `runsc` starts beside
  it, such as `gvisor_sentry`. `runsc` alone cannot start a container;
- `runtime-args`: the options `runsc` is registered with, `--platform=ptrace --network=none --host-uds=open`, the same as `install-gvisor.sh`
  uses on Linux.

In the VM, the seed unpacks those files from the archive with the system's `tar` and `bzip2`, which every pinned release of Fedora CoreOS has.
It checks them against `SHA512SUMS`, puts them with the list and the options in `/var/lib/dbdatakit/gvisor`, and runs `/etc/dbdatakit-vm/gvisor`.
That script registers `runsc` in Docker's `/etc/docker/daemon.json` as the runtime `runsc`. Since Fedora CoreOS runs cgroup v2, where Docker
drives cgroups through systemd, the script adds `--systemd-cgroup`. Where SELinux is on, it gives the files the type of the system's own container
runtime, `container_runtime_exec_t`. The seed then has Docker read its settings again, which stops no container, and makes the host's container
once Docker lists `runsc`, so the host finds `runsc` at its first start. Files that do not match their list stop the seed, and the host stays as
it was.

Docker's settings are on the system disk, which an upgrade of the system boots fresh. `dbdatakit-gvisor.service` runs the same script at each
boot, before Docker starts, so the host finds `runsc` after every boot. The VM enforces SELinux, and `runsc` refuses a container with an SELinux
label, so the host starts each run's container with `label=disable` ([sandbox.md](sandbox.md#selinux-and-gvisor)). A seed that brings another gVisor replaces the files on the data disk, and
the runs that start after the seed use it.

`dbdatakit status` in the VM says what the runs run on:

```
PS> dbdatakit status
...
runs       sandboxed runs on gVisor (the runtime runsc)
```

A VM whose Ignition configuration has no `dbdatakit-gvisor.service` was made by an earlier keeper, and its seed script ignores `gvisor/`: its runs
stay on `runc` after a release upgrade. Make the VM again to run them on gVisor.

#### When gVisor's address fails

Scoop stops the install when it cannot download the archive from gVisor's address or the archive does not match the pinned hash. If gVisor's
address fails for longer than an outage, these are the ways to go on, none of which is built yet:

- publish a second Scoop manifest of the host service without gVisor, which installs a VM whose runs run on `runc`;
- host our own copy of the pinned archive and point the manifest's address at it, with the same pinned hash;
- have the host service on Windows download the archive itself, from the pin's address, before it makes the VM.

## A machine that joins a console

`vm create ... -- join <the console's command, from join on>` makes a VM for a machine that joins a console on another machine, with nothing to
edit: the seed disk tells the new VM's host that it has a join to make ([host-service.md](host-service.md#installing-a-machine-that-joins-a-console)),
so it starts no service; the keeper then starts the VM, waits until the host in its container is ready, and runs the command in it through the
channel. The token is read before the VM is made (`--token -` reads standard input or asks without echo) and never goes onto the seed disk, which the
guest keeps. A refused join shuts the VM down with nothing started and prints the console's message; the host still has the join to make, so after
`vm start`, `vm run --wait 300 -- join ...` with a new command completes it.

## The channel

The host's commands reach the guest over a connection only the keeper's machine opens:

- Under QEMU, the connection is vsock, a socket between the machine and its VM that needs no network.
- Under Hyper-V, the connection is TCP to the VM's address on the keeper's network (`10.78.70.<n>`, [The network](#the-network)), from the
  machine's address on it, `10.78.70.1`. Hyper-V sockets, Hyper-V's vsock, are not used: Hyper-V nested in another VM did not turn the VM off
  after its guest shut down once Hyper-V sockets had been opened to it, and more often the more were opened
  ([What a Windows VM needs from its machine](#what-a-windows-vm-needs-from-its-machine)).

In the guest, the host in its container listens on port 7870 (vsock under QEMU, or TCP from `10.78.70.1` under Hyper-V, as the `channel` section
the seed writes into `host.yaml` says) and serves each connection on its own
([host-service.md](host-service.md#the-keepers-channel-in-the-hosts-container)). It stops within a quarter of a second when its container stops,
so a shutdown of the guest does not wait for it. Over TCP it closes every connection that does not come from `10.78.70.1`, so the containers in the VM and the other VMs on the keeper's
network cannot reach it:

```
The keeper's channel closed a connection from 172.17.0.4: it takes connections from 10.78.70.1 alone.
```

`dbdatakit vm run -- <words>` connects to the VM, sends the words, and runs `dbdatakit <words>` in the host's container as root, the way an
administrator runs the machine's command with `sudo` on a Linux machine:

```
$ dbdatakit vm run --folder ~/vm -- instance list
console  https://console:7800  dbdatakit-console 0.9.0  ready
gateway  https://gateway:7820  dbdatakit-gateway 0.9.0  ready
runner   https://runner:7840   dbdatakit-runner 0.9.0   ready
```

The command's standard output, standard error and exit code come back over the connection; what is piped into `dbdatakit vm run` reaches the
command's standard input. `--wait <seconds>` tries the connection again until the guest answers, so a script can start the VM and then wait for
its host: `dbdatakit vm run --folder ~/vm --wait 300 -- --help`. When the connection fails while the command runs, for example because the
VM stopped, `dbdatakit vm run` exits with 1 and prints `The channel closed during the command, so its end and exit code are not known`, with
the connection's error. The output that came before stays printed, and the command in the guest may have finished or not, so check its effect
before running it again.

Every request carries the channel's key: 32 random bytes the keeper makes with the VM, keeps in its folder (mode 0600, in a folder only its owner
reads) and gives the guest through Ignition (`/etc/dbdatakit-vm/channel.key`, mode 0600). On Linux any local user of the machine can open a vsock
connection to the VM, and on Windows any local user can open a TCP connection to the VM's address. The guest runs the host's commands as root,
so without the key every user of the machine would be root in the VM and could export the services' keys. With it, whoever can run the host's
commands is whoever can read the VM's folder, who can read its disks anyway. The guest refuses a request whose key differs and
runs nothing:

```
The host service in the VM refused the command: the request does not carry the channel's key.
```

The channel runs only the host's own program. The protocol has a version (1); a request of another version
is refused, naming both: `the request speaks version 2 of the channel; this host speaks version 1.`

## The virtualization

`IVirtualMachines` is the one interface the keeper uses for the virtualization: make a data disk, make a system disk as an overlay on an image,
make the seed disk, say how the guest finds its disks and network, start, stop, ask whether the VM runs, and open the channel. Each platform is one
class:

- `QemuVirtualMachines` (Linux): QEMU with KVM, qcow2 disks, the user network with forwarded ports, and `vhost-vsock-pci` for the channel. The
  keeper's side of the channel is `VsockConnector`, a socket of the address family `AF_VSOCK` to the VM's context id.
- `HyperVVirtualMachines` (Windows): Hyper-V through its WMI API (`root\virtualization\v2`), VHDX disks, and an internal switch behind
  Windows NAT, which also carries the channel. The keeper's side of the channel is `TcpGuestConnector`, a TCP connection to the VM's address and
  port 7870. The guest's side is the host in its container, with `channel: { listen: tcp, from: 10.78.70.1 }` in its settings
  (`TcpChannelListener`).

### KVM and QEMU on Linux

QEMU runs the VM as a q35 machine with the host's CPU. It runs in the background with its process id in `qemu.pid` and its monitor on the socket
`qmp.sock` in the VM's folder. `dbdatakit vm stop` asks the guest to shut down through the monitor's ACPI power button
([Stopping the VM](#stopping-the-vm)). The serial console's output is appended to `console.log`, so the boots before an upgrade or a rollback stay readable after it.

The user running the keeper needs to open `/dev/kvm` and `/dev/vhost-vsock` and to have QEMU's programs (`qemu-system-x86_64` and `qemu-img`)
on the PATH. `dbdatakit vm start` says which device it cannot open:

```
/dev/vhost-vsock cannot be opened by this account: the keeper's VMs need KVM (/dev/vhost-vsock readable and writable; load the module vhost_vsock
for /dev/vhost-vsock).
```

`--accel tcg` runs the VM without KVM, emulated. It is many times slower and is meant for trying the keeper on a machine without KVM.

`--publish [<address>:]<port>[:<guest port>]` forwards a port of the machine to the guest, on `127.0.0.1` unless an address is given. The
console's port is forwarded with `--publish 7800`, the Gateway's with `--publish 7820 --publish 7821`.

Each VM's vsock context id is derived from its folder, so two VMs of one machine in two folders get two ids.

### Hyper-V on Windows

The keeper runs as an administrator of a Windows machine with the Hyper-V role (Windows Server 2019 or later, or Windows 10 and 11 Pro and
Enterprise). It makes a generation 2 VM named `dbdatakit-<name>-<id>`, the id derived from the VM's folder, with:

- Secure Boot off ([Secure Boot](#secure-boot));
- a virtual TPM ([The master key](#the-master-key-on-hyper-v));
- its memory fixed at `--memory-mib`, and `--cpus` processors;
- one SCSI controller with the three disks, and the firmware set to boot the system disk first;
- one network adapter on the keeper's switch, with a MAC address derived from the folder;
- the serial console on the named pipe `\\.\pipe\dbdatakit-<name>-<id>-console`, which `dbdatakit vm status` prints. The guest writes its
  journal there, so a client of the pipe (PuTTY, or `Get-Content` on a copy) sees the guest boot and shut down.

The keeper defines the VM at its first start and keeps the definition. At each start it sets what may have changed: the memory, the processors,
the console, the disks (the system disk changes at each upgrade and rollback) and the Ignition configuration's key-value pairs.
It takes the seed disk out and attaches it again at each start. An upgrade of the host's release writes a new `seed.vhd` at the same path, and
Hyper-V gives the VM's own account access to a disk's file only when it attaches the disk, so a VM started on a file it was never given fails
with `Account does not have permission to open attachment ... seed.vhd`.
A change Hyper-V has not finished after 3 minutes stops the command with a message that names the change and Hyper-V's job.
`dbdatakit vm stop` asks the guest to shut down through Hyper-V's shutdown service ([Stopping the VM](#stopping-the-vm)). When Hyper-V refuses
to turn the VM off because it is still between running and off (`RequestStateChange returned 32775`), the command stops with that message and the
VM is left as Hyper-V has it; run the command again once `Get-VM` shows the VM `Off`. Hyper-V nested in another VM did this after the guest had
shut down when Hyper-V sockets had been opened to the VM, which the keeper no longer does
([What a Windows VM needs from its machine](#what-a-windows-vm-needs-from-its-machine)).

Hyper-V starts the VM again when Windows boots if it ran when Windows shut down, before anyone signs in, and shuts it down with Windows. No program
of the keeper needs to run for that.

#### Secure Boot

The VM boots with Secure Boot on. Hyper-V's firmware then runs only a boot loader signed by a certificate its Secure Boot template trusts. The
keeper defines the VM with the template "Microsoft UEFI Certificate Authority", which trusts the certificate authority that signs Linux boot
loaders. Fedora CoreOS boots through Fedora's shim, which that authority signs, and the shim checks the kernel against Fedora's own key.
Hyper-V's default template trusts only Windows' boot loaders, and with it nothing would boot.

Secure Boot stops a changed boot loader or kernel on the system disk from booting, by an administrator of the Windows machine or by root in the
VM. The host's master key sealed to the virtual TPM (`master_key: tpm` seals to PCR 7, which holds the Secure Boot state and the keys it trusts)
opens only when the VM boots with the same Secure Boot state.

`Get-VMFirmware` shows it on the Windows machine:

```
> Get-VMFirmware -VMName dbdatakit-suite-0a1b2c3d | Format-List SecureBoot, SecureBootTemplate
SecureBoot         : On
SecureBootTemplate : MicrosoftUEFICertificateAuthority
```

#### The network

The keeper makes an internal switch named `dbdatakit` once per machine, gives the machine the address `10.78.70.1/24` on it and puts a Windows NAT
of the same name behind it, so the VMs reach the outside through the machine. Each VM gets the address `10.78.70.<n>`, derived from its folder,
and the machine's own DNS servers. Two VMs whose folders give the same address are refused at the start of the second one, naming the first.
Windows keeps one NAT per machine, so a machine that has a NAT of another name already (one that Docker Desktop or another tool made) stops the
start, naming that NAT.

From the machine itself, the guest is reached at its address. `dbdatakit vm status` prints it:

```
> dbdatakit vm status --folder C:\vm
vm         dbdatakit, running
address    10.78.70.214, on the keeper's network of this machine
console    \\.\pipe\dbdatakit-dbdatakit-5e1c08a2-console
system     fedora-coreos 45.20261118.3.1
release    0.9.0 of the host service, from the seed disk
```

The console then answers at `https://10.78.70.214:7800`. `--publish <address>:<port>[:<guest port>]` makes a NAT mapping from an address of the
machine to the guest, for other machines to reach the guest's port. Windows NAT does not forward the loopback address, so a port published on
`127.0.0.1` (what `--publish 7800` means) is refused, naming the VM's address to use instead.

#### The master key on Hyper-V

The VM has a virtual TPM. Hyper-V encrypts the TPM's state with a key protector of the machine's local guardian (`UntrustedGuardian`, made with
Windows' Host Guardian client when the machine has none, the guardian Hyper-V Manager makes for a virtual TPM too). The guardian's keys are in the
machine's certificate store, protected by DPAPI for the machine.

With `master_key: tpm` in its settings ([host-service.md](host-service.md#the-master-key-sealed-to-the-tpm)), the Linux host seals its master
key to that TPM, as on any Linux machine with a TPM. A copy of the VM's folder then opens the services' keys on no other machine: the sealed key on
the data disk needs the TPM's state, and the TPM's state needs the guardian's keys of the machine that made the VM. Without the line, the host keeps
the key in a file only root reads on the data disk, readable by whoever can read the disk. Write `master_key: tpm` into the settings the seed
carries (`--host-settings`) for a VM on Hyper-V.

Moving such a VM to another machine needs the master key exported first with `dbdatakit key export`, because the TPM's key protector belongs to
the machine that made the VM: the copied VM boots on the new machine, but its TPM does not open there, and neither do the services' key rings.
Export the key inside the VM before the move (`dbdatakit vm run --folder <dir> -- key export <file>`), keep the file and its passphrase apart, and
import it in the VM on the new machine before its services start ([backup-and-recovery.md](backup-and-recovery.md#the-keys),
[host-service.md](host-service.md#moving-the-master-key-to-another-machine)).

## Its commands

| Command | What it does |
| --- | --- |
| `dbdatakit vm create --folder <dir> --os <os> --os-version <version> --image <file> --release <zip> ...` | makes the VM: checks and keeps the image, writes the key, the Ignition configuration and the seed disk, and makes the system and data disks. It does not start the VM, unless `-- join ...` follows ([above](#a-machine-that-joins-a-console)) |
| `dbdatakit vm start --folder <dir>` | starts the VM |
| `dbdatakit vm stop --folder <dir>` | shuts the VM down |
| `dbdatakit vm status --folder <dir>` | prints whether the VM runs, its address under Hyper-V, where its serial console is, its system and version, the version it can roll back to, and the host's release |
| `dbdatakit vm upgrade --folder <dir> --os-version <version> --image <file>` | upgrades the system to a pinned release |
| `dbdatakit vm rollback --folder <dir>` | goes back to the system of before the last upgrade |
| `dbdatakit vm run --folder <dir> [--wait <seconds>] -- <words>` | runs `dbdatakit <words>` in the VM |

`--release` names the host's release zip, `dbdatakit-v<version>-linux-x64.zip`, which `DbDataHost/scripts/package.sh` makes. A zip of another name
is refused, since the seed records its version from the name. The zip itself does not go into the VM. `--release-file images.json` is required: it
names the host image the VM runs the host from, and `--load-images` carries that image unless the VM can pull it.

An example, with the release and the images of a build:

```
dbdatakit vm create --folder ~/vm --os fedora-coreos --os-version 45.20261118.3.1 --image ~/os-images/fedora-coreos-45.20261118.3.1-qemu.img \
  --release dbdatakit-v0.9.0-linux-x64.zip --release-file images.json --release-file SHA256SUMS --release-file release.sigstore.json --host-settings host.yaml \
  --load-images images.tar --publish 7800
dbdatakit vm start --folder ~/vm
dbdatakit vm run --folder ~/vm --wait 300 -- status
```

### Stopping the VM

`dbdatakit vm stop` asks the guest to shut down and waits two minutes for the VM to be off. What happens then depends on the guest:

- The VM is off: the guest shut down, unmounting its file systems first.

  ```
  The VM dbdatakit is shut down.
  ```

- The guest shut down, and the VM is still not off: the keeper turns it off. QEMU says the guest powered off, or Hyper-V has lost the guest's
  heartbeat, which stops late in the guest's shutdown. The guest's file systems are unmounted by then, so the disks are as a clean shutdown leaves
  them.

  ```
  The VM dbdatakit shut down, and was turned off since it was not off 2 minutes later.
  ```

- The guest still runs: the keeper leaves the VM running and the command fails. Turning the VM off would be a power cut: what the guest had not
  written to its disks is lost. The data disk's file system recovers from its journal at the next boot, and a database in a container may lose its
  last writes. Read the guest's console for what holds its shutdown, then stop it again. `--force` turns it off anyway:

  ```
  > dbdatakit vm stop --folder C:\vm
  The guest of the VM dbdatakit did not shut down within 120 s and still runs, so the keeper did not turn it off. Look at its console for what holds
  the shutdown, and stop it again; `dbdatakit vm stop --force` turns it off as pulling its power would, which loses what the guest had not written
  to its disks.
  > dbdatakit vm stop --folder C:\vm --force
  The VM dbdatakit did not shut down within 2 minutes and was turned off, as --force asks.
  ```

`vm upgrade` and `vm rollback` stop the VM the same way and never force it: a guest that still runs stops the command before the system disk is
changed. The Windows service `DbDataKit` never forces it either. When the guest still runs as the service stops, the service leaves the VM running
and logs why, and Hyper-V shuts the VM down with Windows.

### Upgrading and rolling back the system

`dbdatakit vm upgrade` checks the new image against its pin, shuts the VM down, makes a new system disk on the new image and starts the VM. The
first boot on the new disk runs Ignition again and mounts the same data disk, so the services start with the same images, settings, keys and
databases. The system disk of before is kept as the way back. An older one kept by an earlier upgrade is deleted.

`dbdatakit vm rollback` shuts the VM down, starts it on the kept system disk and deletes the newer one. The kept disk is as it was when the VM shut
down for the upgrade. The data disk is the same, so what the services wrote after the upgrade stays.

### Upgrading the host's release

On Windows, `dbdatakit upgrade --release` moves the host in the VM to a new release from its files on the machine, and `dbdatakit upgrade rollback`
moves it back ([host-service.md](host-service.md#upgrade-the-host-in-the-vm) has the commands). The VM needs no access to the releases address or
to a registry. Both move the host image and the services' images together, by a handover ([host-service.md](host-service.md#a-handover)).

The upgrade:

1. The keeper shuts the VM down, without forcing it, and writes a new seed disk with the release's files, its host image's name, the image
   archives and gVisor's archive when it is given one ([gVisor](#gvisor)).
2. The keeper starts the VM. Docker starts the host's container as it was; the seed service loads the images, puts the release's files in
   `/etc/dbdatakit/releases/<version>/`, and leaves the release for the host (`pending` in the seed's outcome).
3. Once the host is ready, it applies the release: `dbdatakit upgrade --images` with the release's `images.json`, which checks the release's
   attestation and keeps the way back, as on any machine ([host-service.md](host-service.md#upgrade-to-a-release)), as the work of a handover to
   the release's host image. The next host starts the services from their new images, and the outcome becomes `upgraded <version>`.
4. The keeper reads the seed's outcome through the channel (`dbdatakit seed show --json`), waiting until the host has applied the release, and
   records the release in `vm.json`.

When the image archives do not load, the seed service changes nothing and the host runs on the release it had. When the upgrade or the handover
fails, the host rolls back what the upgrade kept and runs on as it was. Either way the outcome is `failed`, and the command prints the seed's
output with the reason.

The rollback takes one boot at most: the keeper starts the VM when it does not run, and runs `dbdatakit upgrade rollback` through the channel. The
host stops the services, puts the state and the host folders of before back, and hands over to the host image of before, which starts the services
on their images of before. The outcome becomes `rolled-back <version>`. The host that ran the rollback stops once the host of before has taken
over, and the channel it served can close before the command's exit code reaches the keeper. The keeper then reads the seed's report: when it says
`rolled-back` with another release than before, the rollback counts as done; otherwise the command fails, printing what the report says.

A rollback of the services needs the state database's administrator for a state database on another server: `dbdatakit upgrade rollback --admin
<login>` asks for the password and passes it to the guest. An upgrade at the host's start cannot ask for it, so on such a VM the release's upgrade
fails and the host runs on as it was; upgrade it with `dbdatakit vm run --folder <dir> -- upgrade --images /etc/dbdatakit/releases/<version>/images.json
--admin <login>` instead.

On Linux, run the host's own command in the VM, as on any machine: `dbdatakit vm run --folder ~/vm -- upgrade --images <images.json>`, with the
images reachable from the VM. It moves the host and the services to the release's images by a handover.

### What the keeper refuses

- `vm create` in a folder that holds a VM already, a name that is not 1 to 63 lower-case letters, digits and dashes, a system it does not know or
  an image that is not pinned or whose hash differs.
- `vm create`, `service install` on Windows and `upgrade --release` on Windows with a release that does not check as `install.sh` checks one
  ([host-service.md](host-service.md#signed-releases)): `--release-file` gives the release's `images.json`, `SHA256SUMS` and
  `release.sigstore.json`, `images.json` names the host image (`images.host`), the
  attestation checks against the trust built into the program (with the commits `trusted_release_commits` of the host settings lists), it names
  the zip and every file given, and `SHA256SUMS` lists each with its hash. The keeper writes nothing before the release checks, for example:
  `...linux-x64.zip: the release's attestation release.sigstore.json is not among its files, so nothing shows that ... made the release`.
- `vm upgrade` to the release the VM runs already, or to an image of another system.
- `vm rollback` with no kept system disk.
- A folder whose `vm.json` is of another schema than `vm/1`, naming both.
- An upgrade of the host's release to the release the VM runs already.
- An upgrade or rollback of the host's release in a VM an earlier keeper made. Ignition writes the seed script at the first boot of a system disk
  only, so such a VM keeps a script that cannot upgrade the host. `vm.json` records the script's generation as `seed_script`. Make the VM again
  with this release: export the master key from the host in it (`dbdatakit key export <file>`), move the VM's folder aside, make the VM
  (`dbdatakit service install` on Windows, `dbdatakit vm create` on Linux) and import the key (`dbdatakit key import <file>`). The services'
  state stays in the old VM's data disk.

## What a Windows VM needs from its machine

The keeper's VM on Windows runs on Hyper-V. On a Windows machine that is itself a VM, as on VMware ESXi, Hyper-V runs nested, and the machine's
hypervisor must expose hardware virtualization to it (on ESXi, "Expose hardware assisted virtualization to the guest OS").

Hyper-V nested in a VM has one known failure: after the guest shuts down, Hyper-V leaves the VM between running and off for 3 to 10 minutes,
refuses to turn it off (`RequestStateChange returned 32775`), and `Get-VM` stops answering. On GitHub's `windows-2025` runners it happened once
Hyper-V sockets had been opened to the guest, and more often the more were opened. The keeper's channel runs over TCP under Hyper-V for that
reason ([The channel](#the-channel)), and its stops are clean there.

Stops on the runners, by how many channel connections the guest had since it booted:

| Channel | Connections in the boot | Stops | Clean | Hung |
| --- | --- | --- | --- | --- |
| Hyper-V socket | none (the services checked over SSH) | 32 | 32 | 0 |
| Hyper-V socket | 1 | 20 | 19 | 1 |
| Hyper-V socket | 5 | 11 | 3 | 8 |
| Hyper-V socket | 30 | 8 | 0 | 8 |
| Hyper-V socket | a `vm run` every 2 s until the services were ready | 13 | 3 | 10 |
| TCP | 30 | 32 | 32 | 0 |
| TCP | a `vm run` every 2 s until the services were ready | 32 | 32 | 0 |

Waiting until the guest held no Hyper-V socket open before the stop did not help (6 stops, 6 hung), nor did stopping the guest's listener first
(7 stops, 6 hung). Every setting below was tried with Hyper-V sockets in use, one at a time, and none of them stopped the hang:

| Setting changed from the keeper's | Stops | Clean | Hung |
| --- | --- | --- | --- |
| none | 13 | 3 | 10 |
| the virtual TPM off | 4 | 1 | 3 |
| Secure Boot off | 3 | 0 | 3 |
| automatic checkpoints on | 3 | 0 | 3 |
| the automatic stop action set to turn off | 3 | 0 | 3 |
| heartbeat service off | 3 | 0 | 3 |
| guest service interface off | 3 | 0 | 3 |
| time synchronization off | 4 | 1 | 3 |
| key-value pair exchange off (once running) | 4 | 1 | 2 |
| volume shadow copy service off | 5 | 3 | 2 |
| shutdown service off (the guest powers itself off) | 7 | 0 | 4 |
| the guest's kernel with `console=ttyS0` | 3 | 0 | 3 |
| the guest's kernel with `reboot=acpi` | 3 | 0 | 3 |
| the guest powers itself off, and Hyper-V is left to turn the VM off | 3 | 0 | 3 |

With the shutdown service off, 3 of the 7 stops ended with the keeper turning the VM off after its grace, and the turn-off worked. With
`console=ttyS0` the serial console stops in the middle of systemd's shutdown, before the kernel's last line, so it does not show whether the
kernel reached its power-off.

Every runner was image `win25-vs2026 20261213.340.1`, Windows Server 2025 Datacenter build 26100.34034, with virtualization-based security running,
memory integrity off and the root scheduler, on Azure sizes D4ads and D4ds v5 to v7. The processors were AMD EPYC 7763, 9V74 and 9V45 and Intel
Xeon Platinum 8573C and 8370C; both vendors hung over Hyper-V sockets, and the 64 TCP stops ran on 16 runners of both vendors. Turning virtualization-based security off and Windows Server 2022 with the Hyper-V role need a
restart, which the runners do not allow, so they were not tried. The runs: [1](https://github.com/DbDataSync/DbDataKit/actions/runs/50595412701),
[2](https://github.com/DbDataSync/DbDataKit/actions/runs/50598363553), [3](https://github.com/DbDataSync/DbDataKit/actions/runs/50604151107),
[4](https://github.com/DbDataSync/DbDataKit/actions/runs/50609318371), [5](https://github.com/DbDataSync/DbDataKit/actions/runs/50614384491),
[6](https://github.com/DbDataSync/DbDataKit/actions/runs/50617518868), [7](https://github.com/DbDataSync/DbDataKit/actions/runs/50619973035),
[8](https://github.com/DbDataSync/DbDataKit/actions/runs/50621023764), [9](https://github.com/DbDataSync/DbDataKit/actions/runs/50623233779),
and over TCP [10](https://github.com/DbDataSync/DbDataKit/actions/runs/50626794079) and
[11](https://github.com/DbDataSync/DbDataKit/actions/runs/50627288652).

### The test-domain lab

The lab (`testenv/windows-domain`) runs `check-vm.ps1` on a Windows VM that is itself under KVM. Environment: a KVM host with an AMD Ryzen 9 5900X
(nested virtualization on), `srv1` as Windows Server 2025 Standard, build 26100.32230, 6 vCPUs and 14 GiB, BIOS (no UEFI), no TPM, no Secure Boot,
libvirt's `host-passthrough` CPU and a short list of Hyper-V enlightenments, the Hyper-V role on. Windows reports virtualization-based security as
status 2 ("Running") with no security service configured or running, as on the runners (virtualization-based security running, memory integrity
off); it stays 2 with the registry keys for virtualization-based security, memory integrity and Credential Guard set to 0 and after a restart,
because the hypervisor itself is what the status reports. The keeper's VM had 2 vCPUs and 4096 MiB; `srv1` never had less than 6.4 GiB free while
it ran.

| Channel | Connections in the boot | Stops | Clean | Hung |
| --- | --- | --- | --- | --- |
| TCP, in the lab | the channel's own (a `vm run` every 2 s until the services were ready) | 42 | 42 | 0 |

That is 14 runs of `check-vm.ps1` in a row (a first run checked by hand, 3 more, then 10 of a longer loop, ended during its 11th run), each with
a stop at the upgrade, at the rollback and at its end, with no restart of `srv1` between them. A run took 805 to 917 s; the guest booted to its
channel in 167 to 180 s and the services joined 64 to 71 s later; the stop of a running VM took 26 to 34 s at the end of each run. The check
found no hang and no second cause with no Hyper-V socket in use. The first run on `srv1` failed before any stop, because the check granted its ssh
key to `Administrator` and the account is `LAB\Administrator`; it now grants the account with its domain.

`wslc` 3.0.5 on the same machine, in the same state: `wslc load` of a Python image took 7 to 8 s, and `wslc system session terminate` did not
return within 420 s in 5 of 5 attempts, with `srv1` restarted before each. The Hyper-V stop and the `wslc` terminate are therefore different:
the keeper's stop is clean here, and the `wslc` terminate hangs in the lab as it does on the runners.

What to ask for in a Windows VM that runs the keeper's VM, from these runs:

- Windows Server 2025 (build 26100). Server 2022 was not tried.
- Nested virtualization exposed to the Windows VM and the Hyper-V role installed: in libvirt `host-passthrough` with the host's `nested=1`; on
  ESXi, "Expose hardware assisted virtualization to the guest OS" (`vhv.enable`). The ESXi setting was not tried.
- Virtualization-based security as the runners have it: status 2 with no service running. Memory integrity and Credential Guard on were not tried.
- The keeper's channel over TCP, not Hyper-V sockets (the table above); the stop then ended cleanly here.

Not tried: the old Hyper-V socket channel in the lab (the probe's `no-channel` and `runs-30` variants), the integration services of the VM switched
off one at a time, libvirt's `<hyperv mode='passthrough'/>`, UEFI with a virtual TPM and virtualization-based security on, Windows Server 2022,
VMware Workstation, and VMware ESXi.

A VM left in that state is turned off only once its guest has shut down ([Stopping the VM](#stopping-the-vm)), so its disks are as a clean
shutdown leaves them. Turning off a guest that still runs would be a power cut, which `vm stop --force` does only when asked.
