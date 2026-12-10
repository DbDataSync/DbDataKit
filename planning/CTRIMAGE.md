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
| CTRIMAGE-2 | The base image and the console's and the Gateway's images, started from the spike's Dockerfiles: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model); one image per service built on it, each with its own unprivileged `USER` and entry point; packages installed with `scripts/apt-install.sh --archives`, DuckDB and the Build library from `duckdb-cache` and `native-cache`, as the Gateway's Dockerfile does today (an `apt-get` in a build fails in a cloud session); each image's health check calls the program's `health check` command, as today's images do; a CI job builds them; a CI check finds no setuid or setgid file in any image; the licence of each native part is checked and shipped in the image, as Bun's is. The images join the console the way the quickstart joins (`setup.members` and the shared volume `join`, `docs/install.md`, "Docker Compose"), not by announcement | none | M | CI builds the base, console and Gateway images and the setuid check passes; `dist/compose/check.sh` starts the two, each running as its own user ID, and the Gateway joins the console with no `instance confirm` |
| CTRIMAGE-9 | The Runner's and the Workspace's images (neither has a Dockerfile today) and the minimal runtime image for sandboxed runs, with its own user, `tar` (the host copies a run's files in and out with it) and none of the services' programs, which replaces `DbDataSandbox/runtime-image` and is named by the launcher's `runtimes` setting. Until CTRSANDBOX-1, a Runner in a container has no sandbox and runs author code only with `sandbox.missing: allow` | CTRIMAGE-2 | M | CI builds the three images and the setuid check passes; `dist/compose/check.sh` starts the four services, each as its own user ID, joined, and a Build refresh task runs on the Runner's container |
| CTRIMAGE-3 | A service's files split between a host folder and a volume. Today a service has one folder (`DBDATAKIT_DATA_<X>`, `/data` in the images) with its settings, secrets, certificate and state. On the host folder: `server.yaml` or `settings.yaml`, `join-request.yaml`, `FIRST-RUN.txt`, `startup-failure-*.txt` and backups. On the volume: the secret store and its key ring, the certificate, git workspaces, packages, caches and DuckDB files, under a second folder setting beside `DBDATAKIT_DATA_<X>`. Every path comes from configuration, so no service code depends on running in a container. The Gateway's local admin channel (the only one today; the other three get theirs with INSTALLER-7) is a socket in a folder inside its own container (a tmpfs or the volume, since the root is read-only), which no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-9 | M | the image test starts each service with its host folder and volume and finds each file where the list puts it; no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-8 | SQLite is no longer a service's state engine: a service's configuration (and `state move`, and the console's state connections) that names SQLite fails at start or is refused, naming the setting; the services' state suites run on SQL Server and PostgreSQL only. The SQLite engine stays in `DbDataKit.State` for local, single-process uses, which a production state engine never is: Sync's own run state (`DbDataSync.State`), `RunSimulator` in `DbDataKit.Jobs.Testing` (an author's job tests with no server) and `dbdatabuild connection refresh --results` (owner, 2026-12-06: the reasons for removing SQLite were its locking and its tests on Windows, and that no production state is SQLite; both are avoided this way). Tests of SQLite-only service behaviour go with it; SQLite may stay in tests wherever it helps, during the transition or for good (owner, 2026-12-06). The quickstart uses a PostgreSQL container. It lists what it voids (CI-21, CI-24, the SQLite rows of the docs, among them the write-ahead log setting in `Shared/src/DbDataKit.State/README.md`) and updates them. The places found by the audit of the tests' move to PostgreSQL: behaviour tied to "SQLite is one instance's state" (`GatewayState.IsGroup`, `RunnerNames.IsGroup`, `ServingInstanceLease`, `RunnerHost`, `ConsoleActivitySource`, the SQLite path of `ConsoleKnowledgeIndex`; with SQLite gone every state is a group's); `StateConnections.tsx`, `stateApi.ts`, `StateConnectionsController`, `ConsoleStateConnections`; `state move --to-sqlite` and the API's `sqlite_path`; `StateEndpoint.SqliteFile`; `EngineSupport` (SQLite 3.35); the four `dist.json` notes, `scripts/check_dist_state.py`, `dist/README.md`; `scripts/affected.py`'s SQLite patterns; the Playwright story `runner.spec.ts` that writes the Runner's `state.db`; the tests that stay on SQLite until this task (the Gateway's `ManagementTests` started `Alone`, `GroupStateTests.A_second_instance_against_a_sqlite_state...`, `GatewayStateSettingsTests.Nothing_named_is_sqlite...`; the console's `ConsoleStateEngineTests`, `ConsoleStateSettingsFileTests`, `ConsoleActivityTests.On_its_own_sqlite_file...`, `ConsoleScaleOutTests`, `ConsoleStateSnapshotVerbTests.On_sqlite_...`; the Runner's `GroupTests.SQLite_refuses_a_second_server...`, `RunnerServerTests.A_restart_marks_the_runs...`, the `StateApiTests` dry run to a SQLite file) | none | M | the services' state suites pass with no SQLite rows; a test starts a service with `engine: sqlite` and checks the message; Sync's, `RunSimulator`'s and Build's SQLite uses still pass their tests |
| CTRIMAGE-10 | The release builds and pushes the service images and the runtime image in place of the two image rows of `suite-release.yml`, writes their digests into the release's metadata (which the host service checks, CTRHOST-4), and releases the host service as a product (its `dist.json`) | CTRIMAGE-9, CTRHOST-1 | M | a release dry run in CI builds the images and the metadata lists a digest for each; the old image rows are gone |
| CTRIMAGE-12 | The owner's first run of the test-domain lab (`testenv/windows-domain/`, its README has the steps from a bare Ubuntu machine to `results.zip`, and what to send back when a step fails) on the owner's Ubuntu machine with KVM, with the fixes to `testenv/windows-domain/` that run finds; then the owner's run of the spike in that lab, the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. The spike package and its CI half are built: `Shared/tests/DbDataKit.Containers.Spike` (its `package/README.md` has the owner's steps), the jobs `spike` and `spike-images` of `sandbox-wslc.yml`, and what CI found in SPIKE.md | none | S | the lab is built from its README's steps and `spike.ps1 check` passes on `srv1`, with the README changed for every fix the run needed; the owner's `results.zip` is recorded in the direction file, with the tasks it changes |
| CTRIMAGE-14 | The rest of the tests' move to the run's state engine (`DbDataKit.Testing.State`, `DBDATAKIT_TEST_STATE_ENGINE`; `Shared/src/DbDataKit.Testing.State/README.md`). The Servers suite's tests that open a provider type on a test database (`StoreDeployOnRunnerTests`, `CatalogReadFromRunnerTests`, `DraftReadBeforePublishTests`, `GroupJoinByTokenTests`) reach it through the library. `StateCliHarness` (State.Cli), `StateApiHarness` (State.Api) and `StateVerbDatabases` (the Gateway's and the console's suites, identical; its `EverythingUnder` moves to the library) fold into the library. Removes the adapter of CTRIMAGE-4: the State suite's `StateEngines`, which 14 Shared test projects link, is replaced at its call sites by `TestStateDatabase` and deleted. `ConsoleStateConnectionsTests` and the Gateway's tests of a group take `TestEngines.AnyServer`, so the Gateway's suite passes on any run engine. A check (or a test of the library that reads the test projects) fails when a test outside the library opens a provider type on a test database or calls `ClearAllPools`. The library gets a core without xunit, then Build's `ScratchStateDatabase` and Sync's `RunnerRig` and `StateEngineFixture` use it where they open a service's state (Sync's own run state, `RunSimulator` and Build's local results stay on SQLite). CI shows the console's `test` job within its limit and the Runner's `state-engines` job green | none | M | the check passes; no file links `StateEngines.cs`; the Gateway's suite passes with `DBDATAKIT_TEST_STATE_ENGINE=mssql` and `=sqlite`; the console's `test` job and the Runner's `state-engines` job pass in CI |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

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

