# Standard distribution

Every product is distributed the same way, so there is one baseline to maintain and one thing to learn. A product may add routes of its
own, but these always exist. There is no .NET tool package for any product (DbDataSync's was dropped on 2026-11-08), and NuGet publishing is paused.

| | |
|---|---|
| **Package** | `<product>-v<version>-<rid>.zip`, the program files at the zip root (no wrapping folder), one per platform the product ships (`win-x64`, `win-x86`, `linux-x64`) |
| **Checksums** | `SHA256SUMS` on the release, listing every zip |
| **Scoop** | `<product>.json`, a manifest pinned to one release (Windows) |
| **PowerShell** | `install.ps1`: Windows PowerShell 5.1 and PowerShell 7 |
| **bash** | `install.sh`: Linux and macOS |

The products are `dbdatabuild` (`DbDataBuild/dist.json`: a zip of the command line and the Runner runtime, for Linux), `dbdatasync` (`DbDataSync/dist.json`: likewise a zip of the command line and the engine a Runner runs), the Store, `dbdatastore`, and the four services of the suite: the console `dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace`. A service of the suite is released under its program's name.

**The four services** run in containers under the host service, `dbdatakit` (docs/host-service.md), which is the one service registered with Windows or systemd. Each ships one zip, **linux-x64**, framework-dependent on the .NET 10 runtime (`requiresDotnet`), which the images of `dist/images` are built from and which `install.sh` installs for running the service as a process, as `scripts/dev-instance.sh` and the tests do. No install registers one of them as a service: `dist.py` refuses a `dist.json` of one of them that has a `service` block or a Windows platform. The Gateway's zip (`DbDataGateway/scripts/package.sh`) carries the DuckDB engine `libduckdb.so` and the views runtime; the Runner's (`DbDataRunner/scripts/package.sh`) carries the task host in a `taskhost` folder beside the program; the Workspace's notes say a Workspace with no `apps.packageStore` and bun does not build apps, and neither is bundled. Their release workflows (`dbdatagateway-release.yml`, `dbdatarunner-release.yml`, `dbdataworkspace-release.yml`) build on Ubuntu, and `suite-release.yml` calls them and builds the console's zip itself. **Windows-only on the Gateway:** Analysis Services (`ssas`) sources, Windows password sign-in (`Auth: { windows: true }`) and `Bitness: x86` ODBC sources. The Gateway's Linux container refuses a configuration that asks for any of them at start, naming the setting; the ODBC proxy serves Windows-only and 32-bit ODBC drivers to it from a Windows machine (docs/odbc-proxy.md).

**The host service**, `dbdatakit` (`DbDataHost/dist.json`), is released by `suite-release.yml` itself, in its job `host`: a linux-x64 zip and a win-x64 zip (`DbDataHost/scripts/package.sh`, with `--rid win-x64` for the second: self-contained, so the machine needs no .NET runtime, with the relay the host runs in each service container in `relay/`) and the release's `images.json`. `install.sh --system` checks the release's attestation, writes `/etc/dbdatakit/host.yaml` from that `images.json`, and runs the host in a container of the release's host image (`images.json`'s `host`), with the machine's command `/usr/local/bin/dbdatakit`; it installs no program and no systemd unit (docs/host-service.md, "Install it on Linux"). The Linux zip is the program the keeper runs on Linux (`dbdatakit vm`) and that the host image is built from. On Windows the same program runs the suite in the VM keeper's VM. It is installed with Scoop, `scoop install -g dbdatakit` from an elevated prompt; the package carries the Linux zip, `SHA256SUMS`, `release.sigstore.json` and `images.json` beside the program (`scoopWith` in its `dist.json`), and `dbdatakit service install` then makes the VM and registers the service from them (docs/host-service.md, "On Windows, in the VM keeper's VM"). The package does not register the service: the install needs the options of the VM, which only the administrator has (`scoopKeepsService`, `dist/service-scripts.ps1`).

