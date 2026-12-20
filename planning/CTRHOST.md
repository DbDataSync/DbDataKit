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
  VM down within a bound when it stops. `status` is answered on Windows; every other command but `upgrade` passes through the keeper's channel,
  with secrets asked on Windows without echo. `dbdatakit logs <service>` prints a service's output on Linux and, passed through, on Windows. CI's
  job `windows-host-hyperv` (`DbDataHost/tests/check-windows-host.ps1`) installs it on the `windows-2025` runner, reaches the console through the
  front, runs `status` and `logs`, reads the event log, stops and uninstalls it; a stop that ends in CTRHOST-29's hang warns.
- The VM keeper `dbdatakit vm` (library `Shared/src/DbDataKit.VmKeeper`, `docs/vm-keeper.md`) runs the unchanged Linux host in a VM on Linux
  with KVM and QEMU and on Windows with Hyper-V: Fedora CoreOS from the vendor's pinned image under an overlay (qcow2, or a differencing VHDX), a
  data disk of its own, the machine set up by Ignition, the host's commands over vsock (a Hyper-V socket on Windows) with a key, and an upgrade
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
| CTRHOST-2 | The host service on Windows with wslc: it runs under a virtual account; the session's storage on `C:\ProgramData\DbDataKit\WslcData`, never in an account's profile, with Full Control for that account only and the antivirus exclusion for its `.vhdx` files where Defender is used; a volume per service made with `WslcCreateSessionVhdVolume`, owned by the service image's user, and volumes for anything with many small files (a host folder takes 1.4 s to write 500 files, a volume 0.1 s); each host folder's access list checked before it is mounted, the result on the console's posture page; WSL installed by Scoop's install from the tested MSI, with `Microsoft-Windows-Subsystem-Linux` and `VirtualMachinePlatform` turned on first and a restart asked for when Windows needs one (no `wsl --install` and no `winget`, which fail on Windows Server 2025), the tested version defined once and checked against the installed one at start; each container's memory watched and a container over its budget restarted (wslc limits only the whole session); every wslc call with a time limit, in a place where a hang cannot block the host, and a stop in a fixed order (events and streams closed, containers stopped with `SIGTERM`, deleted, then the session terminated on a thread of its own); after a crash, a session whose name stays taken is recovered by the first remedy the lab shows to work every time (waiting and restarting `WSLService` do not: the session stays and `WSLService` cannot stop), and when none works the host stops retrying in a tight loop, shows "Windows must be restarted" on the console's posture page and in the event log, and never restarts Windows itself; published ports on `127.0.0.1` only, at numbers the front does not answer on (HTTP.sys takes a port on every address, loopback included), with other machines coming in through the front, which `serve` starts with the services and whose firewall rules the install makes (`docs/host-service.md`, "The Windows front"), and never a port proxy on a published port; the session never turns on host loopback; the Gateway's `config/` repository in its host folder, which wslc shows as owned by root, is trusted with git's `safe.directory` for that one folder in the Gateway's container, checked first by a run of the spike on wslc; Scoop calls the program's service-install command; the host's `IContainerProcesses` on wslc's process calls, so each container's endpoint (`docs/host-service.md`, "The host API") is served there as Docker's exec serves it on Linux, and the master key under DPAPI for the machine (built in `HostMasterKey`, not yet run on Windows); tested on wslc 3.0.5 and 3.1.0, the one it recommends becoming the tested version. A SQL Server or PostgreSQL container in wslc is offered for development and test only | none | M | a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks |
| CTRHOST-6 | The event log: the host writes each container's start, stop, crash and image change to its event-log source (the journal on Linux; `dbdatakit logs <service>`, which prints a service's output, is built). `dbdatakit config show <service>` prints, on the machine, the same report of the host's and the service's settings that the console's Restore page shows on its Bootstrap tab, from the one definition of that report (`HostConfigReport` in `DbDataKit.Host`, which the host API's call `config` answers), so it works while the console is down; backing up a service's host folder is part of the one backup set (BACKUPRESTORE-1) | CTRHOST-2 | S | a test of `config show` (its output matches the report the console reads), and a test that a crashed container's entry is written |
| CTRHOST-7 | The plan's waiting text copied into the protected files (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`) in one change for the owner's approval, and the plan's direction file reduced to what is still open; the command examples in those files and in the product docs are revisited for the new architecture, since on an install the services' own programs are inside their containers and a person reaches their commands through the host service and the console, not by typing `dbdatakit-<service>` (owner, 2026-12-07) | every other task of the plan CONTAINERS | S | the owner approves the pull request, and `scripts/checks.py` passes |
| CTRHOST-25 | The gateway network on Podman and on wslc. On Linux with Docker 28 or later it is built (`docs/host-service.md`, "The gateway network"). Left: rootful Podman (low priority, owner 2026-12-18: built only if Podman machine becomes the Windows platform), which the host refuses with `network: gateway` today, since Podman's Docker-compatible API has none of the bridge options the gateway network is made with (netavark's static routes, `podman network create --route 0.0.0.0/0,<sidecar>` with `--opt no_default_route=1`, are the likely way: the host would make Podman's networks through its own API); and wslc, where the lab runs the checks of `docs/host-service.md`, "On Windows (wslc)", and their results are written there, saying whether the gateway network can be built on wslc and what the host sets up there that Docker sets up on Linux | none | M | `GatewayNetworkDockerTests` runs on rootful Podman too and passes there; the lab's results of the wslc checks are in `docs/host-service.md` (checked by hand in the lab, since wslc runs only there) |
| CTRHOST-29 | **A VM that Hyper-V does not turn off on the CI runners.** On GitHub's `windows-2025` runners (Azure VMs running Hyper-V nested), Hyper-V often does not finish turning the keeper's VM off once its guest has shut down: the guest's journal reaches `Shutting down.` within seconds of the keeper's request, then the VM stays between running and off for 3 to 10 minutes, a turn-off is refused with 32775 (a state that does not allow it), and `Get-VM` stops answering. Probes on 2026-12-20 found it in 12 of 14 shutdowns, with 2 GiB or 6 GiB of memory, with Docker and the host service stopped first or not, and when the guest only halted and the keeper turned it off; both shutdowns that finished did so at once, and the check then passed in full (upgrade, rollback, data kept, the vTPM key). Ending the VM's worker process (`vmwp.exe`) does not turn it off either: Hyper-V still refuses 2 minutes later. The CI check (`DbDataHost/tests/check-vm.ps1`, `IsHyperVHang`) knows this hang only by its signs: the guest's journal on the serial console reached the end of its shutdown after the stop began (`Stopped target sysinit.target`, `Reached target shutdown.target` or `final.target`, or `Shutting down.`; the journal often stops before its last line reaches the console), and Hyper-V then refused the turn-off with 32775 or did not say the VM was off. It then prints the diagnostics, warns in an annotation naming this task that the upgrade and the rollback were not checked on Hyper-V in that run, leaves them out, and passes; every other failure fails the job, and the KVM job `vm` checks the upgrade and the rollback in full. So until this is solved, most runs of `vm-hyperv` check create, start, the channel, the run, Secure Boot and the vTPM key, but not the upgrade or the rollback. Left: find whether it happens on Hyper-V that is not nested (the lab), and if it does, what the keeper does about it (the vTPM's teardown, the integration services, or the firmware are the next suspects). A turn-off the keeper forced and a guest that only halted hung the same way, which points at Hyper-V's teardown of the VM rather than an ACPI power-off it missed. Two more checks in the lab: (1) read the guest's serial console for the kernel's own last line, `reboot: Power down` (or `System halted` for a halt), which tells whether the kernel reached power-off before Hyper-V stalled; the journal cannot show it, since it ends at `Shutting down.`, and the kernel writes to the serial console only with `console=ttyS0` among its arguments, which the image does not set, so the variant adds it through Ignition's `kernelArguments`; (2) the kernel option `reboot=acpi`, set the same way (never through grub), as one more variant. Why not now: it needs the owner's lab, a Windows machine with Hyper-V on hardware; on the nested runners the probes found no change in the guest that avoids it | none | S | the lab's runs of `check-vm.ps1` on Hyper-V on hardware are written into `docs/vm-keeper.md`, with the count of shutdowns the check forced (checked by hand in the lab, since the runners are nested) |
| CTRHOST-30 | **What makes Hyper-V's nested stop hang, from CI.** A probe workflow on GitHub's `windows-2025` runner (its own file, started on a push of that file and by hand, not part of the pull-request gate) runs the keeper's VM through create, start and stop many times per setting and records, next to each stop's result (clean, or the CTRHOST-29 hang): the runner's CPU vendor and model, whether virtualization-based security and memory integrity are running (Device Guard's status, read without a reboot), the Windows build, and the VM's settings. The settings varied one at a time from the check's own: the virtual TPM off, Secure Boot off, automatic checkpoints off, the automatic stop action turn-off, each integration service off in turn (heartbeat, guest service, time sync, key-value exchange, shutdown), and in the guest `console=ttyS0` (to see whether the kernel prints `reboot: Power down`) and `reboot=acpi`, both through Ignition. A change that clears or cuts the hang goes into the keeper (with its test) and the check; the table of results goes into `docs/vm-keeper.md`, under what a Windows VM needs from the machine it runs on, and CTRHOST-29 is updated with what is left. Settings that need a reboot (turning virtualization-based security off, the Hyper-V role on `windows-2022`) cannot be tested on the runners and are left to CTRHOST-31 | CTRHOST-29 | M | the probe's runs are linked from `docs/vm-keeper.md` with their table, and either the check passes upgrade and rollback on Hyper-V in most runs with the change that did it, or the table shows that no setting the runners allow changes the hang |
| CTRHOST-31 | **The nested Windows hypervisor in the lab.** In the test-domain lab (`testenv/windows-domain`, a Windows Server 2025 VM under KVM on an AMD host), run the lab's wslc repro (load a Python image, then terminate the session from the command line) and `DbDataHost/tests/check-vm.ps1`, counting hangs over repeated runs, first as the lab is, then after each change: (1) read whether virtualization-based security is running in `srv1` (`msinfo32`, or Device Guard's status); (2) the lab VM's Hyper-V features as `<hyperv mode='passthrough'/>` in `lab.sh`, and the host's kernel and QEMU at Ubuntu's newer series; (3) virtualization-based security on and off (UEFI firmware for `srv1` where it needs it); (4) a Windows Server 2022 image beside the 2025 one; (5) the same Windows VM under VMware Workstation Pro on the same host, with "Virtualize AMD-V/RVI" on (KVM's VMs stopped while it runs). The results go into `docs/vm-keeper.md`, beside CTRHOST-30's, as the list of what to ask for in a Windows VM (Windows version, nested virtualization exposed, virtualization-based security), and the changes that help into `lab.sh` and the lab's README. Why not now: it needs the owner's lab, which the owner cannot reach at the moment | CTRHOST-29 | M | the lab's counts for each change are in `docs/vm-keeper.md` and the lab's settings that help are in `lab.sh` (checked by hand in the lab, since no runner can run it) |
| CTRHOST-32 | **The host's program in the keeper's VM moves to a new release from Windows.** The Windows service on the keeper's VM is built (`docs/host-service.md`, "On Windows, in the VM keeper's VM"); the services' images are upgraded from the console. Left: the host's own program in the VM, which comes from the VM's seed disk and stays at that release, and the way back of an upgrade made that way, as CTRHOST-P62 decides | none | S | a job on the `windows-2025` runner moves the host in the VM to a second release and back, and the services keep their data (steps after a stop subject to CTRHOST-29's warning) |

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

