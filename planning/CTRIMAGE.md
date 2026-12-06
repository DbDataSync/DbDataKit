# CTRIMAGE: the images of the four services

## Goal

The console, the Workspace, the Runner and the Gateway run from images built on one Linux base image, one image per service with its own user and
entry point, with configuration on a host folder and data on a volume per service, state on SQL Server or PostgreSQL, and the old install paths gone.
Before any of it is built, a spike proves the parts the design rests on, on Windows with wslc and in a test domain. The overall design is the plan
[CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- Docker Compose quickstart (`dist/compose`) with one image per service for the console and the Gateway.
- The sandbox runtime image and wslc support (`DbDataKit.Sandbox.Wslc`), with the probe `Shared/tests/DbDataKit.Sandbox.WslcProbe` (a session from a
  service, under a local and a virtual account, and the policy check), run in CI by `sandbox-wslc.yml` on Windows Server 2025.
- State engines: SQLite, SQL Server and PostgreSQL (`DbDataKit.State*`, about 90 files touch SQLite).
- Installs: MSI (`dist/msi.py`, `dist-msi-ci.yml`), `install.sh`, `install.ps1 -InstallService`, Scoop; Windows and systemd hosting per service.
- The development instance runs the four services as processes (`scripts/dev-instance.sh`), with SQLite state.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRIMAGE-1 | The proving spike ([SPIKE.md](plans/CONTAINERS/SPIKE.md)), its run in a test domain: the spike package is built (`Shared/tests/DbDataKit.Containers.Spike`, its `package/README.md` has the owner's steps) and its checks that need no domain pass in the job `spike` of `sandbox-wslc.yml`, whose artifact `dbdatakit-spike` is the package; what CI found is in SPIKE.md. Left: the owner runs the package on a domain-joined Windows Server with a second machine (and optionally Linux), which runs S03, S16, S18 to S24 for the first time (the Kerberos path ran only against an MIT KDC on Linux), and a session writes the results into the direction file with `results.zip` and names the code worth keeping | none | S | the owner's run in a test domain is recorded in the direction file with its results file |
| CTRIMAGE-2 | The images: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model, and Chromium and fonts if PAGEFORMAT-12 needs them in the Gateway or the Runner); one image per service built on it, each with its own unprivileged `USER` and entry point; a minimal runtime image for sandboxed runs with its own user and none of the services' programs. A CI check finds no setuid or setgid file in any image. The licence of each native part is checked and shipped in the image, as Bun's is. It replaces the per-service images and the planned images for the Runner and the Workspace | CTRIMAGE-1 | M | CI builds the images and the setuid check passes; `dist/compose/check.sh` starts the four service images, each running as its own user ID, and they join the console |
| CTRIMAGE-3 | Configuration and backups on a host folder; state files, git workspaces, packages, caches and the service's sockets on a volume per service; every path comes from configuration, so no service code depends on running in a container; each service's local admin channel is a socket inside its own container that no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-2 | M | the image test starts each service with its host folder and volume, and checks that no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-4 | SQLite removed as an engine of the suite's state library (`DbDataKit.State*`): SQL Server and PostgreSQL only. Sync's own run state (`DbDataSync.State`, which SAMPLEDATA-4 runs in a temporary folder) is not part of it and stays as it is; the development instance uses the cloud session's installed PostgreSQL (or a `testenv` container) and the quickstart a PostgreSQL container; a configuration that names SQLite fails at start, naming the setting | CLOUDDEV-8 | M | the State suites pass with the SQLite engine gone, and a test starts a service with `engine: sqlite` and checks the message |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays. It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8, KERBEROS-3 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-6 | The programs renamed: the console's `dbdatakit` becomes `dbdatakit-console`, so the host service can take `dbdatakit`; `dbdatagateway`, `dbdatarunner` and `dbdataworkspace` become `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace`. The release notes list the new names | CTRIMAGE-2 | M | the images start each service under its new name, and `scripts/checks.py` passes with no old program name left in the docs and scripts |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- CLOUDDEV-8: the development instance on PostgreSQL, before CTRIMAGE-4.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

### CTRIMAGE-P1: the spike's gRPC check uses gRPC's framing, not Flight SQL (default, awaiting the owner)

**Context.** SPIKE.md asks for "an HTTP/2 gRPC stream" through the front, for CTRHOST-8 to decide whether the front carries the Gateway's Flight
SQL. The spike's container answers `POST /spike.Stream/Pull` with messages in gRPC's framing over HTTP/2 and `grpc-status` in the trailers; it has no
generated code and no Flight SQL server.

**Scenario.** In CI the stream went through HTTP.sys and the reverse proxy whole, 2000 messages of 16 KiB with `grpc-status 0`, at about 80 MiB/s. A
Flight SQL `DoGet` of a large result through the front was not tried, so a limit of the front that only Flight SQL meets (a long-lived stream, a
large message, flow control under load) would show only in CTRHOST-8.

**Options.**

1. As built (the default): the spike proves the path (HTTP/2 end to end, streaming, trailers) and CTRHOST-8 tries Flight SQL through the front in
   its own tests.
2. The spike also runs the Gateway's Flight SQL server in a container and a client through the front. It would put the Gateway's libraries and a
   data source into the spike, beyond the task's size; it would be a task of its own.

**Recommendation.** Option 1: what Flight SQL needs of the path is what the framed stream shows, and CTRHOST-8 builds the real front.

### CTRIMAGE-P2: how the spike runs its checks (default, awaiting the owner)

**Context.** The checks that need the wslc session run inside the spike's service, since only the service's account holds the session.

**Scenario.** The owner runs `.\spike.ps1 run`. The script asks the service for each check on `http://localhost:18481/spike-control/`, with a token
from `C:\ProgramData\DbDataKitSpike\control.token`, which only administrators and the service can read. For S19 the script asks the owner for the
service account's password and sends it in the call's body; the service hands it to the container's probe on standard input. Nothing stores it.

**Options.**

1. As built (the default): one HTTP.sys host for the front and the control port, told apart by port; the control port answers this machine only.
2. A named pipe for the control calls, with its access list for administrators. It keeps the control calls off HTTP entirely, for more code in a
   spike that is thrown away.

**Recommendation.** Option 1, for a spike; the host service's own command channel is CTRHOST-5's design.

### CTRIMAGE-P3: the spike's images are built with Docker on Linux and loaded from one file (default, awaiting the owner)

**Context.** The Windows runner has no Docker, and a `wslc build` that installs packages depends on the machine reaching a package mirror.

**Scenario.** CI's job `spike-images` builds the four images on Ubuntu (the packages through the apt cache), saves them to `spike-images.tar`, and
the spike's service loads that file into its session at its first start (8 seconds). The owner's server needs no registry or mirror. Rebuilding
the images needs the repository and Docker on Linux (`images/build-images.sh`).

**Options.**

1. As built (the default).
2. Build the images with `wslc build` on the Windows runner, and on the owner's server from the Dockerfiles. It tests wslc's own builds, which the
   suite's installs will not use (they pull built images), and fails where the machine cannot reach a mirror.

**Recommendation.** Option 1.

### CTRIMAGE-P4: the spike's jobs run with every Sandbox wslc check (default, awaiting the owner)

**Context.** `scripts/affected.py` selects the Sandbox wslc check when the sandbox's files or the spike's files change, and the check runs all its
jobs.

**Scenario.** A pull request that changes `Shared/src/DbDataKit.Sandbox.Wslc` runs the launcher's wslc job and also the spike's two jobs: about 8
more minutes of a Windows runner and 1 of a Linux runner, in parallel with the launcher's job.

**Options.**

1. As built (the default).
2. A leg of its own for the spike, selected only by the spike's files. It changes how `affected.py` names legs for every suite, which is CI's work,
   not this task's.

**Recommendation.** Option 1 while the spike is in use; when the tasks that need its code have taken it, the spike and its jobs are deleted.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
