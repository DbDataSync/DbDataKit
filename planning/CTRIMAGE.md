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
| CTRIMAGE-13 | The product ids renamed to the programs' names, a clean break with no migration code: the id a server reports on `/version`, in its join and its announcement (`dbdatagateway`, `dbdatarunner`, `dbdataworkspace` and the console's own become `dbdatakit-gateway`, `dbdatakit-runner`, `dbdatakit-workspace`, `dbdatakit-console`), the console's keys for its servers, screens, approvals, lineage and deploy routes (`ServerProducts`, `ConnectionCopy`, `DeployTarget`), the ids the state keeps (`GatewayState.ServiceId`, `RunnerNames.ServiceId`, the Gateway's local admin channel, the console's `instances.yaml`), the default data and client folders under `%LOCALAPPDATA%`, the compose files' instance names and testenv's profile names; `SuiteService.ReleaseName`'s mapping goes, since the two names are one; instances and state an earlier install stored are not read, and the release notes say so; `scripts/check_program_names.py` covers the old ids | none | L | `scripts/check_program_names.py` passes with the old ids in its list, the product suites pass, and the development instance joins its four services under the new ids |
| CTRIMAGE-2 | The base image and the console's and the Gateway's images, started from the spike's Dockerfiles: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model); one image per service built on it, each with its own unprivileged `USER` and entry point; packages installed with `scripts/apt-install.sh --archives`, DuckDB and the Build library from `duckdb-cache` and `native-cache`, as the Gateway's Dockerfile does today (an `apt-get` in a build fails in a cloud session); each image's health check calls the program's `health check` command, as today's images do; a CI job builds them; a CI check finds no setuid or setgid file in any image; the licence of each native part is checked and shipped in the image, as Bun's is. The images join the console the way the quickstart joins (`setup.members` and the shared volume `join`, `docs/install.md`, "Docker Compose"), not by announcement | CTRIMAGE-13 | M | CI builds the base, console and Gateway images and the setuid check passes; `dist/compose/check.sh` starts the two, each running as its own user ID, and the Gateway joins the console with no `instance confirm` |
| CTRIMAGE-9 | The Runner's and the Workspace's images (neither has a Dockerfile today) and the minimal runtime image for sandboxed runs, with its own user, `tar` (the host copies a run's files in and out with it) and none of the services' programs, which replaces `DbDataSandbox/runtime-image` and is named by the launcher's `runtimes` setting. Until CTRSANDBOX-1, a Runner in a container has no sandbox and runs author code only with `sandbox.missing: allow` | CTRIMAGE-2 | M | CI builds the three images and the setuid check passes; `dist/compose/check.sh` starts the four services, each as its own user ID, joined, and a Build refresh task runs on the Runner's container |
| CTRIMAGE-3 | A service's files split between a host folder and a volume. Today a service has one folder (`DBDATAKIT_DATA_<X>`, `/data` in the images) with its settings, secrets, certificate and state. On the host folder: `server.yaml` or `settings.yaml`, `join-request.yaml`, `FIRST-RUN.txt`, `startup-failure-*.txt` and backups. On the volume: the secret store and its key ring, the certificate, git workspaces, packages, caches and DuckDB files, under a second folder setting beside `DBDATAKIT_DATA_<X>`. Every path comes from configuration, so no service code depends on running in a container. The Gateway's local admin channel (the only one today; the other three get theirs with INSTALLER-7) is a socket in a folder inside its own container (a tmpfs or the volume, since the root is read-only), which no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-9 | M | the image test starts each service with its host folder and volume and finds each file where the list puts it; no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-8 | SQLite is no longer a service's state engine: a service's configuration (and `state move`, and the console's state connections) that names SQLite fails at start or is refused, naming the setting; the services' state suites run on SQL Server and PostgreSQL only. The SQLite engine stays in `DbDataKit.State` for local, single-process uses, which a production state engine never is: Sync's own run state (`DbDataSync.State`), `RunSimulator` in `DbDataKit.Jobs.Testing` (an author's job tests with no server) and `dbdatabuild connection refresh --results` (owner, 2026-12-06: the reasons for removing SQLite were its locking and its tests on Windows, and that no production state is SQLite; both are avoided this way). Tests of SQLite-only service behaviour go with it; SQLite may stay in tests wherever it helps, during the transition or for good (owner, 2026-12-06). The quickstart uses a PostgreSQL container. It lists what it voids (CI-21, CI-24, the SQLite rows of the docs, among them the write-ahead log setting in `Shared/src/DbDataKit.State/README.md`) and updates them. The places found by the audit of the tests' move to PostgreSQL: behaviour tied to "SQLite is one instance's state" (`GatewayState.IsGroup`, `RunnerNames.IsGroup`, `ServingInstanceLease`, `RunnerHost`, `ConsoleActivitySource`, the SQLite path of `ConsoleKnowledgeIndex`; with SQLite gone every state is a group's); `StateConnections.tsx`, `stateApi.ts`, `StateConnectionsController`, `ConsoleStateConnections`; `state move --to-sqlite` and the API's `sqlite_path`; `StateEndpoint.SqliteFile`; `EngineSupport` (SQLite 3.35); the four `dist.json` notes, `scripts/check_dist_state.py`, `dist/README.md`; `scripts/affected.py`'s SQLite patterns; the Playwright story `runner.spec.ts` that writes the Runner's `state.db`; the tests that stay on SQLite until this task (the Gateway's `ManagementTests` started `Alone`, `GroupStateTests.A_second_instance_against_a_sqlite_state...`, `GatewayStateSettingsTests.Nothing_named_is_sqlite...`; the console's `ConsoleStateEngineTests`, `ConsoleStateSettingsFileTests`, `ConsoleActivityTests.On_its_own_sqlite_file...`, `ConsoleScaleOutTests`, `ConsoleStateSnapshotVerbTests.On_sqlite_...`; the Runner's `GroupTests.SQLite_refuses_a_second_server...`, `RunnerServerTests.A_restart_marks_the_runs...`, the `StateApiTests` dry run to a SQLite file) | none | M | the services' state suites pass with no SQLite rows; a test starts a service with `engine: sqlite` and checks the message; Sync's, `RunSimulator`'s and Build's SQLite uses still pass their tests |
| CTRIMAGE-10 | The release builds and pushes the service images and the runtime image in place of the two image rows of `suite-release.yml`, writes their digests into the release's metadata (which the host service checks, CTRHOST-4), and releases the host service as a product (its `dist.json`) | CTRIMAGE-9, CTRHOST-1 | M | a release dry run in CI builds the images and the metadata lists a digest for each; the old image rows are gone |
| CTRIMAGE-12 | The owner's first run of the test-domain lab (`testenv/windows-domain/`, its README has the steps from a bare Ubuntu machine to `results.zip`, and what to send back when a step fails) on the owner's Ubuntu machine with KVM, with the fixes to `testenv/windows-domain/` that run finds; then the owner's run of the spike in that lab, the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. The spike package and its CI half are built: `Shared/tests/DbDataKit.Containers.Spike` (its `package/README.md` has the owner's steps), the jobs `spike` and `spike-images` of `sandbox-wslc.yml`, and what CI found in SPIKE.md | none | S | the lab is built from its README's steps and `spike.ps1 check` passes on `srv1`, with the README changed for every fix the run needed; the owner's `results.zip` is recorded in the direction file, with the tasks it changes |
| CTRIMAGE-14 | What is left of the tests' move to the run's state engine: CI shows that the test changes hold there. The changes are built (the Servers suite's four tests and the State CLI's, State API's and verb tests reach their databases through `DbDataKit.Testing.State`; `StateEngines.cs` is gone; the library has a core without xunit, `DbDataKit.Testing.State.Core`, which Sync's `RunnerRig` and State.Engines' `ServiceScratch` use; `scripts/check_test_state_access.py`; the Gateway's group tests on `TestEngines.AnyServer`). The services' suites run on SQL Server and PostgreSQL only, since services refuse SQLite at start (CTRIMAGE-8) | none | S | in CI: the Gateway's suite passes with `DBDATAKIT_TEST_STATE_ENGINE=mssql` and `=postgres`, the console's `test` job passes within its 20 minutes, and the Runner's `state-engines` job passes |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

