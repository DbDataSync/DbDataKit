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
| CTRIMAGE-2 | The base image and the console's and the Gateway's images, started from the spike's Dockerfiles: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model); one image per service built on it, each with its own unprivileged `USER` and entry point; packages installed with `scripts/apt-install.sh --archives`, DuckDB and the Build library from `duckdb-cache` and `native-cache`, as the Gateway's Dockerfile does today (an `apt-get` in a build fails in a cloud session); each image's health check calls the program's `health check` command, as today's images do; a CI job builds them; a CI check finds no setuid or setgid file in any image; the licence of each native part is checked and shipped in the image, as Bun's is. The images join the console the way INSTALLER-18 makes the quickstart join, not by announcement | CTRIMAGE-6, INSTALLER-18 | M | CI builds the base, console and Gateway images and the setuid check passes; `dist/compose/check.sh` starts the two, each running as its own user ID, and the Gateway joins the console with no `instance confirm` |
| CTRIMAGE-9 | The Runner's and the Workspace's images (neither has a Dockerfile today) and the minimal runtime image for sandboxed runs, with its own user and none of the services' programs, which replaces `DbDataSandbox/runtime-image` and is named by the launcher's `runtimes` setting. Until CTRSANDBOX-1, a Runner in a container has no sandbox and runs author code only with `sandbox.missing: allow` | CTRIMAGE-2 | M | CI builds the three images and the setuid check passes; `dist/compose/check.sh` starts the four services, each as its own user ID, joined, and a Build refresh task runs on the Runner's container |
| CTRIMAGE-3 | A service's files split between a host folder and a volume. Today a service has one folder (`DBDATAKIT_DATA_<X>`, `/data` in the images) with its settings, secrets, certificate and state. On the host folder: `server.yaml` or `settings.yaml`, `join-request.yaml`, `FIRST-RUN.txt`, `startup-failure-*.txt` and backups. On the volume: the secret store and its key ring, the certificate, git workspaces, packages, caches and DuckDB files, under a second folder setting beside `DBDATAKIT_DATA_<X>`. Every path comes from configuration, so no service code depends on running in a container. The Gateway's local admin channel (the only one today; the other three get theirs with INSTALLER-7) is a socket in a folder inside its own container (a tmpfs or the volume, since the root is read-only), which no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-9 | M | the image test starts each service with its host folder and volume and finds each file where the list puts it; no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-4 | Every suite's state on the run's engine, chosen in one place (design approved by the owner, 2026-12-07: `planning/plans/CONTAINERS/TEST-STATE-EXAMPLES.md`, from `CTRIMAGE-4-REVIEW.md`). SQLite is the state engine of the product suites' tests today, not only of `DbDataKit.State*` (about 54 test files in the Gateway's suite, 38 in the Runner's, 25 in the console's, and some 30 more projects). `DbDataKit.Testing.State` owns all of the housekeeping behind one interface, `ITestStateEngine`, with PostgreSQL, SQL Server and SQLite implementations; the run's engine is `DBDATAKIT_TEST_STATE_ENGINE` (default `postgres`), and a test names an engine only when it is about the engine (`TestEngines.All`, `.Servers`, `.Sqlite`, `.AnyServer`). Harnesses take the run's engine by default, so no test names PostgreSQL where any engine would do. The older helpers that make their own databases fold into the library, and the folder and child-process helpers move there from the Gateway's and the console's suites. Tests reach the database through the library (`Scalar`, `Execute`, `Tables`), never a provider type. Each CI job chooses its engine with the one variable, which also starts it in testenv and requires it. Pools are cleared per database, a folder's database is dropped when its host ends, and the console's job fits its time limit (measured, the limit raised or the suite split). `Microsoft.Data.Sqlite` as a data source in tests is not state and stays | CLOUDDEV-8 | L | every product's suite passes in CI on PostgreSQL; the Runner's suite also passes with `DBDATAKIT_TEST_STATE_ENGINE=mssql` and with `=sqlite` (a test that needs a server takes one or skips); no test outside the library opens a provider type on the state database or names an engine it is not about (a check, or a test of the library that greps the test projects); the console's job passes within its limit |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-6 | The programs renamed: the console's `dbdatakit` becomes `dbdatakit-console`, so the host service can take `dbdatakit`; `dbdatagateway`, `dbdatarunner` and `dbdataworkspace` become `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace` (in about 290, 244 and 116 files). Not renamed: project and assembly folders, product ids in `dist/suite.json`, release tags and image names, `DBDATAKIT_DATA_*`, state logins, the products' names in joins, and the Windows service, MSI and Scoop names that CTRIMAGE-5 deletes. A new check, `scripts/check_program_names.py`, fails on an old program name in docs and scripts. The release notes list the new names | CLOUDDEV-8 | M | `scripts/check_program_names.py` and `scripts/checks.py` pass; the development instance starts the four services under their new names |
| CTRIMAGE-7 | The test-domain lab, on a Linux machine with KVM (the owner's Ubuntu 26.04): Packer builds a generalized Windows Server 2025 image (evaluation ISO, unattended install, virtio drivers, WinRM); a script makes a libvirt network and the VMs from it (`dc1`, the domain controller and DNS, which is also the spike's second machine; `srv1`, a domain member with WSL and wslc, SQL Server Developer and IIS with Windows sign-in); an Ansible playbook over WinRM promotes the domain, joins the member, makes the spike's service account with AES and its SPN, and installs what each VM needs; both VMs are snapshotted once built, so a run starts clean. It lives under `testenv/windows-domain/`, written so CI runners can be built from the same parts later (the CI subject's open design "Self-hosted runners from the test-domain lab"): the Packer template and the VM script take the VM's role and count as settings, and the playbook is split into roles (domain controller, domain member, WSL, SQL Server, IIS) that a runner's build can reuse | none | M | checked by hand, since no CI runner can run nested virtualization: the owner builds the lab from the README's steps on the Ubuntu machine, `spike.ps1 check` passes on `srv1`, and the steps and the result are in the README |
| CTRIMAGE-8 | SQLite is no longer a service's state engine: a service's configuration (and `state move`, and the console's state connections) that names SQLite fails at start or is refused, naming the setting; the services' state suites run on SQL Server and PostgreSQL only. The SQLite engine stays in `DbDataKit.State` for local, single-process uses, which a production state engine never is: Sync's own run state (`DbDataSync.State`), `RunSimulator` in `DbDataKit.Jobs.Testing` (an author's job tests with no server) and `dbdatabuild connection refresh --results` (owner, 2026-12-06: the reasons for removing SQLite were its locking and its tests on Windows, and that no production state is SQLite; both are avoided this way). Tests of SQLite-only service behaviour go with it; SQLite may stay in tests wherever it helps, during the transition or for good (owner, 2026-12-06). The quickstart uses a PostgreSQL container. It lists what it voids (CI-21, CI-24, CI-P49, the SQLite rows of the docs) and updates them | CTRIMAGE-4 | M | the services' state suites pass with no SQLite rows; a test starts a service with `engine: sqlite` and checks the message; Sync's, `RunSimulator`'s and Build's SQLite uses still pass their tests |
| CTRIMAGE-10 | The release builds and pushes the service images and the runtime image in place of the two image rows of `suite-release.yml`, writes their digests into the release's metadata (which the host service checks, CTRHOST-4), and releases the host service as a product (its `dist.json`) | CTRIMAGE-9, CTRHOST-1 | M | a release dry run in CI builds the images and the metadata lists a digest for each; the old image rows are gone |
| CTRIMAGE-12 | The owner's run of the spike in the test-domain lab (CTRIMAGE-7), the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. The spike package and its CI half are built: `Shared/tests/DbDataKit.Containers.Spike` (its `package/README.md` has the owner's steps), the jobs `spike` and `spike-images` of `sandbox-wslc.yml`, and what CI found in SPIKE.md | CTRIMAGE-7 | S | the owner's `results.zip` is recorded in the direction file, with the tasks it changes |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- CLOUDDEV-8: the development instance on PostgreSQL, before CTRIMAGE-4.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

