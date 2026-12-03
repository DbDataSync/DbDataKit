# CLI-2: the Workspace calls Build in process

## Built

- Build's engine moved to Shared (`git mv`, history kept). `DbDataBuild/src/DbDataBuild.{Core,Models,Sql,Lowering,Define,Targets,Targets.DuckDb,State,Planning,Execution,Apply,Sample,Semantic}` are now `Shared/src/DbDataKit.Build.<X>`.
- About 59 command files moved out of `DbDataBuild.Cli` into `Shared/src/DbDataKit.Build.Commands`: metadata, new, sample, graph, import, render, refresh, apply, init, plan, tests, publish and the report.
  - `CommandExit` holds the exit codes. `CompileCommand` is the compile and validate that `CliApp` held.
  - `Runner/BuildOperations`, `BuildPreflight`, `BuildViews` and `CommandDocument` hold the task catalogs the jobs used.
  - `ProjectCommands` is the in-process API: create, check, compile, lower, sample, lineage, import, package for a Runner, models for a Gateway. Each call returns the exit code and the `dbdatabuild.output/1` document.
- The adapter left in DbDataBuild: `CliApp`'s exit constants forward to `CommandExit`, and `CliApp` calls `CompileCommand`. The program keeps the TUI, MCP, web, agent kit, Runner jobs and the commands CLI-12 moves.
- `DbDataKit.Authoring.Server`:
  - `IBuildEngine` and `BuildAnswer` are new. `BuildProjectKind` and `BuildDraftCompiler` call the engine, and `BuildTool` is deleted.
  - With no engine, the kind says `BuildProjectKind.Missing`.
  - `Authoring.Server` does not reference the engine, so `ModuleReferenceRulesTests` stays green.
- The Workspace server's `InProcessBuildEngine` wraps `ProjectCommands`. `WorkspaceSettings.BuildExecutable` is gone, and `WorkspaceSettings.BuildEngine` is the seam tests use.
- Tests:
  - `ScriptBuildEngine` (Workspace tests, linked into the two DbDataKit test projects) runs the old FakeBuild scripts behind `IBuildEngine`.
  - The real-engine tests (kind, compile, import, lineage) run the engine in process and no longer look for a `dbdatabuild` program.
- Source-scanning tests read both `DbDataBuild/src` and `Shared/src/DbDataKit.Build.*`. Build's: Gate, OriginCatalog, Matrix, ModelSelection. Shared's: `GateInvariantTests`, which gained a product "DbDataKit Build engine".
- `ModuleReferenceRulesTests` has a new list `Clients` (`Build.Commands`). These are projects that call a Gateway through `Serving.Notify` and that no module may reference.
- CI (`dbdataworkspace-ci.yml`) fetches the polyglot library through the native cache and no longer builds the `dbdatabuild` program.
- Repository files:
  - `DbDataKit.slnx`, `Shared/DbDataKit.Shared.slnx` and `DbDataBuild.slnf` list the new projects.
  - `docs/formats.json` has the new version_source paths.
  - The two baselines were remapped to the new paths and shrunk.
  - `scripts/check_docs_commands.py` reads `DbDataKit.Build.*` for `dbdatabuild`'s commands.

Compiled: DbDataKit.Build.Commands, `dbdatabuild`, DbDataBuild.Tests.Unit, Authoring.Server, DbDataWorkspace.Server and its tests, DbDataKit.Server.Tests and DbDataKit.Server.Servers.Tests.

Test runs:

| Tests | Passed |
| --- | --- |
| Build Unit: Gate, ModelSelection, OriginCatalog, Matrix, Template, NewCommand, BuildViewTask | 120 |
| Build Unit: ConnectionFiles, Template filters | 282 |
| Workspace: BuildKind, BuildCompile, Kinds | 19/19 |
| Workspace: BuildLineage, BuildImport, KindBuild | 24/24 |
| ModuleReferenceRulesTests | 20/20 |
| Shared GateInvariantTests | 4/4 |
| `scripts/tests` and every `check_*.py` | pass |

