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
- State engines: a service's state is on SQL Server or PostgreSQL; SQLite stays for state one program keeps for itself (`dbdatasync`'s run state,
  `RunSimulator`, `dbdatabuild connection refresh --check-results`).
- Installs: MSI (`dist/msi.py`, `dist-msi-ci.yml`), `install.sh`, `install.ps1 -InstallService`, Scoop; Windows and systemd hosting per service.
- The development instance runs the four services as processes (`scripts/dev-instance.sh`), with SQLite state.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRIMAGE-13 | The product ids renamed to the programs' names, a clean break with no migration code: the id a server reports on `/version`, in its join and its announcement (`dbdatagateway`, `dbdatarunner`, `dbdataworkspace` and the console's own become `dbdatakit-gateway`, `dbdatakit-runner`, `dbdatakit-workspace`, `dbdatakit-console`), the console's keys for its servers, screens, approvals, lineage and deploy routes (`ServerProducts`, `ConnectionCopy`, `DeployTarget`), the ids the state keeps (`GatewayState.ServiceId`, `RunnerNames.ServiceId`, the Gateway's local admin channel, the console's `instances.yaml`), the default data and client folders under `%LOCALAPPDATA%`, the compose files' instance names and testenv's profile names; `SuiteService.ReleaseName`'s mapping goes, since the two names are one; instances and state an earlier install stored are not read, and the release notes say so; `scripts/check_program_names.py` covers the old ids | none | L | `scripts/check_program_names.py` passes with the old ids in its list, the product suites pass, and the development instance joins its four services under the new ids |
| CTRIMAGE-2 | The base image and the console's and the Gateway's images, started from the spike's Dockerfiles: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model); one image per service built on it, each with its own unprivileged `USER` and entry point; packages installed with `scripts/apt-install.sh --archives`, DuckDB and the Build library from `duckdb-cache` and `native-cache`, as the Gateway's Dockerfile does today (an `apt-get` in a build fails in a cloud session); each image's health check calls the program's `health check` command, as today's images do; a CI job builds them; a CI check finds no setuid or setgid file in any image; the licence of each native part is checked and shipped in the image, as Bun's is. The images join the console the way INSTALLER-18 makes the quickstart join, not by announcement | CTRIMAGE-13, INSTALLER-18 | M | CI builds the base, console and Gateway images and the setuid check passes; `dist/compose/check.sh` starts the two, each running as its own user ID, and the Gateway joins the console with no `instance confirm` |
| CTRIMAGE-9 | The Runner's and the Workspace's images (neither has a Dockerfile today) and the minimal runtime image for sandboxed runs, with its own user, `tar` (the host copies a run's files in and out with it) and none of the services' programs, which replaces `DbDataSandbox/runtime-image` and is named by the launcher's `runtimes` setting. Until CTRSANDBOX-1, a Runner in a container has no sandbox and runs author code only with `sandbox.missing: allow` | CTRIMAGE-2 | M | CI builds the three images and the setuid check passes; `dist/compose/check.sh` starts the four services, each as its own user ID, joined, and a Build refresh task runs on the Runner's container |
| CTRIMAGE-3 | A service's files split between a host folder and a volume. Today a service has one folder (`DBDATAKIT_DATA_<X>`, `/data` in the images) with its settings, secrets, certificate and state. On the host folder: `server.yaml` or `settings.yaml`, `join-request.yaml`, `FIRST-RUN.txt`, `startup-failure-*.txt` and backups. On the volume: the secret store and its key ring, the certificate, git workspaces, packages, caches and DuckDB files, under a second folder setting beside `DBDATAKIT_DATA_<X>`. Every path comes from configuration, so no service code depends on running in a container. The Gateway's local admin channel (the only one today; the other three get theirs with INSTALLER-7) is a socket in a folder inside its own container (a tmpfs or the volume, since the root is read-only), which no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-9 | M | the image test starts each service with its host folder and volume and finds each file where the list puts it; no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-7 | The test-domain lab, on a Linux machine with KVM (the owner's Ubuntu 26.04): Packer builds a generalized Windows Server 2025 image (evaluation ISO, unattended install, virtio drivers, WinRM); a script makes a libvirt network and the VMs from it (`dc1`, the domain controller and DNS, which is also the spike's second machine; `srv1`, a domain member with WSL and wslc, SQL Server Developer and IIS with Windows sign-in); an Ansible playbook over WinRM promotes the domain, joins the member, makes the spike's service account with AES and its SPN, and installs what each VM needs; both VMs are snapshotted once built, so a run starts clean. It lives under `testenv/windows-domain/`, written so CI runners can be built from the same parts later (the CI subject's open design "Self-hosted runners from the test-domain lab"): the Packer template and the VM script take the VM's role and count as settings, and the playbook is split into roles (domain controller, domain member, WSL, SQL Server, IIS) that a runner's build can reuse | none | M | checked by hand, since no CI runner can run nested virtualization: the owner builds the lab from the README's steps on the Ubuntu machine, `spike.ps1 check` passes on `srv1`, and the steps and the result are in the README |
| CTRIMAGE-8 | SQLite is no longer a service's state engine: a service's configuration (and `state move`, and the console's state connections) that names SQLite fails at start or is refused, naming the setting; the services' state suites run on SQL Server and PostgreSQL only. The SQLite engine stays in `DbDataKit.State` for local, single-process uses, which a production state engine never is: Sync's own run state (`DbDataSync.State`), `RunSimulator` in `DbDataKit.Jobs.Testing` (an author's job tests with no server) and `dbdatabuild connection refresh --results` (owner, 2026-12-06: the reasons for removing SQLite were its locking and its tests on Windows, and that no production state is SQLite; both are avoided this way). Tests of SQLite-only service behaviour go with it; SQLite may stay in tests wherever it helps, during the transition or for good (owner, 2026-12-06). The quickstart uses a PostgreSQL container. It lists what it voids (CI-21, CI-24, the SQLite rows of the docs, among them the write-ahead log setting in `Shared/src/DbDataKit.State/README.md`) and updates them. The places found by the audit of the tests' move to PostgreSQL: behaviour tied to "SQLite is one instance's state" (`GatewayState.IsGroup`, `RunnerNames.IsGroup`, `ServingInstanceLease`, `RunnerHost`, `ConsoleActivitySource`, the SQLite path of `ConsoleKnowledgeIndex`; with SQLite gone every state is a group's); `StateConnections.tsx`, `stateApi.ts`, `StateConnectionsController`, `ConsoleStateConnections`; `state move --to-sqlite` and the API's `sqlite_path`; `StateEndpoint.SqliteFile`; `EngineSupport` (SQLite 3.35); the four `dist.json` notes, `scripts/check_dist_state.py`, `dist/README.md`; `scripts/affected.py`'s SQLite patterns; the Playwright story `runner.spec.ts` that writes the Runner's `state.db`; the tests that stay on SQLite until this task (the Gateway's `ManagementTests` started `Alone`, `GroupStateTests.A_second_instance_against_a_sqlite_state...`, `GatewayStateSettingsTests.Nothing_named_is_sqlite...`; the console's `ConsoleStateEngineTests`, `ConsoleStateSettingsFileTests`, `ConsoleActivityTests.On_its_own_sqlite_file...`, `ConsoleScaleOutTests`, `ConsoleStateSnapshotVerbTests.On_sqlite_...`; the Runner's `GroupTests.SQLite_refuses_a_second_server...`, `RunnerServerTests.A_restart_marks_the_runs...`, the `StateApiTests` dry run to a SQLite file) | none | M | the services' state suites pass with no SQLite rows; a test starts a service with `engine: sqlite` and checks the message; Sync's, `RunSimulator`'s and Build's SQLite uses still pass their tests |
| CTRIMAGE-10 | The release builds and pushes the service images and the runtime image in place of the two image rows of `suite-release.yml`, writes their digests into the release's metadata (which the host service checks, CTRHOST-4), and releases the host service as a product (its `dist.json`) | CTRIMAGE-9, CTRHOST-1 | M | a release dry run in CI builds the images and the metadata lists a digest for each; the old image rows are gone |
| CTRIMAGE-12 | The owner's run of the spike in the test-domain lab (CTRIMAGE-7), the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. The spike package and its CI half are built: `Shared/tests/DbDataKit.Containers.Spike` (its `package/README.md` has the owner's steps), the jobs `spike` and `spike-images` of `sandbox-wslc.yml`, and what CI found in SPIKE.md | CTRIMAGE-7 | S | the owner's `results.zip` is recorded in the direction file, with the tasks it changes |
| CTRIMAGE-14 | The rest of the tests' move to the run's state engine (`DbDataKit.Testing.State`, `DBDATAKIT_TEST_STATE_ENGINE`; `Shared/src/DbDataKit.Testing.State/README.md`). The Servers suite's tests that open a provider type on a test database (`StoreDeployOnRunnerTests`, `CatalogReadFromRunnerTests`, `DraftReadBeforePublishTests`, `GroupJoinByTokenTests`) reach it through the library. `StateCliHarness` (State.Cli), `StateApiHarness` (State.Api) and `StateVerbDatabases` (the Gateway's and the console's suites, identical; its `EverythingUnder` moves to the library) fold into the library. Removes the adapter of CTRIMAGE-4: the State suite's `StateEngines`, which 14 Shared test projects link, is replaced at its call sites by `TestStateDatabase` and deleted. `ConsoleStateConnectionsTests` and the Gateway's tests of a group take `TestEngines.AnyServer`, so the Gateway's suite passes on any run engine. A check (or a test of the library that reads the test projects) fails when a test outside the library opens a provider type on a test database or calls `ClearAllPools`. The library gets a core without xunit, then Build's `ScratchStateDatabase` and Sync's `RunnerRig` and `StateEngineFixture` use it where they open a service's state (Sync's own run state, `RunSimulator` and Build's local results stay on SQLite). CI shows the console's `test` job within its limit and the Runner's `state-engines` job green | none | M | the check passes; no file links `StateEngines.cs`; the Gateway's suite passes with `DBDATAKIT_TEST_STATE_ENGINE=mssql` and `=sqlite`; the console's `test` job and the Runner's `state-engines` job pass in CI |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

