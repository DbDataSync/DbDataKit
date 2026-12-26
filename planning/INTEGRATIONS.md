# INTEGRATIONS: the integration product

## Goal

Integrations (code that moves data between the suite and systems that are not its databases, authored in the Workspace and run on the Runner) have one
subject for their features: `DbDataKit.Jobs`, its sources and targets, triggers and screens. Connections are CONNECTIONS'; how author code is contained is
SANDBOX's.

## What exists today

- `DbDataKit.Jobs` (`DbDataKit.Jobs` and its parts), the `integration` project kind, templates, the file and HTTP connections, landing, change
  detection, outbound patterns, recorded HTTP and a fake file share, native libraries for one platform stored once, and downloaded dependencies that are
  not NuGet packages (`downloaded-dependencies.yaml`) (`docs/integrations.md`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |

## Proposed decisions

### INTEGRATIONS-P3: a downloaded dependency with a `source_path` unpacks and checks only the entries in that folder (awaiting the owner)

An author names Ubuntu 24.04's `libfontconfig1` with `source_path: usr/lib/x86_64-linux-gnu`. The package links
`usr/share/doc/libfontconfig1/changelog.Debian.gz` to a file of the package `fontconfig-config`, which the archive does not hold. Unpacking the
whole archive refused that link, so the build failed and no Ubuntu fontconfig could be used, although the build never copies `usr/share/doc`.

- A (built, recommended): with a `source_path`, the build unpacks only the entries in that folder (the unpacker's `select`), and only they are
  checked; the others are counted towards the limit of entries and nothing of them is written. The cache keeps one unpacked folder per archive and
  `source_path`. The libraries above build and load in the Runner's image. A link in the `source_path` to a file of the archive outside it now
  stops the build, because that file is not unpacked. Without a `source_path`, the whole archive is unpacked and checked, as before.
- B: unpack the whole archive, and let a dangling link outside `source_path` pass. Every entry stays checked for paths, devices and size, but a
  link the archive cannot satisfy is accepted where it is not copied, which makes the link rule depend on `source_path` anyway.
- C: keep the whole-archive check; an author repacks such a package as a zip file of the project (`file:`), and loses the address and hash of
  the package's publisher.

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
