# CTRHOST: the host service

## Goal

One small program, versioned apart from the images, runs outside the containers on Linux and on Windows. It starts, stops and upgrades the service
containers, gives each container its own key through an endpoint of its own, writes their lifecycle to the system log and finds every other command
through the console. On Windows it also serves the services' web endpoints through HTTP.sys, with Windows sign-in, the machine's certificates and the
real client address. An end user sees it as DbDataKit: the program is `dbdatakit`, the Windows service and the systemd unit are named DbDataKit, and so
is its event-log source. In the docs and planning it is "the host service". The overall design is the plan [CONTAINERS](plans/CONTAINERS.md) and its
[direction](plans/CONTAINERS/DIRECTION.md).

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
  Sigstore attestation `release.sigstore.json` against the suite's release workflow (`ReleaseAttestation`, `docs/host-service.md`, "Signed releases"). `docs/ui-editors.md` has the row `host-settings`; the
  front's addresses and certificates join it with CTRHOST-8.
- The VM keeper `dbdatakit vm` (library `Shared/src/DbDataKit.VmKeeper`, `docs/vm-keeper.md`) runs the unchanged Linux host in a VM on Linux
  with KVM and QEMU: Flatcar Container Linux or Fedora CoreOS from the vendor's pinned image under a qcow2 overlay, a data disk of its own, the
  machine set up by Ignition, the host's commands over vsock with a key, and an upgrade and rollback of the system that keep the data disk. The
  virtualization is one interface (`IVirtualMachines`) with the QEMU class; CI's job `vm` proves it on both systems. The findings, and what the
  Windows pass must check, are in `planning/plans/CONTAINERS/VM-SPIKE.md`.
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
| CTRHOST-2 | The host service on Windows with wslc: it runs under a virtual account; the session's storage on `C:\ProgramData\DbDataKit\WslcData`, never in an account's profile, with Full Control for that account only and the antivirus exclusion for its `.vhdx` files where Defender is used; a volume per service made with `WslcCreateSessionVhdVolume`, owned by the service image's user, and volumes for anything with many small files (a host folder takes 1.4 s to write 500 files, a volume 0.1 s); each host folder's access list checked before it is mounted, the result on the console's posture page; WSL installed by Scoop's install from the tested MSI, with `Microsoft-Windows-Subsystem-Linux` and `VirtualMachinePlatform` turned on first and a restart asked for when Windows needs one (no `wsl --install` and no `winget`, which fail on Windows Server 2025), the tested version defined once and checked against the installed one at start; each container's memory watched and a container over its budget restarted (wslc limits only the whole session); every wslc call with a time limit, in a place where a hang cannot block the host, and a stop in a fixed order (events and streams closed, containers stopped with `SIGTERM`, deleted, then the session terminated on a thread of its own); after a crash, a session whose name stays taken is recovered by the first remedy the lab shows to work every time (waiting and restarting `WSLService` do not: the session stays and `WSLService` cannot stop), and when none works the host stops retrying in a tight loop, shows "Windows must be restarted" on the console's posture page and in the event log, and never restarts Windows itself; published ports on `127.0.0.1` only, with other machines coming in through the front (CTRHOST-8), and never a port proxy on a published port; the session never turns on host loopback; the Gateway's `config/` repository in its host folder, which wslc shows as owned by root, is trusted with git's `safe.directory` for that one folder in the Gateway's container, checked first by a run of the spike on wslc; Scoop calls the program's service-install command; the host's `IContainerProcesses` on wslc's process calls, so each container's endpoint (`docs/host-service.md`, "The host API") is served there as Docker's exec serves it on Linux, and the master key under DPAPI for the machine (built in `HostMasterKey`, not yet run on Windows); tested on wslc 3.0.5 and 3.1.0, the one it recommends becoming the tested version. A SQL Server or PostgreSQL container in wslc is offered for development and test only | none | M | a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks |
| CTRHOST-8 | The Windows front: the host service listens through HTTP.sys on the machine's addresses for each service's web endpoints (the console, the Gateway's public, Flight SQL and management listeners, the Workspace's and the Runner's management listeners), serves the certificate named for each address from the machine's certificate store, signs people in with Windows (Negotiate: Kerberos, and NTLM where a browser falls back to it), and forwards each request to its container over loopback with a header signed with the service's key that names the client address and, after a Windows sign-in, the person's user principal name and group SIDs; WebSockets, HTTP/2 and gRPC pass through. A service trusts the header only when its signature checks; the shared sign-in controller trades it for a session as it trades a negotiated identity today; the audit records the client address. The install makes the firewall rules for the front's ports. HTTP.sys's kernel-mode Negotiate decrypts tickets with the machine's account, so each name the front answers on has its `HTTP/<name>` SPN on the computer account (the machine's own name is covered by its `HOST` SPN), not on the service account whose keytab the containers use | CTRHOST-2 | M | a Windows test signs in with Windows through the front and gets a session with the person's groups; the audit names the client's address; a request to a container's loopback port with no valid header is not signed in; a Flight SQL query passes through the front |
| CTRHOST-6 | The event log and `logs`: the host writes each container's start, stop, crash and image change to its event-log source (the journal on Linux), and `dbdatakit logs <service>` prints a service's output. `dbdatakit config show <service>` prints, on the machine, the same report of the host's and the service's settings that the console's Restore page shows on its Bootstrap tab, from the one definition of that report (`HostConfigReport` in `DbDataKit.Host`, which the host API's call `config` answers), so it works while the console is down; backing up a service's host folder is part of the one backup set (BACKUPRESTORE-1) | CTRHOST-2 | S | a test of `logs` and of `config show` (its output matches the report the console reads), and a test that a crashed container's entry is written |
| CTRHOST-7 | The plan's waiting text copied into the protected files (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`) in one change for the owner's approval, and the plan's direction file reduced to what is still open; the command examples in those files and in the product docs are revisited for the new architecture, since on an install the services' own programs are inside their containers and a person reaches their commands through the host service and the console, not by typing `dbdatakit-<service>` (owner, 2026-12-07) | every other task of the plan CONTAINERS | S | the owner approves the pull request, and `scripts/checks.py` passes |
| CTRHOST-25 | The gateway network on Podman and on wslc. On Linux with Docker 28 or later it is built (`docs/host-service.md`, "The gateway network"). Left: rootful Podman (low priority, owner 2026-12-18: built only if Podman machine becomes the Windows platform), which the host refuses with `network: gateway` today, since Podman's Docker-compatible API has none of the bridge options the gateway network is made with (netavark's static routes, `podman network create --route 0.0.0.0/0,<sidecar>` with `--opt no_default_route=1`, are the likely way: the host would make Podman's networks through its own API); and wslc, where the lab runs the checks of `docs/host-service.md`, "On Windows (wslc)", and their results are written there, saying whether the gateway network can be built on wslc and what the host sets up there that Docker sets up on Linux | none | M | `GatewayNetworkDockerTests` runs on rootful Podman too and passes there; the lab's results of the wslc checks are in `docs/host-service.md` (checked by hand in the lab, since wslc runs only there) |
| CTRHOST-28 | The Windows pass of the VM spike (owner, 2026-12-19): the Hyper-V backend of `IVirtualMachines` through Hyper-V's WMI API (`root\virtualization\v2`), the vendor's VHDX as the parent of a differencing disk, the VM started at boot with nobody signed in, the `AF_HYPERV` side of the channel, Windows NAT for outbound and a NAT mapping per published port (and whether the client's address arrives), the master key under DPAPI handed to the Linux host at boot; and whether GitHub's Windows runners can turn on the Hyper-V role, which decides whether these checks run in CI or in the lab. The findings go into `planning/plans/CONTAINERS/VM-SPIKE.md`, beside the Linux pass's | none | M | the checks run in the lab or CI and their results are in `planning/plans/CONTAINERS/VM-SPIKE.md`; checked by hand where the role cannot be turned on in CI |

## Open designs

### The front for Linux

On Linux the services listen on their own published ports, which see the client's address, and the identity home takes people's Windows sign-in
with one of the Gateway's Kerberos accounts (`docs/kerberos.md`, "Windows sign-in on Linux"). A front on Linux (a reverse proxy the host runs) would give one place for certificates and NTLM; not needed for the first
release.

### The host as a container

The host service could itself run as a container image, given the Docker socket, so that a machine needs only Docker to install the suite. It would
do the same work as the systemd service: start the services' containers, join them, give each its own key and run sandboxed runs. It alone would hold
the socket, so no service container ever gets it. The same image would run on Kubernetes, starting the services as pods through the Kubernetes API
instead of the Docker socket. Not needed for the first release; the host's work is written behind one interface for starting containers, so a second
way of starting them can be added later.

### A Linux VM on Hyper-V

wslc stays the Windows path Microsoft is building, and the host keeps a wslc backend as a preview until it is stable in the lab. Beside it, the
Windows machine can run the suite in a Linux VM of its own on Hyper-V, with three layers: a small Windows program (a Windows service) that keeps the
VM, the unchanged Linux host `dbdatakit` inside it, and the same containers as on any Linux machine. Inside the VM everything is the Linux suite:
the images, the host API, the sandbox (gVisor included), the egress gateway with CoreDNS and Kerberos with keytabs.

- The operating system is Flatcar Container Linux or Fedora CoreOS, read-only and published by its vendor for Hyper-V. The Windows program uses the
  vendor's VHDX read-only as the parent of a differencing disk, sets the machine up with an Ignition file at its first boot, and upgrades by swapping
  in the next release's image, so the suite never packages or patches a distribution. A data VHDX of our own holds `/var/lib/docker` and
  `/var/lib/dbdatakit`, and is what a backup copies.
- The Windows program creates and starts the VM (Hyper-V's WMI API), maps published ports with Windows NAT, writes to the event log, keeps the
  master key under DPAPI and hands it to the Linux host at boot, and passes `dbdatakit` commands to the Linux host over a Hyper-V socket (vsock in
  the VM).
- On a developer's machine or a CI runner, the same program can run the Linux host in a WSL distribution instead of a VM, with no Hyper-V role:
  a vendor's WSL image with Docker, set up by our script, for development and testing only.
- The cost is two ways of running on Windows while wslc is kept: the Windows program around the Linux host (VM or WSL), and wslc, where the
  Windows host drives the containers itself through the relay.

On Linux with KVM it works on both systems (`docs/vm-keeper.md`, `planning/plans/CONTAINERS/VM-SPIKE.md`); CTRHOST-28 tries it on Windows.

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

### CTRHOST-P54: Flatcar Container Linux for the VM, Fedora CoreOS kept as the second system

Awaiting the owner. The keeper boots either system today, and CI's job `vm` runs one leg for each on every pull request that touches the host
(about 16 minutes of a runner each). An administrator on Windows will install the suite with one system inside, which the installer ships or
downloads, and every fix that the system needs is made for it.

For example: an administrator runs the Windows installer; it puts a 590 MB Flatcar image on the machine (Fedora CoreOS: 890 MB to download, 2 GB on
disk), boots it in about a minute and a half (Fedora CoreOS: under a minute), and upgrades it in two minutes (Fedora CoreOS: two and a half).

- **Flatcar (recommended).** A third of the size; it needed two small changes (the seed run through `bash`, image ids from Docker's own store)
  where Fedora CoreOS needed five (the `/opt` link, an SELinux labels unit, the data disk mounted outside Ignition, a listener of the host's own,
  containerd's store on the data disk); Microsoft is its main maintainer, it publishes Hyper-V images and has an LTS channel. CI then runs only the
  Flatcar leg, and the Fedora CoreOS code stays, checked by its unit tests, until the owner drops it.
- **Fedora CoreOS.** SELinux enforcing in the guest, a second wall between the containers and the system, and a newer Docker (29). CI runs only
  its leg.
- **Both, in CI on each pull request.** No choice to make yet, at the cost of a second leg on every host change.

### CTRHOST-P55: the keeper's channel carries a key

Awaiting the owner. On Linux any local user can open a vsock connection to a VM, and the guest's listener runs `dbdatakit <words>` as root, so
the channel would otherwise give every user of the machine root in the VM, and with it the services' keys.

For example: a user without `sudo` on the Linux machine connects to the VM's vsock port 7870 and asks for `key export`. The guest refuses: `The
host service in the VM refused the command: the request does not carry the channel's key.`, and runs nothing.

- **A key of 32 random bytes per VM (built, recommended).** The keeper makes it with the VM, keeps it in the VM's folder (mode 0600, the
  folder readable by its owner only) and gives it to the guest through Ignition (`/etc/dbdatakit-vm/channel.key`, mode 0600). Whoever can read
  the VM's folder can run the host's commands in it, which is whoever can read its disks anyway. On Windows the same key protects the Hyper-V
  socket, whatever Hyper-V's own access rules turn out to allow.
- **No key, rely on the platform.** On Hyper-V only administrators may open a Hyper-V socket by default, but on Linux nothing limits vsock, so
  the keeper would need its own rule per platform.

## Needs from other subjects

- The Gateway believes `X-Forwarded-For`, `-Proto` and `-Host` only from the addresses in `public.trustedProxies` (`docs/serving-layer.md`, "Behind a
  proxy or load balancer"); behind the front every request arrives from the host, so the front's address goes on that list, or the front's signed
  header carries the client's address.
- The identity home turns a Windows account into a sign-in through one path, `WindowsAccount` (SID, name, UPN, group SIDs and names;
  `Shared/src/DbDataKit.Identity/UpstreamSignIn.cs`), which the sign-in on Windows and the sign-in on Linux both feed; CTRHOST-8 feeds the front's
  signed identity into it.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `.github/workflows/sandbox-wslc.yml`, `Directory.Packages.props` (a reverse proxy library).
