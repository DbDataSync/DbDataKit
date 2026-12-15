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
  `DbDataHost/tests/check-images.sh`). It gives each container its own key through an endpoint of its own, served by a relay it starts in the
  container with Docker's exec, and exports and imports its master key (`docs/host-service.md`, "The host API" and "The key of each service"). The
  host API (`host-api` in `docs/formats.json`) is at version 2; the host answers versions 1 and 2, an image asks a host of version 1 again in that
  version, and what each container may ask is one table (`HostApiCalls`): its own key, the state database, its own health and output (the console
  is told of every service's health), and sandboxed runs for the Runner and the Workspace only. Any command of `dbdatakit` that is not the host's
  own runs as `dbdatakit-console` with the same words in the console's container, and the host prints the answer cleaned of control characters
  (`docs/host-service.md`, "What each container may ask", "Versions of the host API", "Other commands through the console"). It
  gives the services their state database: an external server whose logins the administrator makes (`dbdatakit state grants`, `dbdatakit state
  password`), or a PostgreSQL container it starts itself, where it makes each service's login and stores its password in the service's own store
  (`docs/host-service.md`, "The state database"). `install.sh --system` installs it from its release as the systemd unit
  `dbdatakit`, with `/etc/dbdatakit/host.yaml` written from the release's `images.json`; by default the file names the state container from the
  release's pinned PostgreSQL image and the install starts the unit, and `--state-database none` leaves the state to the administrator's own server
  and the unit stopped. The zip is self-contained, so the machine needs Docker or Podman only (`docs/host-service.md`, "Install it on Linux"; CI's
  `images` job runs `DbDataHost/tests/check-install.sh`). `dbdatakit upgrade
  --images` upgrades the services to a release's images with a way back (a copy of the state database on PostgreSQL, a snapshot on SQL Server, the
  host folders and the old images), and `upgrade rollback` goes back (`docs/host-service.md`, "Upgrade to a release"). `docs/ui-editors.md` has the row `host-settings`; the
  front's addresses and certificates join it with CTRHOST-8.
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
| CTRHOST-10 | The rest of state through the host: for an external server, the host makes the logins itself through an administrator's login given once on standard input and kept nowhere. A login with no password through a Kerberos account comes with KERBEROS-3 | none | M | a test where the host makes the logins on an external PostgreSQL from an administrator's login |
| CTRHOST-2 | The host service on Windows with wslc: it runs under a virtual account; the session on `C:\ProgramData\DbDataKit\WslcData` with Full Control for that account only and the antivirus exclusion for its `.vhdx` files where Defender is used; a volume per service made with `WslcCreateSessionVhdVolume`, owned by the service image's user; each host folder's access list checked before it is mounted, the result on the console's posture page; the WSL version checked against the tested one at start; each container's memory watched and a container over its budget restarted (wslc limits only the whole session); after a crash, a session whose name stays taken is waited for, then `WSLService` restarted; the session never turns on host loopback; the Gateway's `config/` repository in its host folder, which wslc shows as owned by root, is trusted with git's `safe.directory` for that one folder in the Gateway's container, checked first by a run of the spike on wslc; Scoop calls the program's service-install command; the host's `IContainerProcesses` on wslc's process calls, so each container's endpoint (`docs/host-service.md`, "The host API") is served there as Docker's exec serves it on Linux, and the master key under DPAPI for the machine (built in `HostMasterKey`, not yet run on Windows). A SQL Server or PostgreSQL container in wslc is offered for development and test only | none | M | a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks |
| CTRHOST-8 | The Windows front: the host service listens through HTTP.sys on the machine's addresses for each service's web endpoints (the console, the Gateway's public, Flight SQL and management listeners, the Workspace's and the Runner's management listeners), serves the certificate named for each address from the machine's certificate store, signs people in with Windows (Negotiate: Kerberos, and NTLM where a browser falls back to it), and forwards each request to its container over loopback with a header signed with the service's key that names the client address and, after a Windows sign-in, the person's user principal name and group SIDs; WebSockets, HTTP/2 and gRPC pass through. A service trusts the header only when its signature checks; the shared sign-in controller trades it for a session as it trades a negotiated identity today; the audit records the client address. The install makes the firewall rules for the front's ports. HTTP.sys's kernel-mode Negotiate decrypts tickets with the machine's account, so each name the front answers on has its `HTTP/<name>` SPN on the computer account (the machine's own name is covered by its `HOST` SPN), not on the service account whose keytab the containers use | CTRHOST-2 | M | a Windows test signs in with Windows through the front and gets a session with the person's groups; the audit names the client's address; a request to a container's loopback port with no valid header is not signed in; a Flight SQL query passes through the front |
| CTRHOST-4 | The console asks for an upgrade: a host API call that only the console's container may make (a row of `HostApiCalls`) names a release by its version (or asks for a rollback or a finish); the host fetches that release's `images.json` and `SHA256SUMS` itself and runs the upgrade that `dbdatakit upgrade` runs today, stopping and starting the services within `serve`; the console's view of the host (the section "What the host runs" of the Bindings page) shows the way back and offers its rollback | none | M | a test: the console's container asks the fake host for a release, the host fetches and checks it and upgrades; the Gateway's container is refused the call; a release whose `SHA256SUMS` does not match is refused |
| CTRHOST-6 | The event log and the host's commands: the host writes each container's start, stop, crash and image change to its event-log source (the journal on Linux); `config show`, `config backup` and `logs` read a service's host folder and output | CTRHOST-2 | S | tests of each command, and a test that a crashed container's entry is written |
| CTRHOST-7 | The plan's waiting text copied into the protected files (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`) in one change for the owner's approval, and the plan's direction file reduced to what is still open; the command examples in those files and in the product docs are revisited for the new architecture, since on an install the services' own programs are inside their containers and a person reaches their commands through the host service and the console, not by typing `dbdatakit-<service>` (owner, 2026-12-07) | every other task of the plan CONTAINERS | S | the owner approves the pull request, and `scripts/checks.py` passes |
| CTRHOST-15 | The host knows each service it joined by its instance id: it keeps the id the console gave each service it joined, and asks the console for that id rather than for a server whose address names the service, so a server of another machine with the same host name never counts as this machine's service | none | S | a test: a console that lists another machine's `runner` and not this one's still gets a join request for this machine's Runner, and a joined Runner is found by its id after its address changes |
| CTRHOST-16 | The host's master key sealed to the machine's TPM on Linux: with a setting in `host.yaml` the host keeps the key with `systemd-creds` sealed to the TPM, so a copy of the disk alone does not open it; the host checks for a TPM at start and refuses the setting without one, naming it; `dbdatakit key export` unseals the key before sealing it under the passphrase | none | S | a test with a fake `systemd-creds`: the key is sealed and unsealed through it, the setting is refused with no TPM, and an export of a sealed key imports on another machine |
| CTRHOST-17 | A hidden prompt for the master key's passphrase: `dbdatakit key export` and `key import` ask for it without echo when standard input is a terminal (export asks twice), as `secret key-backup` does, and still read the first line of standard input otherwise | none | S | a test runs both commands on a pseudo-terminal and with the passphrase piped in |
| CTRHOST-19 | `dbdatakit state reset <service>`: the host makes a new password for the service's state login and stores it in the service's secret store in one step, for when the two no longer match (a password changed by hand on one side leaves the service restarting with "password authentication failed") | none | S | a test changes the Runner's stored password by hand, sees it fail at its state step, runs `state reset runner`, and sees it start with its login |
| CTRHOST-20 | The release copies the PostgreSQL image it pins for the state container to `ghcr.io/<owner>/dbdatakit-state` and writes that name and digest into `images.json`, so an install pulls every image of the release from one registry and Docker Hub's limits for anonymous pulls never stop it; before the first stable release | none | S | a release dry run pushes the copy to its throwaway registry and `images.json` names it by digest; the install test pulls the state image from there |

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

