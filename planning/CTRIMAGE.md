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
- Installs: the host service is the one install of the four services, on Linux (`install.sh --system`) and on Windows (`dbdatakit service
  install`, in the VM keeper's VM). Their releases are linux-x64 zips the images are built from; none of them registers a Windows service or a
  systemd unit, and their `service` noun and the console's `setup single-server` are refused with a message that names the host service
  (`ContainerServiceCommands`). The MSI and the `dbdatakit-full` Scoop package are gone. Kept: the shared service code the ODBC proxy and the host
  service use, the Gateway's 32-bit worker and its Windows CI job, the SSAS executor and the `semantic-ssas` job.
- The development instance runs the four services as processes (`scripts/dev-instance.sh`), with their state on PostgreSQL.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRIMAGE-17 | **The owner's steps on GitHub around the first suite release** (settings only the owner can make, no code). (1) *Before it:* a tag ruleset that limits who makes release tags, since a host trusts a release signed from a `dbdatakit/v*` tag (`docs/host-service.md`, "Signed releases"): in the repository, Settings → Rules → Rulesets → New ruleset → New tag ruleset; name it "Release tags", Enforcement Active; Target tags → Add target → Include by pattern `dbdatakit/v*`; turn on Restrict creations, Restrict updates and Restrict deletions; Bypass list: Repository admin. No workflow makes these tags (the workflows push only the per-product tags such as `dbdatakit-console/v…`), so nothing else needs a bypass. (2) *Right after it:* GHCR makes each image's package private when the first release pushes it, and an install pulls without signing in, so make each public once: the owner's Packages on GitHub → the package → Package settings → Change visibility → Public, for `dbdatakit-console`, `dbdatakit-gateway` (its `-export` tags are in the same package), `dbdatakit-runner`, `dbdatakit-workspace`, `dbdatakit-runtime`, `dbdatakit-egress`, `dbdatakit-state` and `dbdatakit-host` (the host's own image, which `install.sh` and the keeper's VM run the host from) (`docs/releases.md`, the image table). Why not now: it waits for the first suite release, which pushes the packages (the ruleset can be made any time before it). | | S | checked by hand, since these are GitHub settings: pushing a `dbdatakit/v*` tag as an account that is not an administrator is refused, and `docker pull ghcr.io/<owner>/dbdatakit-console:<version>` works without signing in, the same for each of the seven packages |
| CTRIMAGE-15 | The date a secret last changed on the Gateway: the group's secret store in the state (`GroupSecretStore`) keeps the time of each secret's last change and reports it, so the secrets overview (`GET /api/v1/secrets/overview`) and its screen give `updated` as the encrypted file store does; today every Gateway is a group and `updated` is null for every secret. A change to the state's schema comes with its migration on SQL Server and PostgreSQL | none | S | the Gateway's secrets overview test checks `updated` after a secret is written and again after it changes, on SQL Server and PostgreSQL state; in CI |

## Open designs

## Needs from other subjects

- The host service (`dbdatakit`, `docs/host-service.md`) starts the images on Linux, so the install tests use it.
- SANDBOX-32: what the LGPL asks of a redistributed Bun (it includes JavaScriptCore), checked for the base image too, which carries Bun in
  `/opt/dbdatakit/workspace/bun` with its `LICENSE.md` in `/usr/share/licenses/dbdatakit/bun`.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
