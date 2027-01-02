# DbDataKit.DataModel.Runner

A Store model's tables deployed as a manual Runner task (plan 33 SC24, the Store without its server).

- `ModelDeployPackage.Build(modelText, problems)` makes a model's definition package: `package.yaml` with one manual-only task,
  `deploy`, run by the runtime `dbdatastore-runtime` (`DbDataStore/scripts/runtime-manifest.sh`), with one connection slot,
  `storage`, and the model as `files/model/model.yaml`. `Write` puts it in a folder that `dbdatakit-runner package install` or a
  publish takes. The package carries the model's design lineage in `files/lineage/design.json`: the entity tables and their columns on the slot
  `storage`, and the model as a node (`docs/lineage.md`, "The node description"), so the Runner's lineage shows them once the channel binds the slot.
- `ModelDeployJob` is the task. Its inputs are `dry_run` (default `true`: report, change nothing), `schema` (default the
  model's name) and `model_file`. It opens the `storage` slot with the login the channel binds and creates the model's
  storage when the schema has nothing of it, adds the tables and columns that are missing when it has some (an expand,
  nullable columns), or does nothing. A change that would remove or retype (a contract step) is reported as blocked and
  fails the run without writing. Everything runs in one transaction (`ModelStorage`). The report is the step
  `deploy-report` of the run (`ModelDeployReport`: action `create`, `expand` or `none`, the statements, blocked, notes).
- `StorageGrant` is the slot `storage` as a task gets it: the grant, the definition it stands for and an opener. The opener is the
  runtime's (`dbdatastore-runtime` sets `RemoteRunOptions.SlotFactory` to `StoreGrantConnections.SlotFactory`, with the SQL Server and
  PostgreSQL providers), so this library references no database driver and the Workspace, which builds the packages, reaches no data source.

- A model's package also carries the model's seeds, `seeds/<model>/` of the project with `seeds/macros.sql` and `seeds/files/`, under
  `files/seeds/` (`ModelSeeds.FilesOf`). When it does, `deploy` loads them after it creates or expands the tables, through the loader the
  runtime sets (`ModelSeeds.Loader`), and the report's `seeds` says what each seed inserted, updated and deleted (or would, on a dry run).
  This library runs no seed query: `dbdatastore-runtime` sets the loader, which runs them in DuckDB with `DbDataKit.SampleData`.
  A seed is `seeds/<model>/<entity>.yaml` or `.sql`: the folder is the model's name, which does not change with where the model is deployed, so a
  deploy to another schema loads the same seeds there (a seed query that reads another seed's table as `ref.<entity>` then reads the model's
  name, not the schema's). The seeds load in their own transaction after the tables are created or expanded: a seed row that breaks a
  constraint fails the run and leaves the tables as the deploy made them, and a deploy that is blocked loads no seed. The rows go in by key as
  the project has them, with no `_audit` row and none of the write path's checks (ranges, patterns, approval); the project's history is the
  record of a seed's change. The version column is kept: an inserted row gets `_version = 1`, an updated row its version plus one, and an
  unchanged row keeps its version. Seeds of an effective-dated entity (a key with several rows) and of a model whose instances share tables
  (`instances: column`) are refused, naming the file.

`dbdatastore-runtime` is the runtime's program: it runs the job class that declares the task the runner names (`DBDATAKIT_TASK_NAME`), through
`DbDataKit.Runner.EngineHost`.

The Workspace makes these packages from a `store` project's build (`runner/<model>/` of the artifact) and stages one on a Runner from the
**Deploy** tab of a draft of a store project; that tab runs `deploy` dry first and reads `deploy-report` back (plan 33 SC24).

- `ModelContractJob` is the task `contract` (the contract step of expand-then-contract): without `approve` it records the plan as the step
  `contract-report` (`ModelContractReport`: the hash, the steps, blocked, notes, and the columns it drops as lineage names); with
  `approve=<hash>` it runs exactly that plan in one transaction, or fails and changes nothing. It does not ask who reads a column: the
  console's contract route asks the compatibility check (`CompatibilityCheck`, `docs/lineage.md`) with the nodes of the Runner's group and
  the Gateways the console manages before it passes the hash, and holds the step with a warning until each reader is confirmed.
