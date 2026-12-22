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
| AUTHORING-1 | The Workspace builds the operations package beside the refresh package, and the control service deploys both to the same channel (`POST /api/deploys`); the Runs tab offers `apply_plan`, `ack`, `sample_data` and `seeds` with their inputs (`init` comes with CLI-13). DDL tasks start through the control service after the person approves the exact statements | none | M | `WorkspaceBuildPublishTests`: a build stages both packages; vitest of `ProjectRunsPanel`: the four tasks are offered; a conformance run of `seeds` started from the console through the control service |
| AUTHORING-5 | A form editor for a model's `queries:` in a build project (name, description, `sql` or `request`, parameters), checked as you type | none | M | vitest on the form and its YAML; Playwright: add a query with a list parameter, see a translation error at its line, fix it, publish |
| AUTHORING-17 | The task `facts` of the Runner's built-in package `dbdatakit-metadata`: the server's version and the database settings a kind's checks name, on `DbDataKit.Metadata`'s readers, started, resolved, refused and recorded as `discover` and `describe` are; never a value of a table | none | S | Runner tests on SQL Server and PostgreSQL: `facts` in `dev` answers the server's version and, on SQL Server, whether change tracking is on for the database; an author's `facts` in `prod` runs and its run record names the author |
| AUTHORING-6 | The console's posture page lists the non-production bindings made from the Workspace (Set up for development makes them: a slot bound to a copy `<package>-<slot>-<channel>` whose password names a `dev-login` secret, `docs/authoring-metadata.md`, "How a screen sends a development login"); **Describe columns** writes a query's columns into a Build model's file (a Sync mapping's are written by the card **Query columns** of `@dbdatakit/sync-ui`) | none | S | vitest of the posture list and of Build's use of the columns; Playwright: after Set up for development binds the slot, the posture page lists the binding |
| AUTHORING-13 | The form editor of the `access:` section (rules tables, row rules, column rules) in the Workspace's build and store model panels | none | M | vitest: the form round-trips a model's `access:` section; Playwright: add a column rule, see the check's finding for a missing rules table, publish |
| AUTHORING-25 | On SQL Server, `discover` also lists every database the connection's login can open (`sys.databases`), each with its schemas, and reads the tables of the one asked for (an input `database`); the database pickers offer them. A PostgreSQL connection reads its one database, as today | none | M | a SQL Server conformance test: a login that reads two databases sees both in the cache, and the tables of the second after a read that names it |
| AUTHORING-26 | A read of a database's shape (`discover`, `describe`) needs the Runner's viewer role, not operator: it changes nothing, and the console has already checked that the person has access to the project | none | S | a person who is a viewer on the project's Runner refreshes the catalog; starting any other task still needs operator |
| AUTHORING-32 | One shared step that makes registering a Workspace project kind a recipe (schema, check, build, publish, editor), before the agent, action and knowledge editors | none | M | a test kind registered by the recipe alone gets the editor, check, build and publish |
| AUTHORING-33 | A build project's plan screen answers a deploy plan's questions, as Build's web page does today: the plan is made against the target the channel binds to the project's slot, the screen shows each question with its options, their consequences and Build's proposal, the person chooses (nothing is answered for them), and the answers are kept in the draft so the plan is made again with them | AUTHORING-1 | M | vitest of the screen; Playwright: a plan with a question about a renamed column is answered on the screen and made again with no question left |
| AUTHORING-34 | A build project shows Build's support matrix: the constructs each target supports and the rewrites, from the catalog Build's reference page `matrix.md` is generated from | none | S | vitest: the panel lists each target of the catalog; Playwright opens it from a build project |
| AUTHORING-35 | A build project compares two tables of a target, as Build's web page does today: counts, columns, types, duplicate keys, rows that differ by column and column statistics, through the Runner's `compare` task (needs CLI-13); values only when the person ticks "Show values", shown to that person and never to an agent | none | M | conformance on SQL Server and PostgreSQL: `compare` answers each part, and values only when asked; Playwright: a diff with "Show values" off shows no value |
| AUTHORING-36 | A build project runs its tests and shows each failing test's violating rows: the offline metadata and model tests in the Workspace (`IBuildEngine.RunTests`), the tests that read a target through the Runner's `tests` task | none | S | Playwright: a failing model test shows its violating rows in a build project |
| AUTHORING-37 | Delete Build's web page (`DbDataBuild/src/DbDataBuild.Cli/Web/`), `ToolSurface`, the page's tests (`WebServerTests`, `WebActionsTests`, `OneTimeLinkTests`, `WebApplyConformanceTests`), its Playwright suite `DbDataBuild/tests/DbDataBuild.Web.Tests` and its section of `DbDataBuild/DESIGN.md` (9.7, "The web page"); CLI-6 does it instead if it removes `dbdatabuild` first | AUTHORING-33, AUTHORING-34, AUTHORING-35, AUTHORING-36 | S | Build's tests pass in CI with the page gone |

## Needs from other subjects

- Agents authoring Workspace projects (through MCP or the console's embedded agent, each change approved) and the build-helper on a Workspace build
  project are AGENTTOOLS-8.
- SYNC-2: the target Runner's platform for a sync publish.

## Open designs

### The Runner's built-in package where a group requires signed versions

**What.** The Runner puts its built-in package `dbdatakit-metadata` in a channel through its own publish, so a group with `require_signatures` on
refuses it and a catalog read answers 409 naming the missing signature. The direction is to exempt that package, because it ships beside the Runner's
own program and is as trusted as the program, with the audit line of its install saying so. **Why it waits:** signatures are not built yet, so with
the setting on every publish is refused anyway, and the exemption is a supply chain exception to weigh again when they are. No code changes until then.

## Shared areas touched

- `DbDataKit.Authoring`, `DbDataKit.Authoring.Server`, `Shared/web/workspace`, `Shared/web/console` (posture), `DbDataKit.Agents`.
- `docs/formats.json` and `docs/ui-editors.md` (`catalog-cache/2`), `docs/ui-coverage.md`, `docs/authoring-metadata.md`.
- The Runner (`DbDataKit.Runner`: the built-in package `dbdatakit-metadata`, the binding test by slot), `DbDataKit.Runner.Client`.
- The console's host (`DbDataKit.Server`: the catalog read from a Runner channel).
