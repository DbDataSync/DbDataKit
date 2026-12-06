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
| CTRHOST-1 | The host service on Linux, as the program `dbdatakit`: it starts the service containers this machine runs (Docker or Podman) with fixed options (every capability dropped, a read-only root, `no-new-privileges`, no platform socket, only the service's own host folder and volume, a network shared only by the pairs that call each other), checks their health, restarts a container that stops, checks each host folder's owner and mode before it mounts it, and can start a PostgreSQL or SQL Server container for state with a login per service, or names an external server; it passes each service its state settings (INSTALLER-21); the host joins each service it starts to the console with a join token it asks the console for; `install.sh` installs it as one systemd unit | CTRIMAGE-2, CTRIMAGE-6 | M | an install test on Linux installs with `install.sh`, the four services answer their health checks and join the console, and a test reads each container's options back |
| CTRHOST-2 | The host service on Windows with wslc: it runs under a virtual account; the session on `C:\ProgramData\DbDataKit\WslcData` with Full Control for that account only and the antivirus exclusion for its `.vhdx` files where Defender is used; a volume per service made with `WslcCreateSessionVhdVolume`, owned by the service image's user; each host folder's access list checked before it is mounted, the result on the console's posture page; the WSL version checked against the tested one at start; each container's memory watched and a container over its budget restarted (wslc limits only the whole session); after a crash, a session whose name stays taken is waited for, then `WSLService` restarted; the session never turns on host loopback; Scoop calls the program's service-install command. A SQL Server or PostgreSQL container in wslc is offered for development and test only | CTRHOST-1, CTRIMAGE-1 | M | a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks |
| CTRHOST-3 | The host API's endpoint per container and the key per service: each container gets a socket of its own from the host, mounted only into it, so the endpoint names the caller; the host keeps one master key (DPAPI on Windows; a root-only file, or `systemd-creds` with a TPM, on Linux), derives a key for each service from it and gives each container only its own through its endpoint, never in an environment variable; a new `IKeyProtector` in the services asks for it; the master key is backed up and rotated with the console's key backup | CTRHOST-1 | M | a test starts a service container that opens its secret store with its key, and the key is on no file and in no variable inside the container; a test checks that the Gateway's container cannot open the Runner's store and is refused the Runner's key |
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

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `.github/workflows/sandbox-wslc.yml`, `Directory.Packages.props` (a reverse proxy library).
