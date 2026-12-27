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
  own runs as the program of the service its first word names (`dbdatakit runner secret set ...`), else as `dbdatakit-console`, with the words in
  that service's container, and the host prints the answer cleaned of control characters; the console, the Runner and the Workspace answer `secret
  set|list|delete|check` (and the console `user invite`) on a local channel in their volume, and `--recovery` opens the files of a stopped service
  (`docs/host-service.md`, "What each container may ask", "Versions of the host API", "Other commands through the console", "A service's own commands"). It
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
  (`docs/vm-keeper.md`, "Upgrading the host's release"); `windows-host-hyperv` moves the host to a second release and back.
  The release
  has a win-x64 zip beside the Linux one, and a Scoop manifest installs it with the Linux zip, `SHA256SUMS`, `release.sigstore.json` and `images.json`
  beside the program (`DbDataHost/dist.json`; `docs/install.md`, "On Windows"); `dbdatakit service install` takes that release when it is given none,
  and `windows-host-scoop` installs the package, makes the VM and reaches the console through the front.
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
| CTRHOST-29 | **The keeper's VM stops on a Hyper-V like the target's.** On GitHub's `windows-2025` runners (Azure VMs running Hyper-V nested), Hyper-V left the keeper's VM between running and off for 3 to 10 minutes after its guest shut down, once Hyper-V sockets had been opened to the guest; with the channel over TCP the stops are clean on the runners and in the lab (`docs/vm-keeper.md`, "What a Windows VM needs from its machine"). Left: the same count of stops of `DbDataHost/tests/check-vm.ps1` on Hyper-V nested in a Windows VM on VMware ESXi, the primary target, and on Hyper-V on hardware; a hang there, with no Hyper-V socket opened, is a second cause the runners and the lab did not show. Why not now: no runner or lab VM runs on ESXi; the nested Linux VM is the default path and the owner has the more thorough testing come with the implementation | none | S | the counts of clean stops over repeated runs of `check-vm.ps1` on ESXi and on hardware are in `docs/vm-keeper.md` (checked by hand, since no runner is either) |
| CTRHOST-31 | **The nested Windows hypervisor in the lab, the changes not tried.** The lab's baseline is counted (`docs/vm-keeper.md`, "The test-domain lab"). Left, each counted the same way (`check-vm.ps1` repeated): the VM's Hyper-V integration services (Shutdown, Heartbeat, Guest Service Interface) off one at a time; `HYPERV_MODE=passthrough` in `lab.conf` and the host's kernel and QEMU at Ubuntu's newer series; `srv1` with UEFI and a virtual TPM, virtualization-based security running with memory integrity, then off. Needs the owner for the kernel and QEMU (sudo). Why not now: the nested Linux VM is the default path, the lab's baseline is stable, and the owner has the more thorough testing come with the implementation | CTRHOST-29 | M | the lab's counts for each change are in `docs/vm-keeper.md` and the lab's settings that help are in `lab.conf` (checked by hand in the lab, since no runner can run it) |
| CTRHOST-37 | **A snapshot with the Windows release** (owner, 2026-12-22). After the host's run from its image and the Windows release, both merged (the snapshot carries the host's own image, from which `install.sh` and the keeper's VM run the host: owner, 2026-12-22): a dry run of a suite snapshot from `dev` (`gh workflow run suite-release.yml --ref dev -f snapshot=true -f dry_run=true`; the last suite release run on `dev`, 2026-12-15, failed, and since then the old install paths were removed, the host image added and the Windows zip was added), its failures fixed, then the snapshot itself, published with the Windows zip, its Scoop manifest and the services' images. The services' images must be public for a machine to pull them without signing in (CTRIMAGE-17) | none | S | a snapshot of `dev` is published with the Windows zip and its Scoop manifest, and its dry run and its run are green |
| CTRHOST-39 | Serving groups upgrade rolling, draining first, by image under the host service: one instance of a group at a time is drained, upgraded and serving again before the next. Why not now: waits for the first stable release and TESTING-5 | TESTING-5 | L | the servers suite upgrades a two-instance group with a query running; no query fails; the second instance waits for the first |
| CTRHOST-40 | **gVisor in the keeper's VM.** The seed disk (`docs/vm-keeper.md`, "The seed disk") carries gVisor's `runsc` with its pinned hash, and the seed installs it and registers it with the VM's container platform with `--host-uds=open`, as `install-gvisor.sh` does on Linux, so a Windows install's sandboxed runs use it by default (the host runs its runs on `runsc` where it is registered, `docs/host-service.md`, "gVisor") | none | S | the keeper's VM job in CI runs a sandboxed run under `runsc` in a VM made by `dbdatakit service install` |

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

### CTRHOST-P70: the containers' AppArmor profile on Podman on Ubuntu (awaiting the owner)

An administrator on Ubuntu with rootful Podman sets `network: gateway`. The host starts the egress sidecar, then the console gives the workspace a
new outbound list. The sidecar has to stop the workspace's DNS server (dnsmasq) and start one with the new list. With `no-new-privileges`, which
the host sets on every container, Podman on Ubuntu runs each process under its own profile stacked on the profile of its runtime, crun, and the
process carries the label `containers-default-0.66.0//&crun`. Podman's profile allows a signal only to the label `containers-default-0.66.0`, so
it refuses every signal between two processes of the same container. The old DNS server keeps answering with the old list, and the host's log
says:

