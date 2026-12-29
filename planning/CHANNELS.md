# CHANNELS: channels, previews and test targets

## Goal

A test channel is usable end to end: Build writes into a test target created by a Runner task and bound to the test channel's write slot by the console, a Sync trial run copies a
limited number of rows into an overridden target, both as Runner tasks started from the Workspace; a preview is removed when its branch is merged or
abandoned. How channels work is `docs/publishing.md` and `docs/channel-bindings.md`.

## What exists today

- Channels in every published version's key; promotion with dependency and slot checks; bindings per channel; releases with one approval (the console's
  Releases screen and its browser story, `releases.spec.ts`); read slots resolve, when a version is published or moved and when a run starts (read login only), to the binding of the production channel the channel reads from; write slots never inherit.
- The Store's draft layer; idle previews expire with a notice; when the console relays a draft's merge or abandon, it retires the draft's previews and their draft layers as the person (`ConsolePreviewRetirement`; `docs/publishing.md`, "Channels").
- Production is a setting of the install's channels list (`channels.yaml`, `channels/1`; `ReleaseChannelList`), edited on the console's Channels page and copied to every Gateway and Runner; `scripts/check_production_channel.py` keeps code from deciding production by a channel's name (`docs/publishing.md`, "The channels list").
- The Channels page's list of what is left under a channel off the list, where an administrator moves or removes each item (`ConsoleChannelOrphans`; `docs/publishing.md`, "What is left under a channel off the list").
- The contract guard over the lineage graph and its callers.
- The Runner's connection copies and the console's Bindings page; a back end cannot put a connection on a Runner by itself (the console only). The
  console puts a login, a copy and a channel's bind of a package's slot on a Runner as the signed-in person (`RunnerChannelConnections`,
  `ConsoleChannelConnections`; `docs/channel-bindings.md`, "Putting a connection on a Runner for a channel from code").
- A replication set's task `trial`: one row-limited run of a replication into the connections the run's channel binds, keeping no position, started with **Try** on the Runs tab (`DbDataRunner/README.md`, "A Sync trial run").
- No Build test-target task.
- Lineage does not show a dataset reached through a channel override as its own node; the override's table is not a node of its own.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CHANNELS-4 | The table of a channel override as a lineage node of its own, marked with the channel Waits for the open design "How a test refresh reads the models it does not build". | none | S | a `DbDataKit.Lineage` test records `dw_test.orders` with `channel: test` beside `dw.orders`, and a vitest of the lineage page shows the channel |

## Needs from other subjects

## Proposed decisions

None.

## Open designs

### How a test refresh reads the models it does not build, and where Build's test target is

The owner's direction (2026-12-28):
- On SQL Server, a view in the test database replacing the three-part name (`dw_test.sales.customers` as a view over `dw.sales.customers`) lets
  a test refresh read production's unchanged models where they are.
- Copying production's tables into the test target is allowed, but never automatic and not always in full: a person chooses which tables are
  copied and how much (for example a filter or a sample).
- The rest is open: PostgreSQL's way (`postgres_fdw`, with Kerberos delegation so no password is stored in the database; schemas beside
  production's; or copies), who makes the views, and how a test refresh knows which tables are views and which are copies.

**The original intent** (plan 21, "Channels, previews and sandboxed writes", decision 2, 2026-10-27): a change to a warehouse is tested end to end
with what uses it (a semantic package, a Store entity, an app) without rebuilding the warehouse. For a new model `fact_returns` in `dw`, the test
refresh builds `fact_returns` and its dependents into the test target and reads the unchanged `dim_customer` and `dim_date` from `dw`, as dbt's
`--defer` does; a sample build is a per-run option for fast iteration. Plan 21's test target was a schema beside production's (`<schema>_<channel>`),
with a separate file on DuckDB and a schema made by hand on Oracle. Fully virtual environments (SQLMesh's views over tables named by a hash of their
definition) are not adopted: a DBA could not tell from a table's name which environments it serves.

**How the target became a separate database.** The CHANNELS review of 2026-12-26 made the target a Runner task whose statements a person
approves, and gave the test channel's write slot a connection of its own (a copy the console puts on the Runner). A Build connection points at a
database, and the models name their own schemas (`sales.customers`), so a second connection keeps a test refresh's writes out of production only when
it points at another database. The analysis below took that as a separate database made with `CREATE DATABASE`, which is where the problem of reading
production's tables on PostgreSQL comes from. Nobody chose a database over plan 21's schemas; plan 21's design is option 5 below, whose open risk is
that the engine's own SQL of a native model cannot be renamed automatically.