### Networks with no route out

The host gives each pair of services that call each other an ordinary bridge network, so every service also reaches the outside: the Runner its
databases, the Workspace its package sources and git remotes, the Gateway its sources. The pair networks could instead have no route out, with an
outbound network only for the services that need one, so that each service's outside reach becomes a setting of its own. The Workspace's planned
outbound allow-list would use that setting. To discuss with the owner before it becomes a task.

### A SQL Server state container

The host could start SQL Server as its state database, as it starts PostgreSQL (`state: { engine: sqlserver, image: ... }`, chosen at install with `--state-database sqlserver`). SQL Server has no administrator sign-in over a local socket without a password, and its image takes the `sa` password from a variable at its first start, which the host never uses; the host would set `sa`'s password another way (on standard input through `mssql-conf` before the first start, or derived from the master key), keep it or derive it again, and run `sqlcmd` with it. The image is about 1.5 GB. Not needed for the first release; until then SQL Server is an external server whose logins the administrator makes with `dbdatakit state grants`.

## Proposed decisions

### CTRHOST-P16: what the compose test checked that no test checks now (default, awaiting the owner)

`dist/compose/check.sh` also ran a Build refresh as a task of the Runner's container (`dist/compose/build-refresh.sh`): it gave the Runner the
logins in environment variables, which the host service never sets. That check is gone with `dist/compose`. The checks of where each service keeps
its files and of the Gateway's local admin channel moved into `DbDataHost/tests/check-install.sh`.

