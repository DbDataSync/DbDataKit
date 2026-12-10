# CTRIMAGE: the images of the four services

## Goal

The console, the Workspace, the Runner and the Gateway run from images built on one Linux base image, one image per service with its own user and
entry point, with configuration on a host folder and data on a volume per service, state on SQL Server or PostgreSQL, and the old install paths gone.
Before any of it is built, a spike proves the parts the design rests on, on Windows with wslc and in a test domain. The overall design is the plan
[CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The base image and the console's and the Gateway's images (`dist/images`): the four services' programs in `/opt/dbdatakit/<service>`, DuckDB,
  the polyglot-sql library, Bun, unixODBC with the PostgreSQL and MariaDB drivers, Kerberos and the LDAP client, a user per service (the console 10101,
  the Gateway 10102, the Runner 10103, the Workspace 10104), no setuid or setgid file, and each native part's licence (`native-parts.txt`,
  `licenses/native`), checked by `check-image.sh` in the `images` job of `dbdatakit-ci.yml`. `dist/compose` starts the two images and joins the
  Gateway (CI's test only, until CTRHOST-11). The release still builds the older `DbDataKit/Dockerfile` and `DbDataGateway/Dockerfile`.
- The sandbox runtime image and wslc support (`DbDataKit.Sandbox.Wslc`), with the probe `Shared/tests/DbDataKit.Sandbox.WslcProbe` (a session from a
  service, under a local and a virtual account, and the policy check), run in CI by `sandbox-wslc.yml` on Windows Server 2025.
- State engines: a service's state is on SQL Server or PostgreSQL; SQLite stays for state one program keeps for itself (`dbdatasync`'s run state,
  `RunSimulator`, `dbdatabuild connection refresh --check-results`).
- Installs: MSI (`dist/msi.py`, `dist-msi-ci.yml`), `install.sh`, `install.ps1 -InstallService`, Scoop; Windows and systemd hosting per service.
- The development instance runs the four services as processes (`scripts/dev-instance.sh`), with SQLite state.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRIMAGE-9 | The Runner's and the Workspace's images on the base image (`dist/images/Dockerfile.base` already holds both programs, a user for each, 10103 and 10104, Bun and the polyglot-sql library; each needs its `Dockerfile.<service>` with its `USER`, entry point and health check, a `gateway-join`-style hand-over in `dist/compose`, and its line in the `images` job of `dbdatakit-ci.yml`) and the minimal runtime image for sandboxed runs, with its own user, `tar` (the host copies a run's files in and out with it) and none of the services' programs, which replaces `DbDataSandbox/runtime-image` and is named by the launcher's `runtimes` setting. Until CTRSANDBOX-1, a Runner in a container has no sandbox and runs author code only with `sandbox.missing: allow` | none | M | CI builds the three images and the setuid check passes; `dist/compose/check.sh` starts the four services, each as its own user ID, joined, and a Build refresh task runs on the Runner's container |
| CTRIMAGE-3 | A service's files split between a host folder and a volume. Today a service has one folder (`DBDATAKIT_DATA_<X>`, `/data` in the images) with its settings, secrets, certificate and state. On the host folder: `server.yaml` or `settings.yaml`, `join-request.yaml`, `FIRST-RUN.txt`, `startup-failure-*.txt` and backups. On the volume: the secret store and its key ring, the certificate, git workspaces, packages, caches and DuckDB files, under a second folder setting beside `DBDATAKIT_DATA_<X>`. Every path comes from configuration, so no service code depends on running in a container. The Gateway's local admin channel (the only one today; the other three get theirs with INSTALLER-7) is a socket in a folder inside its own container (a tmpfs or the volume, since the root is read-only), which no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-9 | M | the image test starts each service with its host folder and volume and finds each file where the list puts it; no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-10 | The release builds and pushes the service images (`dist/images`) and the runtime image in place of the two image rows of `suite-release.yml`, deletes `DbDataKit/Dockerfile` and `DbDataGateway/Dockerfile` with their `.dockerignore` files (only those rows build them; the export layer `dist/export/Dockerfile` then builds on the Gateway's image of `dist/images`), and removes the second Dockerfile from the management-port test of `dist/tests/test_dist.py`, writes their digests into the release's metadata (which the host service checks, CTRHOST-4), and releases the host service as a product (its `dist.json`) | CTRIMAGE-9, CTRHOST-1 | M | a release dry run in CI builds the images and the metadata lists a digest for each; the old image rows are gone |
| CTRIMAGE-12 | The owner's first run of the test-domain lab (`testenv/windows-domain/`, its README has the steps from a bare Ubuntu machine to `results.zip`, and what to send back when a step fails) on the owner's Ubuntu machine with KVM, with the fixes to `testenv/windows-domain/` that run finds; then the owner's run of the spike in that lab, the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. The spike package and its CI half are built: `Shared/tests/DbDataKit.Containers.Spike` (its `package/README.md` has the owner's steps), the jobs `spike` and `spike-images` of `sandbox-wslc.yml`, and what CI found in SPIKE.md | none | S | the lab is built from its README's steps and `spike.ps1 check` passes on `srv1`, with the README changed for every fix the run needed; the owner's `results.zip` is recorded in the direction file, with the tasks it changes |
| CTRIMAGE-14 | What is left of the tests' move to the run's state engine: CI shows that the test changes hold there. The changes are built (the Servers suite's four tests and the State CLI's, State API's and verb tests reach their databases through `DbDataKit.Testing.State`; `StateEngines.cs` is gone; the library has a core without xunit, `DbDataKit.Testing.State.Core`, which Sync's `RunnerRig` and State.Engines' `ServiceScratch` use; `scripts/check_test_state_access.py`; the Gateway's group tests on `TestEngines.AnyServer`). The services' suites run on SQL Server and PostgreSQL only, since services refuse SQLite at start | none | S | in CI: the Gateway's suite passes with `DBDATAKIT_TEST_STATE_ENGINE=mssql` and `=postgres`, the console's `test` job passes within its 20 minutes, and the Runner's `state-engines` job passes |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- SANDBOX-32: what the LGPL asks of a redistributed Bun (it includes JavaScriptCore), checked for the base image too, which carries Bun in
  `/opt/dbdatakit/workspace/bun` with its `LICENSE.md` in `/usr/share/licenses/dbdatakit/bun`.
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

### CTRIMAGE-P41: the base image leaves out the built-in embedding model (default, awaiting the owner)

**Scenario.** An administrator pulls the console's image. It has no `all-MiniLM-L6-v2` files: no service loads the built-in model today (only
`DbDataKit.Knowledge.Onnx`, which no service references, can run it), and the model reaches an offline install as a published artifact
(`ModelFiles.Publish` and `Restore`), not as a file of the program.

