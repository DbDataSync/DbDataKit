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
  (`HostUpgrades`; `docs/host-service.md`, "Upgrade from the console"); a check CTRHOST-23 adds to those two methods covers both ways. `docs/ui-editors.md` has the row `host-settings`; the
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
| CTRHOST-2 | The host service on Windows with wslc: it runs under a virtual account; the session on `C:\ProgramData\DbDataKit\WslcData` with Full Control for that account only and the antivirus exclusion for its `.vhdx` files where Defender is used; a volume per service made with `WslcCreateSessionVhdVolume`, owned by the service image's user; each host folder's access list checked before it is mounted, the result on the console's posture page; the WSL version checked against the tested one at start; each container's memory watched and a container over its budget restarted (wslc limits only the whole session); after a crash, a session whose name stays taken is waited for, then `WSLService` restarted; the session never turns on host loopback; the Gateway's `config/` repository in its host folder, which wslc shows as owned by root, is trusted with git's `safe.directory` for that one folder in the Gateway's container, checked first by a run of the spike on wslc; Scoop calls the program's service-install command; the host's `IContainerProcesses` on wslc's process calls, so each container's endpoint (`docs/host-service.md`, "The host API") is served there as Docker's exec serves it on Linux, and the master key under DPAPI for the machine (built in `HostMasterKey`, not yet run on Windows). A SQL Server or PostgreSQL container in wslc is offered for development and test only | none | M | a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks |
| CTRHOST-8 | The Windows front: the host service listens through HTTP.sys on the machine's addresses for each service's web endpoints (the console, the Gateway's public, Flight SQL and management listeners, the Workspace's and the Runner's management listeners), serves the certificate named for each address from the machine's certificate store, signs people in with Windows (Negotiate: Kerberos, and NTLM where a browser falls back to it), and forwards each request to its container over loopback with a header signed with the service's key that names the client address and, after a Windows sign-in, the person's user principal name and group SIDs; WebSockets, HTTP/2 and gRPC pass through. A service trusts the header only when its signature checks; the shared sign-in controller trades it for a session as it trades a negotiated identity today; the audit records the client address. The install makes the firewall rules for the front's ports. HTTP.sys's kernel-mode Negotiate decrypts tickets with the machine's account, so each name the front answers on has its `HTTP/<name>` SPN on the computer account (the machine's own name is covered by its `HOST` SPN), not on the service account whose keytab the containers use | CTRHOST-2 | M | a Windows test signs in with Windows through the front and gets a session with the person's groups; the audit names the client's address; a request to a container's loopback port with no valid header is not signed in; a Flight SQL query passes through the front |
| CTRHOST-6 | The event log and the host's commands: the host writes each container's start, stop, crash and image change to its event-log source (the journal on Linux); `config show`, `config backup` and `logs` read a service's host folder and output | CTRHOST-2 | S | tests of each command, and a test that a crashed container's entry is written |
| CTRHOST-7 | The plan's waiting text copied into the protected files (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`) in one change for the owner's approval, and the plan's direction file reduced to what is still open; the command examples in those files and in the product docs are revisited for the new architecture, since on an install the services' own programs are inside their containers and a person reaches their commands through the host service and the console, not by typing `dbdatakit-<service>` (owner, 2026-12-07) | every other task of the plan CONTAINERS | S | the owner approves the pull request, and `scripts/checks.py` passes |
| CTRHOST-16 | The host's master key sealed to the machine's TPM on Linux: with a setting in `host.yaml` the host keeps the key with `systemd-creds` sealed to the TPM, so a copy of the disk alone does not open it; the host checks for a TPM at start and refuses the setting without one, naming it; `dbdatakit key export` unseals the key before sealing it under the passphrase | none | S | a test with a fake `systemd-creds`: the key is sealed and unsealed through it, the setting is refused with no TPM, and an export of a sealed key imports on another machine |
| CTRHOST-23 | Releases are signed and checked before anything runs: the release job creates GitHub artifact attestations for the host program, `images.json`, `SHA256SUMS` and each image; `install.sh` checks the host program's attestation before installing it, and `dbdatakit upgrade` (and the host's first pull of a release's images) checks the attestations of `images.json` and of each image against this repository's release workflow, refusing a release that has none or names another repository or workflow. No signing key of the suite's own; before the first stable release | none | M | a test changes a byte of `images.json` after signing and the upgrade refuses it naming the file; an image pushed without an attestation is refused; the install test installs a signed host and refuses an unsigned one |
| CTRHOST-24 | An upgrade moves the state container to the release's PostgreSQL image when it is the same major version: after the way back is kept, `dbdatakit upgrade` writes the release's state image into `host.yaml` and restarts the state container on it, and a rollback puts the old image back with the state; a release with a new major version leaves the state container as it is and says that moving it needs a dump and a restore, a step of its own. Before the first stable release | none | S | a test upgrades from one PostgreSQL 17 image to another, sees the state container run the new digest with the services' data intact, rolls back to the old digest, and sees a release on another major version leave the container alone with that message |
| CTRHOST-25 | The gateway network on Podman and on wslc. On Linux with Docker 28 or later it is built (`docs/host-service.md`, "The gateway network"). Left: rootful Podman, which the host refuses with `network: gateway` today, since Podman's Docker-compatible API has none of the bridge options the gateway network is made with (netavark's static routes, `podman network create --route 0.0.0.0/0,<sidecar>` with `--opt no_default_route=1`, are the likely way: the host would make Podman's networks through its own API); and wslc, where the lab runs the checks of `docs/host-service.md`, "On Windows (wslc)", and their results are written there, saying whether the gateway network can be built on wslc and what the host sets up there that Docker sets up on Linux | none | M | `GatewayNetworkDockerTests` runs on rootful Podman too and passes there; the lab's results of the wslc checks are in `docs/host-service.md` (checked by hand in the lab, since wslc runs only there) |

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