### CTRIMAGE-P26: a service with no state named stops at start (default, awaiting the owner)

Ana installs the Runner and types `dbdatakit-runner server run` with no `state:` section and no `DBDATAKIT_STATE_*` variable. Before, that meant a
SQLite `state.db` in the runner's folder. Now the runner exits with exit code 10 and says: "No state engine is named for the Runner: its state is
on SQL Server or PostgreSQL. Name the database in the state: section of <folder>/server.yaml (engine: postgres or mssql, and connection), or in
DBDATAKIT_STATE_RUNNER_ENGINE and DBDATAKIT_STATE_RUNNER_CONNECTION ...". The same holds for the console, its identity home, the Gateway and the
Workspace server, and for their `state` verbs other than `state init`.

- A (built): refuse, naming the setting; there is no default database.
- B: default to a PostgreSQL on `localhost:5432` with a database named after the service, refusing only when it does not answer.

Recommendation: A. A default address would start a service on a database nobody chose; the container host (CTRHOST) is the place that brings a
PostgreSQL for a single machine.

### CTRIMAGE-P27: `state init --topology service` is a database of the service's own (default, awaiting the owner)

`--topology service` was "a SQLite file per service". Now `dbdatakit-gateway state init --topology service --engine postgres --connection
"Host=db;Database=gateway;Username=gateway;Password=secret:state-db"` writes the `state:` section for a SQL Server or PostgreSQL database that only
this service uses, with the built-in schema names; without `--engine` and `--connection` it is refused with exit 2.

