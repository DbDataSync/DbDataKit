# CTRHOST: the host service

## Goal

One small program, versioned apart from the service images, runs on Linux from an image of its own, and on Windows as a Windows service that keeps
the VM the Linux host runs in. It starts, stops and upgrades the service
containers, gives each container its own key through an endpoint of its own, writes their lifecycle to the system log and finds every other command
through the console. On Windows it also serves the services' web endpoints through HTTP.sys, with Windows sign-in, the machine's certificates and the
real client address. An end user sees it as DbDataKit: the program is `dbdatakit`, the Windows service is named DbDataKit, and so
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
  and `dbdatakit state reset <service>` makes that password again when the two no longer match (`docs/host-service.md`, "The state database"). `install.sh --system` installs it from its release's host image
  (`images.json`'s `host`): it writes `/etc/dbdatakit/host.yaml` from the release's `images.json`, the machine's command `/usr/local/bin/dbdatakit`, and
  starts the host's own container, which the platform's restart policy keeps running (no systemd unit and no program on the machine); by default the
  file names the state container from the release's pinned PostgreSQL image, and `--state-database none` leaves the state to the administrator's own
  server and the host not started. The machine needs Docker or rootful Podman only (`docs/host-service.md`, "Install it on Linux" and "The host in
  its own image"; CI's
  `images` job runs `DbDataHost/tests/check-install.sh`, which also runs a Build package's task on the Runner with its connections in the
  Runner's catalog and their logins in its secret store). `dbdatakit upgrade
  --images` upgrades the host and the services to a release's images with a way back, the host by a handover to the release's host image (a copy of the state database on PostgreSQL, a snapshot on SQL Server, the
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
  Windows service starts it in front of the keeper's VM (below).
- The host on Windows with its services in the keeper's VM (`docs/host-service.md`, "On Windows, in the VM keeper's VM"): `host.yaml` with
  `platform: vm` (`C:\ProgramData\DbDataKit\host.yaml`) takes only `folders`, `watch_seconds` and `front`; `dbdatakit service install` makes the
  VM from the options of `vm create` and registers the Windows service DbDataKit (LocalSystem, the event-log source DbDataKit), which starts the
  VM, reads the front's plan from the host inside (`dbdatakit front show`, `host-front-plan`), serves the front at the VM's address, and shuts the
  VM down within a bound when it stops. `status` and `upgrade` are answered on Windows; every other command passes through the keeper's channel,
  with secrets asked on Windows without echo. `dbdatakit logs <service>` prints a service's output on Linux and, passed through, on Windows.
  `dbdatakit upgrade --release` on Windows moves the host image and the services in the VM to a release whose files are on the machine,
  through a new seed disk the host applies at its next start by a handover with a way back, and `upgrade rollback` hands back to the host image of
  before
  (`docs/vm-keeper.md`, "Upgrading the host's release"); `windows-host-hyperv` moves the host to a second release and back. The service tells the
  host in the VM the thumbprints of the certificates the front serves (`dbdatakit front served`, `host-front-certificates`), which the configuration
  report gives the console, so its join command for a machine names the front's certificate and a join pinned to it is accepted. The release
  has a win-x64 zip beside the Linux one, and a Scoop manifest installs it with the Linux zip, `SHA256SUMS`, `release.sigstore.json` and `images.json`
  beside the program (`DbDataHost/dist.json`; `docs/install.md`, "On Windows"); `dbdatakit service install` takes that release when it is given none,
  and `windows-host-scoop` installs the package, makes the VM and reaches the console through the front. The VM runs the sandboxed runs on
  gVisor: the Linux zip carries gVisor's files, the seed registers `runsc` with the VM's Docker and a unit registers it again at each boot
  (`docs/vm-keeper.md`, "gVisor"); `dbdatakit status` says what the runs run on, and the VM checks require gVisor.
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
- The sandbox launcher `dbdatakit-sandbox` runs as a service beside a Runner or a Workspace that runs outside a host container: it holds the
  Docker or Podman socket on Linux, starts the runs' containers and tells its callers apart by their account (`docs/sandbox.md`). Under the host
  service the host starts the runs itself (`docs/host-service.md`, "Sandboxed runs"). The launcher on wslc is built and parked with wslc
  (`planning/PARKED.md`, "wslc, paused until Microsoft releases a stable version").
- The console's program is `dbdatakit-console`, and no program takes the name `dbdatakit`: it is kept for the host service.
- The shared service code installs Windows services and systemd units (`ServiceProvisioner`, `DbDataKit.Hosting.Systemd`). Its Windows service
  code is for the programs that run on Windows itself, the host service and the ODBC proxy; the application services never install as a service of
  the machine. The application services and the standalone sandbox launcher still reference the systemd library; whether it goes depends on whether
  the standalone launcher stays.
- The secret store wraps its keys with `IKeyProtector`; every service picks it with `KeyProtectors.ForService`: the host's key (kind 4) in a
  container the host started, DPAPI on Windows otherwise.
- The shared sign-in controller trades a negotiated Windows identity for a session (`docs/suite-listeners-and-auth.md`, "Windows sign-in");
  `DbDataKit.Web` reads a certificate HTTP.sys serves (`OwnCertificate`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRHOST-25 | The gateway network on rootful Podman. On Linux with Docker 28 or later it is built (`docs/host-service.md`, "The gateway network"). Left: rootful Podman, a supported platform that runs the suite with the relay (low priority, owner 2026-12-23: kept for parity with Docker; the Podman machine design for Windows is gone, since Windows runs the suite in the keeper's VM), which the host refuses with `network: gateway` today, since Podman's Docker-compatible API has none of the bridge options the gateway network is made with (netavark's static routes, `podman network create --route 0.0.0.0/0,<sidecar>` with `--opt no_default_route=1`, are the likely way: the host would make Podman's networks through its own API). The gateway network on wslc is parked with wslc (`planning/PARKED.md`, "wslc, paused until Microsoft releases a stable version"). | none | M | `GatewayNetworkDockerTests` runs on rootful Podman too and passes there |
| CTRHOST-29 | **The keeper's VM stops on a Hyper-V like the target's.** On GitHub's `windows-2025` runners (Azure VMs running Hyper-V nested), Hyper-V left the keeper's VM between running and off for 3 to 10 minutes after its guest shut down, once Hyper-V sockets had been opened to the guest; with the channel over TCP the stops are clean on the runners and in the lab (`docs/vm-keeper.md`, "What a Windows VM needs from its machine"). Left: the same count of stops of `DbDataHost/tests/check-vm.ps1` on Hyper-V nested in a Windows VM on VMware ESXi, the primary target, and on Hyper-V on hardware; a hang there, with no Hyper-V socket opened, is a second cause the runners and the lab did not show. Why not now: no runner or lab VM runs on ESXi; the nested Linux VM is the default path and the owner has the more thorough testing come with the implementation | none | S | the counts of clean stops over repeated runs of `check-vm.ps1` on ESXi and on hardware are in `docs/vm-keeper.md` (checked by hand, since no runner is either) |
| CTRHOST-31 | **The nested Windows hypervisor in the lab, the changes not tried.** The lab's baseline is counted (`docs/vm-keeper.md`, "The test-domain lab"). Left, each counted the same way (`check-vm.ps1` repeated): the VM's Hyper-V integration services (Shutdown, Heartbeat, Guest Service Interface) off one at a time; `HYPERV_MODE=passthrough` in `lab.conf` and the host's kernel and QEMU at Ubuntu's newer series; `srv1` with UEFI and a virtual TPM, virtualization-based security running with memory integrity, then off. Needs the owner for the kernel and QEMU (sudo). Why not now: the nested Linux VM is the default path, the lab's baseline is stable, and the owner has the more thorough testing come with the implementation | CTRHOST-29 | M | the lab's counts for each change are in `docs/vm-keeper.md` and the lab's settings that help are in `lab.conf` (checked by hand in the lab, since no runner can run it) |
| CTRHOST-37 | **A snapshot with the Windows release** (owner, 2026-12-22). After the host's run from its image and the Windows release, both merged (the snapshot carries the host's own image, from which `install.sh` and the keeper's VM run the host: owner, 2026-12-22): a dry run of a suite snapshot from `dev` (`gh workflow run suite-release.yml --ref dev -f snapshot=true -f dry_run=true`; the last suite release run on `dev`, 2026-12-15, failed, and since then the old install paths were removed, the host image added and the Windows zip was added), its failures fixed, then the snapshot itself, published with the Windows zip, its Scoop manifest and the services' images. The services' images must be public for a machine to pull them without signing in (CTRIMAGE-17) | none | S | a snapshot of `dev` is published with the Windows zip and its Scoop manifest, and its dry run and its run are green |
| CTRHOST-38 | A running service's own admin commands through its local channel: the console, the Runner and the Workspace get the local channel the Gateway has (`DbDataKit.Hosting.Local`, a socket in the service's volume); `secret` (the bootstrap and recovery secrets a service needs before it reaches the console: its state login, its TLS certificate's password; every other secret is set from the console, OPENBAO) and the console's `user invite` (which runs the operation `invite create`) call the running service through it; opening the files directly is `--recovery`, refused while the service runs; a host command runs a service's program with the given words in that service's container as its account, as the host runs the console's commands today (`docs/host-service.md`, "Other commands through the console"), so the channel never leaves the container and works on Windows, where nobody can `docker exec` into the keeper's VM | none | M | with the service running, `secret set` adds the value through the channel; a direct open while it runs is refused naming `--recovery`; a test runs `secret set` on the Runner through the host in its container |
| CTRHOST-39 | Serving groups upgrade rolling, draining first, by image under the host service: one instance of a group at a time is drained, upgraded and serving again before the next. Why not now: waits for the first stable release and TESTING-5 | TESTING-5 | L | the servers suite upgrades a two-instance group with a query running; no query fails; the second instance waits for the first |

## Open designs

### The front for Linux

On Linux the services listen on their own published ports, which see the client's address, and the identity home takes people's Windows sign-in
with one of the Gateway's Kerberos accounts (`docs/kerberos.md`, "Windows sign-in on Linux"). A front on Linux (a reverse proxy the host runs) would give one place for certificates and NTLM; not needed for the first
release.

### The host as a container

The host runs only from its image: `docs/host-service.md`, "The host in its own image", says how, what its container needs, the handover and what CI measured. The same image could later run on Kubernetes, starting the services as
pods through the Kubernetes API instead of the platform's socket; the host's work is written behind one interface for starting containers.

### The keeper's VM on Windows

Built: on Windows the suite runs in a Linux VM that the VM keeper makes on Hyper-V, with the unchanged Linux host inside it (`docs/vm-keeper.md`;
`docs/host-service.md`, "On Windows, in the VM keeper's VM"). The same keeper running the host in a WSL distribution is parked (`planning/PARKED.md`).

### A SQL Server state container

The host could start SQL Server as its state database, as it starts PostgreSQL (`state: { engine: sqlserver, image: ... }`, chosen at install with `--state-database sqlserver`). SQL Server has no administrator sign-in over a local socket without a password, and its image takes the `sa` password from a variable at its first start, which the host never uses; the host would set `sa`'s password another way (on standard input through `mssql-conf` before the first start, or derived from the master key), keep it or derive it again, and run `sqlcmd` with it. The image is about 1.5 GB. Not needed for the first release; until then SQL Server is an external server whose logins the administrator makes with `dbdatakit state grants`.

## Proposed decisions

### CTRHOST-P70: gVisor's files travel in the host's Linux zip (awaiting the owner)

A Windows administrator installs the suite with Scoop. Scoop downloads the Windows zip and the Linux zip; `dbdatakit service install` makes the
keeper's VM, and its sandboxed runs run on gVisor with no step of their own. For that, the Linux zip now carries `gvisor/`: `runsc`, the helpers
it starts from `gvisor-bin/` (`gvisor_sentry` among them; `runsc` alone refuses to start a container without them), their `SHA512SUMS`, runsc's
options and gVisor's licence, so the release redistributes gVisor's binaries under its Apache 2.0 licence. The zip grows from about 55 MB to
about 130 MB. Only a Windows install downloads it (`install.sh` on Linux runs the host from its image and does not fetch the zip).

- A (built): the Linux zip carries the files. The keeper checks them against the zip's `SHA512SUMS` (the zip itself is checked against the
  release's attestation) and puts them on the seed disk. One download, one attestation, and a release that raises gVisor's pin works with an
  older Windows program. Cost: 75 MB more for each Windows install.
- B: the release carries gVisor's archive as a file of its own (`gvisor.tar.bz2`, 85 MB), listed in `SHA256SUMS` and the attestation, which
  Scoop downloads beside the zips and the keeper puts on the seed. A Windows install downloads 10 MB more than with A, the archive carries files
  the VM does not use, and the guest must unpack bzip2.
- C: the host image carries the files, and the seed copies them out of it in the VM. No release file grows, but every Linux machine that runs the
  host pulls them in its image, and the image's native parts list (`dist/images/native-parts-host.txt`) gains eight files.

- D: no gVisor in the VM; its runs run on `runc`, and the host warns at each start.

Recommendation: A: it keeps the keeper's input to the one zip it already checks, and costs only the Windows download.

## Needs from other subjects

- TESTING-5: two Gateway instances behind a balancer in CI, before CTRHOST-39.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `Directory.Packages.props` (a reverse proxy library).
