# CTRHOST: the host service

## Goal

One small program, versioned apart from the images, runs outside the containers on Linux and on Windows. It starts, stops and upgrades the service
containers, gives each container its own key through an endpoint of its own, writes their lifecycle to the system log and finds every other command
through the console. On Windows it also serves the services' web endpoints through HTTP.sys, with Windows sign-in, the machine's certificates and the
real client address. An end user sees it as DbDataKit: the program is `dbdatakit`, the Windows service and the systemd unit are named DbDataKit, and so
is its event-log source. In the docs and planning it is "the host service". The overall design is the plan [CONTAINERS](plans/CONTAINERS.md) and its
[direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The sandbox launcher `dbdatakit-sandbox` already runs as a service, holds the Docker or Podman socket on Linux and the wslc session on Windows,
  starts containers, tells its callers apart by their account, has its own event-log source and installs with `install.sh` and Scoop. The host
  service grows from it.
- The console's host is the program `dbdatakit` today; CTRIMAGE-6 renames it `dbdatakit-console` so the host service can take `dbdatakit`.
- The shared service code installs Windows services and systemd units (`ServiceProvisioner`, `DbDataKit.Hosting.Systemd`).
- The secret store wraps its keys with `IKeyProtector`; `DbDataKit.Secrets.Windows` protects them with DPAPI in each service.
- The shared sign-in controller trades a negotiated Windows identity for a session (`docs/suite-listeners-and-auth.md`, "Windows sign-in");
  `DbDataKit.Web` reads a certificate HTTP.sys serves (`OwnCertificate`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRHOST-1 | The host service's program and library on Linux: `Shared/src/DbDataKit.Host` and the program `dbdatakit` (folder `DbDataHost/`), growing from the sandbox launcher, which keeps working until CTRIMAGE-5; its settings file (which services this machine runs, the image digests) as an open format in `docs/formats.json` with its row in `docs/ui-editors.md`; it starts the service containers (Docker or Podman) behind the platform interface with fixed options (every capability dropped, a read-only root, `no-new-privileges`, no platform socket, only the service's own host folder and volume, a network shared only by the pairs that call each other), checks their health, restarts a container that stops, adopts the containers already running after the host itself restarts (on wslc they do not survive, so there it starts them again), and checks each host folder's owner and mode before mounting it. It writes the host service's product doc and its section of `docs/install.md` | CTRIMAGE-3, CTRIMAGE-6 | M | a test starts the services through the host on Docker and reads each container's options back; a stopped container is restarted; a restarted host adopts the running containers |
| CTRHOST-9 | The host joins the services it starts: it runs `dbdatakit-console setup invite <product>` inside the console's container (the command opens the console's state), writes the join request into the service's host folder, and the console calls the service back on its container-network name | CTRHOST-1, INSTALLER-18 | S | a test: the host starts the console and a Runner, and the Runner is joined with nothing typed |
| CTRHOST-10 | State through the host: an external SQL Server or PostgreSQL named in the host's settings, or a PostgreSQL or SQL Server container the host starts; a login per service; each service's login and its password handled as CTRHOST-P1 decides, never in a variable or a file | CTRHOST-3, INSTALLER-21 | M | a test starts the four services on a state container the host made, each with its own login; a second test on an external PostgreSQL |
| CTRHOST-11 | The install on Linux: `install.sh` installs the host service as one systemd unit from its release (CTRIMAGE-10) and the images by digest | CTRHOST-1, CTRHOST-9, CTRIMAGE-10 | M | an install test on Linux installs with `install.sh`, and the four services answer their health checks and join the console |
| CTRHOST-12 | The protected files' text for phase 1, for the owner's approval: CLAUDE.md's SQLite and program-name lines, its folder table's row for the host service and `DbDataSandbox/`, and `testenv`'s `samba-ad` profile | CTRIMAGE-8, CTRIMAGE-6, CTRHOST-1 | S | the owner approves the pull request, and `scripts/checks.py` passes |
| CTRHOST-2 | The host service on Windows with wslc: it runs under a virtual account; the session on `C:\ProgramData\DbDataKit\WslcData` with Full Control for that account only and the antivirus exclusion for its `.vhdx` files where Defender is used; a volume per service made with `WslcCreateSessionVhdVolume`, owned by the service image's user; each host folder's access list checked before it is mounted, the result on the console's posture page; the WSL version checked against the tested one at start; each container's memory watched and a container over its budget restarted (wslc limits only the whole session); after a crash, a session whose name stays taken is waited for, then `WSLService` restarted; the session never turns on host loopback; Scoop calls the program's service-install command. A SQL Server or PostgreSQL container in wslc is offered for development and test only | CTRHOST-1, CTRIMAGE-12 | M | a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks |
| CTRHOST-3 | The host API's endpoint per container and the key per service: each container reaches the host through an endpoint of its own, over the transport CTRHOST-P2 chooses, behind an interface in the services, so the endpoint names the caller; the host keeps one master key (DPAPI on Windows; a root-only file, or `systemd-creds` with a TPM, on Linux), derives a key for each service and gives each container only its own, never in an environment variable; in the services a new `IKeyProtector` kind (4) wraps the key ring with the derived key, chosen by a setting that names the endpoint, in place of the eight places that pick a protector by operating system; the host exports and imports its master key, for BACKUPRESTORE-2; the host API is registered in `docs/formats.json` as an open format (CTRHOST-5 freezes it) | CTRHOST-1, CTRIMAGE-11 | M | a test starts a service container that opens its secret store with its key, and the key is on no file and in no variable inside the container; a test checks that the Gateway's container cannot open the Runner's store and is refused the Runner's key |
| CTRHOST-8 | The Windows front: the host service listens through HTTP.sys on the machine's addresses for each service's web endpoints (the console, the Gateway's public, Flight SQL and management listeners, the Workspace's and the Runner's management listeners), serves the certificate named for each address from the machine's certificate store, signs people in with Windows (Negotiate: Kerberos, and NTLM where a browser falls back to it), and forwards each request to its container over loopback with a header signed with the service's key that names the client address and, after a Windows sign-in, the person's user principal name and group SIDs; WebSockets, HTTP/2 and gRPC pass through. A service trusts the header only when its signature checks; the shared sign-in controller trades it for a session as it trades a negotiated identity today; the audit records the client address. The install makes the firewall rules for the front's ports. HTTP.sys's kernel-mode Negotiate decrypts tickets with the machine's account, so each name the front answers on has its `HTTP/<name>` SPN on the computer account (the machine's own name is covered by its `HOST` SPN), not on the service account whose keytab the containers use | CTRHOST-2, CTRHOST-3, APPHOSTING-5 | M | a Windows test signs in with Windows through the front and gets a session with the person's groups; the audit names the client's address; a request to a container's loopback port with no valid header is not signed in; a Flight SQL query passes through the front |
| CTRHOST-4 | Upgrades by image: the host checks a release's metadata and image digests itself (the console may only ask for a release), keeps a way back before the new image's first start (a SQL Server database snapshot when the service has a database of its own, otherwise BACKUPRESTORE's backup set, a dump or a copy of the database on PostgreSQL), and a rollback restores it with the old image | CTRHOST-1 | M | a test upgrades a service to a newer image that migrates its state, then rolls back, and the old image starts on the restored state, on SQL Server with a snapshot and on PostgreSQL; a release whose digest does not match is refused |
| CTRHOST-5 | The host API versioned: the calls between the host and the images (key, runs, health, logs) are a format in `docs/formats.json`, and an image works with the host's current and previous versions; what each container may ask is fixed (every service its own key; the Runner and the Workspace sandboxed runs; no container starts, stops, upgrades or reads the logs of another); any other command the host is given is asked of the console, whose answer is data the host checks, never a command it runs | CTRHOST-3 | M | a test runs an image against the previous host version; a test of the call matrix refuses the Gateway's container a run and another container's logs; a command the host does not know is answered through the console |
| CTRHOST-6 | The event log and the host's commands: the host writes each container's start, stop, crash and image change to its event-log source (the journal on Linux); `config show`, `config backup` and `logs` read a service's host folder and output | CTRHOST-2 | S | tests of each command, and a test that a crashed container's entry is written |
| CTRHOST-7 | The plan's waiting text copied into the protected files (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`) in one change for the owner's approval, and the plan's direction file reduced to what is still open | every other task of the plan CONTAINERS | S | the owner approves the pull request, and `scripts/checks.py` passes |

## Open designs

### The front for Linux

On Linux the services listen on their own published ports, which see the client's address, and the console and the Gateway accept Windows sign-in
with a keytab (KERBEROS-5). A front on Linux (a reverse proxy the host runs) would give one place for certificates and NTLM; not needed for the first
release.

## Needs from other subjects

- APPHOSTING-5: the Gateway trusts a forwarded client address only from a listed proxy; behind the front every request arrives from the host.
- KERBEROS-5: the Gateway and the console accept the front's signed Windows identity through the same path as a keytab sign-in on Linux.
- `docs/ui-editors.md`: a row for the host service's own settings (which services a machine runs, the image digests, the front's addresses and
  certificates), added with CTRHOST-1.

