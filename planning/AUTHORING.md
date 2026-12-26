# AUTHORING: Workspace authoring of build, sync and store projects

## Goal

Everything a person did on the deleted Build, Sync and Store servers is done from a Workspace project, started where the person works. A project names
connection slots; every read of a database runs on a Runner through the connection the chosen channel binds (CONNECTIONS), with the results back on the
same screen. Every authoring screen has a browser story.

## Direction

A project holds connection slots (CONNECTIONS); the Workspace edits them with the one shared slot form and holds no address, login or secret
(WORKSPACEISOLATION, OPENBAO). Every read and every write of a database is a Runner task through the channel's binding. Build, Sync and the Store are
libraries; no screen or task here names a command-line verb (CLI). AUTHORING-33 to AUTHORING-36 are the conditions for removing Build's command line
(CLI-6). Tasks are written when the owner asks.

The Runner's built-in package `dbdatakit-metadata` is part of the Runner's release: its code ships in the Runner's image, which the release
signature covers, so a group's `require_signatures` applies to published versions only, and the Runner's audit records the built-in package's install
with the release it came from. Today a group with `require_signatures` on refuses it, and a catalog read answers 409.

## What exists today

- Build, sync, store and integration projects in the Workspace (`DbDataKit.Authoring.Server`), built in the Workspace's process with Build's, Sync's
  and the Store's libraries; the console deploys
  their builds to a Runner and a Gateway as the person (`ConsoleDeploys`, `DbDataKit.Deploy`; `docs/publishing.md`).
- Build's `tests`, `status` and `compare` are manual tasks of the refresh package on the Runs tab. The operations package (`apply_plan`, `ack`,
  `sample_data`, `seeds`) is not built by the Workspace, so those run from the Runner's screens only.
- Sync forms: all YAML-only parts have forms; a mapping's **Preview rows** and a strategy's **Try** run on the Runner (`docs/authoring-metadata.md`).
- A sync draft's provisioning plan is made in the Workspace's process from the catalog cache; the source side (change tracking, logical slots) is
  `unknown` until the set's `preflight` checks it live.
- A model's `queries:` are edited as YAML only (the Build server's editor went with the server).
- Many Workspace screens are tested by vitest only, never opened in a browser (`docs/ui-coverage.md`); many browser stories of the console's and
  the Gateway's screens are written and have never run in CI.
- A package's read-only manual task `preflight` runs before the console serves a version in `prod` and from **Re-check** on the Runs tab
  (`docs/publishing.md`, "Preflight before activation"). Build's refresh package, a Store model's package and a Sync set declare it.