### CTRIMAGE-P13: how the host opens a connection into a container (default, awaiting the owner)

**Context.** The relay's framing (`RelayChannel` in `DbDataKit.Sandbox.Relay`) numbers connections from 1 on each side. One channel therefore carries
connections opened from one end only: from inside the container to the host. Spike check S25 needed the other direction too, for a run's calls to
the Runner.

**Scenario.** A run calls `/tmp/dbdatakit-relay/runner.sock` in its own container. Its relay opens the connection to the host. The host must now open
a connection inside the Runner's container, to the Runner's own socket, and join the two.

**Options.**

1. A second relay process in each container that takes connections from the host: `relay --connect <socket>` (what the spike built). The relay
   library stays as it is. Each such container runs two relay processes, each with its own channel to watch.
2. One relay per container carrying both directions: the side that opens a connection takes odd numbers on one side and even numbers on the
   other. This changes the relay's framing, which the sandbox launcher's relay shares, and its tests.

**Recommendation.** Option 2 for CTRHOST-3: one process and one channel per container, and a small change to the framing that ships with both
ends. It changes the library SANDBOX owns, so it would be a task of its own before CTRHOST-3.

### CTRIMAGE-P14: how the host copies a run's files in and out (default, awaiting the owner)

**Context.** The host brokers a run's files: it copies the inputs into the run's volume, makes the package's read-only volume once, and hands the
outputs back. wslc's API has no call that copies a file into a container or a volume.

