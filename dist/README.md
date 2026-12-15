# Standard distribution

Every product is distributed the same way, so there is one baseline to maintain and one thing to learn. A product may add routes of its
own, but these always exist. There is no .NET tool package for any product (DbDataSync's was dropped on 2026-11-08), and NuGet publishing is paused.

| | |
|---|---|
| **Package** | `<product>-v<version>-<rid>.zip`, the program files at the zip root (no wrapping folder), one per platform (`win-x64`, `linux-x64`) |
| **Checksums** | `SHA256SUMS` on the release, listing every zip and the installer |
| **Installer** | `<product>-v<version>-win-x64.msi`: double-click to install (Windows) |
| **Scoop** | `<product>.json`, a manifest pinned to one release (Windows) |
| **PowerShell** | `install.ps1`: Windows PowerShell 5.1 and PowerShell 7 |
| **bash** | `install.sh`: Linux and macOS |

The products are `dbdatabuild` (`DbDataBuild/dist.json`: a zip of the command line and Runner runtime, no service and no installer since plan 33 SC23 deleted the Build server), `dbdatasync` (`DbDataSync/dist.json`: likewise a zip of the command line and the engine a Runner runs, with no service and no installer since plan 33 SC23 deleted the Sync server), `dbdatakit-gateway` and the console, `dbdatakit-console` (`DbDataKit/dist.json`: the zip needs the .NET 10 runtime, the MSI registers the `DbDataKit` service stopped, and its program folder is `%ProgramFiles%\dbdatakit-console`). A service of the suite is released under its program's name. The Gateway ships two zips (plan 33 SC01): **win-x64** (`DbDataGateway/build/package.ps1`: self-contained, with the 32-bit ODBC worker; it feeds the MSI, Scoop and `install.ps1`) and **linux-x64** (`DbDataGateway/scripts/package.sh`: framework-dependent like the Runner's, so it needs the .NET 10 runtime, `requiresDotnet` on that platform in `DbDataGateway/dist.json`; it carries the DuckDB engine `libduckdb.so` and the views runtime and **no worker**; `install.sh` installs it and `dbdatakit-gateway service unit` prints the systemd unit). `dbdatagateway-release.yml` builds the Windows zip on a Windows runner and the Linux one on Ubuntu, and one release holds both under one `SHA256SUMS`. **Windows-only on the Gateway:** Analysis Services (`ssas`) sources, Windows password sign-in (`Auth: { windows: true }`) and `Bitness: x86` ODBC sources; a Linux server refuses a configuration that asks for any of them at start, naming the setting. Everything else, ODBC drivers installed on the machine aside, runs on both. The runner, `dbdatakit-runner`, is described the same way (`DbDataRunner/dist.json`: the .NET 10 runtime, the `DbDataRunner` service, the task host in a `taskhost` folder beside the program); its zips (win-x64 and linux-x64, `DbDataRunner/scripts/package.sh`) and MSI come from `dbdatarunner-release.yml`, which `suite-release.yml` calls. The Workspace server, `dbdatakit-workspace` (`DbDataWorkspace/dist.json`, the `DbDataWorkspace` service; its notes say a Workspace with no `apps.packageStore` and bun does not build apps, neither is bundled) is packaged the same way (`dbdataworkspace-release.yml`, plan 33 SC17). The host service, `dbdatakit` (`DbDataHost/dist.json`), is released by `suite-release.yml` itself, in its job `host`: one linux-x64 zip (`DbDataHost/scripts/package.sh`: self-contained, so the machine needs Docker or rootful Podman and no .NET runtime, with the relay the host runs in each service container in `relay/`) and the release's `images.json`; `install.sh --system` writes `/etc/dbdatakit/host.yaml` from that `images.json` and the systemd unit `dbdatakit` (docs/host-service.md, "Install it on Linux"). It runs on Linux only, so it has no MSI and no Scoop manifest. The Store has no server since plan 33 SC23: `dbdatastore-release.yml` releases its zips (the runtime of a model's package on a Runner and a command line on a folder of models) with no installer and no service, and it is not a member of the suite. Each Store zip carries the DuckDB engine (`libduckdb.so` on Linux, `duckdb.dll` on Windows), which runs a model's seeds when its deploy task loads them; `DbDataStore/scripts/package.sh` fetches it from the pin and fails when the published folder lacks it. The ODBC proxy is two products, `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32` (`DbDataOdbcProxy/dist-x64.json` and `dist-x32.json`), one per bitness of the machine's ODBC drivers: `dbdataodbcproxy-release.yml`, which `suite-release.yml` calls, packs a self-contained zip of each (`DbDataOdbcProxy/scripts/package.sh`: win-x64 for the first, win-x86 for the second, refused when the program is not of that machine type) and releases each under its own tag. Neither has an MSI: its Scoop manifest registers the service (`scoopService` in its `dist.json`, `dist/service-scripts.ps1`; docs/odbc-proxy.md, "Installing it"), and its `install.ps1` installs the zip of its own platform (a 32-bit program under `Program Files (x86)` on a 64-bit machine) and registers the service with `-InstallService`. Each has its own MSI: a product's MSI does not embed the console. To pair them after installing both, make a code on the product (`<program> server pair`) and run `dbdatakit-console instance add <https address> --code <code>`; `dist-msi-ci.yml`, started by hand, does that on a Windows runner (`dist/tests/msi-pairing-e2e.ps1`: the console's MSI installed, a runner built from the same commit paired with it).

