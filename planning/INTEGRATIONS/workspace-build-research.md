# Native libraries, source generators and analyzers in the Workspace's integration build

Since this research, SANDBOX-6 and INTEGRATIONS-4 have merged (#727, #726): the test host is described in `docs/integrations.md`,
"Running the tests in the sandbox", and the integration build uses Roslyn 5.13.

Research only. Branch read: `backup/cli-8` at `a7541974a` (CLI-8's newest), plus `backup/sandbox-6` at `76e58e16d` for the test host.
Nothing in the repository was changed. Experiments ran in the scratchpad (`exp/`, `dl/`) against real packages from nuget.org.

## What the build does today

- `CsxPackageBuilder` (`Shared/src/DbDataKit.Runner.Packaging`) restores with `PackageResolver` (`Shared/src/DbDataKit.Scripting`), compiles with
  Roslyn 4.14 in the Workspace's process, reads the `[RunnerTask]` classes from the symbols, and writes `package.yaml` plus `files/bin/`.
  Nothing it builds is loaded. It reads only metadata of package assemblies (`AssemblyName.GetAssemblyName`).
- The resolver **already collects native files**: `Closure.Native` holds `runtimes/<rid>/native/*` for the RID chain of the machine
  (`Platform.RidChain()`: `linux-x64`, `linux`, `unix`, `any`; musl first on Alpine). It already takes `runtimes/<rid>/lib/` managed assets.
- The builder then refuses any closure with natives (`DBD-INT-NATIVE`, line 194), saying "the task host finds a native library only through a
  deps.json".
- The task host loads a package with `PackageLoadContext` (`Shared/src/DbDataKit.Runner.TaskHost`): an `AssemblyDependencyResolver` on the
  package's assembly, plus a by-file-name fallback beside it.
- Analyzers and generators: `analyzers/` is never read. `CompiledProjectFile` refuses `<Analyzer>`. The suite's own analyzer
  (`DbDataKit.Jobs.Analyzers`, DBKR001/DBKR002) is not run. `docs/integrations.md` section 11 already lists both as open decisions.

## 1. Packages with native libraries

### Finding: the task host already loads natives without a deps.json

The refusal's reason is not right for a single-platform package. `AssemblyDependencyResolver` on an assembly with **no** deps.json treats the
assembly's own folder as the native search folder, and it tries the platform's name forms (`e_sqlite3` finds `libe_sqlite3.so`).

Experiment (`exp/host`, a copy of `PackageLoadContext`'s logic): a library using `Microsoft.Data.Sqlite 10.0.11` (which brings
`SQLitePCLRaw.bundle_e_sqlite3 2.1.12` and the native package `SQLitePCLRaw.lib.e_sqlite3`) was laid out flat, no deps.json:

```
flat/lib.dll  Microsoft.Data.Sqlite.dll  SQLitePCLRaw.core.dll  SQLitePCLRaw.batteries_v2.dll
     SQLitePCLRaw.provider.e_sqlite3.dll  libe_sqlite3.so      <- from runtimes/linux-x64/native/
```

It ran and answered `OK 3.53.3` (`LoadUnmanagedDll(e_sqlite3) -> flat/libe_sqlite3.so`). With the same file left under
`runtimes/linux-x64/native/`, it failed with `DllNotFoundException`. So the flat layout is the one to write. It is also what
`dotnet publish -r linux-x64` writes for one platform, so a package built this way looks like an SDK-built one.

### Mechanism

1. **Pick one platform.** The build targets one RID: the Workspace's setting, defaulting to its own machine's (`RuntimePlatforms.Current`).
   This is the same rule as `SyncPackageSettings.Platform` for Sync drivers. Every Runner on Windows runs in the keeper's Linux VM, so in practice
   the answer is `linux-x64` (or `linux-arm64`).
2. **Restore for it.** Pass that platform's chain to the resolver (`DriverLibrariesPart.RidChainOf` already does this for Sync). One small fix:
   NuGet takes the files of the **single best RID folder** of each package; today's code merges file names across `linux-x64`, `linux` and `unix`.
   Change it to take one group per package.
3. **Carry the files.** Copy each native file into `files/bin/` beside the managed assemblies. Refuse two packages bringing the same native file
   name, and a native whose name equals a managed file (possible on Windows, where both end in `.dll`), each with a finding naming both packages.
4. **Say the platform.** Write `platform: linux-x64` into the built `package.yaml` when the package carries natives. Today `PackageManifestValidator`
   allows `platform` only on runtime packages. `package/1` is open again (formats.json, owner 2026-12-22), so this is an in-place change with a
   release note. A package without natives stays platform-free.
5. **The Runner checks it.** `StagingFollower` already refuses a runtime package for another platform; extend the same check to any package with
   `platform`. The message names both, e.g. "`orders` 4 is built for win-x64; this Runner is linux-x64. Build it on a Workspace set to linux-x64."
6. **Tests in the sandbox (after SANDBOX-6).** `IntegrationTester.RuntimeClosure(binFolder)` takes every `*.dll` as managed and fills no natives.
   It must put non-managed files into `Closure.Native` (and tell native `.dll`s from managed ones by reading the PE header), so
   `ClosureLoadContext.LoadUnmanagedDll` finds them.
7. **CLI.** `dbdatakit-runner package build` shares the builder, so it gains the same support.

No deps.json is generated, and none is needed for this layout. `NativeLibrary.SetDllImportResolver` is not needed either.

### Where it runs

Native code runs only on the Runner (task host, sandboxed or allowed unsandboxed) and in the SANDBOX-6 test host, which runs in the sandbox.
The build never loads a native file: it only copies it. The sandbox mounts the package `:ro` without `noexec`, so `dlopen` works there.

### Overlaps

- `ClosureLoadContext.LoadUnmanagedDll` and `DefaultContextBinder.NativeNames` (Scripting): native loading by name forms, used by Sync's
  libraries and drivers. Reuse for the test host.
- `DriverLibrariesPart` (`Shared/src/DbDataKit.Sync.Libraries`): restores Sync libraries and drivers per platform, natives included, and records the
  platform in `driver-libraries.json`. Same idea; the Runner does not check that index's platform today (a gap in Sync, not in this work).
- `SyncPackageSettings.Platform` (`SyncProjectKind`): the Workspace setting to copy. It has the same default bug: it assumes x64.
- `RuntimePlatforms` and the `platform` key of runtime packages: the manifest key and the staging check to extend. `Supported` lists only
  `win-x64` and `linux-x64`; an arm64 Runner needs `linux-arm64` added.
- DuckDB (`duckdb.pin`, `DuckDbEngine`), polyglot (`PolyglotNative`) and ODBC (`OdbcNativeApi`) are the suite's **own** natives, pinned and
  fetched by script, found with `SetDllImportResolver`. They are not a model for package natives, but they show natives are already in the images.

### Size, risks, what stays refused

- **Size: S to M** (builder, resolver fix, validator, staging check, test host closure, docs, release note; no new program).
- **Risks.** A native needing system libraries the Runner's image lacks (SkiaSharp needs fontconfig; the image is `dotnet/runtime`, Debian) fails
  at run time, not at build. Packages that find their native with their own code by a relative path (for example `runtimes/<rid>/native/` under
  their own folder) will not find it in the flat layout. Size: `DuckDB.NET.Bindings.Full` 1.4.1 is a 101 MB download; its `linux-x64/native/libduckdb.so`
  alone is 65 MB, which the publish sends once.
- **Still refused:** a native for a platform other than the build's; a package whose natives come only through MSBuild `build/` targets; a native
  that extracts itself to a writable folder outside `/tmp` in the sandbox.
- **Example packages.** `Microsoft.Data.Sqlite` (proven above), `DuckDB.NET.Data.Full`.
- **Tests that prove it.** An integration using `Microsoft.Data.Sqlite` from an offline folder feed builds in the Workspace, publishes, and its run
  succeeds through the real task host, sandboxed and allowed-unsandboxed; a package built for `win-x64` is refused at staging on a linux Runner,
  naming both platforms; two packages with one native name are refused naming both; the same test passes in the SANDBOX-6 test host.

**Recommendation:** do it, as one task. Remove `DBD-INT-NATIVE` for the build's own platform and correct the sentence in `docs/integrations.md`
and the CLI-8 release note that says natives need a deps.json.

## 2. Source generators

### Mechanism

1. **Find them.** Read `analyzers/dotnet/roslyn{X.Y}/cs/*.dll` (highest `X.Y` not above the host's Roslyn), else `analyzers/dotnet/cs/`,
   else `analyzers/dotnet/`. Skip `vb/` and resource folders. This replaces what packages' `build/*.targets` do (CommunityToolkit.Mvvm and Refit
   ship targets whose main job is this folder choice).
2. **Load and run them.** `AnalyzerFileReference(path, loader).GetGenerators(LanguageNames.CSharp)`, then
   `CSharpGeneratorDriver.Create(...).RunGeneratorsAndUpdateCompilation`. The generated trees join the compilation; their diagnostics become findings.
3. **Options generators read.** An `AnalyzerConfigOptionsProvider` with `build_property.*` globals: `RootNamespace`, `TargetFramework`,
   `ProjectDir`, plus properties the `.csproj` sets plainly and the ones packages ask for in their props (`CompilerVisibleProperty`, e.g. Refit's
   `RefitInternalNamespace`). Without MSBuild, package props are not run: the build supplies a fixed list and the project's own values.
4. **`AdditionalFiles`.** `CompiledProjectFile` would accept `<AdditionalFiles Include="..."/>` with plain paths (no globs evaluated by MSBuild).
5. **Roslyn versions.** A generator built against a newer Roslyn than the host's will not load (`ReferencesNewerCompiler`). Measured:

   | Generator | Roslyn it references | Loads on the repo's 4.14 |
   | --- | --- | --- |
   | Refit 8.0.0 (`roslyn4.1/cs/InterfaceStubGeneratorV2.dll`) | 4.1 | yes: generated `IApi.g.cs`, compiled |
   | System.Text.Json 10.0.1 package (`roslyn4.4/cs`) | 4.4 | yes: generated the context, compiled |
   | CommunityToolkit.Mvvm 8.4.0 (`roslyn4.12/cs`) | 4.12 | yes (by reference check) |
   | .NET 10's inbox generators (Regex, LibraryImport, System.Text.Json in `Microsoft.NETCore.App.Ref`) | **5.0** | **no**: `ReferencesNewerCompiler` |

   So the framework's own generators need the repository to move to Roslyn 5.x (which is also C# 14, .NET 10's language). They also come only from
   the reference pack, which has no SDK to come from: restore `Microsoft.NETCore.App.Ref` as a package (7 MB, on nuget.org) through the same
   resolver. That also gives the build real reference assemblies, which removes the `DBD-INT-REFS` limit.
6. **Duplicates.** When the framework and a package both bring a generator (System.Text.Json), keep one, as the package's targets do.

### Where it runs: in the sandbox, never in the Workspace's process

A generator is third-party code that runs at build time with the rights of the process that loads it. In the Workspace that process holds the
git workspaces, the audit, the outbound gate and the service's key. The Workspace runs no author code today, and the sandboxing principles say it
must not start. So generators run in a sandbox run, the way two things already do:

- **App builds** (`docs/apps.md`): Bun runs in a sandbox container; the package store is shared read-only by digest.
- **SANDBOX-6's test host** (`backup/sandbox-6`): `dbdatakit-testhost` ships beside the Workspace, is shared into the run with
  `SandboxFolderShares`, reads `request.json` from `/work`, writes `result.json`, and follows `sandbox.missing` (refuse, or allow as a child
  process with a cleared environment, labelled and audited).

A build step in a container would look like this:

1. The Workspace restores in its own process (network through the outbound gate), as now.
2. It stages a run folder: the sources, the compile references, the selected analyzer files, and the options. The package store is shared
   read-only, as for app builds.
3. A new program, `dbdatakit-buildhost` (or a mode of the test host), starts in the sandbox: no network, no secrets, only `/input` and `/work`.
   It runs the generators, then the analyzers on the result, and writes the **generated sources and the diagnostics** as text into `result.json`.
4. The Workspace adds the generated sources to its own compilation and compiles in process, as now, so the task check from symbols and the
   emit stay where they are. Generated code is text; reading it runs nothing.

The alternative is to compile entirely in the sandbox and take back the assembly. It moves more code and gains nothing: a generator can change
the package's code either way, and that code is trusted only when an administrator activates it on the Runner, as now.

Cost: a sandbox start (about 140 ms) plus Roslyn's start in the container, a few seconds, on every check and build of a project that has
generators. Projects without generators keep today's in-process path.

### Overlaps

- `IntegrationTests` / `IntegrationTestRun` / `SandboxFolderShares` (SANDBOX-6): the request/result pattern, the share and `sandbox.missing`.
- The app build's package-store share (`docs/apps.md`).
- `DbDataKit.Jobs.Analyzers` shows how the suite packs an analyzer (`analyzers/dotnet/cs`).

### Size, risks, what stays refused

- **Size: L** with the Roslyn 5 upgrade and the reference pack; **M** without them (package generators only, Roslyn 4.14).
- **Risks.** The repo-wide Roslyn upgrade touches every analyzer project and Scripting. Generators that rely on MSBuild-computed properties get
  defaults and may behave differently than under `dotnet build`. Check latency grows. It depends on SANDBOX-6 landing.
- **Still refused:** packages that need their `build/` targets to do more than choose a folder; `<CompilerVisibleItemMetadata>` beyond a fixed set;
  generators needing a newer Roslyn than the host's (a finding names the package and both versions); a Workspace with no sandbox at `refuse`.
- **Example packages.** Refit 8.0.0 and System.Text.Json's generator (both proven above with Roslyn 4.14); CommunityToolkit.Mvvm 8.4.0.
- **Tests that prove it.** A project using Refit and one using `[JsonSerializable]` build in the Workspace with the generator run in the sandbox,
  and their runs succeed; a generator that opens a socket or reads a file outside its folders fails; the Workspace process loads no assembly from
  `analyzers/` (checked by listing its load contexts); at `sandbox.missing: refuse` the build says which setting; a generator needing a newer
  Roslyn gets a finding.

**Recommendation:** do it after SANDBOX-6, reusing its host. Decide the Roslyn 5 upgrade with it, since the most-used .NET 10 generators need it.

## 3. Analyzers

### Mechanism

- Same discovery and loading as generators (`GetAnalyzers(LanguageNames.CSharp)`), then
  `compilation.WithAnalyzers(analyzers, new AnalyzerOptions(additionalFiles, optionsProvider)).GetAnalyzerDiagnosticsAsync()`, on the compilation
  that already holds the generated sources.
- Severities: from `.editorconfig` and `.globalconfig` (`dotnet_diagnostic.<id>.severity`), with `AnalyzerConfigSet`; and from the project's
  `<NoWarn>`, `<WarningsAsErrors>`, `<TreatWarningsAsErrors>`. Applying per-file severities to the compilation needs a small
  `SyntaxTreeOptionsProvider` of our own.
- Code-fix assemblies (`*.CodeFixes.dll`, which reference `Microsoft.CodeAnalysis.Workspaces`) are skipped.
- Measured: `StyleCop.Analyzers 1.1.118` (Roslyn 1.2) loaded on 4.14 with 178 analyzers and reported `SA1633` and others.

### Where it runs

Third-party analyzers: in the same sandbox run as the generators. **The suite's own analyzer is different**: `DbDataKit.Jobs.Analyzers` is
first-party code that ships with the Workspace. The builder can reference it as a project and add its analyzers in process, with no loader and
no sandbox. That closes the open item in `docs/integrations.md` ("whether the csx build should also run the DbDataKit.Jobs library's analyzer").

### Size, risks, what stays refused

- **Size: S** for DBKR001/DBKR002 in process; **S to M** for third-party analyzers once the generator host exists.
- **Risks.** Analyzer time on large projects; rules that read MSBuild properties get defaults; warnings-as-errors could fail builds that pass today.
- **Still refused:** code fixes; analyzers needing a newer Roslyn (finding); rulesets (`.ruleset`, an MSBuild-era file).
- **Example packages.** `StyleCop.Analyzers 1.1.118` (proven above), `Microsoft.VisualStudio.Threading.Analyzers`.
- **Tests that prove it.** A job with two steps of one name gets DBKR001 at the file and line in the Workspace check; a StyleCop rule set to
  `error` in `.editorconfig` fails the build at its line; at `none` it is silent.

**Recommendation:** run DBKR001/DBKR002 in process now (small, first-party). Add third-party analyzers with the generator host.

## Order of work

1. Native libraries (independent of the sandbox; corrects a wrong limit).
2. DBKR001/DBKR002 in process.
3. After SANDBOX-6: the build host in the sandbox for package generators and third-party analyzers.
4. With the owner's choice: Roslyn 5 and `Microsoft.NETCore.App.Ref` as a restored package, for the framework's generators and real reference assemblies.

## Decisions for the owner

1. **Which platform a build targets.** A Workspace setting defaulting to its own machine (as Sync does), with the Runner refusing a mismatch at
   staging (recommended); or the platform of the Runner chosen at publish, which means restoring again per target.
2. **Who writes `platform:`.** The build adds it to the built `package.yaml` when natives are carried (recommended), or the author must write it.
3. **`platform` on ordinary packages in `package/1`** in place (the format is open), with a release note.
4. **Add `linux-arm64`** to the supported platforms now, or keep x64 only.
5. **Generators and analyzers only in the sandbox**, never in the Workspace's process (recommended), with `sandbox.missing: allow` running the build
   host as a labelled, audited child process as SANDBOX-6 does.
6. **Generate in the sandbox and compile in the Workspace** (recommended), or the whole compile in the sandbox.
7. **Move the repository to Roslyn 5.x** and restore `Microsoft.NETCore.App.Ref`, so .NET 10's own generators (Regex, LibraryImport, JSON) work and
   `DBD-INT-REFS` goes away.
8. **Which subject owns it**: a new task in the integrations subject, a follow-up of CLI-8, or SANDBOX (the build host is a sandboxed run).