- A (built): keep the name `service` with that meaning.
- B: remove `service`, leaving `group` and `install`.

Recommendation: A. A service of its own on its own database is the common case of one machine, and it is what the `dist.json` notes and the
release note tell an administrator to run.

### CTRIMAGE-P28: the Windows legs of the services' suites run on the runner image's PostgreSQL until CTRIMAGE-5 (default, awaiting the owner)

The Windows jobs of the console, Gateway, Runner and Workspace suites kept their state in SQLite files. With SQLite refused, each now starts the
PostgreSQL that GitHub's Windows image comes with (`.github/actions/windows-postgres`), and the Runner's service test names it in `server.yaml`.
The Gateway's Windows job has to keep running anyway: its 32-bit worker tests start a Gateway, and CTRIMAGE-5 keeps that code and its job. Not yet
seen running on Windows: the first run is its proof (the image's PostgreSQL version must be 16 or newer, and it has no pgvector).

- A (built): the action in every Windows job that starts a service.
- B: remove the Windows legs of the console, Runner and Workspace suites now (part of CTRIMAGE-5 early) and keep the action only for the Gateway.

Recommendation: A, until CTRIMAGE-5 removes those legs; it is one step per job and keeps the Windows hosting code tested until then.

### CTRIMAGE-P29: the old install paths start no service until someone names a database (default, awaiting the owner)

No installer writes a `state:` section. After an MSI, Scoop, `install.sh` or `setup single-server` install, each service stops at its first start
until an administrator runs `<program> state init --topology service --engine postgres --connection ...` (the `dist.json` notes and
`dist/README.md` say so). The tests of those paths that start services with no database fail when run: `dist-msi-ci.yml`'s pairing and announce
tests (run by hand), and the suite release's install tests (`suite-scoop-e2e.ps1`, `suite-single-server-e2e.*`, `suite-systemd-e2e.sh`, dry runs
only). The Gateway's MSI test no longer expects its service to run with no configuration.