### CTRIMAGE-P24: Sync's `StateEngineFixture` keeps its own way to its databases (default, awaiting the owner)

**Context.** The test state library has a core without xunit (`DbDataKit.Testing.State.Core`), which Sync's `RunnerRig` now uses to make the
Runner's state database. Sync's `StateEngineFixture` makes the databases of Sync's cross-engine state tests itself.

**Scenario.** `CrossEngineStateTests` runs on SQL Server: it makes its database on `DBDATAKIT_TEST_SQLSERVER`, and its PostgreSQL one on the
`postgres-logical` server, and opens Sync's own run state through the driver libraries Sync installs (`dbdatasync` loads them the same way in
production). Moved to the core, the fixture would make its databases on the plain `postgres` server through the SqlClient and Npgsql factories the
library registers, so the test would no longer cover the drivers Sync installs.

**Options.**

1. As built (the default): `StateEngineFixture` stays as it is; only `RunnerRig`, which opens a service's state, uses the core.
2. The fixture uses the core to make and drop its databases, and keeps opening them through Sync's drivers. The core then needs a way to name the
   `postgres-logical` server as an engine of its own.

**Recommendation.** Option 1: the fixture tests Sync's drivers, not a service's state, which is what the core is for.

### CTRIMAGE-P25: the test-domain lab leaves S23 and S20's PostgreSQL sign-in to CI (default, awaiting the owner)

