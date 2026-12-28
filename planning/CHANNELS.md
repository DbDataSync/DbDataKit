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
| CHANNELS-2 | Build's channel targets: a Runner task makes the target (`dw_test`); it declares `ddl` and starts only after the one approval of its exact statements on `task run` (`docs/publishing.md`, "Runs of a deployed build"). The console puts a copy of the target's connection on the Runner, its login a `vault:` reference (`RunnerChannelConnections.PutCopyAsync`), and binds the write slot in `test` to it (`BindAsync`); no login value is sent (`SendLoginAsync` is not used); the task opens the connection the channel's binding gives. A test-channel version then runs with that binding, and only the changed models and their dependents are built (the rest are read from production's target) | none | L | Build conformance on SQL Server and PostgreSQL: the target task for `test` makes `dw_test`, a test-channel refresh writes there and reads unchanged models from production |
| CHANNELS-4 | The table of a channel override as a lineage node of its own, marked with the channel | CHANNELS-2 | S | a `DbDataKit.Lineage` test records `dw_test.orders` with `channel: test` beside `dw.orders`, and a vitest of the lineage page shows the channel |

## Needs from other subjects

## Proposed decisions

### CHANNELS-P1: Where Build's test target is, and how a test refresh reads the models it does not build

Awaiting the owner. CHANNELS-2 is stopped until it is answered: what the target task creates, the database the console's copy names and how a
test-channel refresh reads production all follow from the answer.

**The scenario.** Ana changes the model `orders` of the project `shop`, whose target is the connection `warehouse` (database `dw`). `orders` reads the
unchanged models `customers` and `products`; `order_totals` reads `orders`. She deploys the draft to the channel `test`. CHANNELS-2 says the test
refresh builds `orders` and `order_totals` in `dw_test` and reads `customers` and `products` from production's target.

**What stops it.** A Build refresh writes and reads through one connection, the slot `warehouse` with its read and write logins
(`DBDATAKIT_BUILD_WAREHOUSE_READ` and `_WRITE`, each a whole connection string the Runner resolves from the binding). Binding `warehouse` in `test`
to a copy whose database is `dw_test` moves the reads there too. A query runs on one connection and Build never joins across two
(`DbDataBuild/docs/models.md`, `copy`). On SQL Server, `orders` in `dw_test` could read `dw.sales.customers` with a three-part name, which Build
does not write today. On PostgreSQL a query cannot read another database at all without the `postgres_fdw` extension. So "read from production's target" does not work on PostgreSQL when the test target is another database, and
the task's Done when asks for PostgreSQL.

**Options.**

1. **The test target is another database, and the models a test refresh does not build are copied in from production.** The refresh copies
   `customers` and `products` from `dw` into `dw_test` (Build's `copy`, through a read slot bound to production's connection with its read login,
   which a read slot unbound in `test` already gets), then builds `orders` and `order_totals`. It works the same on every engine. It costs a copy of
   each unchanged model a changed model reads, at every test refresh (only those, not the whole project).
2. **On PostgreSQL the test target is a set of schemas in production's database** (`sales__test` beside `sales`), and SQL Server's is the database
   `dw_test`, read across with three-part names. Nothing is copied. Every schema name in the lowered SQL is rewritten per channel, the two engines
   behave differently, and production's database holds the test tables (its backups, its permissions, its space).
3. **The test target is another database and a test refresh builds every model.** Nothing is read from production; it works on every engine. A
   test refresh takes as long as production's and reads production's sources in full.
4. **PostgreSQL reads production through `postgres_fdw`.** The extension and a foreign server are needed in `dw_test`, which an administrator of the
   database sets up; it adds an outside dependency per target.

**Recommendation: option 1.** It is the one design that behaves the same on SQL Server and PostgreSQL, keeps test tables out of production's
database, and reuses what exists (Build's `copy` and the read slot that uses production's binding with its read login only). The target task then
creates the database `dw_test` (`CREATE DATABASE`, approved by the person as every `ddl` task is), and the console's copy is production's
connection with the database `dw_test`, its login a `vault:` reference.

## Open designs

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