**Starting points** (the former task on Build's channel targets, folded in here by the owner on 2026-12-28; the tasks are written once the design is settled):
- Build's channel targets: a Runner task makes the target (`dw_test`); it declares `ddl` and starts only after the one approval of its exact statements on `task run` (`docs/publishing.md`, "Runs of a deployed build"). The console puts a copy of the target's connection on the Runner, its login a `vault:` reference (`RunnerChannelConnections.PutCopyAsync`), and binds the write slot in `test` to it (`BindAsync`); no login value is sent (`SendLoginAsync` is not used); the task opens the connection the channel's binding gives. A test-channel version then runs with that binding, and only the changed models and their dependents are built (the rest are read from production's target)..
- Done when, under every design: Build conformance on SQL Server and PostgreSQL shows a test-channel refresh writes nothing into production's
  tables.

**The analysis so far** (the options as they stood when this was a proposal):

**In short.** A test refresh builds only the models that changed, so it needs production's tables for the rest. A Build refresh runs each query on
one connection, and PostgreSQL cannot read another database's tables in one query. So the test refresh copies those tables into a test database
(options 1 and 6), keeps its tables beside production's in production's database (option 5, and option 2 on PostgreSQL), works in a full copy of
production (option 7), builds everything (option 3), or reads production through a PostgreSQL extension (option 4, against the architecture).

Terms used below: a *mapped model* is a table Build reads and does not build; a *native model* is one written in the engine's own SQL, which Build
runs as written; Build *lowers* every other model, turning it into the engine's SQL; Build's *tracking tables* record what each refresh built; a
*three-part name* (`dw.sales.customers`) lets a SQL Server query read another database on the same server; `CREATEDB` and `CREATE ANY DATABASE` are
the server-level rights to make a database.

| Option | Recommended | New work | A test refresh reads | A test refresh writes | Same on both engines | What can go wrong |
| --- | --- | --- | --- | --- | --- | --- |
| 1. Copy in | yes | read slot, generated copies, the task that makes `dw_test` | production, with the read login | `dw_test` | yes | each refresh copies the unchanged tables in full |
| 2. Schemas (PostgreSQL), database (SQL Server) | | schema rename, three-part names, on SQL Server the task that makes `dw_test` | production in place | schemas in `dw` / `dw_test` | no | two behaviours to keep correct; option 5's risks on PostgreSQL |
| 3. Build all | | the task that makes `dw_test`, a copy of mapped models | production's sources in full | `dw_test` | yes | as long as production's refresh |
| 4. `postgres_fdw` | | against the architecture | production through the extension | `dw_test` | no | a password outside the vault |
| 5. Schemas beside production | | schema rename, schema-making task | production in place | schemas in `dw` | yes | native models and tracking tables are not renamed |
| 6. Sync keeps a copy | | a replication set `dw` → `dw_test`, its tables listed by hand, the task that makes `dw_test` | `dw_test` | `dw_test` | yes | a second project; copying only changed rows needs change tracking on `dw` |
| 7. Restored copy | | a restore by an administrator, outside the suite | `dw_test` | `dw_test` | yes | as old as its last restore; holds all of production's data |

**The scenario.** Ana changes the model `orders` of the project `shop`, whose target is the connection `warehouse` (database `dw`). `orders` reads the
unchanged model `customers` and the mapped model `products` (a table in `dw` that Build reads and does not build); `order_totals` reads `orders`.
She deploys the draft to the channel `test`. The starting points above say the test refresh builds `orders` and `order_totals` in the test target and reads
`customers` and `products` from production's target.