- A (built): no Build refresh in the images job; Build's own suites and the Runner's tests cover the refresh outside a container.
- B: a task that runs a Build refresh as a task of the Runner's container started by the host, with its connection in the Runner's catalog and its
  password in the Runner's secret store (after CTRHOST-10), not in a variable. It changes no code of this subject, so it would be a task of its own
  (here or in TESTING).

Recommendation: B, as a task of its own after CTRHOST-10.

### CTRHOST-P17: the apps test's setup through the host service, by hand (default, awaiting the owner)

`docs/apps-testing.md` started its console and Gateway with `dist/compose/quickstart.yml` and `quickstart-apps.yml`. It now starts them with the
host service: the tester writes `host.yaml` with the images' ids and the Gateway's ports 7821 to 7824, the two state sections, the Gateway's modules
and listeners, registers the apps host's client with the identity home, writes its id into the Gateway's `server.yaml` and restarts the container.
These steps were written from the host service's docs and not run.

- A (built): the steps in the page, typed by hand.
- B: a script beside the samples (`DbDataGateway/templates/apps/`) that does the setup through the host service, run once by a CI job. It needs the
  images, so it belongs in the console's `images` job, and adds time there.

Recommendation: B, as a task of its own, run once by hand first; it would also be where INSTALLER's clean break for old ports changes the setup.

### CTRHOST-P34: the services' volumes are not part of the way back (default, awaiting the owner)

The new Workspace image rewrites a file in its volume at its first start (`/volume/...`). After a rollback the old image starts on its restored
state and its restored host folder, and finds the file the new image wrote.

- A (built): the volumes stay as they are; the state database and the host folders are put back.
- B: the upgrade copies each service's volume too (a container the host starts with the volume and a copy of it), and the rollback puts it back. It
  is the volume part of BACKUPRESTORE-1's backup set; it would make this task larger than it is, so it is a task of its own, with BACKUPRESTORE-1.

Recommendation: B, as a task of its own with BACKUPRESTORE-1.

### CTRHOST-P38: a release is checked by its hashes, not by a signature (default, awaiting the owner)

The upgrade checks `images.json` against the `SHA256SUMS` beside it and each image against its digest. Both files come from the same release, so
someone who can change the release's files can change both.

- A (built): the hashes, which catch a damaged or mixed-up download.
- B: the host checks a signature of the release (GitHub's artifact attestation, or a key the host's release carries), a task of its own with a new
  dependency.

Recommendation: B, as a task of its own before the first stable release.

### CTRHOST-P41: an upgrade keeps the state container's image (default, awaiting the owner)

Ben installed release 2026.12.14.1200 with the state container `postgres@sha256:2a3f...`. Release 2026.12.20.0900 pins a newer PostgreSQL 17
patch, `postgres@sha256:77b0...`. `dbdatakit upgrade --images /opt/dbdatakit/release/images.json` writes the services' and the runtime's images
into `host.yaml` and leaves `state.image` as it was, so the state container keeps running the patch of the first install.

- A (built): the upgrade changes only the services' images and the runtime image.
- B: the upgrade also writes the release's state image when it is the same PostgreSQL major version, after it has kept the way back; a new major
  version needs a dump and a restore, which stays a step of its own. It changes `HostUpgrade` and its way back, so a task of its own.

Recommendation: B, as a task of its own before the first stable release.

## Needs from other subjects

- The Gateway believes `X-Forwarded-For`, `-Proto` and `-Host` only from the addresses in `public.trustedProxies` (`docs/serving-layer.md`, "Behind a
  proxy or load balancer"); behind the front every request arrives from the host, so the front's address goes on that list, or the front's signed
  header carries the client's address.
- KERBEROS-5: the Gateway and the console accept the front's signed Windows identity through the same path as a keytab sign-in on Linux.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `.github/workflows/sandbox-wslc.yml`, `Directory.Packages.props` (a reverse proxy library).
