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
  `DbDataHost/tests/check-images.sh`). It does not yet give the services state or keys, or install itself as a unit. `docs/ui-editors.md` has the row `host-settings`; the
  front's addresses and certificates join it with CTRHOST-8.
- The sandbox launcher `dbdatakit-sandbox` already runs as a service, holds the Docker or Podman socket on Linux and the wslc session on Windows,
  starts containers, tells its callers apart by their account, has its own event-log source and installs with `install.sh` and Scoop. The host
  service grows from it.
- The console's program is `dbdatakit-console`, and no program takes the name `dbdatakit`: it is kept for the host service.
- The shared service code installs Windows services and systemd units (`ServiceProvisioner`, `DbDataKit.Hosting.Systemd`).
- The secret store wraps its keys with `IKeyProtector`; `DbDataKit.Secrets.Windows` protects them with DPAPI in each service.
- The shared sign-in controller trades a negotiated Windows identity for a session (`docs/suite-listeners-and-auth.md`, "Windows sign-in");
  `DbDataKit.Web` reads a certificate HTTP.sys serves (`OwnCertificate`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRHOST-10 | State through the host: an external SQL Server or PostgreSQL named in the host's settings, or a PostgreSQL or SQL Server container the host starts; a login per service. For a state container the host starts, the host makes the logins and their passwords itself; for an external server the administrator makes the logins (`state grants` prints the statements) and gives each password once through the host's command, or gives the host an administrator login once and the host makes them; either way the host writes each password into the service's own secret store by running the service's `secret set` in its container, reading standard input, before its first start, never through a variable or a file. A login with no password through a Kerberos account comes with KERBEROS-3 | CTRHOST-3, INSTALLER-21 | M | a test starts the four services on a state container the host made, each with its own login; a second test on an external PostgreSQL |
| CTRHOST-11 | The install on Linux: `install.sh` installs the host service as one systemd unit from its release (CTRIMAGE-10) and the images by digest; `dist/compose`, kept only as CI's way to start the images and join them, and its CI job are deleted, since this install test starts and joins the same services through the host | CTRIMAGE-10 | M | an install test on Linux installs with `install.sh`, and the four services answer their health checks and join the console; no file under `dist/compose` and no CI step that runs it remain |
| CTRHOST-12 | The protected files' text for phase 1, for the owner's approval: CLAUDE.md's SQLite and program-name lines, its folder table's row for the host service and `DbDataSandbox/`, and `testenv`'s `samba-ad` profile | none | S | the owner approves the pull request, and `scripts/checks.py` passes |
| CTRHOST-2 | The host service on Windows with wslc: it runs under a virtual account; the session on `C:\ProgramData\DbDataKit\WslcData` with Full Control for that account only and the antivirus exclusion for its `.vhdx` files where Defender is used; a volume per service made with `WslcCreateSessionVhdVolume`, owned by the service image's user; each host folder's access list checked before it is mounted, the result on the console's posture page; the WSL version checked against the tested one at start; each container's memory watched and a container over its budget restarted (wslc limits only the whole session); after a crash, a session whose name stays taken is waited for, then `WSLService` restarted; the session never turns on host loopback; the Gateway's `config/` repository in its host folder, which wslc shows as owned by root, is trusted with git's `safe.directory` for that one folder in the Gateway's container, checked first by a run of the spike on wslc; Scoop calls the program's service-install command. A SQL Server or PostgreSQL container in wslc is offered for development and test only | none | M | a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks |
| CTRHOST-3 | The host API's endpoint per container and the key per service: each container reaches the host through an endpoint of its own, a Unix socket inside its own container on both platforms, served by a relay process the host starts in the container (through Docker's or Podman's exec on Linux, through wslc's process calls on Windows) and carrying its frames over the process's standard streams with `DbDataKit.Sandbox.Relay`'s framing (each end speaks one version of it, carried in the Ready frame; this task decides whether the relay of a service container is mounted from the host or carried in the image, and if in the image, whether the host also speaks the framing's previous version), one path on both platforms so the Linux jobs test the path Windows depends on, behind an interface in the services, so the endpoint names the caller; the host keeps one master key (DPAPI on Windows; a root-only file, or `systemd-creds` with a TPM, on Linux), derives a key for each service and gives each container only its own, never in an environment variable; in the services a new `IKeyProtector` kind (4) wraps the key ring with the derived key, chosen by a setting that names the endpoint, in place of the eight places that pick a protector by operating system; the host exports and imports its master key, for BACKUPRESTORE-2; the host API is registered in `docs/formats.json` as an open format (CTRHOST-5 freezes it) | none | M | a test starts a service container that opens its secret store with its key, and the key is on no file and in no variable inside the container; a test checks that the Gateway's container cannot open the Runner's store and is refused the Runner's key |
| CTRHOST-8 | The Windows front: the host service listens through HTTP.sys on the machine's addresses for each service's web endpoints (the console, the Gateway's public, Flight SQL and management listeners, the Workspace's and the Runner's management listeners), serves the certificate named for each address from the machine's certificate store, signs people in with Windows (Negotiate: Kerberos, and NTLM where a browser falls back to it), and forwards each request to its container over loopback with a header signed with the service's key that names the client address and, after a Windows sign-in, the person's user principal name and group SIDs; WebSockets, HTTP/2 and gRPC pass through. A service trusts the header only when its signature checks; the shared sign-in controller trades it for a session as it trades a negotiated identity today; the audit records the client address. The install makes the firewall rules for the front's ports. HTTP.sys's kernel-mode Negotiate decrypts tickets with the machine's account, so each name the front answers on has its `HTTP/<name>` SPN on the computer account (the machine's own name is covered by its `HOST` SPN), not on the service account whose keytab the containers use | CTRHOST-2, CTRHOST-3 | M | a Windows test signs in with Windows through the front and gets a session with the person's groups; the audit names the client's address; a request to a container's loopback port with no valid header is not signed in; a Flight SQL query passes through the front |
| CTRHOST-4 | Upgrades by image: the host checks a release's metadata and image digests itself (the console may only ask for a release), keeps a way back before the new image's first start (a SQL Server database snapshot when the service has a database of its own, otherwise BACKUPRESTORE's backup set, a dump or a copy of the database on PostgreSQL), and a rollback restores it with the old image | none | M | a test upgrades a service to a newer image that migrates its state, then rolls back, and the old image starts on the restored state, on SQL Server with a snapshot and on PostgreSQL; a release whose digest does not match is refused |
| CTRHOST-5 | The host API versioned: the calls between the host and the images (key, runs, health, logs) are a format in `docs/formats.json`, and an image works with the host's current and previous versions; what each container may ask is fixed (every service its own key; the Runner and the Workspace sandboxed runs; no container starts, stops, upgrades or reads the logs of another); any other command the host is given is asked of the console, whose answer is data the host checks, never a command it runs | CTRHOST-3 | M | a test runs an image against the previous host version; a test of the call matrix refuses the Gateway's container a run and another container's logs; a command the host does not know is answered through the console |
| CTRHOST-6 | The event log and the host's commands: the host writes each container's start, stop, crash and image change to its event-log source (the journal on Linux); `config show`, `config backup` and `logs` read a service's host folder and output | CTRHOST-2 | S | tests of each command, and a test that a crashed container's entry is written |
| CTRHOST-7 | The plan's waiting text copied into the protected files (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`) in one change for the owner's approval, and the plan's direction file reduced to what is still open; the command examples in those files and in the product docs are revisited for the new architecture, since on an install the services' own programs are inside their containers and a person reaches their commands through the host service and the console, not by typing `dbdatakit-<service>` (owner, 2026-12-07) | every other task of the plan CONTAINERS | S | the owner approves the pull request, and `scripts/checks.py` passes |

## Open designs

### The front for Linux

On Linux the services listen on their own published ports, which see the client's address, and the console and the Gateway accept Windows sign-in
with a keytab (KERBEROS-5). A front on Linux (a reverse proxy the host runs) would give one place for certificates and NTLM; not needed for the first
release.

### The host as a container

The host service could itself run as a container image, given the Docker socket, so that a machine needs only Docker to install the suite. It would
do the same work as the systemd service: start the services' containers, join them, give each its own key and run sandboxed runs. It alone would hold
the socket, so no service container ever gets it. The same image would run on Kubernetes, starting the services as pods through the Kubernetes API
instead of the Docker socket. Not needed for the first release; the host's work is written behind one interface for starting containers, so a second
way of starting them can be added later.

## Proposed decisions

### CTRHOST-P6: the host's settings file and its defaults (default, awaiting the owner)

The administrator writes `/etc/dbdatakit/host.yaml` (`host/1`): `services` lists the services the machine runs, each with `image` and an optional
`publish`; `platform`, `folders` and `watch_seconds` are optional. Example: Ben lists `console` and `runner` with their digests and runs `dbdatakit
serve`; the console publishes 7800 with no `publish` line, the Runner nothing.

Options:

- (a) Built: an image must be pinned, by digest (`<name>@sha256:<digest>`) or, for an image built on the machine, by its id (`sha256:<id>`); a tag is
  refused. `publish` defaults to 7800 for the console and 7821 for the Gateway, and each port must be in the service's block. The file holds no
  environment variables and no other container option, so nothing in it can loosen a container.
- (b) A tag is taken too (`dbdatakit-runner:dev`), for development. The machine then runs whatever the tag points at, and a re-tag changes a service
  without a change to the file.
- (c) No `publish` default: the install writes every port. A hand-written file then needs the ports spelled out.

Recommendation: (a). A digest in the file is what an upgrade (CTRHOST-4) changes and checks, and a developer has the image id at hand.

### CTRHOST-P7: the networks between the service containers (default, awaiting the owner)

Each pair that calls each other in `docs/architecture.md` ("Who calls whom") gets a bridge network of its own: console-gateway, console-runner,
console-workspace and gateway-runner, made only when both services run on the machine. A service with no partner on the machine gets a network of
its own. Example: from the Workspace's container `nslookup console` answers and `nslookup gateway` does not.

Options:

- (a) Built: ordinary bridge networks, so every service also reaches the outside (the Runner its databases, the Workspace its package sources and
  git remotes, the Gateway its sources).
- (b) The pair networks internal (no route out), and an egress network only for the services that need one. Each service's outside reach is then a
  setting of its own, which the Workspace's planned outbound allow-list would use.

Recommendation: (a) now; (b) is a task of its own with the Workspace's allow-list, since it adds a setting and changes what each service may reach.

### CTRHOST-P8: what the host does with a container that stops or fails its health check (default, awaiting the owner)

The host looks at its containers every `watch_seconds` (5). Example: the Runner's process crashes at 10:00:00; the host starts it at once; it
crashes again at 10:00:02 and the host waits 5 seconds, then 10, 20 and on up to 5 minutes between starts; after 5 minutes of running, the next
crash is restarted at once again.

Options:

- (a) Built: a stopped container is started again with that backoff; a container that runs while its image's health check fails is reported
  (`dbdatakit status`: `running, unhealthy`) and left running. The platform's own restart policy is off, so the host behaves the same on wslc.
- (b) Also restart a container that stays unhealthy for a set time (say 3 minutes). A service that is slow to migrate its state on an upgrade
  could then be killed mid-migration.

Recommendation: (a). An unhealthy service is often waiting for its database, which a restart does not fix; the console's posture page can show it.

### CTRHOST-P9: the rules for a service's host folder (default, awaiting the owner)

Before it mounts `/etc/dbdatakit/<service>` at `/data`, the host checks it. Example: an administrator ran `mkdir /etc/dbdatakit/runner` as root
before the first start; the host does not start the Runner and says `belongs to the account 0, and the runner runs as 10103 ... Fix: chown
10103:10103 /etc/dbdatakit/runner && chmod 0700 /etc/dbdatakit/runner`.

Options:

- (a) Built: a missing folder is made, owned by the image's account, mode 0700. An existing one must be a folder (not a link), owned by the image's
  account, with no group write and nothing for others (0700 or 0750). The folder above it must belong to root (or to the account the host runs
  as) with no group or other write. A folder that fails is not mounted, that service is not started, and the others start.
- (b) The host repairs an existing folder itself (chown and chmod). The administrator's own choice of owner would then be overwritten silently.

Recommendation: (a). The image's account is read from the image (`USER 10103:10103`); an image that runs as root or names its account by name is
not started.

### CTRHOST-P10: no screen edits the host's settings (default, awaiting the owner)

`docs/ui-editors.md` has the row `host-settings` with `none (reason)`. Example: to run a Workspace on the machine, the administrator adds it to
`host.yaml` and restarts the host service; the console does not offer it.

Options:

- (a) Built: none. The console runs in a container the host starts; a screen that writes this file would let the console choose every container's
  image and mounts. An upgrade the console asks for, which the host checks itself, is CTRHOST-4.
- (b) A read-only view on the console's posture page of what the host runs (services, digests, folder checks), fed by the host. It needs the host
  API (CTRHOST-3, CTRHOST-5) and is a task of its own.

Recommendation: (a) now, and (b) as a later task of this subject once the host API exists.

### CTRHOST-P11: how the console reaches the Gateway's management API under the host (default, awaiting the owner)

The console in its container calls the Gateway's management API (port 7822) to join it and to manage it. The Gateway's image listens on it on the
container's loopback address only (`DBDATAKIT_Gateway__Management__Listen=https://127.0.0.1:7822`), so the console cannot reach it, and the join's
callback fails. Example: Ben lists `console` and `gateway` in `host.yaml` and runs `dbdatakit serve`; the Gateway must join the console with nothing
typed, and 7822 must not be published on the machine.

Options:

- (a) Built: the host gives the Gateway's container one fixed variable, `DBDATAKIT_Gateway__Management__Listen=https://0.0.0.0:7822`, the same on
  every machine; the settings file still holds no variables. Only the containers on the Gateway's networks (the console and the Runner) reach the
  port; it is published only when `publish` names 7822. The image stays as it is for a `docker run` by hand.
- (b) The Gateway's image listens on the container's addresses itself, as the Runner's (7840) and the Workspace's (7860) images already do, and the
  host sets no variable. A `docker run -p 7822:7822` by hand would then publish the admin API on every address of the machine, which
  `dist/tests/test_dist.py` (the management-port test) forbids today; that test and the image's comment change with it.
- (c) The host writes `management.listen` into the Gateway's `config/server.yaml`. The host would then edit a file the administrator owns, in a git
  repository the Gateway keeps.

Recommendation: (a) while the compose files and a hand-run image exist; (b) once CTRHOST-11 removes `dist/compose` and the host is the only way the
image runs, with the management-port test changed in the same task.

### CTRHOST-P12: where a service under the host gets its state settings, until the host gives them (default, awaiting the owner)

A service refuses to start without a state database, and the host's settings file holds no variables. Example: Ben writes
`/etc/dbdatakit/runner/server.yaml` with `state: { engine: postgres, connection: "Host=db.example.com;Database=runner;..." }`, owned by 10103 with
mode 0600, before the first `dbdatakit serve`; the Runner reads it from `/data`.

Options:

- (a) Built (documentation only, `docs/install.md`): the administrator writes the `state:` section of each service's settings file in its host folder,
  with the login's password in the file, readable by the service's account alone. `DbDataHost/tests/check-images.sh` does this with a PostgreSQL
  container reached at the machine's address. No code changed.
- (b) The host writes the section from its own settings and the password into each service's secret store (CTRHOST-10, with INSTALLER-21).

Recommendation: (a) until CTRHOST-10 lands, which replaces it.

### CTRHOST-P13: when the host joins a service, and how it tells that one has joined (default, awaiting the owner)

Example: the host starts the console, waits for its health check, and before it starts the Runner runs `dbdatakit-console instance list --offline`
in the console's container. The list has no server at `https://runner:...`, so the host runs `setup invite runner --url https://console:7800
--minutes 15` there and writes the answer's `request` to `/etc/dbdatakit/runner/join-request.yaml` (10103, 0600). The Runner joins at its start.

Built:

- A service counts as joined when the console lists a server whose address's host is the service's name (the container's host name). A server of
  another machine with the same host name would count too.
- The host's start waits up to 180 seconds for the console's health check. A service started before the console is ready, or whose request the
  console could not make, starts without one; the watch makes the request once it can and starts the service again.
- A request younger than the token's 15 minutes is left for the service; an older one is replaced with a new token. The old token stays listed on
  the Add a server screen until it ends.
- The token's ceiling is administrator, `setup invite`'s default; no group is named.
- The host joins only to a console on the same machine; a service whose console runs elsewhere is joined with the `pair` command.

Options:

- (a) As built.
- (b) The console's `setup.members` route (the console writes each request into a folder it shares with the service, as `dist/compose` does). The
  console's container would then mount a folder of each other service, which the host's fixed options forbid.
- (c) The service's own `pair --no-restart` run in its container by the host, with the token on standard input. The service writes its own request,
  but the host must start the service before its join and then start it again.

Recommendation: (a). A later task can ask the console for the service by its instance id once the host keeps one per service.

## Needs from other subjects

- The Gateway believes `X-Forwarded-For`, `-Proto` and `-Host` only from the addresses in `public.trustedProxies` (`docs/serving-layer.md`, "Behind a
  proxy or load balancer"); behind the front every request arrives from the host, so the front's address goes on that list, or the front's signed
  header carries the client's address.
- KERBEROS-5: the Gateway and the console accept the front's signed Windows identity through the same path as a keytab sign-in on Linux.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `.github/workflows/sandbox-wslc.yml`, `Directory.Packages.props` (a reverse proxy library).
