# CONTAINERS: direction

The design behind the plan [CONTAINERS](../CONTAINERS.md), and the text that waits for the protected files. The tasks are in the subjects
[CTRIMAGE](../../CTRIMAGE.md), [CTRHOST](../../CTRHOST.md), [CTRSANDBOX](../../CTRSANDBOX.md), [ODBCPROXY](../../ODBCPROXY.md) and
[KERBEROS](../../KERBEROS.md). The review of this direction, and the owner's answers it folds in, is [REVIEW.md](REVIEW.md); the phases and what the
plan adds, retires and defers is [PHASES.md](PHASES.md); the spike that proves it is [SPIKE.md](SPIKE.md).

## Why

Less to develop, test and deploy, and more security and consistency: one way to install and run the four services on Linux and on Windows, in place
of an MSI, per-service installs and per-service Windows and systemd hosting; and every service separated from the others by its own account, key,
volume and endpoint, as it is today, with containers in place of operating-system accounts as the main boundary.

## Where the suite is going

- **One base image, one image per service.** A base image holds every file of the four services and every native part they need (DuckDB, the Build
  library, Bun, the Linux ODBC drivers, krb5). Each service has its own image built on it, with its own unprivileged `USER` (its own user ID) and its
  own entry point: `dbdatakit-console`, `dbdatakit-workspace`, `dbdatakit-runner`, `dbdatakit-gateway`. Sandboxed runs use a minimal runtime image of
  their own, with its own user and none of the services' programs. The image layers are shared, so four service images cost little more to pull
  than one.
- **A host service.** One small program runs outside the containers: a systemd service with Docker or Podman on Linux, a Windows service with wslc on
  Windows. It starts, stops and upgrades the service containers and the sandboxed runs, gives each container its own key, and writes their lifecycle
  events to the system log. Everything else it does, it finds by asking the console. It is versioned apart from the images and is meant to change
  rarely. An end user sees it as DbDataKit: the program `dbdatakit`, the service or unit DbDataKit. The docs call it "the host service".
- **A Windows front.** On Windows the host service also serves the services' web endpoints through HTTP.sys, which is part of Windows: it answers
  on the machine's addresses, serves the TLS certificate from the machine's certificate store, signs people in with Windows (Kerberos, and NTLM where
  a browser falls back to it), sees the real client address, and forwards each request to its container over loopback with a signed header that names
  the client address and, after a Windows sign-in, the person and their group SIDs. It is a few hundred lines in the host service, not IIS.
- **The same Linux on both platforms.** On Windows every container runs in one wslc session, so the services and the runs share one Linux VM and talk
  over container networking and Unix sockets, as they do under Docker on Linux.
- **A Windows ODBC proxy.** Windows-only ODBC drivers (and every 32-bit driver) are read through a proxy that runs as a Windows service outside the
  containers. It is the Gateway's 32-bit worker made into a paired, read-only service, built for x64 and for x86. It moves data only: no end user
  connects to it, and no Sync target writes through it. It also reads SSAS with ADOMD.NET, which runs only on Windows (owner, 2026-12-06). The x64 and x86 builds run as two services of the same code, unless one service with a 32-bit
  child process proves simpler.
- **Kerberos from a keytab.** A service account's password is turned into a keytab of AES keys inside the suite. The containers sign in to SQL
  Server, PostgreSQL and HTTP with it, and on Linux the console and the Gateway accept people's Windows sign-in with it (an SPN registered on the
  account) and read their groups from LDAP. SMB from the containers (`libsmbclient`) comes later.

## Windows sign-in stays

Windows sign-in for people is kept on both platforms; it is not removed without a conversation with the owner.

- **Windows:** the front signs the person in through HTTP.sys and passes the person's user principal name and group SIDs to the service in the
  signed header. The service trades it for a session the way the shared sign-in controller trades a negotiated Windows identity today. NTLM works
  where it works today.
- **Linux:** the console and the Gateway accept Kerberos tickets for an SPN registered on the service account (`setspn -S HTTP/<name> <account>`,
  done once by a domain administrator), from the keytab KERBEROS-2 makes, and read the person's groups with an LDAP (GSSAPI) bind. NTLM is not
  offered on Linux.
- No native Windows install is removed before the front signs people in with Windows (CTRIMAGE-5 depends on CTRHOST-8).

## Program names

