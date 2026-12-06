# CONTAINERS: direction

The design behind the plan [CONTAINERS](../CONTAINERS.md), and the text that waits for the protected files. The tasks are in the subjects
[CTRIMAGE](../../CTRIMAGE.md), [CTRHOST](../../CTRHOST.md), [CTRSANDBOX](../../CTRSANDBOX.md), [ODBCPROXY](../../ODBCPROXY.md) and
[KERBEROS](../../KERBEROS.md).

## Where the suite is going

- **One image.** The console, the Workspace, the Runner and the Gateway run from one Linux container image. The configuration of each container
  says which service it runs. Every native part (DuckDB, the Build library, Bun, the Linux ODBC drivers, krb5, libsmbclient) is in that image.
- **A host service.** One small program runs outside the containers: a systemd service with Docker or Podman on Linux, a Windows service with wslc on
  Windows. It starts, stops and upgrades the service containers and the sandboxed runs, hands the containers the secret store's master key, and
  writes their lifecycle events to the system log. Everything else it does, it finds by asking the console. It is versioned apart from the image and
  is meant to change rarely. An end user sees it as DbDataKit: the program `dbdatakit`, the service or unit DbDataKit. The docs call it "the host
  service".
- **The same Linux on both platforms.** On Windows every container runs in one wslc session, so the services and the runs share one Linux VM and
  talk over container networking and Unix sockets, as they do under Docker on Linux.
- **A Windows ODBC proxy.** Windows-only ODBC drivers (and every 32-bit driver) are read through a proxy that runs as a Windows service outside the
  containers. It is the Gateway's 32-bit worker made into a paired, read-only service, built for x64 and for x86. It moves data only: no end user
  connects to it. The x64 and x86 builds run as two services of the same code, unless one service with a 32-bit child process proves simpler.
- **Kerberos from a keytab.** A service account's password is turned into a keytab of AES keys inside the suite. The containers sign in to SQL
  Server, PostgreSQL, HTTP and SMB with it.

## Program names

- `dbdatakit`: the host service. The Windows service, the systemd unit and the event-log source are named DbDataKit.
- `dbdatakit-console`, `dbdatakit-workspace`, `dbdatakit-runner`, `dbdatakit-gateway`: the four services, inside the image.
- `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32`: the ODBC proxy on Windows.

## Installs

- **First target: one machine.** The host service and the four service containers on one Linux or Windows machine. Installs over several machines
  use the same image and come next.
- **Linux:** `install.sh` installs the host service as one systemd unit.
- **Windows:** Scoop installs globally from an elevated prompt, then calls the program's own service-install command, through the shared service
  code that Scoop installs already use. The host service needs a Windows version with wslc (Windows Server 2025, Windows 11). The ODBC proxy installs
  on any Windows that .NET supports, with no wslc, and pairs with a console on another machine.
- **Gone:** the MSI, the per-service installs of the four services (`install.sh` and `install.ps1 -InstallService` for each service), and their
  per-service Windows and systemd hosting. The shared service code stays for the host service and the proxy.
- **Offline installs** are not a target now. Loading an image from a file already exists in the wslc code and can come back later.

## Where data lives

