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
| CTRIMAGE-1 | The proving spike ([SPIKE.md](plans/CONTAINERS/SPIKE.md)): a spike package the owner runs on a domain-joined Windows Server with wslc and in a test domain, which runs every check of the spike in order and writes its results to one folder to send back: wslc under a service at boot, volumes owned by a service's user and a volume per run, the per-service images' users, containers' profile and memory, host loopback, the Windows front (HTTP.sys with Windows sign-in, client addresses and a forwarded request with a signed header, HTTP/2 and gRPC through it), and Kerberos inside a container (a keytab made from a password, SQL Server, PostgreSQL, HTTP and LDAP sign-in, and accepting a ticket for an SPN). The spike package's checks that need no domain also run in a job of `sandbox-wslc.yml`. The results go into the plan's direction file. Code worth keeping is named in the results, to be adapted by the tasks that need it | none | L | the CI job runs the spike package's checks that need no domain and passes; the owner's run in a test domain is recorded in the direction file with its results file |
| CTRIMAGE-2 | The base image and the console's and the Gateway's images, started from the spike's Dockerfiles: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model); one image per service built on it, each with its own unprivileged `USER` and entry point; packages installed with `scripts/apt-install.sh --archives`, DuckDB and the Build library from `duckdb-cache` and `native-cache`, as the Gateway's Dockerfile does today (an `apt-get` in a build fails in a cloud session); each image's health check calls the program's `health check` command, as today's images do; a CI job builds them; a CI check finds no setuid or setgid file in any image; the licence of each native part is checked and shipped in the image, as Bun's is. The images join the console the way INSTALLER-18 makes the quickstart join, not by announcement | CTRIMAGE-1, INSTALLER-18 | M | CI builds the base, console and Gateway images and the setuid check passes; `dist/compose/check.sh` starts the two, each running as its own user ID, and the Gateway joins the console with no `instance confirm` |
| CTRIMAGE-9 | The Runner's and the Workspace's images (neither has a Dockerfile today) and the minimal runtime image for sandboxed runs, with its own user and none of the services' programs, which replaces `DbDataSandbox/runtime-image` and is named by the launcher's `runtimes` setting. Until CTRSANDBOX-1, a Runner in a container has no sandbox and runs author code only with `sandbox.missing: allow` | CTRIMAGE-2 | M | CI builds the three images and the setuid check passes; `dist/compose/check.sh` starts the four services, each as its own user ID, joined, and a Build refresh task runs on the Runner's container |
| CTRIMAGE-3 | A service's files split between a host folder and a volume. Today a service has one folder (`DBDATAKIT_DATA_<X>`, `/data` in the images) with its settings, secrets, certificate and state. On the host folder: `server.yaml` or `settings.yaml`, `join-request.yaml`, `FIRST-RUN.txt`, `startup-failure-*.txt` and backups. On the volume: the secret store and its key ring, the certificate, git workspaces, packages, caches and DuckDB files, under a second folder setting beside `DBDATAKIT_DATA_<X>`. Every path comes from configuration, so no service code depends on running in a container. The Gateway's local admin channel (the only one today; the other three get theirs with INSTALLER-7) is a socket in a folder inside its own container (a tmpfs or the volume, since the root is read-only), which no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-9 | M | the image test starts each service with its host folder and volume and finds each file where the list puts it; no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-4 | Every suite's state on the run's engine, chosen in one place (design approved by the owner, 2026-12-07: `planning/plans/CONTAINERS/TEST-STATE-EXAMPLES.md`, from `CTRIMAGE-4-REVIEW.md`). SQLite is the state engine of the product suites' tests today, not only of `DbDataKit.State*` (about 54 test files in the Gateway's suite, 38 in the Runner's, 25 in the console's, and some 30 more projects). `DbDataKit.Testing.State` owns all of the housekeeping behind one interface, `ITestStateEngine`, with PostgreSQL, SQL Server and SQLite implementations; the run's engine is `DBDATAKIT_TEST_STATE_ENGINE` (default `postgres`), and a test names an engine only when it is about the engine (`TestEngines.All`, `.Servers`, `.Sqlite`, `.AnyServer`). Harnesses take the run's engine by default, so no test names PostgreSQL where any engine would do. The older helpers that make their own databases fold into the library, and the folder and child-process helpers move there from the Gateway's and the console's suites. Tests reach the database through the library (`Scalar`, `Execute`, `Tables`), never a provider type. Each CI job chooses its engine with the one variable, which also starts it in testenv and requires it. Pools are cleared per database, a folder's database is dropped when its host ends, and the console's job fits its time limit (measured, the limit raised or the suite split). `Microsoft.Data.Sqlite` as a data source in tests is not state and stays | none | L | every product's suite passes in CI on PostgreSQL; the Runner's suite also passes with `DBDATAKIT_TEST_STATE_ENGINE=mssql` and with `=sqlite` (a test that needs a server takes one or skips); no test outside the library opens a provider type on the state database or names an engine it is not about (a check, or a test of the library that greps the test projects); the console's job passes within its limit |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-7 | The test-domain lab, on a Linux machine with KVM (the owner's Ubuntu 26.04): Packer builds a generalized Windows Server 2025 image (evaluation ISO, unattended install, virtio drivers, WinRM); a script makes a libvirt network and the VMs from it (`dc1`, the domain controller and DNS, which is also the spike's second machine; `srv1`, a domain member with WSL and wslc, SQL Server Developer and IIS with Windows sign-in); an Ansible playbook over WinRM promotes the domain, joins the member, makes the spike's service account with AES and its SPN, and installs what each VM needs; both VMs are snapshotted once built, so a run starts clean. It lives under `testenv/windows-domain/`, written so CI runners can be built from the same parts later (the CI subject's open design "Self-hosted runners from the test-domain lab"): the Packer template and the VM script take the VM's role and count as settings, and the playbook is split into roles (domain controller, domain member, WSL, SQL Server, IIS) that a runner's build can reuse | none | M | checked by hand, since no CI runner can run nested virtualization: the owner builds the lab from the README's steps on the Ubuntu machine, `spike.ps1 check` passes on `srv1`, and the steps and the result are in the README |
| CTRIMAGE-8 | SQLite is no longer a service's state engine: a service's configuration (and `state move`, and the console's state connections) that names SQLite fails at start or is refused, naming the setting; the services' state suites run on SQL Server and PostgreSQL only. The SQLite engine stays in `DbDataKit.State` for local, single-process uses, which a production state engine never is: Sync's own run state (`DbDataSync.State`), `RunSimulator` in `DbDataKit.Jobs.Testing` (an author's job tests with no server) and `dbdatabuild connection refresh --results` (owner, 2026-12-06: the reasons for removing SQLite were its locking and its tests on Windows, and that no production state is SQLite; both are avoided this way). Tests of SQLite-only service behaviour go with it; SQLite may stay in tests wherever it helps, during the transition or for good (owner, 2026-12-06). The quickstart uses a PostgreSQL container. It lists what it voids (CI-21, CI-24, CI-P49, the SQLite rows of the docs) and updates them | CTRIMAGE-4 | M | the services' state suites pass with no SQLite rows; a test starts a service with `engine: sqlite` and checks the message; Sync's, `RunSimulator`'s and Build's SQLite uses still pass their tests |
| CTRIMAGE-10 | The release builds and pushes the service images and the runtime image in place of the two image rows of `suite-release.yml`, writes their digests into the release's metadata (which the host service checks, CTRHOST-4), and releases the host service as a product (its `dist.json`) | CTRIMAGE-9, CTRHOST-1 | M | a release dry run in CI builds the images and the metadata lists a digest for each; the old image rows are gone |
| CTRIMAGE-11 | Spike check S25, with no domain, in the spike's CI job: with host loopback off, the host process serves a call from a container and tells two containers apart, through a relay process it starts in each container serving a Unix socket there (the host API's transport on Windows); two container networks in one session; a run on its own volume reaching the Runner through the relay, with the host carrying its frames, and inputs copied into the run's volume by the host. The result goes into the plan's direction file | CTRIMAGE-1 | S | the `spike` job of `sandbox-wslc.yml` records S25, and DIRECTION names the transport |
| CTRIMAGE-12 | The owner's run of the spike in the test-domain lab (CTRIMAGE-7), the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. CTRIMAGE-1's row leaves this subject when its branch merges, since its CI half is done | CTRIMAGE-1, CTRIMAGE-7 | S | the owner's `results.zip` is recorded in the direction file, with the tasks it changes |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

### CTRIMAGE-P21: the names that still say `dbdatagateway` after the release rename (default, awaiting the owner)

**Context.** The programs, release tags, zips, MSIs, images and install folders are `dbdatakit-<service>`. The product id a server reports is
another name: `/version`, the join and the announcement carry it, the console keys its servers, screens, approvals, lineage and deploy routes by it
(`ServerProducts`, `ConnectionCopy`, `DeployTarget`), and the state keeps it (`GatewayState.ServiceId`, `RunnerNames.ServiceId`, the Gateway's local
admin channel, the console's `instances.yaml`). Beside it a few other names follow the old one: the default data and client folders under
`%LOCALAPPDATA%` (`dbdatarunner\server`, `dbdataworkspace\server`, `dbdatagateway\client`, `dbdatarunner\client`), the compose files' instance
name (`DBDATAKIT_INSTANCE_NAME: dbdatagateway`), the testenv profiles (`testenv.sh env dbdatagateway`) and the workflow files
(`dbdatagateway-release.yml`, named for the product folder).

**Scenario.** Ana installs `dbdatakit-gateway-v2026.12.10.1200-linux-x64.zip` into `/opt/dbdatakit-gateway` and joins it to the console.
`dbdatakit-console instance list` shows `gateway-1  https://...  dbdatagateway 2026.12.10.1200`, and the Upgrades screen lists the Gateway's releases
under `dbdatagateway`, read from the tags `dbdatakit-gateway/v...`.

**Options.**

1. As built (the default): these names stay. The console maps a product id to its release name (`SuiteService.ReleaseName`) where it reads the
   feed; nothing stored changes.
2. Rename the product id to the program's name too, and the other names with it, as a task of its own: it changes what the servers send when they
   join and what the console and the state store (a clean break: the instances and state an earlier install stored are not read), and every
   product test that names a product. It is bigger than this task (an L), so it was not built.

**Recommendation.** Option 2 as its own task, if the owner wants one name everywhere ("renames everywhere avoid terminology mismatches"); option 1
until then.

### CTRIMAGE-P22: the compatibility check of the first release under the new names (default, awaiting the owner)

**Context.** `scripts/check_compatibility.py` checks a build against the product's latest stable release, found by its tag `<product>/v...`. No
release has a `dbdatakit-gateway/v...` tag yet.

**Scenario.** The suite release of 2026-12-10 is the first under the new names. Its compatibility check finds `dbdatagateway/v2026.12.1.100` as
the Gateway's previous release and compares the generation and the formats with it.

**Options.**

1. As built (the default): the check's `ALIASES` lists each renamed product's earlier names, as it already did for `dbdataproxy`, so the earlier
   tags count as its releases.
2. No aliases: the first release under the new names is checked against nothing ("no stable release yet"), the next one against the first.

**Recommendation.** Option 1: the first release is the one most likely to break a pair with the last one, and the aliases are a list in a check,
never code in a product.

### CTRIMAGE-P23: where the MSI test gets the Gateway's package before its first release under the new name (default, awaiting the owner)

**Context.** `dist-msi-ci.yml`, started by hand and removed by CTRIMAGE-5, builds the console's and the Runner's packages from the commit and
downloads the Gateway's from its newest stable release, because the Gateway's Windows package is built on Windows. It used to map the Gateway to its
releases under the name before the proxy rename.

**Scenario.** Ben starts the workflow on 2026-12-08. The build job stops with `has no stable release dbdatakit-gateway/v<version> yet, so there is
no Gateway package to build its MSI from`; after the first suite release under the new names it runs as before.

**Options.**

1. As built (the default): the job reads `dbdatakit-gateway/v...` only and says what is missing until the first release.
2. Build the Gateway's Windows package in the workflow (a Windows job running `DbDataGateway/build/package.ps1`), so the job needs no release.
3. Read the newest `dbdatagateway/v...` release until the first new one, as the earlier mapping did.

**Recommendation.** Option 1: the workflow is deleted by CTRIMAGE-5, and the gap lasts until the next suite release.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
