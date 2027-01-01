# Branches, CI and releases

How code reaches `dev`, `test` and `main`, how CI decides what to run, and how a release is cut. The workflows under `.github/workflows/` are the source of
truth; their header comments say how to dispatch them. What a release contains and how people install it is in [`dist/README.md`](../dist/README.md).

## Decisions

- **Code lands on `dev`, is tested on `test` and released from `main`.** The branches and who writes each are in CLAUDE.md, "Branches". The
  ready tasks are combined on `work/batch-<n>`, and its pull request goes into `dev`, merged with a merge commit. Sessions commit planning and
  docs to `dev` directly. Twice a day the workflow **Promotion** (`promotion.yml`) moves `test` to the newest commit of `dev` whose CI is green,
  runs every suite with every leg on it, and when they all pass fast-forwards `main` to the tested commit. Nobody commits to `test` or `main`
  (docs/ci-lessons.md, "The branches dev, test and main" and "The promotion run").
- **No branch protection and no ruleset.** The committers follow the batch model by convention. Revisit if more people commit.
- **CI is change-based.** Each product has one CI workflow that runs on pull requests into `dev` and on pushes to it. A first `changes`
  job diffs the pull request (or the push) and the suites run only when the product's folder, `Shared/`, `testenv/` or the product's
  workflow files changed. A skipped suite still lets the run report success. A newer push to a pull request cancels the older run; runs on
  `dev` always complete.
- **A release is a tag, not a branch move.** A release workflow pushes no branch and merges nothing; it tags a commit that is already on `main`
  and publishes a GitHub Release in this repository.
- **One version scheme: CalVer `YYYY.M.D.HHmm`** from the UTC clock, for every product. A `-beta` suffix is a beta and `-snapshot.g<sha>` a
  snapshot; both are prereleases.
- **Names are per product.** Tags are `<product>/v<version>`. A service of the suite is released under its program's name (`dbdatakit-console/`,
  `dbdatakit-gateway/`, `dbdatakit-runner/`, `dbdatakit-workspace/`), and so is the host service (`dbdatakit/`) and each of the ODBC proxy's two programs
  (`dbdatakit-proxy-x64/`, `dbdatakit-proxy-x32/`); the other products under their own
  (`dbdatabuild/`, `dbdatasync/`, `dbdatastore/`). Container images are `ghcr.io/<owner>/dbdatakit-<image>` (`ghcr.io/<owner>/dbdatakit-gateway`),
  tagged with the version (a stable release also moves `latest`).
  Releases are created with `--latest=false`: GitHub's "latest" is one marker per repository, not per product.
- **NuGet publishing is paused.** No release workflow has a nuget.org push step today. Bringing it back needs a new step and a new Trusted
  Publishing policy, because that policy is bound to the repository and the workflow file name.
- **DbDataSync has no dotnet tool package** (owner decision 2026-11-08): no `PackAsTool`, no `.nupkg`, no `.sha512`, no `dotnet tool install`. Every
  product is distributed as zips, install scripts, Scoop and container images (`dist/README.md`). Sync's updater was deleted with the Sync server (plan 33 SC23).

## Shared code

`Shared/` is consumed by the products at the same commit through project references, so a shared change must be proven against every consumer.

1. **Each product's CI runs when `Shared/` changes** (its `changes` job includes the path).
2. **The shared libraries' own suite runs once**, in `shared-ci.yml` (it calls `_shared.yml`: Linux and Windows, against the engines of
   `testenv/`), not once per product.
3. Conflicts are ordinary merge or rebase conflicts on the batch branch, resolved before the pull request is merged.

`dbdatabuild-conformance-full.yml` runs every engine in one job in every promotion run, on request, and as the gate inside Build's release.

## Compatibility between releases

The control service and each service carry a compatibility generation. They work together when their generations are equal or one apart, and
`scripts/check_compatibility.py` checks each release against the previous one: the management API, publishing, the serving protocols and the file
formats. A renamed product's releases under its earlier names count as its previous releases (the check's `ALIASES`), so the first
release under a new name is checked against the last one under the old name: the first `dbdatakit-gateway/v...` release against
`dbdatagateway/v...`. <!-- retired-name-ok -->

## Cutting a release

**The suite release** (`suite-release.yml`) releases every product from one commit with one CalVer version. Its `guard` job picks the commit
and computes the version, which it hands to the console job and to each product's release workflow (their `version` input). It produces:

