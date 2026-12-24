# INTEGRATIONS: the integration product

## Goal

Integrations (code that moves data between the suite and systems that are not its databases, authored in the Workspace and run on the Runner) have one
subject for their features: `DbDataKit.Jobs`, its sources and targets, triggers and screens. Connections are CONNECTIONS'; how author code is contained is
SANDBOX's.

## What exists today

- `DbDataKit.Jobs` (`DbDataKit.Jobs` and its parts), the `integration` project kind, templates, the file and HTTP connections, landing, change
  detection, outbound patterns, recorded HTTP and a fake file share, native libraries for one platform stored once, and archives that are not NuGet
  packages (`archives.yaml`) (`docs/integrations.md`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |

## Proposed decisions

### INTEGRATIONS-P1: a project names its archives in a file of its own, `archives.yaml` (awaiting the owner)

Ana's integration renders charts with SkiaSharp, and the Runners' image has no fontconfig. She adds `archives.yaml` to the project with
`schema: archives/1`, the archive's https address, its SHA-256, `platform: linux-x64` and `path: usr/lib/x86_64-linux-gnu`. The build fetches the
archive, checks it and copies `libfontconfig.so.1` into `files/bin/`. The Workspace's integration panel lists the archive and edits the file as a form
or as YAML. The format is registered as `integration-archives` in `docs/formats.json`.

- A (built, recommended): a file of the project, read only by the build. The package's `package.yaml` stays what the Runner reads, and the Runner's
  strict reader is unchanged. A project with no archives has no such file.
- B: an `archives:` key in `package.yaml`. One file to edit, but the Runner's reader of `package/1` would have to accept a key that only the build
  uses, and every published package would carry the addresses.

### INTEGRATIONS-P2: a refused archive names the hash it has (awaiting the owner)

Ana writes the archive's address and a wrong hash. The check answers at the archive's line: "The archive fontconfig (https://...) has the SHA-256
3f0c..., and archives.yaml says 0000...; it is not used. Check where the archive comes from before you write its hash."

- A (built, recommended): name both hashes. An author who has no hash from the publisher sees what the archive is, and the sentence asks them to check
  its source. Nothing is used until a person writes the hash into the file, and the commit shows who did.
- B: name only the hash the file says, so an author has to compute the archive's hash on their own machine. That makes copying the shown hash
  impossible, and makes the first build of an archive with no published hash slower to set up.

## Open designs

### Source generators and analyzers in the Workspace's build

The Workspace's build refuses source generators and analyzers today: it compiles in its own process and runs no author code. The research
([workspace-build-research.md](INTEGRATIONS/workspace-build-research.md), sections 2 and 3) found:

- **The suite's own analyzer** (`DbDataKit.Jobs.Analyzers`, DBKR001 and DBKR002) is our code that ships with the Workspace, so it can run in
  process with no sandbox. That closes the open item in `docs/integrations.md` about it.
- **Package generators** (Refit, System.Text.Json's package, CommunityToolkit.Mvvm) load on Roslyn 4.14 and later and generate code. **.NET
  10's own generators** (Regex, LibraryImport, JSON) need Roslyn 5, which the Workspace's integration build now uses (5.13), and the framework's reference
  pack, which can be restored as a package (`Microsoft.NETCore.App.Ref`); that would also remove the limit `DBD-INT-REFS`.
- **Third-party generators and analyzers are author-chosen code** that runs at build time. The proposal is a build host in the sandbox, like
  the test host `dbdatakit-testhost` (`docs/integrations.md`, "Running the tests in the sandbox"): the Workspace restores as now and stages a run folder, the host runs the generators and then the analyzers with no
  network or secrets and returns the generated sources and the diagnostics as text, and the Workspace compiles in its own process as now. Projects
  without generators keep today's path.

**Open questions:** generators and analyzers only in the sandbox (recommended), with
`sandbox.missing: allow` running the host as a labelled, audited child process; generate in the sandbox and compile in the Workspace
(recommended) or compile entirely in the sandbox; restoring the reference pack; adding `linux-arm64` to the supported platforms.

### A semantic query as an outbound source of `DbDataKit.Jobs`

Wanted, not urgent (owner, 2026-11-18). The `DbDataKit.Jobs` library's outbound push (`DbDataKit.Jobs.Outbound`) sends the records of a table, a view, a query of a
connection or a Store entity to an API or a file, batch by batch with idempotency keys, resuming after a failure without repeating what was sent. A
semantic query as a source would let an integration send governed numbers (a measure by region) rather than re-deriving them from tables. **Open
questions:** it goes through the Gateway's Flight SQL, which no `DbDataKit.Jobs` library calls today, so as whom it runs (the task's service account through a
Runner-to-Gateway link, TRUSTZONES) and how its rows get stable keys for the ledger.

## Shared areas touched

- `DbDataKit.Jobs*`, `docs/integrations.md`.
