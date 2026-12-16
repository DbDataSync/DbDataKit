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
  (`HostUpgrades`; `docs/host-service.md`, "Upgrade from the console"). Both ways, the install and `serve`'s pulls check the release's
  Sigstore attestation `release.sigstore.json` against the suite's release workflow (`ReleaseAttestation`, `docs/host-service.md`, "Signed releases"). `docs/ui-editors.md` has the row `host-settings`; the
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
| CTRHOST-24 | An upgrade moves the state container to the release's PostgreSQL image when it is the same major version: after the way back is kept, `dbdatakit upgrade` writes the release's state image into `host.yaml` and restarts the state container on it, and a rollback puts the old image back with the state; a release with a new major version leaves the state container as it is and says that moving it needs a dump and a restore, a step of its own. Before the first stable release | none | S | a test upgrades from one PostgreSQL 17 image to another, sees the state container run the new digest with the services' data intact, rolls back to the old digest, and sees a release on another major version leave the container alone with that message |
| CTRHOST-25 | The gateway network, a second way for service containers to reach the outside beside the relay: the host's settings choose `network: relay` (as today) or `network: gateway`. With `gateway`, each service's networks are internal-only and its one route out is an egress sidecar container the host starts (the only container holding `NET_ADMIN`): nftables there forwards only to the addresses of the names and ports that service may reach, and a DNS server there (CoreDNS, or another that keeps nftables sets in step with its answers, chosen with its reason) answers only those names, so a service has no other way out. The allow-list is a setting per service in `host.yaml` (names, ports, and the host's own ports such as a local SQL Server or the ODBC proxy, reached only through the sidecar). Sandboxed runs keep no network, and the host API and a run's calls stay on the relay. Built and tested on Docker and Podman on Linux; on wslc it is tried in the lab (whether the session uses NAT or Consommé, whether a wslc network can route through the sidecar, nftables in wslc's kernel) and the result written into `docs/host-service.md` | none | M | a test on Docker starts two services with `network: gateway`: each reaches an allowed name and port, a name off its list does not resolve, an address off its list is dropped, a service cannot reach the other's allowed names, and the host's own listener is reached only on an allowed port |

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

### CTRHOST-P51: the host trusts only the release workflow on `main` (built, awaiting the owner)

A team builds a snapshot of a feature branch (`suite-release.yml --ref feature-x -f snapshot=true`) and installs it on a test machine with
`install.sh --system --version <the snapshot>`. The snapshot's attestation is signed with the identity
`https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/feature-x`, and the install stops: "it was signed by ...
feature-x, another repository or workflow than ...@refs/heads/main". Releases and betas from `main` install as before.

- A (built): trust the one identity `suite-release.yml@refs/heads/main`. A snapshot of another branch cannot be installed by `install.sh` or
  upgraded to; the team runs a snapshot's images by pulling them by hand. Anyone who can push to a branch cannot make a release every host accepts.
- B: trust `suite-release.yml` on any ref of this repository. Snapshots install, but anyone who can push a branch and start the workflow makes
  a release every host accepts.
- C: A, plus a setting in `host.yaml` (and an `install.sh` option) naming further refs a machine trusts, for test machines.

Recommendation: A. Who may push to `main` is then the one thing that decides what hosts run.

### CTRHOST-P52: an image the machine holds starts without a check (built, awaiting the owner)

An administrator builds a console image of their own, tags it, and names it in `host.yaml`. `dbdatakit serve` finds the image on the machine and
starts it; it checks attestations only for an image it has to pull. Had the image not been on the machine, the host would have refused to pull it:
"The host does not pull ...: it is not an image the release's attestation names ... To run an image no release of ... attests, pull it yourself
(`docker pull ...`) before the host starts it."

- A (built): check what the host pulls; an image already on the machine runs as it is. Whoever can put an image on the machine is root there
  already (the platform's socket), so a check of held images stops no one who can bypass it.
- B: check every image the host starts against the attestations it holds, held or not, with a setting in `host.yaml` that lists images the
  administrator allows unchecked.

Recommendation: A. It keeps an administrator's own images working with nothing more to set, and still stops a registry or a mirror from handing the
host an image the release did not name.

### CTRHOST-P53: `install.sh` needs `openssl` and checks the attestation's record by its signed timestamp (built, awaiting the owner)

An administrator runs `install.sh --system` on a minimal Debian machine without `openssl`. The install stops before it copies anything:
"openssl is required to check the release's attestation." With `openssl`, the install checks the certificate chain, the workflow identity, the
signature over the statement, and the transparency log's signed entry timestamp (a log of Rekor version 1) or the timestamp authority's token (a log
of Rekor version 2). It does not walk the Merkle inclusion proof of a Rekor version 2 entry; the host program checks that proof at each upgrade and
with `dbdatakit release check`.

- A (built): require `openssl`, and check in `install.sh` what `openssl` can check. No download of a verifier is needed, and the program the install
  puts in place checks the rest.
- B: `install.sh` downloads a pinned `cosign` (or `gh attestation verify`) by its hash and checks with it. Every check runs before install, at the
  cost of a second program to download and pin.
- C: `install.sh` checks only the hashes, and the installed program checks the attestation at its first start.

Recommendation: A. GitHub's attestations today are logged in Rekor version 1, whose signed entry timestamp `install.sh` checks in full.

## Needs from other subjects

- The Gateway believes `X-Forwarded-For`, `-Proto` and `-Host` only from the addresses in `public.trustedProxies` (`docs/serving-layer.md`, "Behind a
  proxy or load balancer"); behind the front every request arrives from the host, so the front's address goes on that list, or the front's signed
  header carries the client's address.
- KERBEROS-5: the Gateway and the console accept the front's signed Windows identity through the same path as a keytab sign-in on Linux.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `DbDataKit.Web` (the front's header, sign-in), `DbDataKit.Identity`,
  `dist/`, `docs/formats.json`, `docs/ui-editors.md`, `.github/workflows/sandbox-wslc.yml`, `Directory.Packages.props` (a reverse proxy library).