### CTRIMAGE-P26: the console's default folders under `%LOCALAPPDATA%` (default, awaiting the owner)

**Scenario.** A developer runs `dbdatakit-console server run` on a laptop with no `--repo` and no `DBDATAKIT_DATA_SERVER`. The console keeps its files
in `%LOCALAPPDATA%\dbdatakit-console\console` and the identity home in `%LOCALAPPDATA%\dbdatakit-console\identity`. A Runner run the same way uses
`%LOCALAPPDATA%\dbdatakit-runner\server`, a Workspace `%LOCALAPPDATA%\dbdatakit-workspace\server`.

**Options.**

1. As built (the default): only the first folder is renamed, so the console keeps `console` and `identity` under it.
2. `%LOCALAPPDATA%\dbdatakit-console\server` and `...\identity`, so `server` is the console's folder as it is under `%ProgramData%\DbDataKit`.

**Recommendation.** Option 1: the rename stays a rename. Option 2 is a one-line change if the owner prefers the install's folder name.

### CTRIMAGE-P27: names the rename left as they are (default, awaiting the owner)

**Scenario.** After the rename a person signs in to the console's web app and reads "Sign in to dbdatakit"; a developer runs
`eval "$(testenv/testenv.sh env dbdatakit)"` for the console's and the shared state suites; the MSI job registers the Gateway's Windows service as
`dbdatagateway`, which Windows takes for `DbDataGateway`.

**Options.**

1. As built (the default): the web app's brand (`PRODUCT` in `Shared/web/console/src/ConsoleShell.tsx`, shown text, not an id), testenv's
   `dbdatakit` profile (it serves several suites, not one service) and the MSI job's lower-case service name (it tests that Windows ignores case)
   stay; only the Gateway's testenv profile is renamed (`dbdatakit-gateway`). The brand and the MSI line are marked `retired-name-ok`.
2. Rename the brand to `dbdatakit-console` and the profile to `dbdatakit-console` too.

**Recommendation.** Option 1: none of the three is a product id. `CLAUDE.md` still names `testenv.sh env dbdatagateway` (line 80), which the owner
changes to `dbdatakit-gateway`; until then it is in `scripts/program_names_baseline.txt`.

### CTRIMAGE-P28: what follows the product ids, and what an old server gets (default, awaiting the owner)

**Scenario.** A Runner of an earlier release announces itself to a console of this release as `dbdatarunner`. The console refuses it as "the
product is not one this console manages", as it refuses any unknown product. The Gateway's MCP module now names itself `dbdatakit-gateway` to an
agent, the console's `dbdatakit-console`; the Workspace commits as `<user>@dbdatakit-workspace.local`; the Gateway's group session key and the
Runner's group key carry check texts with the new names, so a key written by an earlier release does not verify; `state init --topology install`
takes a service name with dashes (`dbdatakit-gateway`, which becomes `dbdatakit_gateway` in a schema name, as before).

**Options.**

1. As built (the default): every name made from a product id follows it; no message names the new id for an old one.
2. As 1, and the console's table of renamed products (`RenamedProducts`, which names DbDataProxy today) also refuses the three old ids with a
   message naming the new one.

**Recommendation.** Option 1: the suite is upgraded as a whole before its first stable release and the release notes say what breaks. Option 2 is
three lines and a test if the owner wants the message.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