**What stops it.** A Build refresh writes and reads through one connection, the slot `warehouse` with its read and write logins
(`DBDATAKIT_BUILD_WAREHOUSE_READ` and `_WRITE`, each a whole connection string the Runner resolves from the binding); a copy also reads its origins'
slots. Every slot a Build package declares is a write slot (`Shared/src/DbDataKit.Build.Commands/Runner/ProjectPublish.cs:146`; a slot that says no `access` is a write slot,
`PackageManifest.cs`), so `test` must bind each one itself and none inherits production's binding. Binding `warehouse` in `test` to a copy whose
database is `dw_test` moves the reads there too. A query runs on one connection and Build never joins across two (`DbDataBuild/docs/models.md`,
`copy`). On SQL Server, `orders` in `dw_test` could read `dw.sales.customers` with a three-part name, which Build does not write today. On
PostgreSQL a query cannot read another database without an extension (`postgres_fdw` or `dblink`). So "read from production's target" does not
work on PostgreSQL when the test target is another database, and the task's Done when asks for PostgreSQL.

**Making the database `dw_test`** (options 1, 3 and 6, and option 2 on SQL Server) is a Runner task with a `ddl` step. `CREATE DATABASE` needs a server-level right (`CREATE ANY
DATABASE` on SQL Server, `CREATEDB` on PostgreSQL) that the write login of `warehouse` does not have. The task connects before `dw_test` exists, so it
cannot open the slot `warehouse` that `test` binds to `dw_test`. It declares a slot of its own, `warehouse_server`, which `test` binds to a console
connection `warehouse-server` on the same server (database `master` on SQL Server, `postgres` on PostgreSQL) whose login is
`vault:warehouse-server-admin`, an account with that right. On PostgreSQL `CREATE DATABASE` cannot run inside a transaction, so the task runs it
alone, outside the transaction its other statements run in; when a later statement fails, the database is left and the task's next run finds it
there. The person approves the exact statements, as for every `ddl` task. Instead of the task, an administrator of the server can make `dw_test` by
hand; the task then makes only its schemas, with the write login.

**Options.**

1. **The test target is another database, and the models a test refresh does not build are copied in from production.** The refresh copies
   `customers` and `products` from `dw` into `dw_test`, then builds `orders` and `order_totals`. It works the same on SQL Server and PostgreSQL and
   keeps test tables out of production's database. It is new work in Build:
   - a second slot for production's target, declared `access: read` (Build declares no read slot today). `test` leaves it unbound, so it uses
     production's binding with the read login only, and the run shows the warning that it reads production's data. The read slot and the copy
     step open their connections through the Runner's shared call `ResolveConnection`
     (`Shared/src/DbDataKit.Runner.Protocol/Protos/runner_v1.proto`), not through Build's `build-login` environment variables. A task that runs
     on hosted connections cannot call it (`docs/architecture.md`, "Planned architecture changes"), so this step moves with Build's runs at the
     SANDBOX step for hosted connections;
   - a copy step the refresh generates for each unchanged model and each mapped model a changed model reads, with that read slot as its origin
     (a copy on the slot `warehouse` would read `dw_test`, because `test` binds that slot to `dw_test`);
   - the task that makes `dw_test`, above.

   Each test refresh copies those tables in full. For the login itself to stay out of `dw`, `dw_test` needs an account of its own (a new `vault:`
   reference) that has no rights in `dw`; with production's account, only the SQL Build writes keeps it out.
2. **On PostgreSQL the test target is a set of schemas in production's database** (`sales__test` beside `sales`), and on SQL Server it is the
   database `dw_test`, read across with three-part names. Nothing is copied. Each reference in the lowered SQL is renamed per channel: a changed
   model's to `sales__test`, an unchanged one's left at `sales`. The two engines behave differently, and the costs of option 5 apply on PostgreSQL.
3. **The test target is another database and a test refresh builds every model.** No built model is copied. A mapped model is not in `dw_test`,
   so `products` is still read from production: a copy step as in option 1, or production's table rebuilt in `dw_test` by hand. A test refresh
   takes as long as production's, reads production's sources in full (each source slot bound in `test` to production's connection, with the
   confirmation), and needs the task that makes `dw_test`.
4. **PostgreSQL reads production through `postgres_fdw`.** `dw_test` gets the extension, a foreign server for `dw` and a user mapping. The user
   mapping keeps production's password in `dw_test`'s catalog, where the vault does not hold it, and the reads go to production outside the shared
   connection code and the channel's binding. That is against the rules for secrets (a secret is a `vault:` reference read by the service that uses
   it) and for connections (`docs/architecture.md`, "Planned architecture changes"), so it needs a decision against the architecture first, and an
   administrator of each database sets it up.