Releases are tagged `<product>/v<version>` in this repository (`<version>` is CalVer `YYYY.M.D.HHmm`; `-beta` is a beta and `-snapshot.g<sha>` a snapshot, both prereleases).

## Stable URLs

A stable release replaces the assets of one fixed prerelease per product, `<product>/dist`, so these never change:

```
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist/install.ps1
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist/install.sh
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist/<product>.json
```

```powershell
irm https://github.com/DbDataSync/DbDataKit/releases/download/dbdatabuild/dist/install.ps1 | iex
scoop install https://github.com/DbDataSync/DbDataKit/releases/download/dbdatabuild/dist/dbdatabuild.json
```

```bash
curl -fsSL https://github.com/DbDataSync/DbDataKit/releases/download/dbdatabuild/dist/install.sh | bash
```

### Beta and snapshot

Each channel has its own fixed prerelease per product, replaced by every release of that channel, so "the newest beta" and "the newest snapshot" have URLs that never change either. They carry the Scoop manifest and the Windows
installer only: `install.ps1` and `install.sh` look for the newest *stable* release, so install a beta or a snapshot with `-Version` / `--version` or with Scoop.

```
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist-beta/<product>.json          the newest beta
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist-beta/<product>.msi
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist-snapshot/<product>.json      the newest snapshot
https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist-snapshot/<product>.msi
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

A host that exports PDFs (the Gateway, which hosts the views module and the subscription task) needs the pinned Chromium, the bundled fonts and the print page. They are not in any product zip (the browser alone is about 420 MB installed): `dist/export_component.py stage` builds the folder from a checkout and `verify` checks it against `chromium.pin`, `fonts.pin` and its own manifest (`dist/tests/test_export_component.py`); `dist/export/Dockerfile` is the same folder as an image layer over the Gateway's image. The Gateway's release attaches it as `dbdatakit-gateway-export-v<version>-<rid>.zip` for each platform (job `package-export` of `dbdatagateway-release.yml`; listed in the release's `SHA256SUMS`), a release asset of its own that no product zip or MSI contains; the product installs it on request: `dbdatakit-gateway export install` downloads the zip of its platform from the release (or `--source`, a folder or an https address, or `DBDATAKIT_EXPORT_RELEASE_BASE`, for a machine with no internet), checks it against `SHA256SUMS` and the pins inside it, installs it in its data directory and sets `views.export`; the console's Server settings screen has the same as a button. **A feature never depends on a person running a Python script**: `export_component.py` is a build-time tool that the release workflow runs. The installers have an option that calls that command for the release they installed, so the choice is made once, at install time: `install.sh --with-pdf-export [--export-source <folder or https address>]`, `install.ps1 -WithPdfExport [-ExportSource <...>]` and `msiexec /i dbdatakit-gateway-v<version>-win-x64.msi ADDPDFEXPORT=1 [EXPORTSOURCE=<...>]` (a product opts in with `exportComponent: true` in its `dist.json`; the MSI action runs before the service starts and a failed download does not undo the install, the installer log has the message, and `dbdatakit-gateway export status` says what is missing). With Scoop, run the command after the install (the manifest's notes say so). See `docs/views.md`, "The export component".

### The embedded pins: a verification line or a warning, never a gate

The program embeds the repository's `chromium.pin` and `fonts.pin` (one source: the files at the repository root, compiled in by `DbDataKit.Views.Export`; a test keeps the embedded text equal to the files): the browser and fonts **this program release was tested with**. They decide nothing. The integrity checks stay as they are: the zip's SHA-256 against the release's `SHA256SUMS`, and the extracted files against the pins and manifest **inside** the zip. A release may carry another Chromium than the one this program was tested with, and a newer browser build is installed and pinned like any other: what browser security patch is allowed is the release's call, not this program's. `export install` and `export status` (and the console's card, the audit entry `export.install` and `/health`'s export line) say one of two things:

- `verified: the browser and fonts this program was tested with (Chromium <X>, fonts <Y>).` when the component's browser version and font set equal the embedded pins;
- `Warning: this component carries Chromium <X> (this program was tested with <Y>): installed as the release pins it.` (and the same for the fonts) when they differ. The component is installed all the same, at warning level, not as an error (`pins_verified` and `pins_note` in the JSON of both commands).

`views.export` is set to pin what the **component carries** (`mode: pinned`, the component's own `chromium.pin`), so a later install of another version replaces it, and a pinned host refuses to start with any Chromium other than the installed pin, as before.

### A host with no internet (the manual route)

No new command: `export install` reads the release's files from a folder. On a machine with internet, download two files from the release `dbdatakit-gateway/v<version>` (GitHub: `https://github.com/<owner>/<repo>/releases/tag/dbdatakit-gateway/v<version>`) and copy them to the host:

