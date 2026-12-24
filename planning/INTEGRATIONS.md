# INTEGRATIONS: the integration product

## Goal

Integrations (code that moves data between the suite and systems that are not its databases, authored in the Workspace and run on the Runner) have one
subject for their features: `DbDataKit.Jobs`, its sources and targets, triggers and screens. Connections are CONNECTIONS'; how author code is contained is
SANDBOX's.

## What exists today

- `DbDataKit.Jobs` (`DbDataKit.Jobs` and its parts), the `integration` project kind, templates, the file and HTTP connections, landing, change
  detection, outbound patterns, recorded HTTP and a fake file share (`docs/integrations.md`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| INTEGRATIONS-4 | The repository moves to the newest stable Roslyn (`Microsoft.CodeAnalysis.CSharp` and `.CSharp.Scripting` 5.13.0 today, from 4.14.0, in the root `Directory.Packages.props`), with the analyzer projects, `DbDataKit.Scripting` and the Workspace's build following; the language version the build compiles with is the newest Roslyn offers for .NET 10. It comes before the source generators and analyzers (owner, 2026-12-24) | none | M | the solution builds with no warnings on 5.13.0; the Scripting, Runner.Packaging and Workspace integration suites pass; an integration using a C# 14 feature builds in the Workspace |
| INTEGRATIONS-1 | Packages with native libraries in the Workspace's build, for one platform: a Workspace setting (default: its own machine's, as Sync's `SyncPackageSettings.Platform`) names the platform; the resolver takes the single best `runtimes/<rid>/native/` folder of each package; the natives are copied flat into `files/bin/` beside the assemblies (the layout the task host already loads without a deps.json; two packages with one native file name are refused naming both); the build writes `platform:` into the built `package.yaml` (`package/1` in place) and the Runner refuses a package built for another platform at staging, naming both; the test host `dbdatakit-testhost` loads them too. `DBD-INT-NATIVE` stays only for another platform's natives, and the sentence in `docs/integrations.md` that says natives need a deps.json is corrected. Research: [workspace-build-research.md](INTEGRATIONS/workspace-build-research.md), section 1 | none | M | an integration using `Microsoft.Data.Sqlite` from a folder feed builds in the Workspace, publishes, and runs through the task host sandboxed and at `sandbox.missing: allow`; its test passes in the test host; a package built for `win-x64` is refused at staging on a linux Runner naming both platforms |
| INTEGRATIONS-2 | A large native library is sent and stored once. Publishing already sends and stores files by their SHA-256 (`docs/publishing.md`, "Artifacts"); this task finds and closes the places that still copy a file per build, version or package: the Workspace's build outputs, the Runner's disk cache and the folder a run reads, the test host's run folder, and retention when versions are pruned | INTEGRATIONS-1 | M | two versions of two packages that carry the same 65 MB `libduckdb.so` leave one copy in the group's artifact store, one on each Runner's disk and one in the Workspace's build store, and publishing the second version sends no bytes of it |
| INTEGRATIONS-3 | Dependencies that are not NuGet packages: a project names an archive (`.zip` or `.tar.gz`) by address and SHA-256, or a file in the project, fetched through the Workspace's outbound gate, checked against its hash and unpacked for the build's platform into the package beside the assemblies. This covers natives a NuGet package does not carry, system libraries the Runner's image lacks (a library SkiaSharp needs, such as fontconfig) and libraries that expect a fixed folder of their own; the task host makes the package's folder the place the system's loader looks for a native's own dependencies. Where it is declared (`package.yaml` or the project), its editor row (`docs/ui-editors.md`) and its entry in `docs/formats.json` come with it | INTEGRATIONS-1, INTEGRATIONS-2 | M | an integration whose native needs a shared library the Runner's image lacks runs once that library comes from a declared archive; an archive whose hash differs is refused naming it; the archive is stored once (INTEGRATIONS-2) |

## Open designs

### Source generators and analyzers in the Workspace's build

The Workspace's build refuses source generators and analyzers today: it compiles in its own process and runs no author code. The research
([workspace-build-research.md](INTEGRATIONS/workspace-build-research.md), sections 2 and 3) found:

- **The suite's own analyzer** (`DbDataKit.Jobs.Analyzers`, DBKR001 and DBKR002) is our code that ships with the Workspace, so it can run in
  process with no sandbox. That closes the open item in `docs/integrations.md` about it.
- **Package generators** (Refit, System.Text.Json's package, CommunityToolkit.Mvvm) load on the repository's Roslyn 4.14 and generate code. **.NET
  10's own generators** (Regex, LibraryImport, JSON) need Roslyn 5 and the framework's reference pack, which can be restored as a package
  (`Microsoft.NETCore.App.Ref`); that would also remove the limit `DBD-INT-REFS`.
- **Third-party generators and analyzers are author-chosen code** that runs at build time. The proposal is a build host in the sandbox, like
  the test host `dbdatakit-testhost` (`docs/integrations.md`, "Running the tests in the sandbox"): the Workspace restores as now and stages a run folder, the host runs the generators and then the analyzers with no
  network or secrets and returns the generated sources and the diagnostics as text, and the Workspace compiles in its own process as now. Projects
  without generators keep today's path.

The Roslyn upgrade comes first (INTEGRATIONS-4). **Open questions:** generators and analyzers only in the sandbox (recommended), with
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