- The operating system is Fedora CoreOS, read-only and published by its vendor for Hyper-V (`docs/vm-keeper.md`, "The operating system
  images", says why it is not Flatcar). The Windows program uses the
  vendor's VHDX read-only as the parent of a differencing disk, sets the machine up with an Ignition file at its first boot, and upgrades by swapping
  in the next release's image, so the suite never packages or patches a distribution. A data VHDX of our own holds `/var/lib/docker` and
  `/var/lib/dbdatakit`, and is what a backup copies.
- The Windows program creates and starts the VM (Hyper-V's WMI API), maps published ports with Windows NAT, writes to the event log, gives the
  VM a virtual TPM to which the Linux host seals its master key (`docs/vm-keeper.md`, "The master key on Hyper-V"), and passes `dbdatakit` commands to the Linux host over a Hyper-V socket (vsock in
  the VM).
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

### CTRHOST-P59: the front takes the services' own certificates without checking them (awaiting the owner)

The front reaches each service's listener over TLS, and the service presents a certificate it made itself. The front reaches them only on this
machine: the keeper's VM on its internal switch, or wslc's published ports on the machine's loopback.

Example: Ada signs in with Windows at `https://suite.example.com:7820/identity/upstream/windows`. The front forwards the request, with her signed
identity in its header, to `https://10.78.70.2:7820` in the VM, and accepts whatever certificate answers there.

- **A. Accept any certificate on those addresses (built).** Nothing to set up. The risk is a program on the Windows machine that takes a service's
  loopback port while the service is down (wslc only; the VM's address is not reachable by such a program): it would receive requests with a signed
  header and could replay one to the real service within its two minutes.
- **B. Pin each service's certificate.** The host reads each service's certificate from its host folder (or the VM) and the front accepts only that
  one. It closes the replay above, and needs the host to follow each renewal the console makes.

Recommendation: A for the keeper's VM now; B on wslc, built with the wslc host, if the owner wants that risk closed.

### CTRHOST-P60: the front passes the management listeners through unopened (awaiting the owner)

The task named HTTP.sys for every listener. The console pins each service's own certificate and renews it; behind HTTP.sys the console would see the
machine's certificate instead, refuse it, and lose the service.

Example: a Runner on the Windows machine `build-1` is joined to a console on another machine, which calls `https://build-1.example.com:7840`. With
the listener passed through, the console's TLS runs to the Runner itself, and its pin and renewal work as on Linux.

- **A. Pass 7822, 7840 and 7860 through as TCP (built).** The service sees the front's address on the console's calls; the console is the only
  caller of those listeners.
- **B. Serve them through HTTP.sys** and have the console pin the front's certificate for a machine behind a front. A renewal of the machine's
  certificate then breaks the pin until the machine joins again, and the console's own renewal of the service's certificate does nothing.

Recommendation: A.

The same question is open for the console's own port 7800 when another machine joins a console that runs on Windows: `dbdatakit join` pins the
thumbprint the console prints, which is the console's own certificate, while the front serves the machine's, so the join stops naming both
thumbprints. Recommendation: the console prints the thumbprint of the certificate the front serves for its address, which the host tells it
through its configuration report.

### CTRHOST-P61: the Windows service runs as LocalSystem (awaiting the owner)

The host's Windows service drives Hyper-V, binds the machine's certificates in HTTP.sys and keeps the firewall's rules. Each of those takes an
administrator, so the service runs as LocalSystem.

Example: on `build-1`, the service starts the VM at boot, binds `suite.example.com`'s certificate on 7800 and 7820, and adds the rules
`DbDataKit front 7800` and `DbDataKit front 7820`. A flaw in the front's code would run with the machine's full rights.

- **A. LocalSystem (built).** Nothing to set up beyond the install.
- **B. A virtual account (`NT SERVICE\DbDataKit`)** in the Hyper-V Administrators group, with the install making the HTTP.sys URL reservations,
  the certificate bindings, read access to the certificates' private keys and the firewall rules once, as an administrator. The service then
  cannot change them: a new port or a renewed certificate needs `dbdatakit service install` again, and a certificate renewed by autoenrollment
  needs its key's access given again.

Recommendation: A while the front follows renewals by itself; B if the owner prefers the smaller rights over that.

### CTRHOST-P62: how the host's program in the keeper's VM moves to a new release (awaiting the owner)

The host's program in the VM comes from the seed disk the VM was made with. On Windows, the services' images are upgraded from the console (the
host in the VM fetches the release from its `releases` address), and `dbdatakit upgrade` is refused, since the host in the VM upgrades on its
command line only with its own service stopped. Nothing moves the host's program in the VM to a new release.

Example: `build-1` was installed with release 2026.12.20.0900. The administrator upgrades the services to 2027.1.10.0900 from the console. The
host in the VM still runs 2026.12.20.0900, and keeps answering the services through its host API version.

- **A. `dbdatakit upgrade --release <zip> [--release-file <file>]... [--load-images <archive>]...` on Windows, with the service stopped.** The
  keeper writes a new seed disk; at the VM's next boot the seed installs the new program and loads the images, then runs
  `dbdatakit upgrade --images` before the host starts, keeping the way back as on Linux. `dbdatakit upgrade rollback` on Windows starts the VM
  with the host's service held back, runs the rollback through the channel and puts the previous program back from a copy the seed keeps. It works
  without access to the `releases` address. The seed's upgrade runs at every keeper's VM, on Linux too.
- **B. The host fetches its own program with the release** when the console asks for an upgrade, keeps the old one as the way back and restarts
  itself. It works the same on Linux and in the VM, and needs the `releases` address.
- **C. As built:** the program in the VM changes only when the VM is made again; a host API version keeps older hosts working with newer images.

Recommendation: A, since the primary target is a Windows VM that may not reach the releases address, and it is the keeper's upgrade the task
named. It is not built: the way back changes what the seed does at every boot, which the owner decides first.

## Needs from other subjects

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `.github/workflows/sandbox-wslc.yml`, `Directory.Packages.props` (a reverse proxy library).
