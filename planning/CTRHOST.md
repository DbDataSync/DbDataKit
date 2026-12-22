# CTRHOST: the host service

## Goal

One small program, versioned apart from the images, runs outside the containers on Linux and on Windows. It starts, stops and upgrades the service
containers, gives each container its own key through an endpoint of its own, writes their lifecycle to the system log and finds every other command
through the console. On Windows it also serves the services' web endpoints through HTTP.sys, with Windows sign-in, the machine's certificates and the
real client address. An end user sees it as DbDataKit: the program is `dbdatakit`, the Windows service and the systemd unit are named DbDataKit, and so
is its event-log source. In the docs and planning it is "the host service". The overall design is the plan [CONTAINERS](plans/CONTAINERS.md) and its
[direction](plans/CONTAINERS/DIRECTION.md).

The primary target on Windows is a Windows VM. Linux with containers, and the keeper's Linux VM with containers, stay supported.

## What exists today

- The host service's program `dbdatakit` (`DbDataHost/`, library `Shared/src/DbDataKit.Host`) runs on Linux with Docker or rootful Podman: it reads
  `/etc/dbdatakit/host.yaml` (`host/1`), starts the service containers with fixed options behind one platform interface (`IServiceContainers`),
  checks each host folder, restarts a container that stops and adopts the running containers when it starts again, and joins the Gateway, the
  Runner and the Workspace to the console beside them (`docs/host-service.md`, "Joining the services"; the images job runs
  `DbDataHost/tests/check-images.sh`), or, once `dbdatakit join` has spent a token the console made for the machine, to a console on another
  machine, a service added later included (`docs/host-service.md`, "Joining a console on another machine"; the images job runs
  `DbDataHost/tests/check-remote-join.sh`). It gives each container its own key through an endpoint of its own, served by a relay it starts in the
  container with Docker's exec, keeps its master key in a file only root can read or sealed to the machine's TPM, and exports and imports it (`docs/host-service.md`, "The host API" and "The key of each service"). The
  host API (`host-api` in `docs/formats.json`) is at version 2; the host answers versions 1 and 2, an image asks a host of version 1 again in that
  version, and what each container may ask is one table (`HostApiCalls`): its own key, the state database, its own health and output (the console
  is told of every service's health), sandboxed runs for the Runner and the Workspace only, and upgrades for the console only. Any command of `dbdatakit` that is not the host's
  own runs as `dbdatakit-console` with the same words in the console's container, and the host prints the answer cleaned of control characters
  (`docs/host-service.md`, "What each container may ask", "Versions of the host API", "Other commands through the console"). It
  gives the services their state database: an external server whose logins the host makes through an administrator's login given once on standard
  input (`dbdatakit state logins --admin`) or the administrator makes (`dbdatakit state grants`, `dbdatakit state password`), or a PostgreSQL container it starts itself, where it makes each service's login and stores its password in the service's own store,
  and `dbdatakit state reset <service>` makes that password again when the two no longer match (`docs/host-service.md`, "The state database"). `install.sh --system` installs it from its release as the systemd unit
  `dbdatakit`, with `/etc/dbdatakit/host.yaml` written from the release's `images.json`; by default the file names the state container from the
  release's pinned PostgreSQL image and the install starts the unit, and `--state-database none` leaves the state to the administrator's own server
  and the unit stopped. The zip is self-contained, so the machine needs Docker or Podman only (`docs/host-service.md`, "Install it on Linux"; CI's
  `images` job runs `DbDataHost/tests/check-install.sh`, which also runs a Build package's task on the Runner with its connections in the
  Runner's catalog and their logins in its secret store). `dbdatakit upgrade
  --images` upgrades the services to a release's images with a way back (a copy of the state database on PostgreSQL, a snapshot on SQL Server, the
  host folders and the old images), and `upgrade rollback` goes back (`docs/host-service.md`, "Upgrade to a release"). An administrator asks for
  the same upgrade, its rollback or its finish from the console's section "What the host runs" (the host API call `upgrade`, console only): the host
  fetches the release's `images.json` and `SHA256SUMS` from its `releases` address, checks them with the same code as the command
  (`HostRelease.Read`, then `HostUpgrade.CheckImagesAsync` for the images), and runs the upgrade inside `serve` with its watch paused
  (`HostUpgrades`; `docs/host-service.md`, "Upgrade from the console"). Both ways, the install and `serve`'s pulls check the release's
  Sigstore attestation `release.sigstore.json` against the suite's release workflow (`ReleaseAttestation`, `docs/host-service.md`, "Signed releases"). `docs/ui-editors.md` has the row `host-settings`, which
  covers the front's names and certificates.
- The Windows front (`Shared/src/DbDataKit.Host.Front`, `docs/host-service.md`, "The Windows front"): a web server on HTTP.sys that answers on
  each published port of the services, serves the certificate of each name in the settings' `front:` section from the machine's store, signs
  people in with Windows when the identity home asks, and forwards each request with the header `X-DbDataKit-Front` (`host-front-header`), signed
  with a key derived from the service's key, which every service checks first (`HostFront.UseHostFront`); the management listeners are passed
  through unopened. The Gateway's identity home takes a Windows sign-in through the front when it runs under the host service on Linux with no
  Kerberos account (`WindowsUpstream(Front: true)`). Shared CI's Windows leg runs its tests on HTTP.sys with a stand-in service. The host's
  Windows service starts it in front of the keeper's VM (below); on wslc it is CTRHOST-2's.
- The host on Windows with its services in the keeper's VM (`docs/host-service.md`, "On Windows, in the VM keeper's VM"): `host.yaml` with
  `platform: vm` (`C:\ProgramData\DbDataKit\host.yaml`) takes only `folders`, `watch_seconds` and `front`; `dbdatakit service install` makes the
  VM from the options of `vm create` and registers the Windows service DbDataKit (LocalSystem, the event-log source DbDataKit), which starts the
  VM, reads the front's plan from the host inside (`dbdatakit front show`, `host-front-plan`), serves the front at the VM's address, and shuts the
  VM down within a bound when it stops. `status` and `upgrade` are answered on Windows; every other command passes through the keeper's channel,
  with secrets asked on Windows without echo. `dbdatakit logs <service>` prints a service's output on Linux and, passed through, on Windows.
  `dbdatakit upgrade --release` on Windows moves the host's program and the services in the VM to a release whose files are on the machine,
  through a new seed disk the guest applies at its next boot with a way back, and `upgrade rollback` moves them back over two boots
  (`docs/vm-keeper.md`, "Upgrading the host's release"); `windows-host-hyperv` moves the host to a second release and back. The service tells the
  host in the VM the thumbprints of the certificates the front serves (`dbdatakit front served`, `host-front-certificates`), which the configuration
  report gives the console, so its join command for a machine names the front's certificate and a join pinned to it is accepted.
- The host's record (`docs/host-service.md`, "The host's record"): under systemd the host writes each entry with its syslog priority, so the
  journal keeps each container's start, crash (warning), image change and stop at its level; the Windows service follows the journal of the host
  in its VM through the channel (`dbdatakit journal`, `HostJournal`) and writes each entry into the Application event log at its level.
  `dbdatakit config show [<service>] [--json]` prints `HostConfigReport`, the report the host API's call `config` gives the console, from the
  settings on the machine. CI's
  job `windows-host-hyperv` (`DbDataHost/tests/check-windows-host.ps1`) installs it on the `windows-2025` runner, reaches the console through the
  front, runs `status` and `logs`, reads the event log, stops and uninstalls it; a stop that ends in CTRHOST-29's hang warns.
- The VM keeper `dbdatakit vm` (library `Shared/src/DbDataKit.VmKeeper`, `docs/vm-keeper.md`) runs the unchanged Linux host in a VM on Linux
  with KVM and QEMU and on Windows with Hyper-V: Fedora CoreOS from the vendor's pinned image under an overlay (qcow2, or a differencing VHDX), a
  data disk of its own, the machine set up by Ignition, the host's commands over vsock (TCP on the keeper's network on Windows) with a key, and an upgrade
  and rollback of the system that keep the data disk. On Hyper-V the VM boots with Secure Boot on, starts with Windows, and the host seals its
  master key to the VM's virtual TPM. The virtualization is one interface (`IVirtualMachines`) with a QEMU class and a Hyper-V class; CI's jobs
  `vm` and `vm-hyperv` prove it. The findings are in `planning/plans/CONTAINERS/VM-SPIKE.md`.
- The sandbox launcher `dbdatakit-sandbox` already runs as a service, holds the Docker or Podman socket on Linux and the wslc session on Windows,
  starts containers, tells its callers apart by their account, has its own event-log source and installs with `install.sh` and Scoop. The host
  service grows from it.
- The console's program is `dbdatakit-console`, and no program takes the name `dbdatakit`: it is kept for the host service.
- The shared service code installs Windows services and systemd units (`ServiceProvisioner`, `DbDataKit.Hosting.Systemd`).
- The secret store wraps its keys with `IKeyProtector`; every service picks it with `KeyProtectors.ForService`: the host's key (kind 4) in a
  container the host started, DPAPI on Windows otherwise.
- The shared sign-in controller trades a negotiated Windows identity for a session (`docs/suite-listeners-and-auth.md`, "Windows sign-in");
  `DbDataKit.Web` reads a certificate HTTP.sys serves (`OwnCertificate`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRHOST-2 | What is left of the host service on Windows with wslc. Built: the libraries `DbDataKit.Sandbox` and `DbDataKit.Sandbox.Wslc` (`WslcSessionOwner`, the linear stop, `SessionStart` with `SessionRestartNotice`, `WslcSessionStart`, `WslStartCheck`, `WslRelease` and `dist/wsl.json`), `dist/wsl-install.ps1`, the memory watch in `DbDataKit.Host`, and the launcher ending its session in that order (`docs/host-service.md`, "The host on Windows (wslc)"; `docs/sandbox.md`, "When a session does not end"). Not built: the Windows host program that starts the services in a wslc session (under a virtual account, the session storage on `C:\ProgramData\DbDataKit\WslcData`, volumes made with `WslcCreateSessionVhdVolume`, published ports on `127.0.0.1` only and never a port proxy, host loopback off); the host's `IContainerProcesses` on wslc's process calls and the wslc `IContainerMemory`; the master key under DPAPI for the machine run on Windows; Scoop's install turning on the two features and installing `dist/wsl.json`'s MSI, and calling the service-install command; each host folder's access list checked and the posture page and event log that show "Windows must be restarted" (`SessionRestartNotice`); the Gateway's `config/` trusted with `safe.directory`, checked first by a run of the spike; the gateway network's lab checks 1 to 9 (`docs/host-service.md`, "On Windows (wslc)"); the front accepting only each service's own certificate. Why not now: the nested Linux VM is the default path on Windows (owner, 2026-12-21), and wslc waits for a more stable release from Microsoft: an image loaded into a live session and many concurrent connections to a published port leave a session that cannot end, and nothing the host does avoids it | none | M | a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks |
| CTRHOST-7 | The plan's waiting text copied into the protected files (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`) in one change for the owner's approval, and the plan's direction file reduced to what is still open; the command examples in those files and in the product docs are revisited for the new architecture, since on an install the services' own programs are inside their containers and a person reaches their commands through the host service and the console, not by typing `dbdatakit-<service>` (owner, 2026-12-07) | every other task of the plan CONTAINERS | S | the owner approves the pull request, and `scripts/checks.py` passes |
| CTRHOST-25 | The gateway network on Podman and on wslc. On Linux with Docker 28 or later it is built (`docs/host-service.md`, "The gateway network"). Left: rootful Podman (low priority, owner 2026-12-18: built only if Podman machine becomes the Windows platform), which the host refuses with `network: gateway` today, since Podman's Docker-compatible API has none of the bridge options the gateway network is made with (netavark's static routes, `podman network create --route 0.0.0.0/0,<sidecar>` with `--opt no_default_route=1`, are the likely way: the host would make Podman's networks through its own API); and wslc, where the lab runs the checks of `docs/host-service.md`, "On Windows (wslc)", and their results are written there, saying whether the gateway network can be built on wslc and what the host sets up there that Docker sets up on Linux. The wslc part waits: wslc is paused until Microsoft releases a more stable wslc (owner, 2026-12-21). | none | M | `GatewayNetworkDockerTests` runs on rootful Podman too and passes there; the lab's results of the wslc checks are in `docs/host-service.md` (checked by hand in the lab, since wslc runs only there) |
| CTRHOST-29 | **The keeper's VM stops on a Hyper-V like the target's.** On GitHub's `windows-2025` runners (Azure VMs running Hyper-V nested), Hyper-V left the keeper's VM between running and off for 3 to 10 minutes after its guest shut down, once Hyper-V sockets had been opened to the guest; with the channel over TCP the stops are clean on the runners and in the lab (`docs/vm-keeper.md`, "What a Windows VM needs from its machine"). Left: the same count of stops of `DbDataHost/tests/check-vm.ps1` on Hyper-V nested in a Windows VM on VMware ESXi, the primary target, and on Hyper-V on hardware; a hang there, with no Hyper-V socket opened, is a second cause the runners and the lab did not show. Why not now: no runner or lab VM runs on ESXi; the nested Linux VM is the default path and the owner has the more thorough testing come with the implementation | none | S | the counts of clean stops over repeated runs of `check-vm.ps1` on ESXi and on hardware are in `docs/vm-keeper.md` (checked by hand, since no runner is either) |
| CTRHOST-31 | **The nested Windows hypervisor in the lab, the changes not tried.** The lab's baseline is counted (`docs/vm-keeper.md`, "The test-domain lab"). Left, each counted the same way (`check-vm.ps1` repeated, and `wslc load` then `wslc system session terminate`): the old Hyper-V socket channel's probe variants `no-channel` and `runs-30` in the lab, to see whether that hang belongs to Azure's nesting or to nested Hyper-V in general; the VM's Hyper-V integration services (Shutdown, Heartbeat, Guest Service Interface) off one at a time; `HYPERV_MODE=passthrough` in `lab.conf` and the host's kernel and QEMU at Ubuntu's newer series; `srv1` with UEFI and a virtual TPM, virtualization-based security running with memory integrity, then off; a Windows Server 2022 image beside the 2025 one; the same Windows VM under VMware Workstation Pro with "Virtualize AMD-V/RVI" on. Needs the owner for the kernel and QEMU (sudo), the Server 2022 evaluation ISO and VMware's licence. Why not now: the nested Linux VM is the default path, the lab's baseline is stable, and the owner has the more thorough testing come with the implementation | CTRHOST-29 | M | the lab's counts for each change are in `docs/vm-keeper.md` and the lab's settings that help are in `lab.conf` (checked by hand in the lab, since no runner can run it) |
| CTRHOST-33 | **The Runner's state login survives `dbdatakit key rotate`** (owner, 2026-12-21). In the test-domain lab, after `dbdatakit key rotate` the Runner's login on the state database and the password in the Runner's own store no longer matched, so the Runner could not open its state until `dbdatakit state reset runner` gave the login a new password (reported in PR #690). Find why the rotation (the services stopped, `secret rewrap-keys` run in a helper container of each, the services started again) leaves the two apart, fix it at its cause for every service, not only the Runner, and add a test that rotates the master key and then opens each service's state | none | S | a test of the host rotates the master key with the four services on a state database and each service opens its state afterwards with no reset; the cause is in `docs/host-service.md`, "Rotating the master key", where a reader needs it |
| CTRHOST-34 | **The host as a container: the proof** (owner, 2026-12-21). Before the host moves into an image, prove the parts that could surprise: (1) the host's image (one more image of the release, in `images.json`) runs the host with the container platform's socket, the host folders mounted at the same paths inside and out (the host hands those paths to the platform for the services' mounts), the relay folder, the master key's folder and, where the key is sealed, the TPM device, on Docker and on Fedora CoreOS with SELinux enforcing (what label the host container needs to use the socket); (2) the restart policy `unless-stopped` brings it back after a reboot and a crash, with no systemd unit of ours, and the host starts the services as today; rootful Podman needs `podman-restart.service` enabled, which the proof checks; (3) the host makes its own container's definition from `host.yaml`, so an install is one `docker run` of the host image; (4) a wrapper `dbdatakit` on the machine runs a command in the running host container, and, when none runs, in a one-off container of the image whose digest the host folder records; (5) the keeper channel's listener runs inside the host container in the keeper's VM, on the VM's network, and `dbdatakit vm run` from Windows reaches it; (6) one handover: the running host stops the services, keeps the way back, starts a host of another image under a second name; the new one takes a lock file in the host folder, starts the services and reports healthy, and the old one removes its own container; a new host that does not report healthy in time is removed by the old one, which restores the way back and starts the services again. What the proof finds is written into `docs/host-service.md` as the design the switch-over builds; nothing of the installed host changes in this task | none | M | a CI job on Linux runs the host from its image on Docker, reboots nothing but restarts the platform and sees the host back, runs a command through the wrapper with and without a running host, and passes one handover and one refused handover with its way back; the keeper's VM job (`vm`) runs the host from its image and `vm run` reaches its channel; the Fedora CoreOS SELinux label is checked in that job |
| CTRHOST-35 | **The host as a container: the switch-over** (owner, 2026-12-21). The host runs only from its image, on every Linux machine and in the keeper's VM: the install is one `docker run` of the host image (no compose file: `host.yaml` stays the one source and the host makes its own container from it); Docker's restart policy keeps it running, so `install.sh`'s systemd unit, the VM's `dbdatakit.service` and `dbdatakit-channel.service` go (the units that format and label the data disk stay); every upgrade, on the machine, from the console and from Windows, is the handover CTRHOST-34 proves, so the console moves the host itself and the way back is the previous host image; the seed disk carries images and settings only, and the host applies a newer seed at its own start by a handover (the seed's install of the host program and its rollback copy go); the host writes each log entry to its standard output as a JSON line with its level, the platform keeps it as the container's log, and `dbdatakit journal` (which the Windows service runs through the channel to copy the entries into the Application event log at their levels) reads it through the platform's API, following new lines from a given time, instead of the systemd journal (the platform's journald driver keeps only two levels); the wrapper is the machine's `dbdatakit` command. The current installed host program is the old path: its tests keep passing until the image path passes them, then the installed program, its unit and its upgrade steps are removed in this task, with the tasks and docs they void updated | CTRHOST-34 | L | the `images`, `vm`, `vm-hyperv` and `windows-host-hyperv` jobs install and run the host only from its image; an upgrade from the console moves the host image and the services and its way back returns both; `install.sh` writes no systemd unit and no host program |

## Open designs

### The front for Linux

On Linux the services listen on their own published ports, which see the client's address, and the identity home takes people's Windows sign-in
with one of the Gateway's Kerberos accounts (`docs/kerberos.md`, "Windows sign-in on Linux"). A front on Linux (a reverse proxy the host runs) would give one place for certificates and NTLM; not needed for the first
release.

### The host as a container

Planned as CTRHOST-34 (the proof) and CTRHOST-35 (the switch-over). The same image could later run on Kubernetes, starting the services as
pods through the Kubernetes API instead of the platform's socket; the host's work is written behind one interface for starting containers.

### A Linux VM on Hyper-V

wslc stays the Windows path Microsoft is building, and the host keeps a wslc backend as a preview until it is stable in the lab. Beside it, the
Windows machine can run the suite in a Linux VM of its own on Hyper-V, with three layers: a small Windows program (a Windows service) that keeps the
VM, the unchanged Linux host `dbdatakit` inside it, and the same containers as on any Linux machine. Inside the VM everything is the Linux suite:
the images, the host API, the sandbox (gVisor included), the egress gateway with CoreDNS and Kerberos with keytabs.

- The operating system is Fedora CoreOS, read-only and published by its vendor for Hyper-V (`docs/vm-keeper.md`, "The operating system
  images", says why it is not Flatcar). The Windows program uses the
  vendor's VHDX read-only as the parent of a differencing disk, sets the machine up with an Ignition file at its first boot, and upgrades by swapping
  in the next release's image, so the suite never packages or patches a distribution. A data VHDX of our own holds `/var/lib/docker` and
  `/var/lib/dbdatakit`, and is what a backup copies.
- The Windows program creates and starts the VM (Hyper-V's WMI API), maps published ports with Windows NAT, writes to the event log, gives the
  VM a virtual TPM to which the Linux host seals its master key (`docs/vm-keeper.md`, "The master key on Hyper-V"), and passes `dbdatakit` commands to the Linux host over TCP on the keeper's
  network (`docs/vm-keeper.md`, "The channel").
- On a developer's machine or a CI runner, the same program can run the Linux host in a WSL distribution instead of a VM, with no Hyper-V role:
  a vendor's WSL image with Docker, set up by our script, for development and testing only.
- The cost is two ways of running on Windows while wslc is kept: the Windows program around the Linux host (VM or WSL), and wslc, where the
  Windows host drives the containers itself through the relay.

The VM keeper is built on Linux with KVM and on Windows with Hyper-V (`docs/vm-keeper.md`, `planning/plans/CONTAINERS/VM-SPIKE.md`). The VM
needs no Windows service: Hyper-V starts it when Windows boots, and the host opens its master key from the VM's TPM. The WSL variant for
development machines is not built.

### Podman machine as the fallback on Windows

On Windows the suite runs on wslc so that the machine stays a Windows machine: Windows does the security, patching and maintenance of the operating
system, and the services inside run on the same Linux containers as everywhere else, one target for testing, upgrades and sandboxing. If wslc cannot
be made reliable for the suite's normal work (images loaded only at install and upgrade, no session ended midway; a Windows restart is an acceptable
recovery for what remains), the fallback is Podman machine (Podman for Windows): it is Apache-2.0 licensed, its API is compatible with Docker's, so
the host's Linux code for starting containers works against it, and the Podman project builds and updates the WSL image it runs in, so the suite
ships and patches no Linux distribution of its own.

### A SQL Server state container

The host could start SQL Server as its state database, as it starts PostgreSQL (`state: { engine: sqlserver, image: ... }`, chosen at install with `--state-database sqlserver`). SQL Server has no administrator sign-in over a local socket without a password, and its image takes the `sa` password from a variable at its first start, which the host never uses; the host would set `sa`'s password another way (on standard input through `mssql-conf` before the first start, or derived from the master key), keep it or derive it again, and run `sqlcmd` with it. The image is about 1.5 GB. Not needed for the first release; until then SQL Server is an external server whose logins the administrator makes with `dbdatakit state grants`.

## Proposed decisions

### CTRHOST-P65: a test build of the host may embed another release trust (awaiting the owner)

The host's program checks every release it upgrades to against the trust it is built with (`dist/release-trust.json`: the suite's release
workflow and Sigstore's roots). CI cannot sign a release as that workflow, so `windows-host-hyperv` could not move the host in the VM to a second
release: the new program's `upgrade --images` refuses the test release.

Example: CI's `vm-inputs` job makes a test Sigstore (`dist/tests/sign_release.py trust`), builds the second release with
`DbDataHost/scripts/package.sh <version> <out> --release-trust <its trust.json>`, and signs that release with it. The program in that zip accepts
only releases the test Sigstore signed. A release of the suite is built without the option and embeds `dist/release-trust.json`, as before. The
same trust is how the VM jobs' keepers accept CI's first release, now that `vm create` and `upgrade --release` check the zip's attestation: each
job builds its keeper with `dotnet publish ... -p:ReleaseTrustFile=<the test trust>`.

- **A. An MSBuild property `ReleaseTrustFile` and `package.sh --release-trust` (built).** Only a build that names it changes; the program reads its
  trust from its own assembly as before, and no setting or variable at run time can change it.
- **B. A trust a machine names at run time** (a setting or a variable). Any administrator, or anything that can write the settings, could then make
  the host accept another signer's release.
- **C. No such build**: the Windows job installs the second release's program only and leaves the services' images, so the attested upgrade in the
  VM is not tested end to end.

Recommendation: A.

### CTRHOST-P66: on rootful Podman the host's container has the restart policy `always` (awaiting the owner)

The design keeps the host running with the restart policy `unless-stopped`. On Docker that brings the host back after a crash, a restart of Docker
and a restart of the machine, and leaves it stopped when an administrator stops it. Rootful Podman has no daemon that outlives a restart: at the
machine's start its unit `podman-restart.service` runs `podman start --all --filter restart-policy=always`, so a container with `unless-stopped`
stays stopped after a reboot. The CI job `host-image` checks this on Ubuntu's Podman: after a power cut and the unit's start, the container with
`always` runs and the one with `unless-stopped` does not.

Example: an administrator installs the suite on a RHEL machine with rootful Podman (`platform: /run/podman/podman.sock`) and reboots it. With
`unless-stopped` the services' containers keep their own policy, but no host runs: nothing restarts a crashed service and `dbdatakit status` runs in a
one-off container. With `always` the host is back at the machine's start.

- **A. `always` on Podman, `unless-stopped` on Docker, and the machine needs `podman-restart.service` enabled (built).** The host asks the platform
  which it is when it creates its container. The cost: on Podman a host an administrator stopped starts again at the next boot.
- **B. `unless-stopped` everywhere**, and the install enables a unit of ours that starts the host's container at boot on Podman. That brings back a
  unit, which the design removes.
- **C. `always` everywhere.** The same on both platforms, but on Docker a stopped host also comes back when Docker restarts.

Recommendation: A. The switch-over's install checks `systemctl is-enabled podman-restart.service` on Podman and enables it.

## Needs from other subjects

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `.github/workflows/sandbox-wslc.yml`, `Directory.Packages.props` (a reverse proxy library).