## Proposed decisions

### CTRHOST-P1: who makes a service's state login and its password (default, awaiting the owner)

**Context.** Each service has a login of its own on the state database (`docs/state-logins.md`), and its password belongs in the service's own
secret store. Today the administrator makes the login (`state grants` prints the statements) and no password passes through the suite. Under the
host service nothing may pass through an environment variable or a file, and a service's secret store opens only with the key the host gives it
(CTRHOST-3).

**Scenario.** Lena installs the suite on a Linux machine with no database server. The host service starts a PostgreSQL container for state. The
Runner needs a login and a password before its first start, and Lena has never seen either.

**Options.**

1. The host makes the logins and their passwords for a state container it starts (it holds the container's administrator password, generated at
   its first start), and for an external server whose administrator login the administrator gave the host once; it writes each password into the
   service's own secret store by running the service's `secret set` in its container, reading standard input, before the service's first start.
   Nothing is printed or written to a file.
2. The administrator always makes the logins (`state grants`), and gives each password once through the host's command, which passes it the same
   way as option 1.
3. Kerberos only (KERBEROS-3): no password for an external SQL Server or PostgreSQL that accepts the service's Kerberos account.

**Recommendation.** Option 1 for a state container the host starts, option 2 for an external server unless the administrator gives the host an
administrator login, and option 3 added with KERBEROS-3. A person never types a password for a state container, and the suite still makes nothing on
a server it was not given rights to.

