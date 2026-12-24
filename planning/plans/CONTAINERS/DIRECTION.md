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
- **A host service.** One small program runs outside the service containers, from its own image: on Linux under Docker or rootful Podman, kept
  running by the platform's restart policy; on Windows inside the VM keeper's Linux VM on Hyper-V, behind a small Windows service (`docs/vm-keeper.md`).
  It starts, stops and upgrades the service containers and the sandboxed runs, gives each container its own key, and writes their lifecycle
  events to the system log. Everything else it does, it finds by asking the console. It is versioned apart from the services' images, and every upgrade of
  the host is a handover from its running image to the release's. An end user sees it as DbDataKit: the program `dbdatakit`, the Windows service
  DbDataKit. The docs call it "the host service".
- **A Windows front.** On Windows the host service also serves the services' web endpoints through HTTP.sys, which is part of Windows: it answers
  on the machine's addresses, serves the TLS certificate from the machine's certificate store, signs people in with Windows (Kerberos, and NTLM where
  a browser falls back to it), sees the real client address, and forwards each request to its container over loopback with a signed header that names
  the client address and, after a Windows sign-in, the person and their group SIDs. It is a few hundred lines in the host service, not IIS.
- **The same Linux on both platforms.** On Windows every container runs in the keeper's VM, so the services and the runs share one Linux VM and talk
  over container networking and Unix sockets, as they do under Docker on Linux.
- **A Windows ODBC proxy.** Windows-only ODBC drivers (and every 32-bit driver) are read through a proxy that runs as a Windows service outside the
  containers. It is the Gateway's 32-bit worker made into a read-only service that joins the suite as a trusted suite peer, built for x64 and for x86. It moves data only: no end user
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

- `dbdatakit`: the host service. The Windows service and the event-log source are named DbDataKit.
- `dbdatakit-console`, `dbdatakit-workspace`, `dbdatakit-runner`, `dbdatakit-gateway`: the four services, inside their images.
- `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32`: the ODBC proxy on Windows.

## Installs

- **First target: one machine.** The host service and the four service containers on one Linux or Windows machine. Installs over several machines
  use the same images and come next.
- **Linux:** `install.sh` installs the host from its image: the machine's command `/usr/local/bin/dbdatakit` and the host's container, which the
  platform's restart policy keeps running. No systemd unit is installed.
- **Windows:** Scoop installs the host's package, and `dbdatakit service install` makes the keeper's VM and registers the Windows service DbDataKit,
  which starts the VM and serves the front (`docs/host-service.md`, "On Windows, in the VM keeper's VM"). The machine needs Hyper-V: Windows on
  hardware, or a Windows VM with nested virtualization. The ODBC proxy installs on any Windows that .NET supports, with no VM, and joins the suite
  by a join token like any other trusted suite peer (TRUST).
- **Gone:** the MSI, `dbdatakit-full`, the per-service installs of the four services (`install.sh` and `install.ps1 -InstallService` for each
  service), and their per-service Windows and systemd hosting. The shared service code stays for the ODBC proxy, the one program of the suite that
  runs on Windows itself.
- **Offline installs** are not a target now. Loading an image from a file can come later.

## Where data lives

- **On a host folder, mounted into the container:** configuration (`server.yaml` and the like) and backups. People edit and copy them with ordinary
  tools: `/etc/dbdatakit/<service>/`, on Linux and inside the keeper's VM on Windows. The host service checks each folder's owner and access list
  before it mounts it and reports the result on the console's posture page. A host folder holds configuration and backups only, never a secret or
  state.
- **On a volume per service (ext4 in the VM):** state engines' files, the Workspace's git workspaces, the Runner's packages, DuckDB files, caches and
  the service's own sockets. Docker or Podman keeps a named volume per service; in the keeper's VM the volumes are on the VM's data disk.
