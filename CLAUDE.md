# Working in the DbDataKit repository

One repository: the suite's services (the application services: the console, Workspace, Gateway and Runner; the host service and the ODBC proxy that run and connect them; the Build, Sync and Store servers were deleted in plan 33 SC23), the command lines and engines they run, and the libraries they share. Read the product's own docs before changing it; `DbDataBuild/CLAUDE.md`
lists rules its tests enforce.

| Folder | What it is | Owns |
| --- | --- | --- |
| `Shared/` | the shared libraries (`DbDataKit.*`, packages under `src/`, tests under `tests/`) | what two or more products need: config, connections, dialects, metadata, secrets, hosting, transfer |
| `DbDataSync/` | replication: `dbdatasync`, a command line on a configuration repository, and the engine a Runner runs (per-run TaskRunner); no server since plan 33 SC23. It is authored as a Workspace sync project, run from that project's Runs tab and the Runner's screens | the replication engine, its drivers, its command line |
| `DbDataGateway/` | Arrow Flight SQL gateway for relational databases | the Flight SQL server, its authentication |
| `DbDataKit/` | the product, the `dbdatakit-console` host (projects `DbDataKit.Server*`; "the console" is the web app of it): the web app (`Shared/web/console`): sign-in through the identity home, its break-glass administrators, the servers it manages (Workspace, Gateway, Runner) and their screens, every module's docs (more arrive slice by slice) | the console's host and its command line |
| `DbDataStore/` | master data models in your own databases (`model/1`, validated writes, history, audit; plan 15): no server since plan 33 SC23; `dbdatastore` is the runtime of a model's package on a Runner and a command line on a folder of models | the store's runtime and its command line |
| `DbDataRunner/` | scheduled and batch work: the runner host (`dbdatakit-runner`; the engine is the library `DbDataKit.Runner`; plan 28 and 28a): a server of the suite's shape (`docs/architecture.md`) that runs the tasks of published packages, each in a process of its own | the host and its command line |
| `DbDataWorkspace/` | the Workspace server (`dbdatakit-workspace`; plan 22a GP31, decision D8; the workspace calls are the library `DbDataKit.Authoring`): the projects people and agents author in git workspaces (an app today, plan 27 adds more kinds) and a record of what was done, a server of the suite's shape (`docs/architecture.md`); no builds yet | the host and its command line |
| `DbDataHost/` | the host service (`dbdatakit`; the library is `DbDataKit.Host`, `docs/host-service.md`): on each machine it starts the services' containers with fixed options, joins them to the console, and gives each container an endpoint to the host and a key of its own | the host's program, its relay, the signer it runs and its command line |
| `DbDataSandbox/` | the sandbox launcher (`dbdatakit-sandbox`, `docs/sandbox.md`): runs author code in a fresh container for each run, and is the only holder of the container platform's socket for those runs | the launcher's program and its command line |
| `DbDataOdbcProxy/` | the ODBC proxy (`dbdatakit-proxy-x64`, `dbdatakit-proxy-x32`, `docs/odbc-proxy.md`): a read-only Windows service that serves Windows-only and 32-bit ODBC drivers to the suite over Arrow Flight | the proxy's programs and their Scoop packages |
| `DbDataBuild/` | CLI that builds tables and views from DuckDB-dialect SQL models, and the runtime of a Build package on a Runner (no server since plan 33 SC23); authored as a Workspace build project | the model language, lowering, targets, plans |
| `dist/` | install scripts and Scoop generation for every product | packaging |
| `testenv/` | SQL Server and PostgreSQL containers shared by the suites | test engines |
| `scripts/` | repository-wide checks (Python, standard library only) | rules about the repository as a whole |
| `docs/` | cross-product documentation: `architecture.md` (the suite's shape and decisions), `releases.md`, `suite-*.md` | |
| `planning/` | the open work: `README.md` is the one index of subjects in priority order, `<SLUG>.md` is one subject (goal, tasks, needs, proposed decisions), `ROLES.md` is how the work is run | |

A product references a shared library as `<DbDataKitReference Include="Hosting.Cli" />` (its `Directory.Build.targets` turns it into a
project reference in this repository, a package reference otherwise). Do not copy shared code into a product.

**Reusable libraries live under `Shared/` (owner, 2026-11-16).** A library that more than one service, command line, engine or package composes, or
that is written to be composed (a feature such as quality, lineage, delivery, a task a package can declare), is a project `Shared/src/DbDataKit.<Name>`
with its tests in `Shared/tests/DbDataKit.<Name>.Tests`, never a project under a product's folder. A product's folder holds only what makes that
product: its host, its command line, its own engine and that engine's internals. When code in a product folder turns out to be needed by a second
product, it moves to `Shared/src/DbDataKit.*` first (an adapter in the product if that keeps the old tests passing), then the second product uses it.

## Build setup

- The root `Directory.Build.props` (target framework, language version, nullable), `Directory.Packages.props` (**every** NuGet version)
  and `global.json` (SDK) apply to everything; each product's props imports the root one and adds its own.
- Versions live only in the root `Directory.Packages.props`. A `PackageReference` has no `Version`; the one allowed `VersionOverride`
  is listed in `scripts/check_package_versions.py`.
- `global.json` is read from the nearest folder only. `Shared/`, `DbDataGateway/`, `DbDataHost/` and `DbDataSandbox/` have their own copy that adds the Microsoft Testing
  Platform runner (xunit v3); Sync and Build test on VSTest (xunit v2) and use the root one.
- `DbDataKit.slnx` lists every project (`scripts/check_solution.py` keeps it complete); `<Product>.slnf` is each product's filter of it.
- Warnings are errors in every product.

## Build and test

```
dotnet build DbDataKit.slnx                                   # everything
python3 -I scripts/checks.py --tests                         # every repository check and the script tests (--list shows them)
```

`scripts/checks.py` runs every `scripts/check_*.py`; a new check is a new file with that prefix. `--tests` adds the script tests, `--only <name>` runs one check.

Before a pull request into `dev` merges: `python3 -I scripts/checks.py --premerge` (it adds the `scripts/premerge_*.py` checks, such as
`premerge_no_wip.py`, which fails while any file exists under `planning/wip/`; CI runs them on pull requests into `dev`, on pushes to `dev`, and in
the full run on `test`).

Per product, from its folder: `dotnet build`, then the suites below. Run the suites a change can affect; CI runs the rest on the pull request.

- **Shared, DbDataGateway, DbDataHost, DbDataSandbox, DbDataKit, DbDataStore, DbDataRunner, DbDataWorkspace** (xunit v3, MTP): `dotnet test --project tests/<Name>`. If the test host cannot start (`Handshake failures`),
  run the built executable: `tests/<Name>/bin/Debug/net10.0/<Name>`; `-class` and `-method` select tests.
- **DbDataSync**: `dotnet test --filter "Category!=Integration"` (add `DbDataSync.slnf`); `Category=Integration` needs the engines.
- **DbDataBuild**: `../scripts/fetch-polyglot.sh` once, then `dotnet test tests/DbDataBuild.Tests.Unit`. The conformance suite needs engines.
- A full development instance in a Claude Code session (the application services built and run from the checkout, the console in the preview, MCP tools through .mcp.json): docs/cloud-dev.md; it keeps its state in PostgreSQL (`DBDATAKIT_TEST_POSTGRES`; docs/cloud-dev.md, "The state in PostgreSQL").

Docker in a cloud (Claude Code on the web) session: Docker is installed but its daemon is not running at start, so `docker info` says it cannot
connect. Start it yourself, as root: `(nohup dockerd > /tmp/dockerd.log 2>&1 &); sleep 8; docker info` (it listens on `/var/run/docker.sock`).
Do not conclude Docker is unavailable, and do not skip the SQL Server and PostgreSQL runs of a state or engine test for that reason: start the
daemon, then `testenv/testenv.sh up mssql postgres`. Two limits of that environment, found by running `testenv` there: Docker Hub answers anonymous pulls with `429 Too Many Requests` (pull through the
mirror and tag the result: `docker pull mirror.gcr.io/library/postgres:17 && docker tag mirror.gcr.io/library/postgres:17 postgres:17`, the same for
`mirror.gcr.io/pgvector/pgvector:pg17` (and `:pg16` for `postgres16`; SQL Server 2022 pulls from `mcr.microsoft.com` directly), then `DBDATAKIT_TEST_PULL=false testenv/testenv.sh up ...`), and downloads over https inside a `docker build` fail,
because the build's containers do not trust the session proxy's certificate (`apt-get` over http may work or be refused, depending on the
environment's network), so a testenv image must be pulled whole, never built with a package install, and the suite's images are built as
`docs/cloud-dev.md`, "The images under the host service", says.
Then `eval "$(testenv/testenv.sh env dbdatakit)"` sets `DBDATAKIT_TEST_SQLSERVER` and `DBDATAKIT_TEST_POSTGRES` for the state suites.

In a cloud session the session-start hook (`scripts/session-start.sh`) starts the machine's PostgreSQL 16 on localhost:5432, with pgvector from the
environment's setup script. It sets `DBDATAKIT_TEST_POSTGRES` and its parts for the session's commands, so the state suites' PostgreSQL runs and the
development instance need no testenv there. `eval "$(testenv/testenv.sh env ...)"` replaces those variables with testenv's (port 15432): start
testenv's `postgres` only for PostgreSQL 17.

Test engines (every variable of a test, harness or CI step is `DBDATAKIT_TEST_<NAME>`; `docs/testing-environment.md` has the old-to-new table):

- One environment for every suite, `testenv/docker-compose.yml`, one profile per engine: `testenv/testenv.sh up mssql postgres`, then
  `eval "$(testenv/testenv.sh env dbdatakit-gateway)"` (also `dbdatakit`, `dbdatabuild`, `dbdatasync`); `down` when finished. Profiles: `mssql`
  (14330, SQL Server Agent on), `mssql-target` (14331), `postgres` (15432), `postgres-logical` (15433), `mysql` (13306), `mariadb`
  (13307), `oracle` (15210). The previous release of each state engine (N-1, plan 29b U01) runs beside the current ones and is left out of a bare `up`:
  `mssql2022` (14333, SQL Server 2022) and `postgres16` (15434, `pgvector/pgvector:pg16`); `testenv/testenv.sh up mssql2022 postgres16`, then
  `eval "$(testenv/testenv.sh env dbdatakit-older)"` points `DBDATAKIT_TEST_SQLSERVER` / `DBDATAKIT_TEST_POSTGRES` (and the explicit `DBDATAKIT_TEST_SQLSERVER2022` /
  `DBDATAKIT_TEST_POSTGRES16`) at them, so the State suites (`DbDataKit.State.Tests`, `.State.Engines.Tests`, `.State.Cli.Tests`, `.Scheduling.Tests`) run on them; CI does this in the job `state-older-engines`. Sync: `testenv/testenv.sh up mssql mssql-target postgres-logical mysql mariadb oracle`, then
  `eval "$(testenv/testenv.sh env dbdatasync)"`. `postgres-logical` is the one second engine of a kind (wal_level=logical and wal2json,
  built from `testenv/postgres-logical` on a fresh `postgres:17`), kept apart so the plain `postgres` stays what the other suites test.
  Run one stack at a time on a machine: the ports are fixed.
- The test domain: the profile `samba-ad`, a Samba AD domain controller (realm `DBKIT.TEST`; Kerberos on 10088, LDAP on 10389), with
  `eval "$(testenv/testenv.sh env ...)"` giving its `DBDATAKIT_TEST_SAMBA_AD_*` variables (`docs/testing-environment.md`, "The test domain (Samba AD)").
- The DuckDB engine (`duckdb.pin`): `scripts/fetch-duckdb.sh` (or `.ps1`) downloads and hash-checks it. They read `DUCKDB_RELEASE_BASE` (a `file://` folder or an https address) before the pin's address and retry a failed download; CI fills a folder from the Actions cache with
  `.github/actions/duckdb-cache`, so a GitHub release outage does not fail runs (`scripts/check_duckdb_cache.py` makes a new job use it; `docs/ci-lessons.md`).
- The polyglot-sql library (`polyglot.pin`, the polyglot-sql FFI release that `DbDataKit.Sql.Polyglot` loads for Build, the Runner and the Workspace): `scripts/fetch-polyglot.sh` downloads it into `.polyglot/<rid>/` and checks the archive against the hash in the repository. It reads `POLYGLOT_RELEASE_BASE` (a `file://` folder or an https address) before upstream's address and retries; CI fills the folder `.native-archives/` with `.github/actions/native-cache`, and `scripts/check_native_cache.py` makes every job or Dockerfile that fetches the library use it.
- Tests with ODBC data sources (the Gateway's SQL Server tests, the tests of the shared ODBC libraries `DbDataKit.Connections.Odbc` and `DbDataKit.Odbc.Metadata`) need unixODBC and Microsoft's "ODBC Driver 18 for SQL
  Server" installed on the machine. In a cloud session run `scripts/install-odbc.sh` (Debian/Ubuntu; it is the CI install, safe to repeat).

## Making changes

How the work is run is [planning/ROLES.md](planning/ROLES.md): the owner, the sessions the owner talks with, the workers they start
(`.claude/agents/worker.md`), who merge their own tasks, and the reviewer that combines several (`.claude/agents/reviewer.md`), and the `plan-reviewer` that checks applied planning and docs
(`.claude/agents/plan-reviewer.md`). In short:

- **A session does no product code work.** A conversation with the owner talks, designs, writes and changes planning (subject files, proposed decisions,
  open designs) and starts workers, reviewers and the `plan-reviewer`; it writes no product code, fixes no tests and resolves no merge conflicts. That work is a worker's
  (code, tests) or the reviewer's (mechanical conflicts while combining). The same holds for everything around the code: scripts, hooks,
  `.claude/` settings, `.mcp.json`, the cloud environment's settings and setup script, and services started to try something. A session reads
  (code, docs, planning) and may build or run something only to answer a question, saying so; it changes nothing outside `planning/` until the owner has
  agreed the plan.
- **Talk with the owner in short messages, one question at a time** ([planning/ROLES.md](planning/ROLES.md), "Talking with the owner"): the answer or
  question first, each question complete on its own; proposed text for docs and planning shown in small batches and applied only after approval.
- **Some files change only with the owner's approval** ([planning/ROLES.md](planning/ROLES.md), "Files only the owner changes"): `CLAUDE.md`,
  `planning/ROLES.md`, `docs/architecture.md`, the `writing` skill and the protection's own settings and hook. Claude Code asks before writing them.
- **A new request starts in `planning/`, not in the code** ([planning/ROLES.md](planning/ROLES.md), "A new request"): find the subjects that cover it in
  `planning/README.md` and read them, check the product docs they name, say what exists, what overlaps and what contradicts, and work the plan out
  with the owner before any change. Ask what the owner means when the request could mean more than one thing; do not offer to build first.
- **Look for overlaps first:** Before designing a format, a library or a screen, look for what already does part of it: `docs/formats.json`, `Shared/src`, `Shared/web` and the subjects in `planning/`. The subject names each overlap it found and says whether it reuses it, extends it or differs on purpose, and why.
- **Define each fact once** (`docs/code-standards.md`): a name, a list of known values, a default or a limit is defined once, in the shared library every part that uses it can reach, and everything else, tests included, uses that definition.
- **Sandboxing principles for new code** (`planning/SANDBOX.md`): new code that runs author code gives it no secrets, no network and no files beyond what the feature needs, and names what it needs. Until the sandbox library exists, such code runs the way similar code runs today, with no isolation built for that one feature, and the subject names the SANDBOX step that will contain it. New code that reaches an outside system for author code opens the connection in our own code, never handing the author's code an address and a login. A new connection kind comes with a fake or a recording, so its tests run with no live system. Existing code is not changed for this; it moves at its SANDBOX step.
- **Follow the planned architecture** (`docs/architecture.md`, "Planned architecture changes"): code those changes replace is not the pattern for
  new work. A new call between DbDataKit services uses the suite's certificates and a rule in the signed trust policy, never a pairing, code, shared
  key or trust list of its own. A new secret is a `vault:` reference read by the service that uses it, never a value in a service's store, group
  state, configuration or the console. A database connection goes through the shared connection code and a Runner's channel binding. Build, Sync
  and the Store run as libraries in the Workspace and in Runner tasks; their command lines are being removed and are not a target for new work.
  Windows work runs in the keeper's VM; only the host service and the ODBC proxy run on Windows itself. A feature that needs anything else proposes
  it as a decision first.
- Open work is a **subject** in `planning/` (`planning/README.md` is the only index; the owner sets its order, status and assignment). A worker builds one
  subject's tasks on `backup/<slug>-<n>` (`backup/installer-3`), edits only its subject file and the code and docs its tasks need, starts each commit
  message with the task id (`INSTALLER-3: ...`), merges `dev` into its branch before its pull request merges, builds what it recommends for choices its task leaves open, and reports significant choices and questions (`.claude/agents/worker.md`).
  A worker merges its own ready task into `dev` by its own pull request once its local tiers pass (`docs/agent-workflow.md`: the repository checks, the build and the suites its change affects) and `python3 -I scripts/checks.py --premerge` passes after its last merge of `dev`. If nothing else waits on it, it lets the pull request's CI finish and fixes what it finds; otherwise it merges and cancels the run. `dev`'s own run and the promotion to `test` check the combined work, and a failure there is tracked and fixed forward (`docs/ci-failures.md`). Several pull requests may be open at once. The reviewer is used only when two or more ready branches go in together or conflict: it combines them into one batch branch `work/batch-<n>` and merges its pull request (title listing the slugs) into `dev`. A drafting worker (`.claude/agents/drafter.md`) is started only when the owner asks for one.
  A session commits planning and docs straight to `dev`; a change to a file only the owner changes is shown to the owner first and then committed to `dev`.
- **Nothing stays only on one machine:** every commit is pushed to its branch as soon as it is made; a report names the branch and commit where the work is pushed. A harness that starts on another branch name switches to the standard one before
  its first push.
- **Work in progress lives in `planning/wip/<SLUG>/<SLUG>-<n>.md`** on the task's branch, never in the subject file or a product doc: what is built so far,
  open questions, choices made (each with an example). A task branch is ready when it has none: finished work leaves the subject file, an answered
  question becomes design in the product doc, an unanswered question or a significant choice becomes a proposed decision `<SLUG>-P<n>` (a concrete scenario with
  options and a recommendation), every other choice is written into the product doc, a need goes under "Needs from other subjects". A pull request into `dev` cannot merge while any file exists under
  `planning/wip/` (`scripts/premerge_no_wip.py`, run by CI on pull requests into `dev`, on pushes to `dev`, and in the full run on `test`).
- **Follow-up work is done, not queued** (`planning/ROLES.md`, "Follow-up work"): what is found while working is fixed in that task; a new task row
  needs the owner's request or a "Why not now:" reason, and `scripts/check_plans.py` refuses one without either.
- **Product docs describe how the product is**: what it does, why and an example, never as a list of decisions. Write and check them, and every other text in the repository, with the
  `writing` skill (`.claude/skills/writing/SKILL.md`): plain sentences a reader can act on, no slogans, no decisions, owners or dates in product docs. A doc's one date is its review date
  (`<!-- reviewed: YYYY-MM-DD -->` under the title, set when the owner approves a full review of the file; the skill and [planning/ROLES.md](planning/ROLES.md), "Review dates"). When the owner answers a proposed
  decision (in any session; the answer is recorded under the proposal), the proposal leaves the subject file and its outcome is written into the doc that
  describes that part, in a commit whose message names the proposal id and says `answered by the owner: <the answer>`. Nothing is dropped from planning
  without the owner's word, and a commit that removes design text says where it went.
- **`docs/architecture.md` shows where the suite is going**: a subject that changes the architecture keeps its direction in the section "Planned
  architecture changes", marked Planned or In progress, and each landed task moves its part into the description of what is built
  ([planning/ROLES.md](planning/ROLES.md), "Architecture directions").
- **A finished subject becomes product documentation**: the pull request that lands its last task writes what is still useful into the docs beside the code
  and deletes the subject file. `scripts/check_plans.py` keeps `planning/` consistent (the index, slugs, task and proposal ids, references between
  subjects) and refuses any document that links to the old plans folder or to a subject that is gone.
- **Code comments describe the code** (what it does and why), never a plan, task id, proposal or subject; a comment may point at a finished doc as
  `Design: docs/<path>.md#<anchor>` ([docs/code-comments.md](docs/code-comments.md)).
- **Never lose an exception's details** ([docs/error-handling.md](docs/error-handling.md)): code that throws its own error in place of one it caught
  passes the original as the inner exception, logs it, or both; a `Dispose`, `finally` or cleanup step never replaces the error already on its way
  out. This holds in product code, tests and scripts.
- Before anything is pushed, read `docs/ci-lessons.md` and run its "before you push" list. A new CI problem and its fix are added to that file in the same
  commit that fixes it.
- Shared files (`docs/ci-lessons.md`, `docs/formats.json`, `docs/ui-editors.md`, `Directory.Packages.props`, `DbDataKit.slnx`, the check baselines) are
  edited by adding entries, never by rewriting others' entries; release notes are never cut.
- A task that deletes code lists the tasks and documents it voids and updates them in the same pull request.
- Machine resources, build slots and backups for a session with several workers: `docs/agent-workflow.md` (and the skill `agent-batches`).
- **Done means its test passes:** a task's "Done when" is a test run in CI, or it says what is checked by hand and why.
- **Adapter first, delete second:** a task that replaces code keeps the old tests passing unchanged, then deletes the old code as its last step once the new code passes them. Only when the old code cannot go in the same task does a removal task exist: it is written into the same subject at the same time with its `Why not now:`, the adding task names it, and `scripts/check_plans.py` fails when an adapter task names no removal task that exists or is merged.
- A clean break is allowed, but never a silent one: a changed file format fails with a message naming the file, and a test says so.
- **The suite is in heavy development, before its first stable release.** Breaking changes are expected across the repository. While building, a task does not keep old file formats, command names, APIs or stored data working: it changes them and says so in the release notes, and a format marked open in `docs/formats.json` may change in place. Compatibility is still part of every design: a subject that introduces a format, API or command says how it will be versioned and what stays stable, and when the owner decides one is stable, it is marked frozen and every rule about versions and compatibility applies to it from then on.
- **Formats are listed and frozen** (plan 24a UC02): `docs/formats.json` has each definition and file format with its current and previous version and whether it is open or frozen.
  `scripts/check_formats.py` fails when the code declares another version than the file says (a bump needs its entry) and when a file of a frozen format changed (its sha256 is recorded).
  A frozen format is never edited: the change is the next number, with a new entry and new hashes (`python3 -I scripts/check_formats.py --hash <file>`).
- **Everything built and published has an editor screen** (owner, 2026-11-08): a stored format, or a thing a person authors or publishes by file or command, is not finished until a screen in the console, the Workspace (its build, sync and store projects), the Runner or the Gateway edits it, or `docs/ui-editors.md` says `none (reason)`; a screen that cannot be built in the same task is a task of the subject that owns the screen, with its `Why not now:`, and the row names it; adding a row is described in that page, and `scripts/check_ui_editors.py` keeps it complete.
  `scripts/check_ui_editors.py` fails, naming the format, when one registered in `docs/formats.json` has no row there; a task that adds or widens an editor changes its row in the same commit.
- Branches: pushing a work-in-progress branch is fine; leaving it behind is not. The workflow `delete-merged-branch.yml` deletes a pull request's branch
  when it merges; a branch that was pushed and then abandoned, or whose work moved into another branch, is deleted by whoever abandoned it, in the same
  session. Sessions cannot delete remote branches themselves: the list `scripts/branches-to-delete.txt` and the workflow `delete-listed-branches.yml`
  (see `docs/branch-cleanup.md`) do it. Bring a branch up to date by merging `dev` into it rather than copying it to a new name. `backup/*` branches (`scripts/backup_branches.py`, `docs/agent-workflow.md`) are the exception: pending work is pushed there as a backup and they are deleted automatically as soon as `main` contains them, or when the batch pull request that names their task merges. A `pins/` branch whose pull request was closed without a fix is kept on purpose, so
  Pin updates does not offer that release again; it is deleted (`scripts/branches-to-delete.txt`) when its fix merges.

**Branches.** Every agent and session uses these names and nothing else:

| Branch | Purpose | Who writes it |
| --- | --- | --- |
| `dev` | The one working branch and the default: every task's code (by its pull request), and all planning, docs and owner answers. A task is done when its pull request into `dev` is green and merged | sessions, straight away for planning and docs; code only by a merged pull request |
| `test` | The commit of `dev` under the full run: promotion moves it to `dev`'s newest commit whose CI is green | CI only (the promotion run) |
| `main` | The stable branch: the last commit of `test` that passed the full run. A failure in the full run is fixed by a pull request into `dev`, and `main` waits for the next green run | CI only (the promotion run) |
| `work/batch-<n>` | Two or more ready task branches combined for one pull request into `dev` (a single ready branch goes in by its worker's own pull request) | the reviewer |
| `backup/<slug>-<n>` | One task's work in progress, including its `planning/wip/` file, which never leaves this branch | its worker |
| `backup/draft-<area>` | A drafting worker's batch of tasks, finished on the same branch | its drafting worker, then the worker that finishes it |
| `status` | The status page | CI only |
| `pins/<name>-<release>` | One pinned download moved to a newer release, for one pull request into `dev` | the workflow Pin updates only |
| `dependabot/…` | One Dependabot update, for one pull request into `dev` | Dependabot only |