**Scenario.** A Runner asks for a run with three input files. The host makes the run's volume and starts the run's container with the relay first.
The spike then runs `tar -x -C /work` in the run's container as the run's user, writing the files to its standard input (114 ms for 4 MiB on wslc),
then the run's command. After the command ends it runs `tar -c -C /work/out` and reads the outputs (80 ms for 1 MiB). The package's volume is
filled once by a container of the base image that mounts it (937 ms on wslc, the container's start included).

**Options.**

1. As the spike did: copies through processes in the run's container, before its command starts and after it ends. The run image needs `tar`, and
   the copy runs as the run's user inside the run's container.
2. A helper container for every copy, which mounts the run's volume: the run's container never runs a program of the host's. Each copy costs a
   container start, about 0.4 to 0.9 s on wslc.
3. The files over the relay's channel, to a small receiver the run image carries.

**Recommendation.** Option 1 for a run's inputs and outputs, and a container of its own only to fill a package version's volume, as the spike did.

### CTRIMAGE-P15: the host API's transport on Linux (awaiting the owner)

**Context.** The owner chose a Unix socket inside each container on both platforms: on Linux the host's socket mounted into the container, on
Windows a relay the host starts in the container. Spike check S25 ran the relay under Docker as well, with the same code as on wslc.

**Scenario.** On a Linux machine the host starts the Gateway's container. With the mounted socket, the Gateway connects to the socket the host
mounted into its container, and the host knows the caller by the socket that accepted the call. With the relay, the host runs `relay --socket` in
the container through Docker, as on Windows. Under Docker on GitHub's Linux runner a relay started in about 0.09 s, a call took about 0.4 ms, and 64 MiB passed at 270 MiB/s.

**Options.**

1. As chosen: the host's socket mounted on Linux, the relay on Windows. Linux runs no relay process, and its calls skip a copy.
2. The relay on both platforms: one code path, and the Linux CI jobs test the path Windows uses.

**Recommendation.** Option 2, so the path Windows depends on is tested on every Linux run. It changes the owner's answer for Linux and the row of
CTRHOST-3.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
