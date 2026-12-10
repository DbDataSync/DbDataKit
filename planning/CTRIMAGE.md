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
| CTRIMAGE-2 | The base image and the console's and the Gateway's images, started from the spike's Dockerfiles: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model); one image per service built on it, each with its own unprivileged `USER` and entry point; packages installed with `scripts/apt-install.sh --archives`, DuckDB and the Build library from `duckdb-cache` and `native-cache`, as the Gateway's Dockerfile does today (an `apt-get` in a build fails in a cloud session); each image's health check calls the program's `health check` command, as today's images do; a CI job builds them; a CI check finds no setuid or setgid file in any image; the licence of each native part is checked and shipped in the image, as Bun's is. The images join the console the way the quickstart joins (`setup.members` and the shared volume `join`, `docs/install.md`, "Docker Compose"), not by announcement | none | M | CI builds the base, console and Gateway images and the setuid check passes; `dist/compose/check.sh` starts the two, each running as its own user ID, and the Gateway joins the console with no `instance confirm` |
| CTRIMAGE-9 | The Runner's and the Workspace's images (neither has a Dockerfile today) and the minimal runtime image for sandboxed runs, with its own user, `tar` (the host copies a run's files in and out with it) and none of the services' programs, which replaces `DbDataSandbox/runtime-image` and is named by the launcher's `runtimes` setting. Until CTRSANDBOX-1, a Runner in a container has no sandbox and runs author code only with `sandbox.missing: allow` | CTRIMAGE-2 | M | CI builds the three images and the setuid check passes; `dist/compose/check.sh` starts the four services, each as its own user ID, joined, and a Build refresh task runs on the Runner's container |
| CTRIMAGE-3 | A service's files split between a host folder and a volume. Today a service has one folder (`DBDATAKIT_DATA_<X>`, `/data` in the images) with its settings, secrets, certificate and state. On the host folder: `server.yaml` or `settings.yaml`, `join-request.yaml`, `FIRST-RUN.txt`, `startup-failure-*.txt` and backups. On the volume: the secret store and its key ring, the certificate, git workspaces, packages, caches and DuckDB files, under a second folder setting beside `DBDATAKIT_DATA_<X>`. Every path comes from configuration, so no service code depends on running in a container. The Gateway's local admin channel (the only one today; the other three get theirs with INSTALLER-7) is a socket in a folder inside its own container (a tmpfs or the volume, since the root is read-only), which no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-9 | M | the image test starts each service with its host folder and volume and finds each file where the list puts it; no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-10 | The release builds and pushes the service images and the runtime image in place of the two image rows of `suite-release.yml`, writes their digests into the release's metadata (which the host service checks, CTRHOST-4), and releases the host service as a product (its `dist.json`) | CTRIMAGE-9, CTRHOST-1 | M | a release dry run in CI builds the images and the metadata lists a digest for each; the old image rows are gone |
| CTRIMAGE-12 | The owner's first run of the test-domain lab (`testenv/windows-domain/`, its README has the steps from a bare Ubuntu machine to `results.zip`, and what to send back when a step fails) on the owner's Ubuntu machine with KVM, with the fixes to `testenv/windows-domain/` that run finds; then the owner's run of the spike in that lab, the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. The spike package and its CI half are built: `Shared/tests/DbDataKit.Containers.Spike` (its `package/README.md` has the owner's steps), the jobs `spike` and `spike-images` of `sandbox-wslc.yml`, and what CI found in SPIKE.md | none | S | the lab is built from its README's steps and `spike.ps1 check` passes on `srv1`, with the README changed for every fix the run needed; the owner's `results.zip` is recorded in the direction file, with the tasks it changes |
| CTRIMAGE-14 | What is left of the tests' move to the run's state engine: CI shows that the test changes hold there. The changes are built (the Servers suite's four tests and the State CLI's, State API's and verb tests reach their databases through `DbDataKit.Testing.State`; `StateEngines.cs` is gone; the library has a core without xunit, `DbDataKit.Testing.State.Core`, which Sync's `RunnerRig` and State.Engines' `ServiceScratch` use; `scripts/check_test_state_access.py`; the Gateway's group tests on `TestEngines.AnyServer`). The services' suites run on SQL Server and PostgreSQL only, since services refuse SQLite at start | none | S | in CI: the Gateway's suite passes with `DBDATAKIT_TEST_STATE_ENGINE=mssql` and `=postgres`, the console's `test` job passes within its 20 minutes, and the Runner's `state-engines` job passes |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

### CTRIMAGE-P35: Sync's `StateEngineFixture` keeps its own way to its databases (default, awaiting the owner)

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

