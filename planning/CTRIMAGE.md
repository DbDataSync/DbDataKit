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
  its keys, certificate and other files in `/volume` (`DBDATAKIT_VOLUME_<X>`; docs/install.md, "The data folder and the volume"). In the `images` job the host service starts the four images and joins the
  Gateway, the Runner and the Workspace (`DbDataHost/tests/check-images.sh`), and `install.sh` installs the host service from a release made there
  (`DbDataHost/tests/check-install.sh`). The suite release
  builds, checks and pushes these images, the runtime image and the Gateway's export variant (on the Gateway's image), and lists each by its digest
  in `images.json` (`release-images/1`, `dist/release_images.py`), an asset of the host service's release `dbdatakit/v<version>`
  (`DbDataHost/dist.json`); `docs/releases.md`, "The images of a release".
- The runtime image of sandboxed runs (`dist/images/Dockerfile.runtime`: the pinned .NET runtime image as 65534, with `tar` and none of the services'
  programs; published by the suite release, which names it under `dotnet` in the sandbox launcher's runtimes files of the Runner's and the
  Workspace's packages) and wslc support (`DbDataKit.Sandbox.Wslc`), with the probe `Shared/tests/DbDataKit.Sandbox.WslcProbe` (a session
  from a service, under a local and a virtual account, and the policy check), run in CI by `sandbox-wslc.yml` on Windows Server 2025.
- State engines: a service's state is on SQL Server or PostgreSQL; SQLite stays for state one program keeps for itself (`dbdatasync`'s run state,
  `RunSimulator`, `dbdatabuild connection refresh --check-results`).
- Installs: MSI (`dist/msi.py`, `dist-msi-ci.yml`), `install.sh`, `install.ps1 -InstallService`, Scoop; Windows and systemd hosting per service.
- The development instance runs the four services as processes (`scripts/dev-instance.sh`), with SQLite state.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-12 | The owner's first run of the test-domain lab (`testenv/windows-domain/`, its README has the steps from a bare Ubuntu machine to `results.zip`, and what to send back when a step fails) on the owner's Ubuntu machine with KVM, with the fixes to `testenv/windows-domain/` that run finds; then the owner's run of the spike in that lab, the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. The spike package and its CI half are built: `Shared/tests/DbDataKit.Containers.Spike` (its `package/README.md` has the owner's steps), the jobs `spike` and `spike-images` of `sandbox-wslc.yml`, and what CI found in SPIKE.md | none | S | the lab is built from its README's steps and `spike.ps1 check` passes on `srv1`, with the README changed for every fix the run needed; the owner's `results.zip` is recorded in the direction file, with the tasks it changes |
| CTRIMAGE-15 | The date a secret last changed on the Gateway: the group's secret store in the state (`GroupSecretStore`) keeps the time of each secret's last change and reports it, so the secrets overview (`GET /api/v1/secrets/overview`) and its screen give `updated` as the encrypted file store does; today every Gateway is a group and `updated` is null for every secret. A change to the state's schema comes with its migration on SQL Server and PostgreSQL | none | S | the Gateway's secrets overview test checks `updated` after a secret is written and again after it changes, on SQL Server and PostgreSQL state; in CI |

## Open designs

## Needs from other subjects

- The host service (`dbdatakit`, `docs/host-service.md`) starts the images on Linux, so the install tests use it.
- SANDBOX-32: what the LGPL asks of a redistributed Bun (it includes JavaScriptCore), checked for the base image too, which carries Bun in
  `/opt/dbdatakit/workspace/bun` with its `LICENSE.md` in `/usr/share/licenses/dbdatakit/bun`.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

### CTRIMAGE-P61: a service installed on its own gets its state database from settings the administrator writes before the install, and its password from the service's own secret store (default, awaiting the owner)

**Scenario.** Ana installs the suite on a Windows server with `scoop install -g dbdatakit-full`. Before that she makes four empty databases on her
PostgreSQL server and sets the machine variables `DBDATAKIT_STATE_SERVER_ENGINE=postgres` and `DBDATAKIT_STATE_SERVER_CONNECTION=Host=db;Database=dbdatakit_console;Username=dbdatakit_console;Password=secret:dbdatakit:server:state:host`
(and the same for `GATEWAY`, `RUNNER` and `WORKSPACE`). She stores each login's password once with `<program> secret set dbdatakit:server:state:host`
from an elevated prompt, run from the release's zips extracted to a folder of her own. The install then starts every service on its database. On Linux,
Ben installs each service with `install.sh --system`, writes `/etc/<program>/state.env` with the same two variables and a drop-in `EnvironmentFile=`
for each unit, makes `/var/lib/dbdatakit/<service>` owned by the service's user, and stores the password with `sudo -u <program> <program> secret set
dbdatakit:server:state:host`, so each key ring is its service's. He runs `setup single-server` as root with the console's file read first; it makes each
server's join token by running the console's own `setup invite --format json` as `dbdatakit-console` (`runuser`), because root never opens another
account's key ring. A root command that needs another account's store stops with exit code 1 and says which account to run it as. No installer asks for
the database; the suite dry run's install legs do exactly this (`dist/tests/suite-state.ps1`, `dist/tests/suite-systemd-e2e.sh`), and
`docs/install.md`, "The state database of a service installed on its own", says it.

The password is never in a variable or a settings file. Why not `state init`: on Windows it writes the Gateway's `config\server.yaml` as the
administrator, and the Gateway then cannot make its configuration repository in a folder another account owns.

**Options.**

1. As built (the default): the variables or `state.env` name the engine and the connection, the password always goes through the service's secret store
   by `secret set` run as the account that owns the service's folder, and the installers stay as they are. These install paths are removed by
   CTRIMAGE-5 (the host service and the images replace them), so nothing is added to them.
2. The installers ask for it: `setup single-server --state-engine --state-connection` and a password read once from standard input, which the setup
   stores in each service's store as that service's account, and the Scoop package reading the same from the administrator's environment. Simpler for
   Ana and Ben, but it adds options to code CTRIMAGE-5 deletes.

**Recommendation.** Option 1: the host service already names the state with nothing typed on Linux, and the Windows host (CTRHOST-2) will do the same
there.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
