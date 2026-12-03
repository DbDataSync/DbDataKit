# BUILD: Build after its server

## Goal

Build's remaining work as a Workspace project and a Runner package: what its tasks and screens still lack once the Build server is gone. Authoring a
build project in the Workspace is AUTHORING's; the Runner itself is RUNNER's.

## What exists today

- Build's tracking copy on the Runner, its divergences and their resolve, and the console's Tracking page (`docs/ui-editors.md`, the row of Build's
  tracking tables).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| BUILD-1 | Build tracking, the rest, and the effective tracking mode shown per connection and replication; switch-primary as an action | SYNC-5 | M | Playwright: a restored target shows diverged; switch-primary moves the primary and is audited; it refuses while a side is down |

## Proposed decisions

### BUILD-P1: the model test file is a format of its own in the registry (default, awaiting the owner)

**Scenario.** Ana's project has `models/marts/fct_orders.yml` (a model file, `build-model` format 2 when it has `checks`) and
`tests/models/marts/fct_orders.yml` (its test). The test file now writes its rows as table blocks; the model file has not changed. `docs/formats.json`
lists the test file as `build-model-test`, current 2 and previous 1 (the rows as mappings), beside `build-model`, which stays at 2. **Options:** (a) as
built, a format of its own, so the model file's `schemaVersion` keeps meaning what it does; (b) bump `build-model` to 3, which would make a model file
of format 3 mean nothing new. **Recommendation:** (a).

### BUILD-P2: format 1 of a model test is recognised by its rows, with no version key (default, awaiting the owner)

**Scenario.** Ana pulls the new release and runs `dbdatabuild project tests run`. Her `tests/models/marts/fct_orders.yml` still writes
`- {order_id: 1, amount: 10.00}` under `given`. The run reports that file as an error (DDB-106: "`tests/models/marts/fct_orders.yml` is a model test of
format 1 ... format 2 writes each `given` table and `expect` as a table block"), with the rewrite, and runs her other tests. The file carries no
version key, as the table file carries none. **Options:** (a) as built, the shape tells the formats apart; (b) a `schemaVersion: 2` key in every test
file, required from now on; (c) also a command that rewrites a format 1 file (`project tests upgrade`). **Recommendation:** (a), without (c) while the
suite is before its first stable release: the release note shows the rewrite, and every template is already rewritten.

### BUILD-P3: what a test's table block allows (default, awaiting the owner)

**Scenario.** Ana writes a case whose model returns no rows: `expect: {columns: [order_id], rows: []}`; `columns` is required even with no rows. She
gives `staging.orders` the same `order_id` twice to test a deduplication: the rows load, because a test's table has no key. She writes
`columns: [{name: order_id, type: BIGINT}]`: refused, a test block names columns only, since every table a test fills is declared by a model. `hints:`
in a block is refused as an unknown key. **Options:** (a) as built; (b) let `expect` leave out `columns` when it has no rows (`expect: {rows: []}`);
(c) accept `{name, type}` columns where the type must equal the model's, as a sample table file does. **Recommendation:** (a), with (b) if empty
expectations turn out to be common.

## Shared areas touched

- `DbDataBuild`, the Runner's tracking routes, the console's Tracking page.