**The Store** (`dbdatastore-release.yml`) releases its zips, the runtime of a model's package on a Runner and a command line on a folder of models, with no installer and no service. Each Store zip carries the DuckDB engine (`libduckdb.so` on Linux, `duckdb.dll` on Windows), which runs a model's seeds when its deploy task loads them; `DbDataStore/scripts/package.sh` fetches it from the pin and fails when the published folder lacks it.

**The ODBC proxy** is two products, `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32` (`DbDataOdbcProxy/dist-x64.json` and `dist-x32.json`), one per bitness of the machine's ODBC drivers: `dbdataodbcproxy-release.yml`, which `suite-release.yml` calls, packs a self-contained zip of each (`DbDataOdbcProxy/scripts/package.sh`: win-x64 for the first, win-x86 for the second, refused when the program is not of that machine type) and releases each under its own tag. Each is a Windows service installed with Scoop: its manifest registers the service (`scoopService` in its `dist.json`, `dist/service-scripts.ps1`; docs/odbc-proxy.md, "Installing it").

Releases are tagged `<product>/v<version>` in this repository (`<version>` is CalVer `YYYY.M.D.HHmm`; `-beta` is a beta and `-snapshot.g<sha>` a snapshot, both prereleases).

## Stable URLs

A stable release replaces the assets of one fixed prerelease per product, `<product>/dist`, so these never change:

```
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist/install.ps1
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist/install.sh
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist/<product>.json
```

```powershell
irm https://github.com/DbDataSync/DbDataKit/releases/download/dbdatasync/dist/install.ps1 | iex
scoop install https://github.com/DbDataSync/DbDataKit/releases/download/dbdatasync/dist/dbdatasync.json
```

```bash
curl -fsSL https://github.com/DbDataSync/DbDataKit/releases/download/dbdatabuild/dist/install.sh | bash
```

### Beta and snapshot

Each channel has its own fixed prerelease per product, replaced by every release of that channel, so "the newest beta" and "the newest snapshot" have URLs that never change either. They carry the Scoop manifest
only: `install.ps1` and `install.sh` look for the newest *stable* release, so install a beta or a snapshot with `-Version` / `--version` or with Scoop.

```
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist-beta/<product>.json          the newest beta
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist-snapshot/<product>.json      the newest snapshot
```

```powershell
scoop install https://github.com/DbDataSync/DbDataKit/releases/download/dbdatasync/dist-snapshot/dbdatasync.json
```

Every manifest pins one release's zip and its SHA256. Every release, whatever its channel, also carries its own copy of `install.ps1`, `install.sh` and `<product>.json`, so a particular build can always be installed by its own URL:
`.../releases/download/<product>/v<version>/<product>.json`.

