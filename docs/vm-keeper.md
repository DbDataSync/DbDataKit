# The VM keeper

The VM keeper runs the suite's Linux host service in a virtual machine of its own. The VM boots a container operating system that its vendor
publishes and patches, and the Linux host service (`dbdatakit`, [host-service.md](host-service.md)) runs inside it as it runs on any Linux machine.
The keeper makes the VM's disks, starts and stops it, upgrades its operating system and rolls it back, and passes the host's commands into it.

The keeper is `dbdatakit vm`, a command of the host's own program, and the library `DbDataKit.VmKeeper` (`Shared/src/DbDataKit.VmKeeper`). It runs
on Linux with KVM and QEMU. Hyper-V on Windows is planned: it uses the same disks, the same Ignition configuration and the same channel, with a
small class of its own for the virtualization ([The virtualization](#the-virtualization)).

A machine can run the suite this way when its administrator wants the services' containers kept apart from the machine's own system, or when the
machine's system cannot run the host service itself. On a Linux machine that runs Docker or Podman, the host service installed directly
([host-service.md](host-service.md#install-it-on-linux)) needs no VM.

## The operating system images

The keeper's system is Flatcar Container Linux, from the stable channel (`flatcar` in its commands, `flatcar_production_qemu_image.img`, about
590 MB). It is the system because:

- its image is a third of Fedora CoreOS's on disk (590 MB against 2 GB), which an installer that ships or downloads it feels;
- it needs two small changes to run the host (the seed script run through `bash`, since `/etc` is `noexec`, and image ids from Docker's own store),
  where Fedora CoreOS needs five, and its SELinux is not enforcing, so nothing has to be relabelled;
- Microsoft is its main maintainer, it publishes images for Hyper-V, and it has an LTS channel beside stable;
- its upgrade and rollback are faster: about 120 and 110 seconds on a GitHub runner with KVM, against about 155 and 145.

The keeper also boots Fedora CoreOS, from the stable stream (`fedora-coreos`, `fedora-coreos-<version>-qemu.x86_64.qcow2.xz`, about 890 MB to
download and 2 GB unpacked). It would offer SELinux enforcing in the guest, a second wall between the containers and the system, and a newer Docker
(29 against Flatcar's 28). Its code stays, covered by the keeper's unit tests; CI boots only Flatcar.

Each image is pinned by its version and by the SHA-256 of the file in `Shared/src/DbDataKit.VmKeeper/os-images.json`, which is built into the
program. For a compressed download the file also pins the SHA-256 of the download. `dbdatakit vm create` and `dbdatakit vm upgrade` take the image
as a file and refuse one whose hash differs from the pin, or a version that is not pinned:

```
fedora-coreos 45.1 is not a pinned image for qemu; the pinned ones are 45.20261118.3.1, 45.20261201.3.2.
```

`DbDataHost/tests/fetch_os_image.py` downloads a pinned image, checks it, unpacks it and prints the file's path:

```
$ python3 -I DbDataHost/tests/fetch_os_image.py flatcar 4757.2.5 ~/os-images
/home/ana/os-images/flatcar-4757.2.5-qemu.img
```

The keeper copies the image into the VM's `images/` folder, read only, and never writes to it. Each system disk is a qcow2 overlay on it, so the
image stays as the vendor published it.

## The disks

A VM has three disks, each named in the guest by its serial number under `/dev/disk/by-id/virtio-<serial>`:

- The system disk (`dbdatakit-system`): `system-<version>.qcow2`, an overlay on the vendor's image. Everything the system writes outside the data
  disk goes here and is dropped at the next upgrade.
- The data disk (`dbdatakit-data`): `data.qcow2`, 40 GiB unless `--data-gib` says otherwise. It holds an ext4 file system labelled
  `dbdatakit-data`, made at the first boot and kept through every upgrade and rollback. The guest mounts it at `/var/lib/dbdatakit`.
- The seed disk (`dbdatakit-seed`): `seed.img`, read only, with the host's release and the images to load ([The seed disk](#the-seed-disk)).

Four folders of the data disk are mounted where the host and Docker keep their files, so the whole state of the services is on the data disk:

| Folder of the data disk | Mounted at | What it holds |
| --- | --- | --- |
| `docker` | `/var/lib/docker` | the containers and the volumes, the state container's database among them, and the images when Docker keeps them itself |
| `containerd` | `/var/lib/containerd` | the images when Docker keeps them in containerd's store, as Docker 29 on Fedora CoreOS does |
| `etc` | `/etc/dbdatakit` | `host.yaml`, the host folder of each service and the host's master key |
| `opt` | `/opt/dbdatakit` | the host's program and its release files (on Fedora CoreOS, where `/opt` is a link to `/var/opt`, the folder is mounted at `/var/opt/dbdatakit`) |

The VM's folder holds the disks, the record `vm.json`, the channel's key, the Ignition configuration and the serial console's output,
`console.log`. The keeper makes the folder readable by its owner only, and writes the key and the Ignition configuration with mode 0600.

## What Ignition sets up

The keeper writes an Ignition configuration (spec 3.3.0) and hands it to the guest through QEMU's firmware configuration, under the name each
system reads: `opt/org.flatcar-linux/config` for Flatcar, `opt/com.coreos/config` for Fedora CoreOS. Ignition runs at the first boot of each new
system disk, so after an upgrade it sets the new system up again in the same way.

The configuration:

- names the VM's host name;
- makes the data disk's file system if it has none. A unit of its own mounts it, makes its four folders and mounts them. Ignition itself never
  mounts the data disk, since Ignition gives every file under a path it mounts the label of that path, which on Fedora CoreOS would take away
  the SELinux labels of the program and of Docker's files at each upgrade;
- on Fedora CoreOS, which enforces SELinux, adds `dbdatakit-labels.service`, which gives the four folders the labels the system's policy
  gives their paths, once, before Docker and the seed start (the file `/var/lib/dbdatakit/selinux-labelled` records that it ran);
- writes the channel's key to `/etc/dbdatakit-vm/channel.key` (mode 0600) and the seed script to `/etc/dbdatakit-vm/seed`;
- adds `dbdatakit-seed.service`, which installs the release from the seed disk before the host starts;
- adds `dbdatakit.service`, the unit `install.sh --system` writes on any Linux machine, which runs `/opt/dbdatakit/dbdatakit serve` after the seed
  service once `/etc/dbdatakit/host.yaml` exists;
- adds `dbdatakit-channel.service`, the channel's listener ([The channel](#the-channel));
- masks the system's own updates (Flatcar's `update-engine` and `locksmithd`, Fedora CoreOS's `zincati`), since the keeper upgrades the system by
  giving it a new image.

`--ignition <file>` merges an administrator's own Ignition configuration into the keeper's, for example an SSH key for the vendor's user `core`:

```json
{"ignition":{"version":"3.3.0"},"passwd":{"users":[{"name":"core","sshAuthorizedKeys":["ssh-ed25519 AAAA... ana@example.com"]}]}}
```

A configuration of another Ignition version than 3.x is refused when the VM is made.

## The seed disk

The seed disk is a tar archive written straight to the disk, padded to whole MiB, which the guest reads with `tar -f /dev/disk/by-id/virtio-dbdatakit-seed`.
It holds, in this order:

- `version`: the host's release version;
- `program/`: the release zip's files, with `dbdatakit` executable;
- `program/release/`: the files `--release-file` names, such as `images.json`, `SHA256SUMS` and `release.sigstore.json`;
- `host.yaml`: the settings `--host-settings` names, when given;
- `images/`: the image archives `--load-images` names, each made with `docker save`.

At each boot `dbdatakit-seed.service` reads `version` first. When `/var/lib/dbdatakit/seed-version` holds the same version, the release is
installed already and the service stops there. Otherwise it puts the program into `/opt/dbdatakit` (and gives it the SELinux labels of that
folder when SELinux is on), loads each image archive with `docker load`,
writes `/etc/dbdatakit/host.yaml` from the seed (or with `dbdatakit settings init --images` from the release's `images.json` when the seed has
none and the file does not exist yet), and records the version. An upgrade of the system therefore installs nothing again: the program, the
images and the settings are on the data disk.

The images the services run are named in `host.yaml` by their digests or ids, as on any machine. A digest (`<image>@sha256:<digest>`) names the
same image everywhere. An id depends on where Docker keeps its images: Flatcar's Docker keeps them in its own store, which names an image by the
digest of its config, and Fedora CoreOS's Docker keeps them in containerd's store, which names it by the digest of its manifest or index. An id
copied from `docker image inspect --format '{{.Id}}' <image>` on the machine that saved the archive is the id in the VM only when both keep their
images the same way. For Flatcar, take the config's digest from the archive's `manifest.json` instead:

```
$ tar -xOf images.tar manifest.json | jq -r '.[] | select(.RepoTags | index("dbdatakit-console:dev")) | .Config'
blobs/sha256/13088ef3cb2f58cd627fa30200aa4925a5a4daaf1101180aec6f95927c939d20
```

The image's id in the VM is then `sha256:13088ef3...`. A `host.yaml` that names an id the VM does not hold stops that service, and the host's
journal says `The host does not pull sha256:...`.

## The channel

The host's commands reach the guest over vsock, a socket between the machine and its VM that needs no network. In the guest,
`dbdatakit-channel.service` runs `dbdatakit channel listen`, which listens on vsock port 7870 and serves each connection on its own. The host's
program listens itself because Fedora CoreOS's SELinux policy does not let systemd listen on a vsock socket. `dbdatakit vm run -- <words>`
connects to the VM, sends the words, and runs `dbdatakit <words>` in the guest as root, the way an administrator runs it with `sudo` on a Linux
machine:

```
$ dbdatakit vm run --folder ~/vm -- instance list
console  https://console:7800  dbdatakit-console 0.9.0  ready
gateway  https://gateway:7820  dbdatakit-gateway 0.9.0  ready
runner   https://runner:7840   dbdatakit-runner 0.9.0   ready
```

The command's standard output, standard error and exit code come back over the connection; what is piped into `dbdatakit vm run` reaches the
command's standard input. `--wait <seconds>` tries the connection again until the guest answers, so a script can start the VM and then wait for
its host: `dbdatakit vm run --folder ~/vm --wait 300 -- --help`.

Every request carries the channel's key: 32 random bytes the keeper makes with the VM, keeps in its folder (mode 0600, in a folder only its owner
reads) and gives the guest through Ignition (`/etc/dbdatakit-vm/channel.key`, mode 0600). On Linux any local user of the machine can open a vsock
connection to the VM, and the guest runs the host's commands as root, so without the key every user of the machine would be root in the VM and
could export the services' keys. With it, whoever can run the host's commands is whoever can read the VM's folder, who can read its disks anyway.
On Windows the same key protects the Hyper-V socket, whatever Hyper-V's own access rules allow. The guest refuses a request whose key differs and
runs nothing:

```
The host service in the VM refused the command: the request does not carry the channel's key.
```

The channel runs only the host's own program, and refuses `channel` as the command. The protocol has a version (1); a request of another version
is refused, naming both: `the request speaks version 2 of the channel; this host speaks version 1.`

## The virtualization

`IVirtualMachines` is the one interface the keeper uses for the virtualization: make a data disk, make a system disk as an overlay on an image,
start, stop, ask whether the VM runs, and open the channel. Each platform is one class:

- `QemuVirtualMachines` (Linux): QEMU with KVM, qcow2 disks, the user network with forwarded ports, and `vhost-vsock-pci` for the channel. The
  keeper's side of the channel is `VsockConnector`, a socket of the address family `AF_VSOCK` to the VM's context id.
- Hyper-V (Windows) is planned, with the same disks converted to VHDX, the channel on a Hyper-V socket to the service id of port 7870
  (`00001ebe-facb-11e6-bd58-64006a7986d3`), and the same guest side.

### KVM and QEMU on Linux

QEMU runs the VM as a q35 machine with the host's CPU. It runs in the background with its process id in `qemu.pid` and its monitor on the socket
`qmp.sock` in the VM's folder. `dbdatakit vm stop` asks the guest to shut down through the monitor and turns the VM off when it has not stopped
after two minutes. The serial console's output is appended to `console.log`, so the boots before an upgrade or a rollback stay readable after it.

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

## Its commands

| Command | What it does |
| --- | --- |
| `dbdatakit vm create --folder <dir> --os <os> --os-version <version> --image <file> --release <zip> ...` | makes the VM: checks and keeps the image, writes the key, the Ignition configuration and the seed disk, and makes the system and data disks. It does not start the VM |
| `dbdatakit vm start --folder <dir>` | starts the VM |
| `dbdatakit vm stop --folder <dir>` | shuts the VM down |
| `dbdatakit vm status --folder <dir>` | prints whether the VM runs, its system and version, the version it can roll back to, and the host's release |
| `dbdatakit vm upgrade --folder <dir> --os-version <version> --image <file>` | upgrades the system to a pinned release |
| `dbdatakit vm rollback --folder <dir>` | goes back to the system of before the last upgrade |
| `dbdatakit vm run --folder <dir> [--wait <seconds>] -- <words>` | runs `dbdatakit <words>` in the VM |

`--release` names the host's release zip, `dbdatakit-v<version>-linux-x64.zip`, which `DbDataHost/scripts/package.sh` makes. A zip of another name
is refused, since the seed records its version from the name.

An example, with the release and the images of a build:

```
dbdatakit vm create --folder ~/vm --os flatcar --os-version 4757.2.5 --image ~/os-images/flatcar-4757.2.5-qemu.img \
  --release dbdatakit-v0.9.0-linux-x64.zip --host-settings host.yaml --load-images images.tar --publish 7800
dbdatakit vm start --folder ~/vm
dbdatakit vm run --folder ~/vm --wait 300 -- status
```

### Upgrading and rolling back the system

`dbdatakit vm upgrade` checks the new image against its pin, shuts the VM down, makes a new system disk on the new image and starts the VM. The
first boot on the new disk runs Ignition again and mounts the same data disk, so the services start with the same images, settings, keys and
databases. The system disk of before is kept as the way back. An older one kept by an earlier upgrade is deleted.

`dbdatakit vm rollback` shuts the VM down, starts it on the kept system disk and deletes the newer one. The kept disk is as it was when the VM shut
down for the upgrade. The data disk is the same, so what the services wrote after the upgrade stays.

Upgrading the host's own release inside the VM is the host's command, as on any machine ([host-service.md](host-service.md#upgrade-to-a-release)):
`dbdatakit vm run --folder ~/vm -- upgrade --images images.json`, with the images reachable from the VM.

### What the keeper refuses

- `vm create` in a folder that holds a VM already, a name that is not 1 to 63 lower-case letters, digits and dashes, a system it does not know or
  an image that is not pinned or whose hash differs.
- `vm upgrade` to the release the VM runs already, or to an image of another system.
- `vm rollback` with no kept system disk.
- A folder whose `vm.json` is of another schema than `vm/1`, naming both.