```
The egress sidecar could not put its settings in force (exit code 1): dbdatakit-egress: the workspace's DNS server (process 135) did not end within 10 seconds (kill: /usr/local/bin/dbdatakit-egress: 211: kill: Permission denied /usr/local/bin/dbdatakit-egress: 217: kill: Permission denied; its label containers-default-0.66.0//&crun (mixed), apply's containers-default-0.66.0//&crun (mixed))
```

The refusal is not limited to the sidecar or to the gateway network. On CI's runner (Podman 5.7 on Ubuntu 26.04), a plain container started with
`no-new-privileges` and nothing else refused a main process ending its own child with SIGTERM, an exec ending a process an earlier exec started,
and SIGKILL. The kernel's log names the rule: `operation="signal" profile="containers-default-0.66.0" ... denied_mask="send" signal=term
peer="containers-default-0.66.0//&crun"`. Every container the host and the sandbox launcher start has `no-new-privileges`: the service
containers, the state container (`Shared/src/DbDataKit.Host/HostStateServer.cs`), the host's runs (`Shared/src/DbDataKit.Host/HostRuns.cs`) and
the sandbox launcher's run containers (`Shared/src/DbDataKit.Sandbox/ISandboxContainers.cs`). So on Podman on Ubuntu a Runner cannot end a task's
process when the task is cancelled or goes over its memory limit (`Shared/src/DbDataKit.Runner.Limits/MemoryWatchdog.cs`), and a service cannot
end a child process it started (`Shared/src/DbDataKit.Hosting.Children/ChildProcessHost.cs`). Podman's own stop of a container works. Without
`no-new-privileges` the profile is not stacked and every signal works. Podman 5.6 in a Fedora container (quay.io/podman/stable:v5.6), on a
kernel without AppArmor, does not refuse; it also accepts `apparmor=unconfined`.

- **A (built):** on Podman the host starts the sidecar with `apparmor=unconfined`. Every other security option stays: every capability dropped
  but NET_ADMIN, `no-new-privileges`, a read-only root, the platform's seccomp profile. A removes a layer from the one container that parses outside
  DNS answers and holds NET_ADMIN. AppArmor does not guard the firewall (NET_ADMIN does), so a compromised dnsmasq could open every service's way
  out with or without the profile; what is lost is AppArmor's refusal of mount, ptrace and raw `/proc` writes, which Podman's masked and read-only
  `/proc` and `/sys` paths and the dropped capabilities also guard. A does nothing for the other containers.
- **D (recommended; tried by hand on CI's runner, runs 160868143402, 160876972194 and 160887720447):** a profile of our own,
  `dbdatakit-container`, is loaded on the machine, and on Podman, where AppArmor is enabled, the host starts every container with
  `apparmor=dbdatakit-container`. The profile keeps Podman's rules and allows signals between the container's own processes under both labels
  (`peer=dbdatakit-container` and `peer="crun//&dbdatakit-container"`), and signals from crun to the container. crun still stacks its profile on
  top (`crun//&dbdatakit-container (mixed)`); every signal within the container worked, with `no-new-privileges`, with the sidecar's options and
  without, and `podman stop` ended each container at once. It fixes the sidecar and every other container. Costs: the profile is ours to keep in
  step with Podman's, and an upgrade that changes it must reload it. The keeper's VM (Fedora CoreOS, Docker, SELinux) is not affected and gets no
  profile.
  - Where AppArmor is enabled: Podman's API says so (`host.security.apparmorEnabled` in `/libpod/info`). Without AppArmor, Podman refuses a named
    profile: `apparmor profile "dbdatakit-container" specified, but Apparmor is not enabled on this system` (Podman 5.6 in a Fedora container,
    through the CLI and through the API), so the host sets the option only where Podman reports AppArmor enabled.
  - What `dbdatakit check` tests: from inside the host's container it creates a short container with `apparmor=dbdatakit-container` through the
    socket, and reports Podman's error when the profile is not loaded. Podman checks that a named profile is loaded before it starts the container;
    that error has not been seen on a machine yet.
  - Who loads the profile. The host runs in its own container with no `apparmor_parser`, no CAP_MAC_ADMIN and no securityfs, the install puts no
    program or unit on the machine (`docs/host-service.md`, "Install it on Linux"), and upgrades run in the host's container.
    - D1 (recommended): `install.sh` writes `/etc/apparmor.d/dbdatakit-container` and loads it with `apparmor_parser -r` where AppArmor is enabled.
      The machine then holds one file of ours, which "Install it on Linux" has to name next to "the install puts no program and no systemd unit
      on the machine". The system's own AppArmor service loads the file again at each boot. An upgrade that changes the profile needs `install.sh`
      again.
    - D2: the host's container gets CAP_MAC_ADMIN, `/sys/kernel/security` and `apparmor_parser`, and loads the profile at each start and upgrade.
      Upgrades need nothing more, and the host's container gains a privilege that changes the machine's security policy, which every other
      container is denied.