- **On a host folder, mounted into the container:** configuration (`server.yaml` and the like) and backups. People edit and copy them with ordinary
  tools: `C:\ProgramData\DbDataKit\<service>\` on Windows, `/etc/dbdatakit/<service>/` on Linux.
- **On a volume (ext4 in the VM):** state engines' files, the Workspace's git workspaces, the Runner's packages and run folders, DuckDB files, caches
  and the sockets. A folder shared from Windows is slow for many small files, and a socket in it does not reach Windows.
- **The state database** is SQL Server or PostgreSQL: an external server, or a container the host starts. A SQL Server or PostgreSQL container in
  wslc is for development and test only. SQLite is no longer a state engine.
- **Volumes on wslc:** at the host service's start the volume is created again and the directories are put in with the image user's UID and GID
  through a tar stream (`CopyTo`), so no container runs as root to fix permissions. Docker on Linux does the same with a named volume.
- **wslc's data folder:** `C:\ProgramData\DbDataKit\WslcData`, passed to the session, Full Control for the host service's account only, its `.vhdx`
  files excluded from antivirus scanning.

## Security

- **Sandboxed runs share the VM with the services.** On Windows the WSL VM's kernel is the boundary for now. A separate wslc session for runs (a
  second VM) is later hardening. On Linux gVisor is used when the administrator installed it, and is optional; wslc cannot run it.
- **The master key.** The host service protects one master key (DPAPI on Windows; a root-only file, or `systemd-creds` where the machine has a TPM,
  on Linux) and hands it to each container at its start. The secret store already wraps its keys with a protector (`IKeyProtector`); the new
  protector asks the host.
- **ACLs and the event log** stay for the two Windows programs, the host service and the proxy. The host service writes the containers' starts,
  stops, crashes and image changes to its event-log source.
- **Kerberos.** The keytab holds AES keys only, never the RC4 key (it is the NT hash). It is a secret like a password, and every read is audited.
  A ticket cache belongs to a whole process, so a process signs in as one account; the Runner can give each task process its own.
- **The wslc VM's limits:** no sysctl, no kernel modules, no raw devices (so no TPM inside), and no connection from Windows to a Unix socket in
  the VM. The proxy and the host reach the containers over loopback TCP with the pairing trust, or through wslc's own process and file calls.

## Upgrades

- An upgrade pulls the new image, pinned by digest. The host backs up the state before the new image's first start, since that start migrates it,
  and a rollback restores the backup with the old image.
- The host service and the image are loosely coupled: an image works with the host service's current and previous versions. The host API is a
  frozen format in `docs/formats.json` once it settles. The first release need not be final; the aim is a host service that seldom needs a feature.
- Automatic upgrades come later.

## Development

- The services stay ordinary .NET programs. `dotnet build`, `dotnet test` and `scripts/dev-instance.sh` run them as processes from the checkout, as
  today. No service code depends on running in a container: paths, sockets and the master key come from configuration.
- State in development and tests is a PostgreSQL or SQL Server container from `testenv`.
- Windows development runs in WSL, with the checkout in the distro's own file system (`~/src/DbDataKit`), not under `/mnt/c`.
- The image is built by CI and by the install tests, and by a developer only to test the image.

## Removing what this replaces

As soon as the first checks show the path works, code, plans and tests that only serve the old install paths are removed. Each removal task names the
tasks and documents it voids. The subjects this touches, left unchanged until the owner has reviewed this plan:

- INSTALLER: the MSI, the per-service installs and hosting, Docker Compose with one image per service (INSTALLER-26 becomes CTRIMAGE-2).
- SANDBOX: the launcher becomes part of the host service; SANDBOX-23 (a runtime image for wslc) becomes the one image; the relay for runs goes.
- The Gateway: the 32-bit worker becomes the proxy; the Gateway in the container keeps ODBC for Linux drivers.
- The state library: the SQLite engine and its tests.
- CLI: its open design "One program for every service, or one per service" proposed `dbdatakit <role> run`; it conflicts with the host service
  taking `dbdatakit` and with one program name per service, and is settled when the owner reviews this plan.
- CI: the Windows runs of the suites, the MSI jobs and the SQLite engine runs.

## Later

- Native AOT for the proxy and the host service, so no 32-bit .NET runtime is deployed.
- A separate wslc session for sandboxed runs.
- gMSA accounts, with the host service reading the managed password and refreshing the keytab.
- Installs over several machines, documented as the second target.
- Automatic upgrades, and offline installs.

## Text for protected files

Tasks write here what a protected file (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`, the `product-docs` skill) should say, under the
file's name, instead of editing it. CTRHOST-7 copies it into those files in one change for the owner's approval.

### docs/architecture.md, "Planned architecture changes"

- **Planned.** The four services will run from one Linux container image under a host service: a systemd service with Docker or Podman on Linux, a
  Windows service with wslc on Windows. The host service starts, stops and upgrades the containers and the sandboxed runs. The MSI and the
  per-service installs are being removed; SQLite is no longer a state engine. Windows-only ODBC drivers are read through an ODBC proxy, a Windows
  service that the console pairs and configures.

### planning/ROLES.md, "Plans"

- A plan may have a folder `planning/plans/<NAME>/` beside its file, holding its design (`DIRECTION.md`) and the text its tasks propose for
  protected files. The plan's file keeps the shape `scripts/plan_status.py` reads.

### CLAUDE.md

- (none yet)