- **Run folders:** each sandboxed run gets a volume of its own, and the host brokers it, the same way on both platforms (owner, 2026-12-06): the
  caller sends the run's inputs through its endpoint and the host copies them in; each package version's shared files are a read-only volume the
  host made and sealed once; the run's first process is the relay, whose frames the host carries to the caller; the host hands the outputs back.
  The host copies a run's files with `tar` run in the run's container as the run's user, before its command starts and after it ends, and fills a
  package version's volume once with a container of its own (owner, 2026-12-07).
  A running container cannot be given a new mount, so this is how a Runner in a container reaches a run that starts after it. A socket in a per-run
  host folder cannot be reached from another container (the spike's CI run, 2026-12-06).
- **The state database** is SQL Server or PostgreSQL: an external server, or a container the host starts, with a login per service
  (`docs/state-logins.md`). SQLite is no longer a service's state engine; it stays for local, single-process uses (Sync's run state, an author's job
  tests, Build's local results), which a production state never is (owner, 2026-12-06). Development in Claude cloud sessions uses their installed PostgreSQL.
- **The keeper's VM** keeps `/var/lib/docker` and `/var/lib/dbdatakit` on a data disk of its own, which an upgrade of the VM's system keeps and a
  backup copies (`docs/vm-keeper.md`).

## Security

- **Separation between services.** Each service runs as its own user ID, with its own volume, its own key and its own endpoint on the host. Only the
  pairs that call each other in `docs/architecture.md` ("Who calls whom") share a container network. A service's local admin channel stays inside its
  own container.
- **Keys.** The host service protects one master key (a root-only file, or sealed to the machine's TPM; in the keeper's VM, to the VM's virtual TPM),
  derives a key for each service from it, and gives each container only its own, through that container's endpoint and never in an environment
  variable. The secret store already wraps its keys with a protector (`IKeyProtector`); the new protector asks the host. The master key has a backup
  and a rotation, through the console's key backup (BACKUPRESTORE).
- **The host API.** Each container reaches the host through an endpoint of its own, so the endpoint names the caller: a Unix socket inside the
  container. The host starts a relay process in each container through Docker's or Podman's exec; the relay serves the socket and carries its
  frames over the process's standard streams (the framing of `DbDataKit.Sandbox.Relay`) (owner, 2026-12-06), and carries connections opened from
  either end, so one relay per container serves both directions (owner, 2026-12-07).
  What each may ask is fixed: every service its own key; the Runner and the Workspace sandboxed runs; no container starts, stops, upgrades or reads
  the logs of another. The console's answers are data the host checks, never commands it runs.
  The spike's CI run checked this transport (S25, 2026-12-06, [SPIKE.md](SPIKE.md)): the host told two containers apart by the relay that carried
  each call, whatever the call claimed, and a run with no network, on its own volume, reached the Runner's socket inside the Runner's container.
- **Service containers** start with every capability dropped, a read-only root and `no-new-privileges`, no platform socket and only their own
  mounts. The images carry no setuid or setgid file (the spike's base image had 13). The host service watches each container's memory and restarts
  one over its budget.
- **Sandboxed runs share the machine with the services**, on Linux and in the keeper's VM on Windows. The first release accepts this (owner,
  2026-12-06) and contains it: a key per service, a run image with its own user, a volume per run, and no keytab, ticket cache or `KRB5*` variable
  in a run. The stance is security by default with reasonable opt-outs an administrator decides: where a default such as a fresh volume per run
  costs too much for work that runs often, an administrator can choose another way (CTRSANDBOX, "Runs that start often"). gVisor is used when the
  administrator installed it, in the keeper's VM too, and is optional.
- **ACLs and the event log** stay for the two Windows programs, the host's Windows service and the ODBC proxy. The host's Windows service writes
  the host's journal from the VM, with the containers' starts, stops, crashes and image changes, to its event-log source.
- **Kerberos.** The keytab holds AES keys only, never the RC4 key (it is the NT hash). It is a secret like a password, kept in the vault (OPENBAO),
  written only to memory-backed storage when used, and every read is audited. A ticket cache belongs to a whole process, so a process signs in as
  one account; the Runner can give each task process its own ticket cache, never the keytab.
- **The ODBC proxy** listens with mutual TLS: a caller presents its suite certificate, and the signed policy decides which group may read which
  source (TRUST). It runs one parsed `SELECT` with ODBC's read-only access mode, and the source's login is the real limit. Each read is audited with
  the calling service and the run or person. A container in the keeper's VM reaches the proxy on the Windows machine's address, as a container on
  another machine would.

## Windows: the keeper's VM

On Windows the suite runs in the VM keeper's Linux VM on Hyper-V, with the unchanged Linux host and the same containers as on any Linux machine
(`docs/vm-keeper.md`; the findings are in [VM-SPIKE.md](VM-SPIKE.md)). wslc, which the spike and the lab tried first ([SPIKE.md](SPIKE.md),
[WSL-REPORT.md](WSL-REPORT.md)), is parked until Microsoft releases a stable version (`planning/PARKED.md`, "wslc, paused until Microsoft releases a
stable version"): in the lab, a killed process, an image loaded into a live session or many connections to a published port left a session that
only a restart of Windows ended.

## Upgrades

- An upgrade pulls the new images, pinned by digest. The host checks the release's metadata and digests itself; the console may only ask for a
  release.
- Before the new image's first start, which migrates the state, the host keeps a way back: a SQL Server database snapshot when the service has a
  database of its own, otherwise a snapshot of BACKUPRESTORE's backup set (a dump or a copy of the database on PostgreSQL). A rollback restores it
  with the old image.
- The host service and the images are loosely coupled: an image works with the host service's current and previous versions. The host API is a
  frozen format in `docs/formats.json` once it settles. The first release need not be final; the aim is a host service that seldom needs a feature.
- The host itself upgrades by a handover from its running image to the release's host image, with a way back, on Linux and in the keeper's VM
  (`docs/host-service.md`, "Upgrade to a release").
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

- the shared service code (Windows service registration, `ServiceProvisioner`, the event-log source), for the ODBC proxy;
- DPAPI key protection (`DbDataKit.Secrets.Windows`), for the programs that run on Windows itself;
- the access-list code of the startup library, for the proxy;
- the Gateway's 32-bit worker (`DbDataGateway.Worker`), which becomes the proxy, and the SSAS executor (`DbDataKit.Semantic.Ssas`), which the
  proxy runs, each with its tests and the Windows CI jobs that run them (`semantic-ssas`); between CTRIMAGE-5 and the proxy, 32-bit ODBC sources and
  SSAS have no path from the containers, a gap the owner accepts as long as nothing is lost for good;
- the AD CS enroller (`DbDataKit.Hosting.Certificates.Windows`), for the certificates open design;
- the sandbox launcher's request checks (`SandboxRequestCheck`), unchanged inside the host service;
- the Windows sign-in code (`WindowsSignIn`, the Gateway's Negotiate path), which the front and the keytab path call.

What the plan retires and defers, subject by subject, is in [PHASES.md](PHASES.md).

## Later

- Native AOT for the proxy, so no 32-bit .NET runtime is deployed.
- SMB file connections from the containers through `libsmbclient`, signed in with a Kerberos account.
- Kerberos constrained delegation (S4U) for BI tools reading as the person.
- gMSA accounts, with the host service reading the managed password and refreshing the keytab.
- Installs over several machines, documented as the second target.
- Automatic upgrades, and offline installs.

## Text for protected files

Tasks write here what a protected file (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`, the `product-docs` skill) should say, under the
file's name, instead of editing it. CODECLEANUP-12 copies it into those files in one change for the owner's approval.

### docs/architecture.md, "Planned architecture changes"

- **Planned.** The four services will run from images built on one Linux base image, one image per service with its own user, under a host
  service that runs from its own image: on Linux under Docker or rootful Podman, on Windows in the VM keeper's Linux VM on Hyper-V. The host service
  starts, stops and upgrades the containers and the sandboxed runs, gives each container its own key, and upgrades itself by a handover to the
  release's host image; on Windows its Windows service also serves the services' web endpoints through HTTP.sys, with Windows sign-in and the
  machine's certificates. The MSI, `dbdatakit-full` and the per-service installs are being removed; SQLite is no longer a state engine. Windows-only
  ODBC drivers are read through the ODBC proxy, a read-only Windows service and the one program of the suite that runs on Windows itself; it joins
  the suite like any other trusted suite peer, and the console configures it. Every peer joins the suite by a join token and gets a certificate from the
  suite's signer; every call between peers is mutual TLS under one signed policy (TRUST).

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
