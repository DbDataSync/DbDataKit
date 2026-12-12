# CTRIMAGE: the images of the four services

## Goal

The console, the Workspace, the Runner and the Gateway run from images built on one Linux base image, one image per service with its own user and
entry point, with configuration on a host folder and data on a volume per service, state on SQL Server or PostgreSQL, and the old install paths gone.
Before any of it is built, a spike proves the parts the design rests on, on Windows with wslc and in a test domain. The overall design is the plan
[CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The base image and an image per service (`dist/images`): the four services' programs in `/opt/dbdatakit/<service>`, DuckDB, the polyglot-sql
  library, Bun, unixODBC with the PostgreSQL and MariaDB drivers, Kerberos and the LDAP client, a user per service (the console 10101, the Gateway
  10102, the Runner 10103, the Workspace 10104), no setuid or setgid file, and each native part's licence (`native-parts.txt`, `licenses/native`),
  checked by `check-image.sh` in the `images` job of `dbdatakit-ci.yml`. Each image keeps the service's settings, join request and logs in `/data` and
  its keys, certificate and other files in `/volume` (`DBDATAKIT_VOLUME_<X>`; docs/install.md, "The data folder and the volume"). `dist/compose/services.yml` starts the four images and joins the Gateway, the
  Runner and the Workspace, and a Build refresh runs as a task of the Runner's container (CI's test only, until CTRHOST-11). The release still builds
  the older `DbDataKit/Dockerfile` and `DbDataGateway/Dockerfile`.
- The runtime image of sandboxed runs (`dist/images/Dockerfile.runtime`: the pinned .NET runtime image as 65534, with `tar` and none of the services'
  programs; not published yet) and wslc support (`DbDataKit.Sandbox.Wslc`), with the probe `Shared/tests/DbDataKit.Sandbox.WslcProbe` (a session
  from a service, under a local and a virtual account, and the policy check), run in CI by `sandbox-wslc.yml` on Windows Server 2025.
- State engines: a service's state is on SQL Server or PostgreSQL; SQLite stays for state one program keeps for itself (`dbdatasync`'s run state,
  `RunSimulator`, `dbdatabuild connection refresh --check-results`).
- Installs: MSI (`dist/msi.py`, `dist-msi-ci.yml`), `install.sh`, `install.ps1 -InstallService`, Scoop; Windows and systemd hosting per service.
- The development instance runs the four services as processes (`scripts/dev-instance.sh`), with SQLite state.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-10 | The release builds and pushes the service images (`dist/images`) and the runtime image in place of the two image rows of `suite-release.yml`, deletes `DbDataKit/Dockerfile` and `DbDataGateway/Dockerfile` with their `.dockerignore` files (only those rows build them; the export layer `dist/export/Dockerfile` then builds on the Gateway's image of `dist/images`), and removes the second Dockerfile from the management-port test of `dist/tests/test_dist.py`, writes their digests into the release's metadata (which the host service checks, CTRHOST-4), and releases the host service as a product (its `dist.json`) | CTRHOST-1 | M | a release dry run in CI builds the images and the metadata lists a digest for each; the old image rows are gone |
| CTRIMAGE-12 | The owner's first run of the test-domain lab (`testenv/windows-domain/`, its README has the steps from a bare Ubuntu machine to `results.zip`, and what to send back when a step fails) on the owner's Ubuntu machine with KVM, with the fixes to `testenv/windows-domain/` that run finds; then the owner's run of the spike in that lab, the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. The spike package and its CI half are built: `Shared/tests/DbDataKit.Containers.Spike` (its `package/README.md` has the owner's steps), the jobs `spike` and `spike-images` of `sandbox-wslc.yml`, and what CI found in SPIKE.md | none | S | the lab is built from its README's steps and `spike.ps1 check` passes on `srv1`, with the README changed for every fix the run needed; the owner's `results.zip` is recorded in the direction file, with the tasks it changes |
| CTRIMAGE-15 | The date a secret last changed on the Gateway: the group's secret store in the state (`GroupSecretStore`) keeps the time of each secret's last change and reports it, so the secrets overview (`GET /api/v1/secrets/overview`) and its screen give `updated` as the encrypted file store does; today every Gateway is a group and `updated` is null for every secret. A change to the state's schema comes with its migration on SQL Server and PostgreSQL | none | S | the Gateway's secrets overview test checks `updated` after a secret is written and again after it changes, on SQL Server and PostgreSQL state; in CI |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- SANDBOX-32: what the LGPL asks of a redistributed Bun (it includes JavaScriptCore), checked for the base image too, which carries Bun in
  `/opt/dbdatakit/workspace/bun` with its `LICENSE.md` in `/usr/share/licenses/dbdatakit/bun`.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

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