5. **The test target is a set of schemas beside production's, on both engines** (`sales__test` beside `sales` in `dw`). A test refresh reads the
   unchanged and the mapped models where they are, in `sales`, and copies nothing. It needs no new database and no server-level right. Each
   reference in the lowered SQL is renamed per channel: a changed model's to `sales__test`, an unchanged one's left at `sales`. It writes into `dw`
   with production's write login, after an administrator confirms the binding once; the run warns. Its costs:
   - a native model is never lowered (`DbDataBuild/docs/models.md`), so the rename cannot reach it, and it writes where its SQL says;
   - Build's tracking tables are shared with production unless they are renamed too;
   - the write login needs the right to create schemas, and a `ddl` task, approved like any other, creates them;
   - on PostgreSQL a name is at most 63 characters, so the `__test` suffix can make a name too long;
   - its tables take production's backups and space.
6. **A Sync replication set keeps `customers` and `products` current in `dw_test`.** The set replicates from `dw` into `dw_test` incrementally, and
   the test refresh builds only the changed models, reading the rest in `dw_test`. Nothing new in Build beyond the task that makes `dw_test`; Sync
   already reads production with a read login and writes a target. It is a second project, and its tables must be listed in the set by hand (or
   generated from the Build project's unchanged and mapped models, which is new work). Copying only changed rows needs change tracking turned on for
   `dw`'s tables by its administrator (on PostgreSQL, `wal_level = logical`, which needs a restart of the server) or a column that only grows; a
   model Build rebuilds in full on every refresh is copied whole each time.
7. **`dw_test` is a restored copy of production, and only the changed models are built into it.** An administrator of the server restores a backup of `dw`
   as `dw_test`, outside the suite; the suite has no restore. The test refresh reads and writes only `dw_test`. Nothing new in Build; the copy is as
   old as its last restore, and it holds production's data in full.

**Recommendation: option 1.** Of the options that keep test tables out of `dw` (1, 3, 6 and 7), option 1 is the only one that builds only the
changed models, needs no second project and no administrator's restore, and works the same on both engines. What you give up: each test refresh
copies the unchanged tables in full, which for large tables takes about as long as reading them once. Options 2 and 5 cost less in Build but rest on
a rename that cannot reach native models and must also cover the tracking tables; a rename that misses one writes into production's tables. Option 6
is a good later step for large tables, once change tracking is on. If option 1 is built, a team that restores copies can still point `test` at a
restored `dw_test`; the copy steps then bring its unchanged tables up to date. In option 1 the task that makes `dw_test` opens `warehouse_server`
with `vault:warehouse-server-admin`; where an administrator would rather not give a Runner a login with `CREATE ANY DATABASE` or `CREATEDB`, they
make `dw_test` by hand and the task makes only its schemas. The console's copy is production's connection with the database `dw_test`, its login a
`vault:` reference.


### The tabs that run a deployed build, when a draft goes to several channels

The Runs, Provisioning and Deploy tabs of a Workspace project run the newest deploy of the draft that a Runner took. When a draft is often deployed to more than one Runner or channel, the tabs list every Runner and channel it was deployed to, and the person picks one.

### A stable id for each channel

The channel name is the key in six tables of every group's state database (`definition_serving`, `definition_binding`, `definition_instance_status`,
`definition_activation_hold`, `definition_staged_hold`, `definition_event`), in an app instance's `channel` field, and in the console's and the servers'
files (`bindings.yml`, a Runner group's `runner.yaml` and `bindings.yaml`). The channels list is a file (`channels.yaml`), so no foreign key reaches it, and a
rename leaves everything under the old name. A stable id for each channel in `channels.yaml`, with the name as its label, the tables keyed by the id, and
the console rewriting its own files in the rename's commit would make a rename change only the label and keep each version's events under the channel's id across renames. When a channel is taken off the list, the Channels page lists what is left under it, and an administrator moves or removes each item there (`docs/publishing.md`). Open: whether the files carry the id or the name, and when it is worth doing.

## Shared areas touched

- `DbDataKit.Runner.Client`, `DbDataKit.Authoring.Server`, Build's and Sync's runtime packages, `DbDataKit.Lineage`.
- `docs/channel-bindings.md`, `docs/ui-editors.md`.