The task that removed SQLite as a service's state engine was written to void CI-21, the Windows flake of `ProtocolTests.A_job_that_ignores_the_cancel...(engine: "Sqlite")`. That theory row is
a local use (the Jobs library's own store) and still runs on Windows in the shared libraries' job, so the flake can still happen after this task.
`planning/CI.md` now says CI-21 goes with CTRIMAGE-5, as `planning/plans/CONTAINERS/PHASES.md` already did.

- A (written): CI-21 stays until the Windows runs it serves are gone.
- B: drop CI-21 now and accept the flake on the shared job.

Recommendation: A.

### CTRIMAGE-P33: an administrator hands a group's data source to another client (default, awaiting the owner)

Every Gateway now keeps its state on a server engine, so a data source a client publishes is the group's, kept in the state and served from
`group/connections/`. `POST /api/v1/data-sources/{name}/adopt` only knew a file in the configuration folder: an administrator who hands the
data source `sales-ro` from the Workspace key `build-2` to `build-1` got "There is no data source 'sales-ro'".

- A (built): the call publishes the group's next version of the file with `managed_by: build-1`, served at once by this instance and by the
  others when they next look; the answer and the audit are the ones a file in the configuration folder gives.
- B: refuse it and send the administrator to the hand-over of a whole client (`PUT /api/v1/settings/handovers/{client}`).

Recommendation: A; without it the hand-over of one data source that worked on a single Gateway is gone.

### CTRIMAGE-P34: the secrets overview gives no date on the Gateway (question, awaiting the owner)

The secrets overview (`GET /api/v1/secrets/overview`) lists when each secret was last changed (`updated`). The encrypted file store gives that
date; the store a Gateway group keeps in its state does not. Since every Gateway is now a group, the overview shows `updated: null` for every
secret, and the test now checks only that the field is there.

- A (as built): `updated` stays null on the Gateway.
- B: a task that has the state's secret store keep and report the date of each change.

Recommendation: B, as a task of its own; it adds a column to a state module and is outside this task.

### CTRIMAGE-P36: the Gateway's tests of how its state is chosen still name each server engine (default, awaiting the owner)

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

### CTRIMAGE-P37: what the check of test databases looks for (default, awaiting the owner)

**Context.** `scripts/check_test_state_access.py` fails when a test file that makes a test database through the library also opens a provider type
itself or calls `ClearAllPools`. It looks for the SQL Server and PostgreSQL types only. The services now refuse SQLite as their state engine, so
their suites make server databases only; SQLite state databases are left in the suites of the state library and the command lines, which test
that engine on purpose (a lock it holds, a file it deletes).

**Scenario.** The Gateway's `GroupStateTests` and the console's `ConsoleStateSnapshotVerbTests` still call `SqliteConnection.ClearAllPools()` in
their cleanup before they delete their folders. The check passes them. A test that writes `new NpgsqlConnection(db.RealConnection)` fails the
check, naming the file and the line, and the test uses `db.OpenConnection()` (or `db.OpenConnection(connectionString)` for a string it made from
`RealConnection`) instead.

**Options.**

1. As built (the default): the server providers only, in every suite. A service's test may still clear SQLite's pools in its cleanup, and the
   state library's and command lines' tests keep naming SQLite's types.
2. SQLite's types too, in the services' suites only (the Gateway, the console, the Runner, the Workspace): a service's test that names
   `SqliteConnection` or clears its pools fails the check, and the cleanup calls above go. The state library's and command lines' suites keep
   SQLite's types, as they test that engine. The earlier form of this option, a library call that releases a SQLite file for the tests a service
   ran on SQLite, is dropped: no service test runs on SQLite any more.

**Recommendation.** Option 1. Option 2 would only remove a few cleanup calls that do no harm on a server run; it is worth it only if SQLite
code starts to come back into the services' suites.

### CTRIMAGE-P38: the console's default folders under `%LOCALAPPDATA%` (default, awaiting the owner)

**Scenario.** A developer runs `dbdatakit-console server run` on a laptop with no `--repo` and no `DBDATAKIT_DATA_SERVER`. The console keeps its files
in `%LOCALAPPDATA%\dbdatakit-console\console` and the identity home in `%LOCALAPPDATA%\dbdatakit-console\identity`. A Runner run the same way uses
`%LOCALAPPDATA%\dbdatakit-runner\server`, a Workspace `%LOCALAPPDATA%\dbdatakit-workspace\server`.

**Options.**

1. As built (the default): only the first folder is renamed, so the console keeps `console` and `identity` under it.
2. `%LOCALAPPDATA%\dbdatakit-console\server` and `...\identity`, so `server` is the console's folder as it is under `%ProgramData%\DbDataKit`.

**Recommendation.** Option 1: the rename stays a rename. Option 2 is a one-line change if the owner prefers the install's folder name.

### CTRIMAGE-P39: names the rename left as they are (default, awaiting the owner)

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

### CTRIMAGE-P40: what follows the product ids, and what an old server gets (default, awaiting the owner)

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