**Options.**

1. As built (the default): the model stays out of the image; the image that first runs it (the service that can bind `builtin`, KN06's wire)
   adds it.
2. Put the two files (about 90 MB) in the base image now, fetched by hash at build time. CI then needs a cache for them, like `bun-cache`, since
   Hugging Face fails as GitHub's releases do; that is a new action and check (a task of its own, about S), and every image grows by 90 MB for
   files nothing loads.

**Recommendation.** Option 1.

### CTRIMAGE-P42: the ODBC drivers in the base image (default, awaiting the owner)

**Scenario.** An administrator adds an ODBC data source on the Gateway's container. The image has unixODBC and Ubuntu's PostgreSQL and MariaDB
drivers (`odbc-postgresql`, `odbc-mariadb`, registered in `/etc/odbcinst.ini` by their packages). A source that needs Microsoft's "ODBC Driver 18
for SQL Server" is refused with the driver manager's "Can't open lib" message; SQL Server itself is reached through the Gateway's own SqlClient
connection, which needs no ODBC driver.

**Options.**

1. As built (the default): the drivers Ubuntu ships, under their own licences (copyright files in `/usr/share/doc`).
2. Add `msodbcsql18`: its packages come from packages.microsoft.com with Microsoft's signing key and need `ACCEPT_EULA=Y`, so the release accepts
   Microsoft's licence terms for everyone who pulls the image, and the apt cache needs a second source (a task of its own, about S).

**Recommendation.** Option 1; a person who needs Microsoft's driver builds an image on the Gateway's with it.

### CTRIMAGE-P43: a one-off root container hands a member its join request in the compose files (default, awaiting the owner)

**Scenario.** `dist/compose/check.sh dist/compose/gateway.yml dbdatakit-gateway` starts the console (user 10101), which writes
`/join/gateway/join-request.yaml` readable by its own user only. Once the console is healthy, the service `gateway-join` (the Gateway's image,
`user: "0"`) runs `take-join-request.sh /join/gateway /data 10102:10102`: it copies the request into the Gateway's data volume, owned by 10102,
mode 0600, removes it from `join` and exits. The Gateway then starts with its image's own entry point, as 10102, and joins.

**Options.**

1. As built (the default): the hand-over in the test's setup; no product code changes, and the Gateway's container never runs as root.
2. Every image shares a group (10100, as the spike's did) and the console writes the request group-readable: a product change that lets every
   service's user read every other member's token in a shared folder.
3. The member's entry point starts as root, takes the request and drops to its user (`setpriv`): the Gateway's container then runs as root first,
   and the check that each service runs as its own user can no longer read it from the image.

**Recommendation.** Option 1. The host service does the same job later (CTRHOST-9 writes the request into the service's host folder), so the
product stays as it is.

### CTRIMAGE-P44: the user of each service (default, awaiting the owner)

**Scenario.** `docker inspect -f '{{.Config.User}}' dbdatakit-gateway:dev` says `10102:10102`. The base image makes `dbdatakit-console` 10101,
`dbdatakit-gateway` 10102, `dbdatakit-runner` 10103 and `dbdatakit-workspace` 10104, in the order of their port blocks, each in a group of its own
number. A volume written by an earlier image (the console's ran as 1654, the Gateway's as root) needs a `chown` before the new image opens it (the
release notes say so).

**Options.**

1. As built (the default): these IDs, a group per service.
2. One group for the four (the spike's 10100), so a folder can be shared by group.

**Recommendation.** Option 1: no folder is shared between services, and the host service gives each container only its own.

### CTRIMAGE-P45: the release keeps the older Dockerfiles until it moves to the new images (default, awaiting the owner)

**Scenario.** A pull request builds and tests the images of `dist/images` in the `images` job of `dbdatakit-ci.yml`, which replaces the jobs
`image` and `compose`. `suite-release.yml` still builds and pushes `DbDataKit/Dockerfile` and `DbDataGateway/Dockerfile`, and the export layer
still builds on the latter, so no pull request builds those two files any more; a change that breaks them shows in the release's dry run.

**Options.**

1. As built (the default): CTRIMAGE-10 moves the release to `dist/images` and deletes the two files.
2. Keep the old `image` job building `DbDataKit/Dockerfile` until then: about ten more minutes of CI on each pull request that changes the console.

**Recommendation.** Option 1.

### CTRIMAGE-P46: the compose files kept as the apps test's setup, and what the quickstart page says (default, awaiting the owner)

**Scenario.** A developer follows `docs/apps-testing.md`: builds the images, runs `docker compose -f dist/compose/quickstart.yml -f
dist/compose/quickstart-apps.yml up -d --wait` and publishes the sample apps. `quickstart.yml` and `quickstart-apps.yml` stay for that manual test
and CI checks `quickstart.yml`'s join beside `gateway.yml`'s. `docs/quickstart.md` now names the single-server install, a `state init` per service,
the setup link and the Servers page, and says the container install is planned.

**Options.**

1. As built (the default): the two files stay until CTRHOST-11 deletes `dist/compose`; the quickstart page starts from the single-server install.
2. Delete `quickstart.yml`, `quickstart-apps.yml` and `quickstart/` now, and move the apps test to a Gateway the developer runs from the checkout.

**Recommendation.** Option 1: the apps test keeps working until the host service starts the same images.

### CTRIMAGE-P47: a change to the Gateway, the Runner or the Workspace alone builds the images in the full run only (question, awaiting the owner)

**Scenario.** A pull request changes only `DbDataRunner/src`. The base image holds the Runner's program, but the `images` job runs with the
console's own leg (`scripts/affected.py`: the console's files, `dist/images`, `dist/compose`, `licenses/native`), so the pull request does not
build it; the full run on `next` does, and a Runner change that breaks the image's build shows there.

**Options.**

1. As built: the images are built on a pull request when the console's own files or the images' files change.
2. A rule in `scripts/affected.py` that selects the console's `own` leg for any change in the four services' folders: every such pull request then
   also runs the console's other own jobs (its engine and server tests).
3. As 2, but with a leg of its own for the images (a change to `_changes.yml` and the suites' legs).

**Recommendation.** Option 1 until the Runner's and the Workspace's images exist (CTRIMAGE-9); then option 3.

### CTRIMAGE-P48: licence texts for native parts whose package carries none (default, awaiting the owner)

**Scenario.** `check-image.sh` finds `libmsalruntime.so` (from `Microsoft.Identity.Client.NativeInterop`, through SqlClient's Azure sign-in) in
the Gateway's folder. Its package declares the licence `MIT` and "© Microsoft Corporation" in its metadata and carries no licence file, so
`licenses/native/msalruntime/LICENSE` is the MIT text with that copyright and a line saying where it was taken from. The other texts are the
projects' own files at the pinned versions (DuckDB, polyglot-sql, Bun, SQLitePCLRaw) or the files inside the NuGet packages (libgit2, libsodium).

**Options.**

1. As built (the default): the MIT text with the declared copyright.
2. Leave the file out and record only the SPDX expression for such a part.

**Recommendation.** Option 1: the image then carries a text for every native file.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
