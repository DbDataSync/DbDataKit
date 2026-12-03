# CLI-12: the Workspace calls the offline project verbs in process

## Built

- These commands moved from `DbDataBuild.Cli` into `Shared/src/DbDataKit.Build.Commands`:
  - `ModelCreateCommand`, `ModelUpdateCommand`, `DefineCommand` and `ConnectionCapture` (the latter two are what model update and project update use);
  - `ProjectUpdateCommand`, `ProjectTests/TestListCommand`, `SemanticShowCommand`;
  - `ViewNewCommand`, `ViewValidateCommand`, `ReviewCommand` (`project show plan`), `SampleDataCommand` (`project sample-data`).
  `TestCommand`, `RenderCommand.Loads` and `RefreshViews` were already in the library from CLI-2.
- `PlanBrowser` moved from `DbDataBuild.Tui` into `DbDataKit.Build.Planning`, with its namespace now `DbDataBuild.Planning`. `ReviewCommand` reads plan files with it, and it uses no part of the terminal library.
- `ProjectCommands` (Build.Commands) gained one call per verb, each returning the exit code and the `dbdatabuild.output/1` document:
  - `CreateModel`, `UpdateModels`, `UpdateProject`;
  - `ListTests`, `RunTests`;
  - `ShowLoads`, `ShowSemantic`, `ShowRefresh`, `ShowPlan`;
  - `NewView`, `ValidateViews`, `Seed`.
- `CommandResult` was renamed `CommandOutcome`, because `DbDataBuild.Tui.Model` already has a `CommandResult` and the program saw both.
- `IBuildEngine` (Authoring.Server) gained the same twelve calls. Views are named by a string, `dashboard` or `report`, because Authoring.Server does not reference `DbDataKit.Views`.
- `InProcessBuildEngine` (Workspace server) implements the twelve calls and is now public, so the tests can build it.
- `ScriptBuildEngine` (Workspace tests) maps each call to the command line's arguments.
- New test class `WorkspaceBuildVerbsTests`. It makes a project from the starter template, then runs each verb in process. No `dbdatabuild` program is looked for.

Compiled: `dbdatabuild`, DbDataBuild.Tests.Unit, DbDataWorkspace.Tests, DbDataKit.Server.Tests, DbDataKit.Server.Servers.Tests.

Test runs:

| Tests | Passed |
| --- | --- |
| `WorkspaceBuildVerbsTests` | 7/7 |
| Build Unit: TuiModel, ReviewCommand, ModelCreate, ProjectUpdateDialect, ProjectUpdateMappedModels | 46/46 |
| `scripts/tests` | OK |
| every `check_*.py` | pass |

## Shared files changed

- `Shared/src/DbDataKit.Authoring.Server/BuildEngine.cs`: Build's own file.
- `DbDataWorkspace/src/DbDataWorkspace.Server/BuildEngine.cs`.
- `DbDataWorkspace/tests/DbDataWorkspace.Tests/ScriptBuildEngine.cs`.
- None of the files the Sync drafter changes: `ChildProgram`, `StandardProjectKinds`, `WorkspaceServer`, `WorkspaceSettings`, `WorkspaceHarness`, `FakeSync`.

## Left

- The verbs are not offered through the Workspace's HTTP surface or its agent operations; AGENTTOOLS-8 offers them. The "Done when" test is met at the engine level only: `WorkspaceBuildVerbsTests` calls the engine the Workspace server wires, not an endpoint. It has not run in CI.
- `project update` from the catalog cache, the way `project import --from-cache` reads it, is not built. Only the offline mode is offered.
- The test asserts little on the content of each document, beyond the exit code and one fact per verb. The starter template has no semantic models, refresh plans, plan files or views of its own, so those verbs are run on an empty set (refresh after a compile).
- `project seed` in the row: the command is `project sample-data`. `Seed` runs it, through `TableQueryRunner` (Build.Sample), which uses `DbDataKit.SampleData`. No store sample code was touched.

## Defaults taken (each awaiting the owner)

1. **The engine offers only the offline mode of model update and project update, and never asks a question.** Example: an agent runs `UpdateProject(root, [], answers: null, acceptInferred: false, check: false)` on a project where a column's type cannot be inferred. The command stops on the open question with a finding. It does not wait on an input that will never come. To get past it, the caller gives an answers file or `acceptInferred: true`.
2. **The sample data file is written inside the draft**, by default at `.dbdatabuild/sample-data.duckdb` under its root. Example: `Seed(root, 7, 20, null)` leaves the file in the draft's folder; the starter's `.gitignore` keeps it out of a commit. The alternative is a scratch folder of the Workspace.
3. **`IBuildEngine` grows one method per verb, not one generic "run a command" call.** Example: `RunTests(root, names, tags, kind, limit, strict)` is typed, so AGENTTOOLS-8 maps an operation's fields onto it. The interface now has 21 methods, and every stand-in implements them all.
4. **`InProcessBuildEngine` is public** in the Workspace server, so its tests can construct it. The alternative is `InternalsVisibleTo` for the test project.
5. **`PlanBrowser`'s namespace changed** from `DbDataBuild.Tui.Model` to `DbDataBuild.Planning`, unlike the other moved types, which kept theirs. Example: `PlansWindow.cs` gained `using DbDataBuild.Planning;`. A planning library holding a `Tui` namespace would mislead.