- `dbdatakit`: the host service. The Windows service, the systemd unit and the event-log source are named DbDataKit.
- `dbdatakit-console`, `dbdatakit-workspace`, `dbdatakit-runner`, `dbdatakit-gateway`: the four services, inside their images.
- `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32`: the ODBC proxy on Windows.

## Installs

- **First target: one machine.** The host service and the four service containers on one Linux or Windows machine. Installs over several machines
  use the same images and come next.
- **Linux:** `install.sh` installs the host service as one systemd unit.
- **Windows:** Scoop installs globally from an elevated prompt, then calls the program's own service-install command, through the shared service
  code that Scoop installs already use. The install makes the Windows firewall rules for the front's ports. The host service needs a Windows
  version with wslc (Windows Server 2022 or 2025, Windows 11). The ODBC proxy installs on any Windows that .NET supports, with no wslc, and pairs
  with a console on another machine.
- **Gone:** the MSI, the per-service installs of the four services (`install.sh` and `install.ps1 -InstallService` for each service), and their
  per-service Windows and systemd hosting. The shared service code stays for the host service and the proxy.
- **Offline installs** are not a target now. Loading an image from a file already exists in the wslc code and can come back later.

## Where data lives

- **On a host folder, mounted into the container:** configuration (`server.yaml` and the like) and backups. People edit and copy them with ordinary
  tools: `C:\ProgramData\DbDataKit\<service>\` on Windows, `/etc/dbdatakit/<service>/` on Linux. The host service checks each folder's owner and
  access list before it mounts it, since a service inside its container cannot judge a Windows access list, and reports the result on the console's
  posture page. On wslc a host folder is a `virtiofs` mount that the container sees as root with mode 777, about ten times slower than a volume for
  small files: it holds configuration and backups only, never a secret or state.
- **On a volume per service (ext4 in the VM):** state engines' files, the Workspace's git workspaces, the Runner's packages, DuckDB files, caches and
  the service's own sockets. A folder shared from Windows is slow for many small files, and a socket in it does not reach Windows. On wslc a volume is
  made with `WslcCreateSessionVhdVolume`, owned by the service image's user; Docker on Linux uses a named volume per service.
- **Run folders:** each sandboxed run gets a volume of its own, and the host brokers it, the same way on both platforms (owner, 2026-12-06): the
  caller sends the run's inputs through its endpoint and the host copies them in; each package version's shared files are a read-only volume the
  host made and sealed once; the run's first process is the relay, whose frames the host carries to the caller; the host hands the outputs back.
  The host copies a run's files with `tar` run in the run's container as the run's user, before its command starts and after it ends, and fills a
  package version's volume once with a container of its own (owner, 2026-12-07).
  A running container cannot be given a new mount, so this is how a Runner in a container reaches a run that starts after it. On wslc a 256 MiB volume takes about 0.27 s to make and 0.1 s to remove, and a run
  with its own volume about 0.7 s; a socket in a per-run host folder cannot be reached from another container (the spike's CI run, 2026-12-06).
- **The state database** is SQL Server or PostgreSQL: an external server, or a container the host starts, with a login per service
  (`docs/state-logins.md`). SQLite is no longer a service's state engine; it stays for local, single-process uses (Sync's run state, an author's job
  tests, Build's local results), which a production state never is (owner, 2026-12-06). Development in Claude cloud sessions uses their installed PostgreSQL.
- **wslc's data folder:** `C:\ProgramData\DbDataKit\WslcData`, passed to the session, Full Control for the host service's account only, its `.vhdx`
  files excluded from antivirus scanning.

## Security

- **Separation between services.** Each service runs as its own user ID, with its own volume, its own key and its own endpoint on the host. Only the
  pairs that call each other in `docs/architecture.md` ("Who calls whom") share a container network. A service's local admin channel stays inside its
  own container.
- **Keys.** The host service protects one master key (DPAPI on Windows; a root-only file, or `systemd-creds` where the machine has a TPM, on Linux),
  derives a key for each service from it, and gives each container only its own, through that container's endpoint and never in an environment
  variable. The secret store already wraps its keys with a protector (`IKeyProtector`); the new protector asks the host. The master key has a backup
  and a rotation, through the console's key backup (BACKUPRESTORE).
- **The host API.** Each container reaches the host through an endpoint of its own, so the endpoint names the caller: a Unix socket inside the
  container on both platforms. The host starts a relay process in each container (through Docker's or Podman's exec on Linux, through wslc's process
  calls on Windows); the relay serves the socket and carries its frames over the process's standard streams (the framing of
  `DbDataKit.Sandbox.Relay`) (owner, 2026-12-06). On Windows this is needed: a Windows program cannot connect to a socket in the VM, and host
  loopback stays off. On Linux the host's socket could be mounted instead, but the relay is used there too, so every Linux CI run tests the path
  Windows depends on (owner, 2026-12-07).
  What each may ask is fixed: every service its own key; the Runner and the Workspace sandboxed runs; no container starts, stops, upgrades or reads
  the logs of another. The console's answers are data the host checks, never commands it runs.
  The spike's CI run checked this transport in a wslc session with host loopback off, and the same code under Docker on Linux (S25, 2026-12-06,
  [SPIKE.md](SPIKE.md)). The host told two containers apart by the relay that carried each call, whatever the call claimed. A relay started in
  about 0.1 s, and a call through it took about 2 ms on wslc once its connection was open. 64 MiB passed at 85 MiB/s on wslc and at 270 MiB/s under
  Docker. A run with no network, on its own volume, reached the Runner's socket inside the Runner's container. The host carried the run's
  connections from the run's relay to a second relay in the Runner's container, because a relay channel carries connections opened from one end
  only. The relay will carry connections opened from either end, so one relay per container serves both directions (owner, 2026-12-07; CTRHOST-13). On wslc the host's steps for one run (its volume, its container and relay, copying its inputs in, taking its outputs back, removing it)
  took about 1.2 s beside the run's own command, and the run's calls to the Runner about 3 ms each.
- **Service containers** start with every capability dropped, a read-only root and `no-new-privileges` where the platform sets them, no platform
  socket and only their own mounts. wslc sets none of the three: a container there has a seccomp filter, no AppArmor label and `no_new_privs` unset,
  so the images carry no setuid or setgid file (the spike's base image had 13). wslc limits memory and CPU only for the whole session, and a
  container that took more than the session's memory was not stopped, so the host service watches each container's memory and restarts one over its
  budget.
- **Sandboxed runs share the VM with the services on Windows.** An escape from a run reaches the VM that holds the services, where today it reaches a
  VM that holds only runs. The first release accepts this (owner, 2026-12-06) and contains it: a key per service, a run image with its own user, a folder
  per run, and no keytab, ticket cache or `KRB5*` variable in a run. A separate wslc session for runs is later hardening. The stance is security by default with reasonable opt-outs an administrator decides: where a
  default such as a fresh volume per run costs too much for work that runs often, an administrator can choose another way (CTRSANDBOX, "Runs that
  start often"). On Linux gVisor is used when
  the administrator installed it, and is optional; wslc cannot run it.
- **ACLs and the event log** stay for the two Windows programs, the host service and the proxy. The host service runs under a virtual account,
  not LocalSystem, and writes the containers' starts, stops, crashes and image changes to its event-log source.
- **Kerberos.** The keytab holds AES keys only, never the RC4 key (it is the NT hash). It is a secret like a password, kept in the Runner's or the
  Gateway's secret store, written only to memory-backed storage when used, and every read is audited. A ticket cache belongs to a whole process, so a
  process signs in as one account; the Runner can give each task process its own ticket cache, never the keytab.
- **The ODBC proxy** listens with TLS and a pinned certificate. A caller holds a credential per group and source that the console signs but cannot
  use itself. It runs one parsed `SELECT` with ODBC's read-only access mode, and the source's login is the real limit. Each read is audited with the
  calling service and the run or person.
- **The wslc VM's limits:** no sysctl, no kernel modules, no raw devices (so no TPM inside), and no connection from Windows to a Unix socket in the
  VM. The host reaches the containers over loopback TCP or through wslc's own process and file calls.
- **No host loopback.** wslc's host loopback setting lets a container reach every TCP listener on the Windows host, including those bound to
  127.0.0.1 only (the spike reached 29 of 29: RDP, SMB, WinRM among them). The session does not turn it on. A container reaches the ODBC proxy on the
  machine's own address over TLS, as a container on another machine would.

## wslc on Windows

- **Support:** the mode the suite uses (the container API, from a Windows service) is supported for production (the owner's research, 2026-12-06;
  Microsoft's WSL FAQ recommends the container API for production apps). WSL is pinned to a version the suite has tested and staged like any other
  dependency.
- **Networking (the owner's findings):** a container reaches the host by a host name wslc provides; ports are published with the usual options and
  need Windows firewall rules made by hand; DNS resolves through the Windows host and reaches the domain's names; all outside traffic goes through
  wslc's user-space network stack (Consommé), whose limits fit these uses. The front makes the client address and LAN-facing ports a matter of HTTP.sys,
  not of wslc's port publishing.
- **What the spike's CI run found (2026-12-06, no domain):** the session runs from a Windows service under a virtual account in session 0; each
  container runs as its image's user; a volume made with an owner belongs to that user, is closed to the other service's user and keeps its data
  across a session restart. The containers do **not** survive a restart of the host service's process, so an upgrade of the host service restarts
  the services: the host service is kept small and upgraded rarely. After the process is killed, the session's name can stay taken for two minutes or
  more (`0x800700B7`); `wsl --shutdown` does not free it and does not end the session, a restart of `WSLService` does (the session's end is seen
  within a second). The lab later showed that waiting and restarting `WSLService` do not recover it (below). A port published by wslc shows the container wslc's gateway
  (169.254.73.254), not the client, which the front's signed header answers. The front worked: Negotiate passed the user and their groups, forged
  headers were refused, HTTP/2 and gRPC passed, at 170 to 350 MiB/s on the same machine. The details are in [SPIKE.md](SPIKE.md) on the spike's
  branch.
- **What the lab found (test domain, wslc 3.0.5 and 3.1.0, 2026-12-15 and 16).** The spike ran on a Windows Server 2025 member of the test domain; the
  details and numbers are in [SPIKE.md](SPIKE.md), "What the lab found (domain)", "wslc 3.0.5 and 3.1.0 compared (lab)" and "What this means for the
  host service (from the lab)". What changes the plan:
  - A session starts at boot with nobody signed in, six seconds after Windows, and is ready in 12 seconds.
  - **A killed process can leave its session stuck for good.** In a session that has been in use, the new process never gets the name back (about 57
    attempts in 7 minutes, then the same), the old session's worker stays alive and `WSLService` cannot stop, so waiting and restarting it do not
    recover; only a restart of Windows did (5 of 5 on 3.0.5, 4 of 5 on 3.1.0). CTRHOST-2 tries other remedies in the lab and, when none works, tells the
    administrator that Windows must be restarted.
  - **WSL comes from its MSI.** On Windows Server 2025 `wsl.exe --install` fails, both Windows features it needs are off, and `winget` fails to open its
    index; the host service's install turns the features on and installs the tested MSI.
  - Published ports listen on the host's loopback only, so other machines come in through the front. A container reaches the host through the
    session's host name and not through the host's own name. wslc does not limit one container's memory inside the session.
  - Windows sign-in through the front works from another machine with Kerberos through the machine account's `HOST` SPN, with the person's groups and
    their address passed on.
  - wslc 3.1.0 removes the two-minute block when `WSLService` restarts and changes nothing else measured; it is a pre-release.
- **Still to prove:** several days running (a 4.8-hour soak on 3.1.0 had no unanswered sample and no change of session); the Negotiate endpoint with
  LDAP under wslc (S20 and S21; the spike has no setting for the LDAP server, KERBEROS-3 and KERBEROS-5 carry it); and the recovery after a crash
  (CTRHOST-2).

## Upgrades

- An upgrade pulls the new images, pinned by digest. The host checks the release's metadata and digests itself; the console may only ask for a
  release.
- Before the new image's first start, which migrates the state, the host keeps a way back: a SQL Server database snapshot when the service has a
  database of its own, otherwise a snapshot of BACKUPRESTORE's backup set (a dump or a copy of the database on PostgreSQL). A rollback restores it
  with the old image.
- The host service and the images are loosely coupled: an image works with the host service's current and previous versions. The host API is a
  frozen format in `docs/formats.json` once it settles. The first release need not be final; the aim is a host service that seldom needs a feature.
- Automatic upgrades come later.

## Development

- The services stay ordinary .NET programs. `dotnet build`, `dotnet test` and `scripts/dev-instance.sh` run them as processes from the checkout, as
  today. No service code depends on running in a container: paths, sockets and keys come from configuration.
- State in development and tests is PostgreSQL: the cloud session's installed PostgreSQL, or a container from `testenv`, and SQL Server from
  `testenv`.
- Windows development runs in WSL, with the checkout in the distro's own file system (`~/src/DbDataKit`), not under `/mnt/c`.
- The images are built by CI and by the install tests, and by a developer only to test an image.

## Removing what this replaces

Code, plans and tests that only serve the old install paths are removed as the new paths land; the order does not matter as long as nothing needed
later is removed (owner, 2026-12-06). Each removal task names the tasks and documents it voids. Kept through the removals, because later work uses it:

- the shared service code (Windows service and systemd registration, `ServiceProvisioner`, the event-log source), for the host service and the
  proxy;
- DPAPI key protection (`DbDataKit.Secrets.Windows`), for the master key;
- the access-list code of the startup library, for the host service's folder checks and the proxy;
- the Gateway's 32-bit worker (`DbDataGateway.Worker`), which becomes the proxy, and the SSAS executor (`DbDataKit.Semantic.Ssas`), which the
  proxy runs, each with its tests and the Windows CI jobs that run them (`semantic-ssas`); between CTRIMAGE-5 and the proxy, 32-bit ODBC sources and
  SSAS have no path from the containers, a gap the owner accepts as long as nothing is lost for good;
- the AD CS enroller (`DbDataKit.Hosting.Certificates.Windows`), for the certificates open design;
- the sandbox launcher's request checks (`SandboxRequestCheck`), unchanged inside the host service;
- the Windows sign-in code (`WindowsSignIn`, the Gateway's Negotiate path), which the front and the keytab path call.

What the plan retires and defers, subject by subject, is in [PHASES.md](PHASES.md).

## Later

- Native AOT for the proxy and the host service, so no 32-bit .NET runtime is deployed.
- A separate wslc session for sandboxed runs.
- SMB file connections from the containers through `libsmbclient`, signed in with a Kerberos account.
- Kerberos constrained delegation (S4U) for BI tools reading as the person.
- gMSA accounts, with the host service reading the managed password and refreshing the keytab.
- Installs over several machines, documented as the second target.
- Automatic upgrades, and offline installs.

## Text for protected files

Tasks write here what a protected file (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`, the `product-docs` skill) should say, under the
file's name, instead of editing it. CTRHOST-7 copies it into those files in one change for the owner's approval.