### CTRHOST-P2: how a container reaches the host service (default, awaiting the owner)

**Context.** Each container asks the host for its key and the Runner and the Workspace ask it for runs, so the call starts in the container. On
Linux a Unix socket mounted only into that container names the caller. On Windows a program on Windows cannot connect to a Unix socket in the wslc
VM, and the host loopback stays off (it opens every listener on the host to the containers; the spike's CI run).

**Scenario.** The Runner's container starts on Windows and asks for its key. Its only way to Windows would be host loopback, which is off.

**Options.**

1. The service talks to a Unix socket inside its own container on both platforms. On Linux the host's socket is mounted there. On Windows the host
   starts a small relay process in each container through wslc's process calls, serving that socket and carrying its frames over the process's
   standard streams to the host (the framing of `DbDataKit.Sandbox.Relay`, which exists). The endpoint names the caller on both.
2. The host starts each service's process itself through the platform's process call, with the host API on its standard streams. It ties the
   service's lifetime and its output to that channel.
3. The host polls each container over a port it publishes. Calls cannot start in the container, which a run request needs.

**Recommendation.** Option 1: the services see one transport on both platforms, the caller's identity is the endpoint, and its Windows half reuses
the relay's framing. CTRIMAGE-11 (spike check S25) proves it before CTRHOST-3 is built.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `.github/workflows/sandbox-wslc.yml`, `Directory.Packages.props` (a reverse proxy library).