### A SQL Server state container

The host could start SQL Server as its state database, as it starts PostgreSQL (`state: { engine: sqlserver, image: ... }`, chosen at install with `--state-database sqlserver`). SQL Server has no administrator sign-in over a local socket without a password, and its image takes the `sa` password from a variable at its first start, which the host never uses; the host would set `sa`'s password another way (on standard input through `mssql-conf` before the first start, or derived from the master key), keep it or derive it again, and run `sqlcmd` with it. The image is about 1.5 GB. Not needed for the first release; until then SQL Server is an external server whose logins the administrator makes with `dbdatakit state grants`.

## Proposed decisions

### CTRHOST-P1: the gateway network's outside network drops Docker's protection of container addresses

Awaiting the owner. With `network: gateway`, every connection of a service crosses from the service's own bridge to the sidecar's outside bridge
inside the machine. Docker's default (`gateway_mode_ipv4=nat`) drops a packet that reaches a container's address from another bridge, which drops
exactly these connections on a machine with `br_netfilter` loaded (every Docker machine with a bridge network). The host makes the outside network
`dbdatakit-egress` with `nat-unprotected`, so Docker leaves that protection off for that one network. Example: a person on another machine with a
route to 172.24.0.0/16 sends a packet straight to the sidecar's address 172.24.0.2. Docker no longer drops it; the sidecar's own firewall does
(input dropped but DNS from the services' sides, forwarding only to the services' sets and their published ports). The services' own networks keep
Docker's protection.

- Keep `nat-unprotected` on the outside network, with the sidecar's firewall as its guard (recommended: it is what makes the gateway network work
  on a stock Docker, and only the sidecar is on that network).
- Leave Docker's protection on and have the sidecar take its outside address on the service bridges instead (routed mode): more networks and more
  rules, and nothing reaches the sidecar's outside address directly. Not built.

### CTRHOST-P2: a service with no outbound list reaches nothing under the gateway network

Awaiting the owner. In the services' own settings (`DbDataKit.Outbound`) a missing list means "connect anywhere". In `host.yaml` with
`network: gateway`, a service without `outbound` reaches nothing outside the machine's containers: the Workspace with no list cannot fetch from
`api.nuget.org` until the administrator adds `https://api.nuget.org`. Its calls to the console and the state database still work.

- Nothing without a list (recommended, built: the reason to choose `gateway` is a list the machine enforces, and a forgotten list fails closed and
  shows in the service's errors).
- Everything without a list, as the services' own lists do: one meaning for a missing list across the suite, but a forgotten list leaves that
  service open.

### CTRHOST-P3: the egress image is part of every release, and `images.json` becomes `release-images/3`

Awaiting the owner. The suite release builds, checks and pushes `ghcr.io/<owner>/dbdatakit-egress` with the other images, `images.json` lists it
as `egress`, and the host refuses a `release-images/2` file naming it. `dbdatakit settings init` writes `egress:` into a new `host.yaml` (with
`network: relay`, so it starts nothing), and an upgrade rewrites that line as it rewrites the services' images. Example: an administrator who sets
`network: gateway` on a machine installed from a release of this version needs no other change; an install from an older release's `images.json`
stops, naming the file and its schema. The package `dbdatakit-egress` on GHCR has to be made public once after the first release that pushes it
(`docs/releases.md`, "The images of a release").

- Release the image with the suite and pin it in `images.json` (recommended, built: the sidecar and the host speak one version of the settings, so
  they come from the same release).
- Leave the image out of releases and let administrators build it from `dist/images/Dockerfile.egress`: no format change, but no pinned image to
  install and no upgrade path.

## Needs from other subjects

- The Gateway believes `X-Forwarded-For`, `-Proto` and `-Host` only from the addresses in `public.trustedProxies` (`docs/serving-layer.md`, "Behind a
  proxy or load balancer"); behind the front every request arrives from the host, so the front's address goes on that list, or the front's signed
  header carries the client's address.
- KERBEROS-5: the Gateway and the console accept the front's signed Windows identity through the same path as a keytab sign-in on Linux.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `.github/workflows/sandbox-wslc.yml`, `Directory.Packages.props` (a reverse proxy library).