**Scenario.** `dist/compose/check.sh dist/compose/services.yml dbdatakit-gateway dbdatakit-runner dbdatakit-workspace` starts the console (user
10101), which writes `/join/gateway/join-request.yaml` readable by its own user only. Once the console is healthy, the service `gateway-join` (the Gateway's image,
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
and CI checks `quickstart.yml`'s join beside `services.yml`'s. `docs/quickstart.md` now names the single-server install, a `state init` per service,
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

**Recommendation.** Option 3, now that the Runner's and the Workspace's images exist (`dist/images/Dockerfile.runner` and `Dockerfile.workspace`).

### CTRIMAGE-P48: licence texts for native parts whose package carries none (default, awaiting the owner)

**Scenario.** `check-image.sh` finds `libmsalruntime.so` (from `Microsoft.Identity.Client.NativeInterop`, through SqlClient's Azure sign-in) in
the Gateway's folder. Its package declares the licence `MIT` and "© Microsoft Corporation" in its metadata and carries no licence file, so
`licenses/native/msalruntime/LICENSE` is the MIT text with that copyright and a line saying where it was taken from. The other texts are the
projects' own files at the pinned versions (DuckDB, polyglot-sql, Bun, SQLitePCLRaw) or the files inside the NuGet packages (libgit2, libsodium).

**Options.**

1. As built (the default): the MIT text with the declared copyright.
2. Leave the file out and record only the SPDX expression for such a part.

**Recommendation.** Option 1: the image then carries a text for every native file.

### CTRIMAGE-P49: the runtime image's user is 65534 (default, awaiting the owner)

**Scenario.** `docker inspect -f '{{.Config.User}}' dbdatakit-runtime:dev` says `65534:65534` (`nobody`). A sandboxed run on wslc starts as 65534,
since wslc cannot set a container's account; the Linux launcher passes `--user 65534` (its `sandbox_uid` default) as before. The run's user is none
of the services' users (10101 to 10104), so no file of a service's volume belongs to it.

**Options.**

1. As built (the default): 65534, as the image it replaces had. The wslc check (`LauncherProbe`, `SandboxedTaskTests`) expects 65534 and the
   launcher's default `sandbox_uid` is 65534, so nothing else changes.
2. A user of its own in the suite's block, such as `dbdatakit-run` 10105 in a group of its own: the image, the launcher's default `sandbox_uid`, the
   two wslc tests and `docs/sandbox.md` change together (about S; it needs the Windows run of `sandbox-wslc.yml` to prove it).

**Recommendation.** Option 1: `nobody` owns no file in the image or in a run's volumes, which is what a run's user needs.

### CTRIMAGE-P50: the launcher's `runtimes` names the runtime image once the release publishes it (default, awaiting the owner)

**Scenario.** An administrator installs the sandbox launcher on Windows. `runtimes.wslc.yaml` still lists no runtime, because no release has
published `dist/images/Dockerfile.runtime` yet, so the administrator lists one or puts the image as a file in `images\dotnet.tar`, as before. On
Linux, `runtimes.yaml` still names Microsoft's runtime image by digest, which is the same image with its setuid bits; the launcher runs it
as 65534. The wslc check in CI builds the new image and lists it by hand.

**Options.**

1. As built (the default): CTRIMAGE-10, which publishes the image, also writes its digest under `dotnet` in `runtimes.yaml` and
   `runtimes.wslc.yaml`.
2. Name it now by a tag (`ghcr.io/<owner>/dbdatakit-runtime:<version>`): a launcher installed before the first release that publishes it fails to
   pull the image.

**Recommendation.** Option 1.

### CTRIMAGE-P51: the compose test gives the Build task its logins through the Runner's environment (default, awaiting the owner)

**Scenario.** `dist/compose/check.sh --build-refresh <package> dist/compose/services.yml ...` runs `build-refresh.sh` in the Runner's container: it
makes the starter project for PostgreSQL, deploys it on the database `warehouse`, installs the Build runtime package and a package `cafe` with one
task `refresh`, runs it and waits for `succeeded`. The task has no connection slot: it reads `DBDATAKIT_BUILD_POSTGRES_READ` and `_WRITE`, which
`services.yml` sets on the Runner and `DBDATAKIT_RUNNER_TASK_ENVIRONMENT` passes on, as the Build conformance test of a refresh on a Runner does. The
package `project publish --to runner` writes, with its slot, is not installed as it is.

**Options.**

1. As built (the default): the test proves the image (the runtime unpacks into the Runner's volume, DuckDB and the polyglot library load, the task
   reaches the database), with the logins from the environment.
2. Install the published package as it is, with a connection file in the Runner's `connections/` folder, its login in the Runner's secret store and
   the slot bound in the channel: the Runner's command line has no verb that binds a slot, so the test would call the Runner's publish API with a
   token from `server pair`, or the console's, a larger script (about S).

**Recommendation.** Option 1: binding is the Runner's own code, tested by its suite; the compose test is about the image.

### CTRIMAGE-P52: the volume's folder is `DBDATAKIT_VOLUME_<SERVICE>`, the data folder when unset (default, awaiting the owner)

**Scenario.** The Runner's image sets `DBDATAKIT_DATA_RUNNER=/data` and `DBDATAKIT_VOLUME_RUNNER=/volume`. The Runner keeps `server.yaml`, the join
request and `logs/` in `/data`, and its certificate, secret store, cache, scratch folders and socket in `/volume`. `docker exec runner
dbdatakit-runner cert ...` inherits both variables and finds the same files. A developer runs `dbdatakit-runner server run --repo ~/runner-dev`
with no `DBDATAKIT_VOLUME_RUNNER`: every file is in `~/runner-dev`, as before.

**Options.**

1. As built (the default): one variable per service, read wherever the service or a command opens a file of the volume; no root variable like
   `DBDATAKIT_DATA`, and no `--volume` option (a command given `--repo` in a container still uses the container's volume).
2. Also a root `DBDATAKIT_VOLUME` (the service's folder under it) and a `--volume` option on every command that takes `--repo`.

**Recommendation.** Option 1: the host service starts each container with both variables, and a process run needs neither.

### CTRIMAGE-P53: the images mount the data folder on `/data` and the volume on `/volume` (default, awaiting the owner)

**Scenario.** `dist/compose/services.yml` mounts `console-data:/data` and `console-volume:/volume` (named volumes standing in for a folder of the
host and the service's volume), the settings file on `/data/settings.yaml`, and `check.sh` finds `settings.yaml`, `FIRST-RUN.txt` and `logs/` in
`/data` and `tls.pfx`, `secrets/keys` and `instances.yaml` in `/volume`. The quickstart's `docker compose exec gateway cat
/data/identity/FIRST-RUN.txt` still works.

**Options.**

1. As built (the default): `/data` stays the data folder, as the earlier images, compose files and docs had it; `/volume` is new.
2. `/etc/dbdatakit/<service>` and `/var/lib/dbdatakit/<service>`, the paths of a Linux install, or `/config` and `/data`: clearer names, and every
   compose file, script and page that names `/data` changes.

**Recommendation.** Option 1; the host service (CTRHOST-1) can choose other mount points by setting the two variables.

### CTRIMAGE-P54: the Gateway's image turns its local admin channel on (default, awaiting the owner)

**Scenario.** `docker exec gateway dbdatakit-gateway access mask-key-status` answers from the running Gateway: the image sets
`management.localChannel: true` and its folder `/volume/run/local` through variables, so the socket is in the Gateway's volume, mode 0700, reachable
by the Gateway's user and root in its container. An install of the Gateway outside a container keeps the channel off unless its settings turn it on.

**Options.**

1. As built (the default): on in the image, off elsewhere.
2. Off in the image too; an administrator sets `DBDATAKIT_Gateway__Management__LocalChannel=true` on the container.

**Recommendation.** Option 1: under the host service, the commands run in the container (INSTALLER-7) and need the channel; nothing outside the
container reaches it.

### CTRIMAGE-P55: where the files the task's list did not name go (default, awaiting the owner)

**Scenario.** The console's configuration it keeps in git (`connections/`, `agents/`, `skills/`, `agent-policy.yml`, `bindings.yml`), its
`instances.yaml` and `pending.json`, and every service's `management-audit.log` go to the volume. The console's `bundle.json` and bundle token stay
in the data folder. The Gateway writes the data sources its group publishes to `group/connections/` in the data folder, beside `config/`, because its
configuration reads them from there. A relative `state.housekeeping.backup_directory` and a semantic model's relative `catalog` are read from the
data folder.

**Options.**

1. As built (the default): what a person edits by hand or what the settings point at is in the data folder; what the service writes for itself is in
   the volume.
2. The console's configuration repository in the data folder too, so an administrator can read it with ordinary tools; on wslc a folder of the host
   is slow for git's many small files.

**Recommendation.** Option 1: the console's screens edit that configuration and keep its history.

### CTRIMAGE-P56: the Gateway's configuration repository in a folder of the host on wslc (question, awaiting the owner)

**Scenario.** The Gateway's `config/` is a git repository in its data folder. On Docker on Linux the host service gives the folder to the Gateway's
user (10102), and git opens it. On wslc a folder of the host is a `virtiofs` mount the container sees as owned by root with mode 777, so git refuses
a repository its user does not own, and the Gateway's start fails at the folder step, naming the owner.

**Options.**

1. The host service on Windows (CTRHOST-2) sets git's `safe.directory` for that one folder in the Gateway's container.
2. The Gateway keeps `config/` in its volume and copies `server.yaml` from the data folder at each start.
3. The Gateway's settings leave git, with their history in the state.

**Recommendation.** Option 1, checked by the spike's wslc run before CTRHOST-2 is built.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