- The shared authoring reads are built for every kind: channel picker, Set up for development, Refresh, Test, Describe columns, newest `preflight`
  (`docs/authoring-metadata.md`). Built today, Set up for development stores the login on the Runner, copies the draft's connection file there and
  binds the slot; by the direction (CONNECTIONS) it binds a connection the person picks or creates in the console, and nothing is copied from the project.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| AUTHORING-1 | The Workspace builds the operations package beside the refresh package, calling `OperationsPackage` as a library (today `internal` in `DbDataKit.Build.Commands`, reached only by the command line, which is not a target), and the control service deploys both to the same channel (`POST /api/deploys`); the Runs tab offers `apply_plan`, `ack`, `sample_data` and `seeds` with their inputs (the package also has `init`, `publish` and `key_map_repair`: setting up a connection's key map, publishing its definitions and repairing the key map). DDL tasks start after the one approval on the operation `task run` (AGENTTOOLS-7) | AGENTTOOLS-7 | M | a new `WorkspaceBuildPublishTests`: a build stages both packages; vitest of `ProjectRunsPanel`: the four tasks are offered; a Build conformance test runs `seeds` started from the console through the control service |
| AUTHORING-5 | A form editor for a model's `queries:` in a build project (name, description, `sql` or `request`, parameters), checked as you type | none | M | vitest on the form and its YAML; Playwright: add a query with a list parameter, see a translation error at its line, fix it, publish |
| AUTHORING-17 | The task `facts` of the Runner's built-in package `dbdatakit-metadata` (its list in `MetadataPackage`): the server's version and the database settings a kind's checks name, extending `ServerFacts` and `ServerFactsProbe` in `DbDataKit.Metadata`, started, resolved, refused and recorded as `discover` and `describe` are; never a value of a table. Its first user is the sync draft's provisioning plan, whose source side is `unknown` until `preflight` runs; the test that `facts` answers 404 (`RunnerMetadataTests`) changes | none | S | Runner tests on SQL Server and PostgreSQL: `facts` in `dev` answers the server's version and, on SQL Server, whether change tracking is on for the database; a person's `facts` in `prod` runs and its run record names the person |
| AUTHORING-6 | **Describe columns** writes a `native` model's query columns into its `columns:` (a `kind: native` model holds a query in its engine's own dialect, on one connection, `DbDataBuild/docs/models.md`; the Runner's `describe` reads it), as a Sync mapping's are written by the card **Query columns** of `@dbdatakit/sync-ui` | none | S | vitest of Build's use of the columns; Playwright: Describe columns on a model's query writes its columns into the model's file |
| AUTHORING-13 | The form editor of the `access:` section (rules tables, row rules, column rules) in the Workspace's build and store model panels | none | M | vitest: the form round-trips a model's `access:` section; Playwright: add a column rule, see the check's finding for a missing rules table, publish |
| AUTHORING-26 | A read of a database's shape (`discover`, `describe`) needs the Runner's viewer role, not operator: it changes nothing, and the console has already checked that the person has access to the project. The built-in route (`POST /api/v1/metadata/{channel}/{task}`, `RunnerMetadataApi`, the package `dbdatakit-metadata`, its task names from `MetadataPackage.Discover`/`Describe`, which `ConsoleCatalogRead` uses in place of its own copy) accepts a viewer. A project's own `discover` and `describe` tasks are the author's code: they accept a viewer only when an administrator has approved that version of the package for it (the per-version approval the sandbox uses), and otherwise need operator (owner, 2026-12-26). `docs/authoring-metadata.md` says which role each needs | none | S | a person who is a viewer on the project's Runner refreshes the catalog through the built-in route; a viewer is refused a project's own `discover` until its version is approved, then runs it; starting any other task still needs operator |
| AUTHORING-32 | One shared step that makes registering a Workspace project kind a recipe (schema, check, build, publish, editor), before the agent, action and knowledge editors | none | M | a test kind registered by the recipe alone gets the editor, check, build and publish |
| AUTHORING-33 | A build project's plan screen answers a deploy plan's questions, as Build's web page does today: the plan is made against the target the channel binds to the project's slot, the screen shows each question with its options, their consequences and Build's proposal, the person chooses (nothing is answered for them), and the answers are kept in the draft so the plan is made again with them | AUTHORING-1 | M | vitest of the screen; Playwright: a plan with a question about a renamed column is answered on the screen and made again with no question left |
| AUTHORING-34 | A build project shows Build's support matrix for the targets of the project's connections only, from the shared catalog (`ReferencePages.Matrix`) that Build's reference page `matrix.md` is generated from; the whole matrix stays that docs page in the console and the Workspace, which the panel links to | none | S | vitest: the panel lists each target of the catalog; Playwright opens it from a build project |
| AUTHORING-35 | A build project compares two tables of a target, as Build's web page does today: counts, columns, types, duplicate keys, rows that differ by column and column statistics, through the Runner's `compare` task (its answer already holds each part), with the task's inputs for the columns to compare, the columns left out and a row limit; values only when the person ticks "Show values", and those come back by the path that answers rows and never keeps them (`docs/authoring-metadata.md`, "Rows and trials are answered, never kept"): the run record's `view-result` keeps counts only, so no value reaches a run record, a log, an agent or an audit | none | M | conformance on SQL Server and PostgreSQL: `compare` answers each part, and values only when asked; Playwright: a diff with "Show values" off shows no value |
| AUTHORING-36 | A build project runs its tests and shows each failing test's violating rows: Build's metadata and model tests run in the Workspace on an in-memory DuckDB and contact no target (`IBuildEngine.RunTests`); no screen or route calls it yet, and the new call is written once as an operation (`DbDataKit.Operations`) | none | S | Playwright: a failing model test shows its violating rows in a build project |
| AUTHORING-38 | **A project follows a git remote.** On the Workspace's screens a person creates a project from a git remote (cloned through the outbound list, the remote's login a `vault:` reference), or gives an existing project a remote. The Workspace fetches the remote and shows when it has moved; a draft is updated from it (a pull, with conflicting files shown to resolve). A merge pushes the draft's branch and gives the pull-request link, through the push path already built for a project's remote (`WorkspaceApi`), which nothing sets today (`WorkspaceProjects.Find` passes none). BACKUPRESTORE-1 leaves a project with a git remote out of the Workspace's snapshot; BACKUPRESTORE-4 pushes the console's repository with `GitRemotePusher`. Merge refuses a remote project today (`WorkspaceOperations.cs`, `WorkspaceApi.cs`, `DbDataWorkspace/README.md`); the merge operation becomes the push. The Workspace reads the remote's login through `VaultChains`, as the Runner and the Gateway do | none | L | a test creates a project from a test remote; a commit made on the remote shows in the Workspace and pulls into a draft; a merge pushes a branch and returns its link; a remote not on the outbound list is refused, naming it |

## Needs from other subjects

- Agents authoring Workspace projects (through MCP or the console's embedded agent, each change approved) and the build-helper on a Workspace build
  project are AGENTTOOLS-8.

## Shared areas touched

- `DbDataKit.Authoring`, `DbDataKit.Authoring.Server`, `Shared/web/workspace`, `DbDataKit.Agents`.
- `docs/formats.json` and `docs/ui-editors.md` (`catalog-cache/2`), `docs/ui-coverage.md`, `docs/authoring-metadata.md`.
- The Runner (`DbDataKit.Runner`: the built-in package `dbdatakit-metadata`, the binding test by slot), `DbDataKit.Runner.Client`.
- The console's host (`DbDataKit.Server`: the catalog read from a Runner channel).
