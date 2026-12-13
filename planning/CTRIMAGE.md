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
  Runner and the Workspace, and a Build refresh runs as a task of the Runner's container (CI's test only, until CTRHOST-11). The suite release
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

### CTRIMAGE-P57: the host service's release takes the console's old release name `dbdatakit` (default, awaiting the owner)

**Scenario.** The suite release tags the host service `dbdatakit/v2026.12.20.1415` and publishes its install files into the fixed release
`dbdatakit/dist`. That fixed release, `dbdatakit/dist-beta` and `dbdatakit/dist-snapshot`, and the tags `dbdatakit/v2026.11.13.1657-beta` and older,
are the console's from before its rename to `dbdatakit-console`. A stable release replaces `install.sh` in `dbdatakit/dist` with the host's, but the
console's old `install.ps1`, `dbdatakit.json` (Scoop) and `dbdatakit.msi` stay there beside it, and `scoop install` of that manifest still installs an
old console. `scripts/check_program_names.py` no longer flags the tag, zip and artifact names `dbdatakit` (the host's now); it still flags
`ghcr.io/<owner>/dbdatakit` and the other old uses. `scripts/check_compatibility.py` still counts `dbdatakit/v...` tags as the console's earlier
releases; since the host is released only with the console, the console's own tag of the same version wins, so the check reads the same commit.

**Options.**

1. As built (the default): the release name is the program's, `dbdatakit`, as for every service; the owner deletes the three old fixed releases
   `dbdatakit/dist*` and their tags before the first release that holds the host service (`scripts/branches-to-delete.txt` deletes branches, not
   releases, so by hand: `gh release delete dbdatakit/dist --cleanup-tag`, and the same for `dist-beta` and `dist-snapshot`).
2. Release the host service as `dbdatakit-host` (tag `dbdatakit-host/v<version>`, zip `dbdatakit-host-v<version>-linux-x64.zip`), with the program
   still `dbdatakit`. No old release shares its name, but its release name is no longer its program's.

**Recommendation.** Option 1, with the old fixed releases deleted.

### CTRIMAGE-P58: the host service's zip needs the .NET 10 runtime on the machine (default, awaiting the owner)

**Scenario.** An administrator installs the host service on an Ubuntu machine with Docker. The zip `dbdatakit-v<version>-linux-x64.zip` is
framework-dependent, like every product's Linux zip, so the machine needs the .NET 10 runtime (`requiresDotnet: 10.0` in `DbDataHost/dist.json`)
before `dbdatakit serve` starts. The relay in `relay/` runs with the `dotnet` of each service's image either way.

**Options.**

1. As built (the default): framework-dependent, about 1 MB; the install puts the .NET 10 runtime on the machine.
2. Self-contained for linux-x64 (`--self-contained true` in `DbDataHost/scripts/package.sh`, `requiresDotnet` removed), about 30 MB more: the
   machine needs Docker or Podman only, and the host's runtime is upgraded with the host's release, not by the machine's package manager. A change of
   one line; the install (CTRHOST-11) then installs no .NET.

**Recommendation.** Option 1 until CTRHOST-11 decides how the install sets up the machine; option 2 is worth it if that install would otherwise add a
.NET runtime only for the host.

### CTRIMAGE-P59: a dry run builds and pushes the images to a registry on the runner (default, awaiting the owner)

**Scenario.** A worker dispatches `suite-release.yml` on its branch with `-f snapshot=true -f dry_run=true`. The job `images` builds the six
images, checks them, starts the console's image on PostgreSQL and the export image's browser, then starts a registry container on the runner
(`registry:2` on 127.0.0.1:5000) and pushes the images there. Their digests go into the dry run's `images.json` under the names people would pull
(`ghcr.io/<owner>/dbdatakit-console@sha256:...`), which nobody can pull, and into the Runner's and the Workspace's zips. A snapshot that is not a dry
run still builds no images. The dry run's install tests (`suite-install-linux` and the Windows ones) then install a sandbox launcher whose `dotnet`
image cannot be pulled, so its probe fails; the install script reports that as a note and goes on.

**Options.**

1. As built (the default): the dry run runs the same push and digest steps as a release, against a registry that disappears with the job.
2. Push a dry run's images to GHCR under a tag of their own (`dryrun-<version>`): the digests can be pulled and tried, but every dry run leaves
   images in the registry that need cleaning up.
3. A dry run builds and checks the images but pushes nothing and writes no digests: `images.json` is then only checked on a real release.

**Recommendation.** Option 1.

### CTRIMAGE-P60: `images.json` is an asset of the host service's release, and a product released alone keeps the repository's runtimes (default, awaiting the owner)

**Scenario.** Ben upgrades his machine to the suite release 2026.12.20.1415. He downloads `images.json` from the release `dbdatakit/v2026.12.20.1415`
(the host service's), which lists `console`, `gateway`, `runner`, `workspace` (the names `host.yaml` uses), `runtime` and `gateway-export`, each as
`ghcr.io/<owner>/<image>@sha256:<digest>`, with the release's version and commit. When the owner dispatches `dbdatarunner-release.yml` alone, its zips
keep the sandbox launcher's runtimes files of the repository (Microsoft's .NET runtime image on Linux, none on Windows), since no runtime image was
pushed with it.

**Options.**

1. As built (the default): one file, on the host's release, since the host reads it; a product released alone names no released runtime.
2. A fixed release of its own (`dbdatakit-images/v<version>` with `images.json`), so the images are listed even for a snapshot that releases no host;
   one more release per suite release.
3. A product released alone looks up the runtime image of the newest suite release and names it: its sandbox then runs an image of another commit.

**Recommendation.** Option 1.


## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