- `dbdatakit-gateway-export-v<version>-<rid>.zip` (`<rid>` is `linux-x64` or `win-x64`, the host's platform), and
- `SHA256SUMS` of the same release (it lists the zip; the install refuses a zip whose SHA-256 is not listed there).

Put them in one folder, **flat** (`D:\release-files\SHA256SUMS` and the zip beside it), or in the layout a mirror uses, `<folder>/dbdatakit-gateway/v<version>/` holding the same two files. Then on the host:

```
dbdatakit-gateway export install --source D:\release-files
```

or set `DBDATAKIT_EXPORT_RELEASE_BASE=D:\release-files` (a `file://` address works too; an https address that serves the two files, an internal mirror, is read the same way; plain http is refused). `--version <release>` names the release when it is not this program's own version, `--rid` the platform. The command checks the zip against `SHA256SUMS` and the pins inside it, installs it in the data directory's `export-component` folder and sets `views.export`; restart the gateway afterwards. `dbdatakit-gateway export status` says whether it is installed, whole and in use, and which of the two lines above applies.

## What the installers do

Both find the newest **stable** release whose tag starts with `<product>/v` (GitHub's own "latest" is one marker for the whole repository
and is not used), download that platform's zip and `SHA256SUMS`, refuse to continue on a mismatch, replace the program files, and keep any
file the product lists as `preserve` (none today: DbDataGateway keeps its settings in `%ProgramData%`, away from the program files). Installing again is how you upgrade.

| | `install.ps1` | `install.sh` |
|---|---|---|
| a specific version | `-Version 2026.10.19.1200` | `--version 2026.10.19.1200` |
| allow a prerelease as "latest" | `-IncludePrerelease` | `--prerelease` |
| show what would happen | `-DryRun` | `--dry-run` |
| install for all users | `-Machine` (elevated) | `--system` (root); for a service it also makes the system user the service runs as (named as the program, in the group `dbdatakit`) and writes `/etc/systemd/system/<program>.service`, which runs as that user |
| install directory | `-InstallDir` | `--install-dir` |
| leave PATH alone | `-NoPath` | `--no-link` |
| register the Windows service | `-InstallService` | n/a (the unit is printed by `<program> service unit`) |
| join a console by announcement | `-AnnounceUrl <url>` | `--announce-url <url>`; with `--system` (root) it writes the systemd drop-in `/etc/systemd/system/<program>.service.d/announce.conf` (`--systemd-dir <d>` for another place) |
| a fork or mirror | `-Repo`, `-ApiBase` | `--repo`, `--api-base` |

A product with a Windows service (`service` in `dist.json`: DbDataGateway's `DbDataGateway`, DbDataRunner's `DbDataRunner`) is handled for you: a running
service is stopped before the files are replaced and started again afterwards, including when the copy fails, and `-InstallService` registers
it (and implies `-Machine`, since a service belongs in Program Files). A service that was stopped stays stopped.

Defaults: per-user (`%LOCALAPPDATA%\Programs\<product>` + user PATH; `~/.local/share/<product>` + a symlink in `~/.local/bin`), unless the
product's `windowsScope` is `machine` (`%ProgramFiles%\<product>`, elevated; `/opt/<product>` with `--system`), as for a product that is a Windows service.
Example: the Gateway's `install.ps1` installs in `%ProgramFiles%\dbdatakit-gateway`, and `install.sh --system` in `/opt/dbdatakit-gateway`.

## One package for a single server

> **Changes under [planning/INSTALLER.md](../planning/INSTALLER.md) (not built yet).** The package will copy no program files (the services run from Scoop's `current` folder), its `post_install` will only print the console commands to run next (a new `setup this-machine` subcommand of the console that registers, starts and joins every service), its `pre_uninstall` will only stop the services, and pairing by a code made on each server gives way to a join token the console makes. What follows describes the package as it is today; plan 36 IS15 rewrites this section.

`dbdatakit-full` is one Scoop manifest that installs every member product of a suite release on one machine (plan 33 section 6a). The members are listed in start order in `dist/suite.json`, each with its `dist.json` and its folder; `dist.py bind --suite dist/suite.json` writes `dbdatakit-full.json` from them. Every member of a suite release has the same version, so the manifest pins one version of all of them: `url` and `hash` are lists of each member's win-x64 zip, `extract_to` a list of folders and `bin` a list of `[<folder>\<exe>, <alias>]` pairs, so every program is on the PATH.

| member (its release name and its program) | folder |
| --- | --- |
| `dbdatakit-console` (the console) | `console` |
| `dbdatakit-gateway` | `gateway` |
| `dbdatakit-runner` | `runner` |
| `dbdatakit-workspace` | `workspace` |

```powershell
scoop install -g https://github.com/<owner>/DbDataKit/releases/download/dbdatakit-full/dist/dbdatakit-full.json
```

The fixed releases are `dbdatakit-full/dist`, `dbdatakit-full/dist-beta` and `dbdatakit-full/dist-snapshot` (the channel is the version's suffix, as for the products), each holding only `dbdatakit-full.json`; `.github/actions/publish-suite-dist` publishes it.

**What the install does** (`dist/suite-scripts.ps1`, bound by `dist.py` into the manifest's `post_install` and `pre_uninstall`; plan 33 SC12 and SC13). Only `scoop install -g` from an elevated prompt: a per-user install is refused with a message that says to use `-g`, and so is an install while a member's service is registered from another folder (a product's own MSI, `install.ps1` or manifest). Nothing is changed before those checks pass. Then:

1. the machine variables of `globalEnv` are set (as before), so a command run by hand reads the folder the services use;
2. the program files of this version are copied to `%ProgramData%\DbDataKit\bin\<version>` (Scoop refuses to update an app while a process runs from its folder, so no service runs from there), then each member's `service install` from that copy (registered stopped, the same as the MSI), in the order of `dist/suite.json`; a service registered from another version's copy is stopped, unregistered and registered again from this one, with the same data;
3. the console is started and its health check awaited;
4. for each other member: `<program> server pair --max-role <roles>` prints a single-use code, the member's service is started, `dbdatakit-console instance add <default address> --code <code> --name <product>` uses the code, and nothing else sees it: it is read into a variable, never written to a file, the log or the notes, and scrubbed from an error message. This is not auto-approval: the person who runs `scoop install -g` is the elevated administrator who would have typed those commands. A member with no default address (`_MANAGEMENT_ADDRESS` in `dist.py`) is registered and left unpaired;
5. it says where the console is and **prints the setup link** for the first administrator (read from `FIRST-RUN.txt` in `%ProgramData%\DbDataKit\server`, where the console wrote it whole; plan 23a FQ19), and names `dbdatakit-console setup link` for a new one; a console that has a user already made no link and the script says so. No state settings are written.

It is idempotent: a registered service is not registered again, a member the console already lists (`instance list --offline`) is not paired again, and a service that runs is not started again, so a repeat after a failure converges. A failure at one member is collected, the rest go on, and the install ends with an error naming each member and the reason; the notes of the manifest list the commands by hand for every step.

**Uninstall and update.** `scoop uninstall -g` goes through the members in reverse order: `instance remove <product>` in the console, `server unpair` of the console's pairing on the member, stop, `service uninstall`; a step that fails is a warning and the next member goes on. The machine variables are removed as before (all but `DBDATAKIT_DATA`). Settings and data under `%ProgramData%\DbDataKit` stay; a purge is the administrator's, by hand. `scoop update` only stops the services that run from the old version's copy; the script tells the two apart by Scoop's `$cmd` (`uninstall` or `update`) and, when `$cmd` says anything else or nothing (it was never seen from a `pre_uninstall` script), by the app's folder: an update has already extracted a newer version beside this one (compared by the version in the folder name, or by creation time when a name is no version), a real uninstall has none, and an older version Scoop kept does not make an uninstall an update; the new version's `post_install` copies its files, re-registers the services from the copy (they are paired already), starts them and removes the old copy. `scoop uninstall -g` also removes the copy of that version.

The job `suite-install-windows` of `suite-release.yml` (a dry run) runs `dist/tests/suite-scoop-e2e.ps1` on a Windows runner: it installs Scoop, serves the dry run's zips from the machine (`dist.py bind --suite --base-url`), checks a per-user install and an install over another route's service are refused, installs globally, checks every service runs and answers its health check and the console lists each member as ready, runs the install script again, updates to a second version and uninstalls.

Use **one route per machine**: the package installs under Scoop's folder, while a product's own MSI, `install.ps1` or manifest uses its own and registers the same service names. A member that folds into another server leaves `dist/suite.json` in the same commit.

### The whole install on one server, one command

The commands the script runs, one by one, for a machine that runs only the Console, the Gateway and the Runner (or to finish a step by hand), are in `docs/suite-single-server-install.md`.

In an elevated PowerShell, with [Scoop](https://scoop.sh) installed:

```powershell
scoop install -g https://github.com/<owner>/DbDataKit/releases/download/dbdatakit-full/dist/dbdatakit-full.json
```

That is all: when it returns, every member's service is registered, running and paired with the console, and the console's address and the setup link for the first administrator are printed (the link is also in `%ProgramData%\DbDataKit\server\FIRST-RUN.txt`; `dbdatakit-console setup link` makes a new one). Open the link once, register a passkey and the members' screens are there. The install is idempotent, so running it again after a failure (or `scoop update dbdatakit-full`) finishes what is missing.

**What it changes on the machine:**

| where | what |
| --- | --- |
| `%ProgramData%\scoop\apps\dbdatakit-full` | the members' programs, one folder each (`console`, `gateway`, `runner`, ...), where the shims point; no service runs from here |
| `%ProgramData%\DbDataKit\bin\<version>` | the copy of those programs the services run from; replaced by an update, removed by an uninstall |
| the machine `PATH` (Scoop's shims) | `dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner`, `dbdatakit-workspace` |
| the Service Control Manager | one service per member (`DbDataKit`, `DbDataGateway`, `DbDataRunner`, `DbDataWorkspace`), set up by the member's own `service install` (its start mode and account) |
| machine variable | `DBDATAKIT_DATA=%ProgramData%\DbDataKit`, under which each service keeps a folder (`server`, `gateway`, `runner`, ...) with its state, certificate and settings |
| the console's and each member's data folder | the pairings (the console pins each member's certificate; each member lists the console as a paired client) |

`scoop uninstall -g dbdatakit-full` removes the pairings and the services and the files; `%ProgramData%\DbDataKit` (settings, data, `DBDATAKIT_DATA`) stays until the administrator deletes it. **One route per machine:** the install is refused when a member's service is already registered from another folder, so a machine that has a product from its own MSI, `install.ps1` or manifest uninstalls it first. For a machine that runs one product, or products that join by announcement (plan 33 SC10), use the product's own route above.

### Joining a console by announcement (separately installed products)

Where products are installed one by one on separate machines, nobody types a pairing code: give each server the console's private announce address and an administrator confirms it. (The single-server case of Console, Gateway and Runner is `docs/suite-single-server-install.md`: the one Scoop command, or the same steps by hand with the commands the install script runs, which pair with codes and need no announce port.)

1. Console: `dbdatakit-console server run --announce-listen http://<console address>:7801` (its private port; keep it on the network the servers share).
2. Each server: install with the address, `msiexec /i dbdatakit-gateway-v<version>-win-x64.msi ANNOUNCEURL=http://<console address>:7801 /qn` (the MSI sets the machine variable `DBDATAKIT_ANNOUNCE_URL` before it registers the service and refuses an address that is not http or https), or `install.ps1 -AnnounceUrl ...`, or on Linux `sudo install.sh --system --announce-url ...`, which writes the systemd drop-in `<program>.service.d/announce.conf` (`Environment="DBDATAKIT_ANNOUNCE_URL=..."`, a drop-in is read whether or not the unit exists yet; `--system` also writes the unit) and reloads systemd; without `--system` it only prints the `Environment=` line.
3. Administrator: `dbdatakit-console instance pending`, then `dbdatakit-console instance confirm <id or name>` (or the console's screen). A server that announces is **not** paired and not trusted until then; the announcement is never a confirmation. A removal leaves the variable in place, as it leaves the data folders (another product on the machine reads it).

## Adding or changing a product

Edit `<Product>/dist.json`:

| key | |
|---|---|
| `product`, `displayName`, `description`, `homepage`, `license` | identity; `product` is the tag prefix, the zips' and the MSI's prefix and the install folder (a service of the suite uses its program's name, `dbdatakit-gateway`); `displayName` is what Add/Remove Programs and the installers' messages show |
| `platforms` | `{ "<rid>": { "exe": "<file in the zip>" } }`. `win-*` feed install.ps1 and Scoop, the rest install.sh |
| `windowsScope` | `user` or `machine` |
| `preserve` | files an upgrade never overwrites |
| `service` | `{ "name", "register" }`: the Windows service, and the arguments that register it (`{name}` is substituted). A service of the suite (`dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner`, `dbdatakit-workspace`) has no `name` here: `dist.py` and `msi.py` read it from the suite's table of services, `Shared/src/DbDataKit.Hosting.Startup/SuiteServices.cs`, through `dist/suite_services.py`, and refuse a `dist.json` that names another one. Any other product names its own service |
| `requiresDotnet` | warns after install when that runtime is missing. A platform may carry its own (`"linux-x64": { "exe": "...", "requiresDotnet": "10.0" }`) for a product whose Windows zip is self-contained and whose Linux zip is not (the Gateway); `install.sh` reads it, the product-level one wins, and install.ps1, Scoop and the MSI read only the product-level one |
| `msi.upgradeCode` | the installer's fixed GUID, **never changed** (it is how a newer version finds the older one) |
| `msi.addToPath` | the installer puts its folder on the machine PATH |
| `announces` | `true` for a server that announces itself to a console (every product with a `service` except the console): the MSI takes `ANNOUNCEURL=<console announce address>` and sets the machine variable `DBDATAKIT_ANNOUNCE_URL`, `install.ps1 -AnnounceUrl` sets it for the machine or the user, `install.sh --announce-url` writes the systemd drop-in for the product's unit when run with `--system` as root (the unit is named for the program: `dbdatakit-gateway`, `dbdatakit-runner`, `dbdatakit-workspace`), and prints the line otherwise; the address must be http or https with no white space, quotes, backslash, `%` or `$` |
| `service.unregister` | the command the installer runs on removal (with `register`, `{name}` is substituted) |
| `requiresVcRuntime` | the Windows program needs the Visual C++ Redistributable: `install.ps1` warns when `vcruntime140.dll` is missing and the Scoop manifest suggests `extras/vcredist2022` |
| `notes` | printed after install and shown by Scoop |
| `globalEnv` | `[ { "name": "<VARIABLE>", "programData": "<folder under %ProgramData%>" } ]`: the Scoop manifest sets these **machine** variables after `scoop install -g` and removes them (only while they still hold that value) on uninstall; a per-user install sets nothing. **`DBDATAKIT_DATA` is the exception (plan 33 SC31):** every product's manifest sets it to the same `%ProgramData%\DbDataKit`, the root under which each service keeps a folder named for it (`server`, `gateway`, `runner`, `sync`, `build`, `store`, `workspace`), so an uninstall **never removes it**: another product still installed reads it, and the manifest's notes say it is left for the administrator to remove with the last product (a manifest whose only variable is `DBDATAKIT_DATA` has no `pre_uninstall` at all; the suite manifest emits it once). The folder must be the one the product defaults to for a service (`dist/tests` checks it against the source) |

**State settings.** No installer writes state settings. A service's state is on SQL Server or PostgreSQL, and a service started with no database named stops and names the setting to change. The administrator names the database before the first start, which for `dbdatakit-full` and `setup single-server` means before running them, since they start the services they register: on Windows in the machine variables `DBDATAKIT_STATE_<SERVICE>_ENGINE` and `_CONNECTION`, on Linux in the same variables in `/etc/<program>/state.env`, read by the unit through a drop-in. The connection names the login's password as `secret:dbdatakit:server:state:host`, and the password is stored once in the service's own store with `<program> secret set dbdatakit:server:state:host`, run as the account that owns the service's folder: an elevated prompt on Windows, the service's user on Linux (`docs/install.md`, "The state database of a service installed on its own"). A service whose settings file the administrator may write before its first start can take the product's own verb instead: `<program> state init --topology service --engine sqlserver|postgres --connection "<connection with Password=secret:NAME>"` for a database of the service's own, or `--topology group|install ... --login <role> [--admin-connection <reference> --apply]` for one database shared by a group or by the whole install; on Windows the Gateway's settings file is in the configuration repository it makes itself, so its database is named with the variables. `<program>` is `dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner` or `dbdatakit-workspace`. Each package's `notes` say so, and `scripts/check_dist_state.py` fails when a product that has the verb has no such note, or when a note mentions SQLite. Neither the MSI nor Scoop runs the verb: they would need a database, an administrator's credentials and a secret, none of which an installer has.

The release workflow builds the zips and `SHA256SUMS`, then calls `.github/actions/publish-dist`, which runs `dist/dist.py bind` to bake
`dist.json` into copies of the templates here (the installers refuse to run unbound) and uploads them. Tests are in `dist/tests`: they run
both installers against a local fake of the GitHub releases API (`dist-ci.yml`).

`suite-release.yml` is the one release of everything from one commit: it builds the console's zips and MSI, calls the six product release workflows (build, gateway, runner, store, workspace, sync), builds and pushes the images of `dist/images` (`ghcr.io/<owner>/dbdatakit-console`, `-gateway`, `-runner`, `-workspace`, `-runtime`, and the Gateway's `<version>-export` variant), and releases the host service, `dbdatakit` (`DbDataHost/dist.json`: a linux-x64 zip, and `images.json`, which names each image of the release by its digest; `docs/releases.md`, "The images of a release"). `-f dry_run=true` builds all of it, keeps each product's files as the run's `release-<product>` artifacts, checks every one has its zips, MSI (the Store's, Build's and Sync's zips only; the host service's zip and `images.json`) and a verifying `SHA256SUMS`, and tags and publishes nothing. Every product of one suite release gets the same version string (the product workflows take it as their `version` input). Each product workflow still releases on its own.

If a `<product>/dist` release is deleted or loses its files, run the `dist-republish.yml` workflow for that product
(`gh workflow run dist-republish.yml --ref main -f product=dbdatakit-gateway`): it re-binds the files for the newest stable release and uploads them. `-f product=dbdatakit-full` binds the single-server Scoop manifest again with the generator of the ref it runs on, for the suite version in `-f version=...` (any channel; empty means the newest stable) from each member's release, and replaces the asset of that channel's fixed `dbdatakit-full` release: for a changed manifest without a new release of every product.

## The Windows installer (MSI)

A single file to copy to a machine and double-click (or `msiexec /i <file>.msi /qn` for a silent install). It copies the package to
`%ProgramFiles%\<product>` (`%ProgramFiles%\dbdatakit-gateway`), the folder `install.ps1` uses, and for a product with a Windows service it runs the product's own service install (the service is registered
stopped, so it can be configured first). Stable releases also keep the newest one at
`https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist/<product>.msi`.

* **Upgrading** is installing a newer MSI over the old one: the service is stopped for the file copy, the registration is kept, and the service
  is started again. Installing an older one over a newer one is refused. Settings and data (`%ProgramData%`) are never touched. The installer
  waits for the service to stop and to start for as long as the service says it is stopping or starting, with no limit of its own. If an upgrade
  does not end, look at the service's state (`sc.exe query <service>`) and the installer's log (`msiexec /i <file>.msi /l*v install.log`).
* **Removing** is Add/Remove Programs (or `msiexec /x`): the program folder, the service registration and the PATH entry go; settings and data stay.
* **Properties:** `INSTALLSERVICE=0` installs the files and registers no service. `SKIPDOTNETCHECK=1` skips a product's check for the .NET 10 runtime.
* **PATH:** a product whose `msi.addToPath` is set puts its folder on the machine PATH (open a new terminal).
* **Built with wixl** (msitools, LGPL; `apt install wixl`), not the WiX toolset, by `dist/msi.py` from `dist.json`. `dist-msi-ci.yml` installs, upgrades,
  refuses a downgrade and removes each product's MSI on a Windows runner, so what is described here is what ran there. It runs only when started
  by hand (`gh workflow run dist-msi-ci.yml --ref <branch>`). Each wait of its test script has a bound: an msiexec call 300 seconds, a start of the
  service 120 seconds, and each phase's step 10 minutes in a job of 30, so a hang fails the run with a line naming what it waited for.
* **Unsigned** today, so Windows shows "Unknown publisher" and SmartScreen may warn. Signing needs a certificate.
* **With the other routes:** all of them install to the same folder, so use one per machine. `install.ps1` leaves no Add/Remove Programs entry;
  installing the MSI over it is fine.
* **Version:** an MSI version has three fields, so CalVer is shown as `YY.M.(day*1440+minute)` (2026.10.19.509 is 26.10.27669). It sorts in release
  order; the real version is in the entry's comments.

## Not covered

* No macOS packages are built yet; `install.sh` already knows `osx-*` and `linux-arm64` and uses them once a product lists them.