- B: keep Podman's profile, and on a list change the host replaces the sidecar instead of signalling inside it. Every service's connections out
  drop for a moment, and the firewall's sets start empty, so a connection to an address a service resolved before the change is dropped until it
  looks the name up again. B does nothing for the other containers.
- C: keep Podman's profile, and start the new DNS server on another port, with the firewall sending port 53 to it; the old one stays running,
  unused, until the sidecar is next replaced. Each list change leaves one idle process behind. C does nothing for the other containers.
- E: a DNS server that rereads its list from a file without a signal, for example CoreDNS with its `reload` plugin. It needs a different server and
  a new image, with its own way to fill the firewall's sets. E does nothing for the other containers.
- F: start the containers on Podman without `no-new-privileges`. Every signal works under Podman's own profile, and a setuid program in a container
  could again gain privileges. Not recommended.
- Signalling from outside the container does not work. The platform's kill call reaches only the container's first process, and dnsmasq's SIGHUP
  rereads its hosts files but not its `address=` and `nftset=` lines, and is a signal all the same.

Recommendation: D with D1, because the refusal also stops the Runner and the services from ending their own processes on Podman on Ubuntu, which
A leaves broken, and D1 keeps the host's container without a privilege over the machine's security policy. A, which is built, stays until D is
built; D then replaces `apparmor=unconfined` with the profile. Until then, `docs/host-service.md` tells an administrator on such a machine to use
Docker to run tasks.

## Needs from other subjects

- TESTING-5: two Gateway instances behind a balancer in CI, before CTRHOST-39.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `Directory.Packages.props` (a reverse proxy library).
