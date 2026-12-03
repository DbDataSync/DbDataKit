# SEEDS-2: a Build project's seeds published and loaded on a Runner (draft)

Drafted on `backup/draft-seeds`; compiled, a few unit tests run (below). Not ready.

## Built

- `Shared/src/DbDataKit.SampleData/Seeds.cs`: `SeedData.Only(keep)`, a view of the run seeds with some tables, so a project whose seed tables
  are on several connections loads only one connection's tables (the seeds still run and are checked together, so one seed may read another).
- `DbDataBuild/src/DbDataBuild.Execution/MutationGate.cs`: `MutationGate.OpenSharedAsync`, the write login as a shared `WriteGate` on the shared
  `AdoWriteExecutor` (Build's own executor runs only Build's `GateStatement`s and refuses transactions and scalars, which `SeedTarget` needs).
  Same options as Build's gate (full-value log, permitted kinds).
- `DbDataBuild/src/DbDataBuild.Cli/DeploySeedsCommand.cs`: `dbdatabuild connection deploy <connection> --seeds [--dry-run]`.
  - Runs `Seeds.Load` + a Build-worded refusal of a seed for a table that is no mapped model + `Seeds.Run` against the mapped models
    (`SampleShapes.Of`: declared columns, grain as key), then keeps the tables whose mapped model is on the connection (`connections`, else the
    project's default connections).
  - Creates a seed table the connection lacks from its mapped model (`ddl.CreateSchema`, `ddl.CreateTable`, as `connection sample-data` does),
    then `SeedTarget.ApplyAsync`. Dry run: `SeedTarget.PlanAsync` on the tables that exist (a table it would create counts every row as an
    insert); without the write login a dry run lists the seeds and their rows only.
  - JSON output: `seeds` (table, file, rows, inserted, updated, deleted, created); a branch added to `data_connection_deploy` in
    `DbDataBuild/schemas/output.schema.json`.
- `DbDataBuild/src/DbDataBuild.Cli/CliApp.cs`, `DeployCommand.cs`: the `--seeds` option of `connection deploy` (refused with `--write-plan`,
  `--apply-plan`, `--ack`).
- Build's operations package (`DbDataBuild/src/DbDataBuild.Cli/Runner/OperationsPackage.cs`, `OperationJobs.cs`, `RunnerHost.cs`): `seeds/` is one
  of the package's source folders (so publishing a version with `project publish --to runner --operations` carries it), and a fourth manual task
  `seeds` (input `connection`, dry-run capable) runs `connection deploy <connection> --seeds` (`SeedsJob`). These are Build's files, not the
  Runner product's; no file under `DbDataRunner/` or `Shared/src/DbDataKit.Runner*` was touched.
- Tests: `DbDataBuild/tests/DbDataBuild.Tests.Unit/DeploySeedsTests.cs` (new, offline: picking by connection, the refusal of a seed of an
  unknown table, a dry run with no login, a seed that reads `scale` refused before connecting); `BuildOperationsTests` updated for the fourth task
  and the `seeds` arguments.

## Left

- **The "Done when" test**: a conformance test (engines; `DbDataBuild/tests/DbDataBuild.Tests.Conformance`, beside
  `BuildOperationsOnRunnerTests`) that publishes the operations package of a project with seeds, runs `seeds` on a Runner, then publishes a second
  version with a row added, one changed and one removed, runs it again and compares the target each time, on SQL Server and PostgreSQL. Not
  written, not run.
- The generated command reference (`CommandReferenceTests`, `UPDATE_GOLDEN=1`) and any golden of `connection deploy`'s options: the new `--seeds`
  option changes them. Not regenerated. Also the agent kit (`DbDataBuild/src/DbDataBuild.Cli/AgentKit/SKILL.md`, the list of commands that change
  a database) and the MCP server's offered commands (`--seeds` writes, like `--apply-plan`) need the option; not done.
- Who starts `seeds` when a version is deployed: nothing in the Workspace or the console deploys a Build version on a Runner by running
  `apply_plan` today (the Workspace publishes only the refresh package, `BuildProjectKind`). The deploy flow that runs `apply_plan` and then
  `seeds` belongs to whatever builds that flow (PUBLISHING / RUNNER); see the defaults below.
- Product docs: `DbDataBuild/DESIGN.md` 15.6 (a "Seeds" paragraph after the sample queries) and `docs/` for the command are not written, because
  the command's shape is a default (below). `Shared/src/DbDataKit.SampleData/README.md` describes `SeedData.Only` (added).
- A tracking record of a seed load (the event in the tracking tables, as an apply records one): none is written.

## Defaults taken (each awaiting the owner)

1. **Seeds load as their own step, not inside the apply of a plan.** `connection deploy sqlserver --seeds` (and the Runner task `seeds`) loads
   them; `connection deploy --apply-plan` does not. Why: a version whose only change is a seed row plans nothing ("Nothing to do"), so no plan is
   applied and an apply-bound load would never run. Example: version 12 adds `MX` to `seeds/ref/country.yaml`; the deployer runs `apply_plan`
   (nothing to do) and then `seeds`, which inserts `MX`. Other option: the apply and the full `connection deploy` flow also load the seeds after
   a successful apply (and the full flow when nothing is planned).
2. **A seed table the connection lacks is created by the seed load**, from its mapped model, not by the plan. Build's deploy does not create
   mapped models (they are tables that exist), but the subject says the table "is created by the same deploy that creates the project's other
   tables". Example: `ref.country` is a mapped model with a seed and no table yet; `--seeds` runs `CREATE SCHEMA ref` and `CREATE TABLE
   ref.country (...)`, then inserts 250 rows. An existing table is not altered: a column the model added is a failed insert naming the seed.
   Other option: the planner plans a mapped model that has a seed like a built table (create, expand), and the seed load only loads rows.
3. **A seed belongs to the connections its mapped model is on** (`connections:` of the mapped model, else the project's default connections),
   and every seed runs and is checked on every load, whichever connection. Example: `ref.country` on `[sqlserver]` only; `--seeds postgres`
   loads nothing and says "No seed fills a table on `postgres`".
4. **A failed seed load leaves the structure as the apply left it** (they are separate steps); the load itself is one transaction.
5. **Dry run** counts with the write login (staged in a transaction that is rolled back) and, without it, only lists the seeds and their rows.