### docs/architecture.md, "Planned architecture changes"

- **Planned.** The four services will run from images built on one Linux base image, one image per service with its own user, under a host
  service: a systemd service with Docker or Podman on Linux, a Windows service with wslc on Windows. The host service starts, stops and upgrades the
  containers and the sandboxed runs and gives each container its own key; on Windows it also serves the services' web endpoints through HTTP.sys, with
  Windows sign-in and the machine's certificates. The MSI and the per-service installs are being removed; SQLite is no longer a state engine.
  Windows-only ODBC drivers are read through an ODBC proxy, a read-only Windows service that the console pairs and configures.

### docs/architecture.md, other sections that change when the plan lands

- "The four services": the programs are `dbdatakit-console`, `dbdatakit-workspace`, `dbdatakit-runner` and `dbdatakit-gateway`; `dbdatakit` is the
  host service. "Installing" describes the host service and the images.
- "State, backups and shared formats": SQL Server or PostgreSQL; no SQLite.
- "Who calls whom": the Runner reads a Windows-only or 32-bit ODBC driver through the ODBC proxy, not through the Gateway.
- "How our code calls our code": the 32-bit ODBC worker leaves the list of separate processes; the host service and the ODBC proxy are programs of
  their own.

### planning/ROLES.md, "Plans"

- A plan may have a folder `planning/plans/<NAME>/` beside its file, holding its design (`DIRECTION.md`) and the text its tasks propose for
  protected files. The plan's file keeps the shape `scripts/plan_status.py` reads.

### CLAUDE.md

- The folder table: the four products' rows name their programs `dbdatakit-<service>`, and a row for the host service and the ODBC proxy is added
  where their code lands.
- "Build and test": the state suites run on SQL Server and PostgreSQL only.
- The test engines' list of `testenv` profiles gains `samba-ad` (the test domain: a Samba AD domain controller, realm `DBKIT.TEST`; Kerberos on
  10088, LDAP on 10389), with `eval "$(testenv/testenv.sh env ...)"` giving its `DBDATAKIT_TEST_SAMBA_AD_*` variables (added by CTRIMAGE-1).