**Context.** The spike's `linux-check.sh` (S23: S19 to S21 in a container under Docker on Linux) and S20's PostgreSQL sign-in need a Linux
machine with Docker and a PostgreSQL with GSSAPI in the domain. The test-domain lab has two Windows VMs and neither of those. The Linux job of
"Sandbox wslc check" runs both on every run, against testenv's Samba AD domain and `testenv/samba-ad/postgres-gss.sh`.

**Scenario.** The owner builds the lab, runs the spike on `srv1` and sends back `results.zip`. Its `results.md` shows S20's PostgreSQL part as
`skipped` (no `PostgresHost` in the settings) and has no S23 record. The S23 and PostgreSQL results come from CI's artifacts
`spike-linux-results` instead, signed in to Samba, not to a Windows domain controller.

**Options.**

1. As built (the default): the lab leaves both out, and its README says that CI runs them against the Samba domain.
2. The Ubuntu host runs `linux-check.sh` against the lab: Docker on the host, and its resolver pointed at `dc1` for `lab.test`, plus a second
   SPN on the service account for the host's name. About a day of work in `lab.sh` and the README; PostgreSQL stays out.
3. A Linux VM in the lab, joined to the domain, with Docker and PostgreSQL with GSSAPI: S23 and S20's PostgreSQL part run against Windows.
   A third kind of image (a Linux Packer build) and about 4 GB more memory, which still fits 32 GB beside `dc1` and `srv1`.

**Recommendation.** Option 1. The Kerberos path from a Linux container is the same against Samba and against Windows (AES keys, a keytab from the
password, an SPN on the account), and CI checks it on every run. Option 3 is the one to take if the owner's run finds a difference between the
two domains in S19 to S21; it would be a task of its own.

### CTRIMAGE-P26: the Gateway's tests of how its state is chosen still name each server engine (default, awaiting the owner)

**Context.** `GroupStateTests` runs its group tests on `TestEngines.AnyServer`: the run's engine when it is a server, otherwise a server that is
up. `GatewayStateSettingsTests` keeps three theories over `postgres` and `mssql`, which check that the Gateway starts on the engine its settings
name.

**Scenario.** The Gateway's CI job runs with `DBDATAKIT_TEST_STATE_ENGINE=postgres` and only PostgreSQL up: the group tests run on
PostgreSQL, and the three theories run on PostgreSQL and skip on SQL Server. A developer runs the suite with `=mssql` on a machine with both servers
up: the group tests run once, on SQL Server, and the three theories run on both engines.

**Options.**

1. As built (the default): the theories stay, since what they check is the choice of engine.
2. They also take `AnyServer`, and the choice of engine is checked only on the run's engine.

**Recommendation.** Option 1.

### CTRIMAGE-P27: what the check of test databases looks for (default, awaiting the owner)

**Context.** `scripts/check_test_state_access.py` fails when a test file that makes a test database through the library also opens a provider type
itself or calls `ClearAllPools`. It looks for the SQL Server and PostgreSQL types only.

**Scenario.** `ConsoleScaleOutTests` moves a SQLite state to a server and calls `SqliteConnection.ClearAllPools()` before it deletes the folder
of the SQLite file. The check passes it. A test that writes `new NpgsqlConnection(db.RealConnection)` fails the check, naming the file and the
line, and the test uses `db.OpenConnection()` instead.

**Options.**

1. As built (the default): the server providers only. A test may still clear SQLite's pools before it deletes a file it made.
2. SQLite's types too, with the library offering a call that releases a SQLite file. The tests that would change are those CTRIMAGE-8 moves off
   SQLite, so this waits for it.

**Recommendation.** Option 1 now; option 2 is not needed once CTRIMAGE-8 has moved those tests.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