A **snapshot** is cut from any branch or commit (`suite-release.yml` or a product's release workflow, dispatched against that branch with `-f snapshot=true`; `-f sha=<commit>` picks a commit of it). It skips every guard of a
release: the commit need not be on `main`, need not have a green CI run, and Build's full conformance suite is not run. The version is `YYYY.M.D.HHmm-snapshot.g<first seven characters of the commit>`, so two snapshots never share a
version and the version names the commit. A suite snapshot builds no container images. It is always a prerelease, and it never touches the stable `<product>/dist` release.

To pass options through a pipe:
`... | bash -s -- --version 2026.10.19.1200` and, in PowerShell,
`& ([scriptblock]::Create((irm <url>))) -Version 2026.10.19.1200`.

## The export component

A host that exports PDFs (the Gateway, which hosts the views module and the subscription task) needs the pinned Chromium, the bundled fonts and the print page. They are not in any product zip (the browser alone is about 420 MB installed): `dist/export_component.py stage` builds the folder from a checkout and `verify` checks it against `chromium.pin`, `fonts.pin` and its own manifest (`dist/tests/test_export_component.py`); `dist/export/Dockerfile` is the same folder as an image layer over the Gateway's image. The Gateway's release attaches it as `dbdatakit-gateway-export-v<version>-<rid>.zip` for each platform (job `package-export` of `dbdatagateway-release.yml`; listed in the release's `SHA256SUMS`), a release asset of its own that no product zip contains; the product installs it on request: the **Install** button on the Gateway's Server settings screen in the console, or `sudo dbdatakit gateway export install` on the machine, which runs in the Gateway's container while it runs, downloads the zip of its platform from the release (or `--source`, a folder or an https address, for a machine with no internet; `DBDATAKIT_EXPORT_RELEASE_BASE` works only for a Gateway run from a checkout), checks it against `SHA256SUMS` and the pins inside it, installs it in its data directory and sets `views.export`; restart the Gateway afterwards. The Gateway, and so its Install button, reaches the release only when its outbound list (`gateway/outbound.yaml`, set on its page in the console) names the release's address; otherwise put the files under its host folder and use `--source`. **A feature never depends on a person running a Python script**: `export_component.py` is a build-time tool that the release workflow runs. `install.sh` has an option that calls that command for the release it installed, so the choice is made once, at install time: `install.sh --with-pdf-export [--export-source <folder or https address>]` runs `export install` of the program it installed (a product opts in with `exportComponent: true` in its `dist.json`; a failed download does not undo the install, and that program's `dbdatakit-gateway export status` says what is missing). The Gateway's image of the release with the component is its `<version>-export` variant. See `docs/views.md`, "The export component".

### The embedded pins: a verification line or a warning, never a gate

The program embeds the repository's `chromium.pin` and `fonts.pin` (one source: the files at the repository root, compiled in by `DbDataKit.Views.Export`; a test keeps the embedded text equal to the files): the browser and fonts **this program release was tested with**. They decide nothing. The integrity checks stay as they are: the zip's SHA-256 against the release's `SHA256SUMS`, and the extracted files against the pins and manifest **inside** the zip. A release may carry another Chromium than the one this program was tested with, and a newer browser build is installed and pinned like any other: what browser security patch is allowed is the release's call, not this program's. `export install` and `export status` (and the console's card, the audit entry `export.install` and `/health`'s export line) say one of two things:

- `verified: the browser and fonts this program was tested with (Chromium <X>, fonts <Y>).` when the component's browser version and font set equal the embedded pins;
- `Warning: this component carries Chromium <X> (this program was tested with <Y>): installed as the release pins it.` (and the same for the fonts) when they differ. The component is installed all the same, at warning level, not as an error (`pins_verified` and `pins_note` in the JSON of both commands).

`views.export` is set to pin what the **component carries** (`mode: pinned`, the component's own `chromium.pin`), so a later install of another version replaces it, and a pinned host refuses to start with any Chromium other than the installed pin, as before.

### A host with no internet (the manual route)

No new command: `export install` reads the release's files from a folder. On a machine with internet, download two files from the release `dbdatakit-gateway/v<version>` (GitHub: `https://github.com/<owner>/<repo>/releases/tag/dbdatakit-gateway/v<version>`) and copy them to the host:

- `dbdatakit-gateway-export-v<version>-<rid>.zip` (`<rid>` is `linux-x64`), and
- `SHA256SUMS` of the same release (it lists the zip; the install refuses a zip whose SHA-256 is not listed there).

The command runs in the Gateway's container and reads the folder there, so put them in a folder under the Gateway's host folder, which the
container mounts at `/data`: **flat** (`/etc/dbdatakit/gateway/release-files/SHA256SUMS` and the zip beside it), or in the layout a mirror uses,
`<folder>/dbdatakit-gateway/v<version>/` holding the same two files. Then on the host:

```
sudo dbdatakit gateway export install --source /data/release-files
```

An https address that serves the two files, an internal mirror, is read the same way (plain http is refused), and so is
`DBDATAKIT_EXPORT_RELEASE_BASE` in the environment of a Gateway run from a checkout (under the host service, use `--source`). `--version <release>` names the release when it is not this program's own version,
`--rid` the platform. The command checks the zip against `SHA256SUMS` and the pins inside it, installs it in the data directory's `export-component`
folder and sets `views.export`; restart the Gateway afterwards. `sudo dbdatakit gateway export status` says whether it is installed, whole and in use,
and which of the two lines above applies.

## What the installers do

Both find the newest **stable** release whose tag starts with `<product>/v` (GitHub's own "latest" is one marker for the whole repository
and is not used), download that platform's zip and `SHA256SUMS`, refuse to continue on a mismatch, replace the program files, and keep any
file the product lists as `preserve` (none today: the ODBC proxy keeps its settings in `%ProgramData%`, away from the program files). Installing again is how you upgrade.

| | `install.ps1` | `install.sh` |
|---|---|---|
| a specific version | `-Version 2026.10.19.1200` | `--version 2026.10.19.1200` |
| allow a prerelease as "latest" | `-IncludePrerelease` | `--prerelease` |
| show what would happen | `-DryRun` | `--dry-run` |
| install for all users | `-Machine` (elevated) | `--system` (root); for the host service it installs the host from its image instead: `/etc/dbdatakit/host.yaml`, the release's files in `/etc/dbdatakit/releases/<version>`, the command `/usr/local/bin/dbdatakit` and the host's container (docs/host-service.md, "Install it on Linux") |
| install directory | `-InstallDir` | `--install-dir` |
| leave PATH alone | `-NoPath` | `--no-link` |
| a fork or mirror | `-Repo`, `-ApiBase` | `--repo`, `--api-base` |

Neither installer registers a service of the suite: the host service runs them, and a server joins the console with the single-use command the
console's Add a server page prints. An option an installer does not have stops it before anything is fetched.

Defaults: per-user (`%LOCALAPPDATA%\Programs\<product>` + user PATH; `~/.local/share/<product>` + a symlink in `~/.local/bin`), unless the
product's `windowsScope` is `machine` (`%ProgramFiles%\<product>`, elevated; `/opt/<product>` with `--system`), as for the ODBC proxy, which is a Windows service.
Example: `install.sh --system` installs the Runner in `/opt/dbdatakit-runner`.

## Adding or changing a product

Edit `<Product>/dist.json`:

| key | |
|---|---|
| `product`, `displayName`, `description`, `homepage`, `license` | identity; `product` is the tag prefix, the zips' prefix and the install folder (a service of the suite uses its program's name, `dbdatakit-gateway`); `displayName` is what the installers' messages and Scoop show |
| `platforms` | `{ "<rid>": { "exe": "<file in the zip>" } }`. `win-*` feed install.ps1 and Scoop, the rest install.sh. A service of the suite has `linux-x64` alone |
| `windowsScope` | `user` or `machine` |
| `scoopWith` | `{ "zips": ["<rid>"], "files": ["<name>"], "optionalFiles": ["<name>"] }`: what the Scoop package puts beside the program besides its own zip. A zip of another platform is saved under the extension `.zip_`, so that Scoop copies it instead of unpacking it, and the package's `post_install` gives it its name back. A file takes its hash from `SHA256SUMS` when the release lists it, otherwise from the file beside `SHA256SUMS`; a file in `files` that is not beside it fails the bind, and one in `optionalFiles` is left out (the host's `images.json`, which a snapshot has none of). `"pinned": [{ "pin": "<repository path>", "arch": "<arch>" }]` lists outside downloads by their pin file: the package downloads each from the pin's `<arch>.url` and Scoop checks it against the pin's `<arch>.sha512`, so the release carries no copy (the host's gVisor archive, `DbDataSandbox/src/DbDataSandbox/gvisor.pin`). It is saved under a trailing `_` too, so that Scoop does not unpack it. `dist.py bind --pinned-base <url>` serves each from `<url>/<its file name>` instead, with the same hash (the Windows install test) A pin whose file name ends in anything but `.zip` or `.bz2` fails the bind. |
| `scoopKeepsService` | `true` for a product whose own command registers its Windows service (needs `service.name`, `service.unregister` and `windowsScope` `machine`): the Scoop package registers nothing, refuses a per-user install, starts a service that was stopped for an update from the new version (Scoop refuses to update a program that runs), and stops and unregisters the service on an uninstall, keeping the data |
| `preserve` | files an upgrade never overwrites |
| `service` | `{ "name", "register", "unregister" }`: the Windows service of a product that is one (the ODBC proxy), and the arguments that register and remove it (`{name}` is substituted). A service of the suite (`dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner`, `dbdatakit-workspace`) has none: `dist.py` refuses one, since the host service runs them |
| `requiresDotnet` | warns after install when that runtime is missing. A platform may carry its own (`"linux-x64": { "exe": "...", "requiresDotnet": "10.0" }`) for a product whose Windows zip is self-contained and whose Linux zip is not; `install.sh` reads it, the product-level one wins, and install.ps1 and Scoop read only the product-level one |
| `requiresVcRuntime` | the Windows program needs the Visual C++ Redistributable: `install.ps1` warns when `vcruntime140.dll` is missing and the Scoop manifest suggests `extras/vcredist2022` |
| `notes` | printed after install and shown by Scoop. A text is printed by every install; an object `{ "linux": "...", "windows": "..." }` prints each platform's text only on that platform (`install.sh` the `linux` text; `install.ps1` and the Scoop manifest the `windows` text), for a product with both |
| `globalEnv` | `[ { "name": "<VARIABLE>", "programData": "<folder under %ProgramData%>" } ]`: the Scoop manifest sets these **machine** variables after `scoop install -g` and removes them (only while they still hold that value) on uninstall; a per-user install sets nothing. **`DBDATAKIT_DATA` is the exception (plan 33 SC31):** both ODBC proxies' manifests set it to the same `%ProgramData%\DbDataKit`, the root under which each keeps a folder named for it, so an uninstall **never removes it**: the other proxy, still installed, reads it, and the manifest's notes say it is left for the administrator to remove with the last product (a manifest whose only variable is `DBDATAKIT_DATA` has no `pre_uninstall` at all). The folder must be the one the product defaults to for a service (`dist/tests` checks it against the source) |

**State settings.** No installer writes state settings. The host service gives each service it runs its state database (docs/host-service.md, "The state database"). A service run as a process stops at its first start until a database is named for it, and names the setting to change: the variables `DBDATAKIT_STATE_<SERVICE>_ENGINE` and `_CONNECTION`, or `<program> state init --topology service --engine sqlserver|postgres --connection "<connection with Password=secret:NAME>"`, with the password stored once in the service's own store by `<program> secret set` (`docs/install.md`, "The state database of a service run as a process"). `<program>` is `dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner` or `dbdatakit-workspace`. Each package's `notes` say so, and `scripts/check_dist_state.py` fails when a product that has the verb has no such note, or when a note mentions SQLite.

The release workflow builds the zips and `SHA256SUMS`, then calls `.github/actions/publish-dist`, which runs `dist/dist.py bind` to bake
`dist.json` into copies of the templates here (the installers refuse to run unbound) and uploads them. Tests are in `dist/tests`: they run
both installers against a local fake of the GitHub releases API (`dist-ci.yml`).

`suite-release.yml` is the one release of everything from one commit: it builds the console's zip, calls the six product release workflows (build, gateway, runner, store, workspace, sync), builds and pushes the images of `dist/images` (`ghcr.io/<owner>/dbdatakit-console`, `-gateway`, `-runner`, `-workspace`, `-runtime`, and the Gateway's `<version>-export` variant), and releases the host service, `dbdatakit` (`DbDataHost/dist.json`: a linux-x64 zip, a win-x64 zip, and `images.json`, which names each image of the release by its digest; `docs/releases.md`, "The images of a release"). `-f dry_run=true` builds all of it, keeps each product's files as the run's `release-<product>` artifacts, checks every one has its zips (the host service's zip and `images.json`) and a verifying `SHA256SUMS`, and tags and publishes nothing. Every product of one suite release gets the same version string (the product workflows take it as their `version` input). Each product workflow still releases on its own.

If a `<product>/dist` release is deleted or loses its files, run the `dist-republish.yml` workflow for that product
(`gh workflow run dist-republish.yml --ref main -f product=dbdatakit-gateway`): it re-binds the files for the newest stable release and uploads them. The workflow offers every product that has a dist file, the host service (`dbdatakit`) and the ODBC proxies (`dbdatakit-proxy-x64`, `dbdatakit-proxy-x32`) among them, and finds the file by the product name inside it; `scripts/check_dist_republish.py` keeps the list of products complete.

## Not covered

* No macOS packages are built yet; `install.sh` already knows `osx-*` and `linux-arm64` and uses them once a product lists them.