- the console (`dbdatakit-console`): its linux-x64 zip, `SHA256SUMS`, the tag `dbdatakit-console/v<version>` and its GitHub Release;
- the Gateway, the Runner, the Workspace, Build, the Store and Sync, each by calling its own release workflow (zips, install files, tag, GitHub
  Release). The console, the Gateway, the Runner and the Workspace ship a linux-x64 zip alone, which their images are built from: the host service
  runs them ([host-service.md](host-service.md));
- the ODBC proxy, by calling `dbdataodbcproxy-release.yml`: a win-x64 zip of `dbdatakit-proxy-x64` and a win-x86 zip of `dbdatakit-proxy-x32`, each
  with its own tag, GitHub Release, `install.ps1` and Scoop manifest;
- the images of `dist/images`, pushed to GHCR ([The images of a release](#the-images-of-a-release));
- the host service (`dbdatakit`, `DbDataHost/`): its linux-x64 zip, its win-x64 zip, `images.json`, `SHA256SUMS`, the attestation `release.sigstore.json`, the
  tag `dbdatakit/v<version>`, its GitHub Release and the Scoop manifest that installs the Windows program ([docs/install.md](install.md#on-windows)).

```
gh workflow run suite-release.yml --ref main                       # a release of everything
gh workflow run suite-release.yml --ref main -f beta=true          # a beta of everything
gh workflow run suite-release.yml --ref main -f dry_run=true       # build everything, tag and publish nothing
gh workflow run suite-release.yml --ref dbdatakit/v2026.12.14.1200   # the commit of that release again, as a new release
gh workflow run suite-release.yml --ref <branch> -f snapshot=true  # a snapshot of any branch
gh workflow run suite-release.yml --ref <branch> -f snapshot=true -f dry_run=true   # a dry run of any branch, images included
```

**Each product release is still dispatchable alone** (`dbdatabuild-release.yml`, `dbdatagateway-release.yml`, `dbdatarunner-release.yml`, `dbdatasync-release.yml`,
`dbdataodbcproxy-release.yml`, same inputs; an empty `version` means the clock now).

**The guard.** A suite release releases the commit it was dispatched against and no other, because the host checks that its `images.json` records
the commit the release's attestation was signed at ([host-service.md](host-service.md#signed-releases)). Unless it is a snapshot, a suite release
refuses to run when dispatched against anything but `main` or a version tag of the host (`dbdatakit/v<version>`), and when that commit is not on
`main`. To release an older commit of `main`, dispatch the workflow against the host's version tag at that commit. A product's release dispatched
alone still takes `sha`, a commit on `main`. A stable release (not a beta, a snapshot or a dry run) also needs a green tier 5 run: a successful Promotion run (`Tier 3 on test`) on the
commit, or on the nearest commit before it when only planning, documentation or Markdown changed since. Without one it stops before building,
naming the missing run; `gh workflow run promotion.yml --ref main` starts one on the newest commit of `main` (`scripts/promotion.py
require-green`, docs/ci-lessons.md, "The promotion run"). The action `.github/actions/release-guard` is this guard with the version step: it
picks the commit, checks both green runs and computes the version, and the suite release and every product's release use it.

**Open formats.** A stable release ships only formats that are frozen in `docs/formats.json`, so a file written by that release keeps being read
by the next ones. The guard runs `python3 -I scripts/check_formats.py --release`, which lists each format whose status is still `open`:

- A stable release with an open format stops before building. The run's summary and its error lines name each open format. Freeze each one (its
  status `frozen` and the hashes of its files, see the header of `scripts/check_formats.py`) on `dev`, and release once that commit reaches `main`.
- A beta, a snapshot or a dry run with an open format goes on. The run's summary lists the open formats under "Warning: open formats", and each
  is a warning line of the run.

The check runs once per release, in the guard of the workflow that was dispatched. When the suite release calls a product's release, that
product's guard leaves it to the suite's.

```
$ python3 -I scripts/check_formats.py --release
2 format(s) of docs/formats.json still open: a stable release ships only frozen formats; freeze each one first
  model (DbDataStore entity model (schemaVersion))
  connection (Serving data source (a connection file, schema: connection/N))
```

Every release that is not a snapshot also needs a gate on that exact commit:

- the console, Gateway, Runner, Store, Workspace, Sync and the ODBC proxy look up a successful run of the product's CI workflow for the commit (a lookup, not a re-run;
  any successful run counts, so a flake that was re-run to green is accepted). A commit that changes only planning, documentation or Markdown has no
  product CI run of its own. Its **Pull request** run runs no product suite, except the .NET build and unit tests of a suite whose tests declare a
  changed document (`TestReadsDoc`) or whose projects compile it in. The nearest commit before it that has a product CI run covers it when nothing but those paths changed since, and the
  commit's own Repository checks run (which checks what the builds read from those files) is green. For example, a release of `main` right after a
  planning merge is covered by the green run of the code merge before it. `scripts/ci_paths.py require-green` is that guard
  (`docs/ci-lessons.md`, "Which changes start which workflow");
- Build runs the full conformance suite on every engine on that commit, then the unit suite and a smoke test of each executable.

**Inputs.** `beta` adds `-beta` and marks the release a prerelease. `snapshot` cuts a prerelease from any branch or commit with none of the
guards (not on `main`, no green CI, no conformance gate) and builds no images; it never touches a stable `<product>/dist` release. `dry_run`
builds everything, images included, keeps each product's files as the run's `release-<product>` artifacts, checks that each holds its zips and a
`SHA256SUMS` that lists them and that the host service's `images.json` names every image by its digest, and tags and publishes nothing. A dry run
pushes the images to a registry it starts on the runner, so the push gives their digests as a release's push does; nothing reaches GHCR.
`snapshot` with `dry_run` is a dry run of any branch.

**Order of steps.** Build, check and package; then tag; then publish. The tag is made after the package is confirmed, so a failed run leaves
nothing to clean up and a retry just computes a new version. A stable release also replaces the assets of the fixed `<product>/dist` release
(stable install URLs); see `dist/README.md`.

## The images of a release

The job `images` of `suite-release.yml` builds the images of `dist/images` from the released commit, checks them and pushes them:

| Image | What it is |
| --- | --- |
| `ghcr.io/<owner>/dbdatakit-console` | the console |
| `ghcr.io/<owner>/dbdatakit-gateway` | the Gateway |
| `ghcr.io/<owner>/dbdatakit-gateway:<version>-export` | the Gateway with PDF export: the export layer (`dist/export/Dockerfile`) on the Gateway's image |
| `ghcr.io/<owner>/dbdatakit-runner` | the Runner |
| `ghcr.io/<owner>/dbdatakit-workspace` | the Workspace |
| `ghcr.io/<owner>/dbdatakit-runtime` | the runtime image of sandboxed runs (`dist/images/Dockerfile.runtime`) |
| `ghcr.io/<owner>/dbdatakit-egress` | the egress sidecar of the host service's gateway network (`dist/images/Dockerfile.egress`; [host-service.md](host-service.md#the-gateway-network)) |
| `ghcr.io/<owner>/dbdatakit-state` | PostgreSQL's own image `postgres:17` as its tag is at the release, the state database the host service starts |
| `ghcr.io/<owner>/dbdatakit-vault` | OpenBao's own image as `dist/images/openbao.pin` pins it (OpenBao 2.7.4, Mozilla Public License 2.0, its licence in the image), the vault node the host service starts for a zone ([host-service.md](host-service.md#the-vault-node)). The suite ships OpenBao and never HashiCorp Vault's programs. Its native part is OpenBao's one static program, `/usr/bin/bao`, on Alpine; about 75 MB to pull, and about 40 MiB of memory while idle |

Before it pushes, the job runs `dist/images/check-images.sh` (no setuid or setgid file, every licence, each service as its own user, the runtime
image without the services, the egress image with its script and a dnsmasq that fills nftables sets), starts the console's image on a PostgreSQL state database until its health check passes, and starts the export
image's browser. Each image gets the release's version as its tag; a stable release also moves `latest` (`latest-export` for the export variant).

GHCR makes the package of an image private when the first release pushes it, and a machine that installs the suite pulls without signing in. After
the first release that pushes an image, make its package public once: on GitHub, the owner's **Packages**, the package (for example
`dbdatakit-state`), **Package settings**, **Change visibility**, **Public**. Every image in the table above needs it; `dbdatakit-state` is the
newest. An install that cannot pull a private image stops at the pull with `denied` or `unauthorized` from `ghcr.io`.

The host service's release carries `images.json`, which names each image by its digest. It also names `state`, the PostgreSQL image the host service
starts as the services' state database: the job pulls PostgreSQL's own image `postgres:17` from Docker Hub as its tag is at the release and
pushes it to `ghcr.io/<owner>/dbdatakit-state`, with the same tags as the suite's images. A machine that installs the release then pulls every
image from one registry, and a registry mirror or an allow-list of hosts needs only `ghcr.io`. `dist/release_images.py` writes and checks the file,
and refuses an image that is not under the same registry and owner as the console's:

```json
{
  "schema": "dbdatakit-release-images/3",
  "version": "2026.12.13.1415",
  "commit": "<the released commit>",
  "images": {
    "console": "ghcr.io/<owner>/dbdatakit-console@sha256:<digest>",
    "gateway": "ghcr.io/<owner>/dbdatakit-gateway@sha256:<digest>",
    "runner": "ghcr.io/<owner>/dbdatakit-runner@sha256:<digest>",
    "workspace": "ghcr.io/<owner>/dbdatakit-workspace@sha256:<digest>",
    "runtime": "ghcr.io/<owner>/dbdatakit-runtime@sha256:<digest>",
    "egress": "ghcr.io/<owner>/dbdatakit-egress@sha256:<digest>",
    "state": "ghcr.io/<owner>/dbdatakit-state@sha256:<digest>",
    "host": "ghcr.io/<owner>/dbdatakit-host@sha256:<digest>",
    "gateway-export": "ghcr.io/<owner>/dbdatakit-gateway@sha256:<digest>"
  }
}
```

The service names are the ones the host service's settings use (`/etc/dbdatakit/host.yaml`, [host-service.md](host-service.md#the-settings-file)),
so an administrator copies each image from `images.json` into the settings file as it is. `host` is the host service's own image, which `install.sh` and the keeper's VM
run the host from ([host-service.md](host-service.md#the-host-in-its-own-image)); every name but `gateway-export` is required.

The job `host` signs the release with a GitHub artifact attestation, `release.sigstore.json`. Its subjects are the zip, `images.json`,
`SHA256SUMS` and each image of `images.json` by its digest (`dist/release_images.py subjects` prints the images' lines). The job then runs
`dbdatakit release check` on the release's folder with the program it built, so a release the host would refuse is never published; a snapshot
of another branch is not checked, since the host accepts it only on a machine that lists its commit. A dry run is
not signed. `install.sh`, `dbdatakit upgrade` and the host's pulls check the attestation ([host-service.md](host-service.md#signed-releases)).

The Runner's and the Workspace's packages carry the sandbox launcher, whose runtimes file names the image each runtime runs. The release writes the
runtime image it pushed under `dotnet` in that file: `sandbox/runtimes.yaml` in the linux-x64 zip and `sandbox/runtimes.wslc.yaml` in the win-x64
zip (`dist/release_images.py pin-runtime`, called by each product's `scripts/package.sh`). A product released on its own, without the suite release,
keeps the file of the repository.

## The licences of the native parts

The images carry each native part's licence under `/usr/share/licenses/dbdatakit`, as `dist/images/native-parts.txt` lists them with the
SHA-256 of each text, and `check-images.sh` fails an image that lacks one. A release zip that ships a native part carries the same files beside
it: the Workspace's zip has Bun's in `bun/`, copied and checked by `dist/images/part-licences.sh`, and the release job checks the zip again
before it publishes.

Bun is MIT, but it links JavaScriptCore (WebKit, LGPL-2.0) and tinycc (LGPL-2.1) into its program. The LGPL asks more of a program that
includes such a library than its licence text: a copy of the LGPL itself, and a way for the person who receives the program to get the
library's source and to link the program again with a changed library. So Bun's licence files are four:

- `LICENSE.md`, Bun's own, which says how to link Bun again;
- `LGPL-2.0-JavaScriptCore.txt` and `LGPL-2.1-tinycc.txt`, the texts of the two licences as those projects publish them;
- `SOURCES.md`, which names the Bun release and the WebKit and tinycc commits it was built from, and says how a relinked `bun` is made to run
  under the Workspace (its hash in the `bun.pin` beside it).

The suite offers that source by linking to it: `SOURCES.md` points at the exact commits on GitHub, the same way Bun's own `LICENSE.md` points
at its WebKit fork. A release carries no source archives of its own and makes no written offer, since the suite ships Bun unmodified. For
example, someone who wants the JavaScriptCore source of the `bun` in `dbdatakit-workspace-v1.4.0-linux-x64.zip` opens `bun/SOURCES.md` and
follows the link to the WebKit commit Bun 1.3.14 was built from.

`SOURCES.md` names the release `bun.pin` pins, and a test fails when the pin moves to another version without it. Moving Bun to a new release
means taking the new WebKit and tinycc commits from Bun's build files (`scripts/build/deps/webkit.ts` and `tinycc.ts` in Bun's repository),
and their licence texts at those commits.

## Registry notes

- A GHCR package that was created by another repository's workflow belongs to that repository: under the package's "Manage Actions access",
  add this repository with Write before the first push from here, or the push is refused.
- NuGet is paused (see Decisions).