- A (built): leave the installers and their tests as they are; CTRIMAGE-5 removes them and the container host brings the database.
- B: give `setup single-server` a `--state-connection` that names each service's database, and give the install tests a PostgreSQL (a task of
  INSTALLER, about M).

Recommendation: A. B builds on code that CTRIMAGE-5 deletes.

### CTRIMAGE-P30: a SQLite change no longer runs the Windows legs of a pull request (default, awaiting the owner)

`scripts/affected.py` treated SQLite's files and lines (`*Sqlite*`, `journal_mode`, `Microsoft.Data.Sqlite`) as Windows-sensitive, because the
services' Windows tests ran on SQLite. A pull request that changes `SqliteStateDialect.cs` now runs the Linux legs only; the Windows legs run in
the full run.

- A (built): SQLite is not Windows-sensitive.
- B: keep the patterns, since `dbdatasync` and `RunSimulator` still keep a SQLite file on Windows.

Recommendation: A. The locking trouble SQLite had on Windows came from a service's many writers; a local state has one program.

### CTRIMAGE-P31: the SQLite code of the state library stays for the local uses (default, awaiting the owner)

The audit named `StateEndpoint.SqliteFile` and the SQLite row of `EngineSupport` (3.35). Both stay: `dbdatasync`, `RunSimulator` and
`dbdatabuild connection refresh --check-results` open their SQLite files through them, and `state verify --other-sqlite` compares one. A service
never reaches them, since its start and its `state` verbs refuse SQLite first.

- A (built): keep them.
- B: move the local uses to an API of their own and delete them from the services' path.

Recommendation: A; B is a refactoring with no behaviour to show for it.

### CTRIMAGE-P32: CI-21 stays until CTRIMAGE-5 (question, awaiting the owner)

CTRIMAGE-8's row says it voids CI-21, the Windows flake of `ProtocolTests.A_job_that_ignores_the_cancel...(engine: "Sqlite")`. That theory row is
a local use (the Jobs library's own store) and still runs on Windows in the shared libraries' job, so the flake can still happen after this task.
`planning/CI.md` now says CI-21 goes with CTRIMAGE-5, as `planning/plans/CONTAINERS/PHASES.md` already did.

- A (written): CI-21 stays until the Windows runs it serves are gone.
- B: drop CI-21 now and accept the flake on the shared job.

Recommendation: A.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