## Shared files changed (the Sync drafter on `backup/draft-cli-sync` touches the same code)

- `Shared/src/DbDataKit.Authoring.Server/StandardProjectKinds.cs`: the first parameter is now `IBuildEngine? build` in place of the Build tool. Sync's parameter is untouched.
- `ChildProgram.cs` is unchanged; only `BuildTool.cs` was deleted.
- `DbDataWorkspace.Server`: `WorkspaceSettings.cs`, `WorkspaceServer.cs` (the `StandardProjectKinds.Create` line), `WorkspaceOutbound.cs`.
- `.github/workflows/dbdataworkspace-ci.yml`.
- `DbDataWorkspace/tests/DbDataWorkspace.Tests/WorkspaceHarness.cs`: one line, `BuildEngine = ScriptBuildEngine.Of(buildExecutable)`.
- The Sync drafter changes `ChildProgram.cs` (summary only), `StandardProjectKinds.cs`, `WorkspaceServer.cs`, `WorkspaceSettings.cs`, `WorkspaceHarness.cs` and `FakeSync.cs`. Build's changes in those files are each one parameter, line or property, so the branches should merge with small conflicts at most.
- The adapter's removal is CLI-10, which already exists. No new task was added; the Sync drafter's CLI-16 is Sync's.

## Left

- The "Done when" run in CI: the Workspace's build-kind tests with no `dbdatabuild` on the machine. Not run in CI. The DbDataKit CI jobs that run the Workspace may also need the polyglot library fetched; not checked.
- The FakeBuild-script tests still pass through `ScriptBuildEngine`, so they are not "unchanged" in the row's sense. Rewriting them as in-process fakes, or as real-engine tests, is left.
- Full suites not run: Build Unit in full, Build conformance, Workspace in full, DbDataKit.
- Runner jobs stay in the program (CLI-4). The adapter goes with CLI-10.

## Defaults taken (each awaiting the owner)

1. **Namespaces stay `DbDataBuild.*` in the moved projects; library names are `DbDataKit.Build.*`.** Example: a file in `Shared/src/DbDataKit.Build.Models` still says `namespace DbDataBuild.Models;`, so nothing that uses it changed. Renaming to `DbDataKit.Build.*` would touch every file and every test; proposed for CLI-10.
2. **Moved projects are versioned 0.4.0 (Build's version) and write no XML documentation file**, unlike other Shared libraries. Example: building `DbDataKit.Build.Lowering` does not fail on the hundreds of public members that have no doc comment. Turning on documentation is its own task.
3. **The support matrix and the templates stay under `DbDataBuild/`** and the Shared projects embed them by relative path. Example: `DbDataKit.Build.Commands` embeds `../../../DbDataBuild/templates/**`, so a template is still edited where Build's docs say. The alternative is to move them to the library.
4. **The engine API returns the JSON document, not typed results.** Example: `Check(root)` returns exit 1 and the `dbdatabuild.output/1` text, and the Workspace reads its diagnostics the way it read the child's output. This keeps one parser; typed results would be a later step.
5. **An engine call has no time limit.** The old child had 120 seconds and was killed past that. Example: a model whose lowering loops would now hold a thread pool thread until it ends, where before the build kind reported a timeout. The proposal is to pass a cancellation token into the commands.
6. **Exceptions from the engine are not caught in `ProjectCommands`.** The host records them. Example: a bug that throws `NullReferenceException` in lowering fails the Workspace request with the exception logged, where the command line printed only its type.
7. **`ModuleReferenceRulesTests` gains a category `Clients`**, for a project that references `Serving.Notify` to call a Gateway and is referenced by no module. Example: `DbDataKit.Build.Commands` references `Serving.Notify` for the deploy guard. Without this category the test asked to name it as a module or as the core, and neither is true. The alternative is to move the guard behind an interface.
8. **The "without the program" tests now test the stand-in.** Example: `WorkspaceBuildCompileTests` builds `new BuildProjectKind(null)` to stand for a server started without the engine, and asserts on `BuildProjectKind.Missing`. A Workspace server always has the engine today, so this only covers a host that leaves it out.
