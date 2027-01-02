# Model kinds: what each is and how it operates

A **model** is a table or view in a connection's database, described by files in `models/`. Its **model kind** (`kind:`) says what the tool does with it. There are seven. The reference for every key is `DESIGN.md` section 6 (6.1 kinds, 6.2 rules, 6.5.2 copies, 6.5.4 native models, 6.6 loads); this page is the summary.

## At a glance

| Model kind | What it is | Files | Built by the tool? | Persisted as | Default load |
|---|---|---|---|---|---|
| `view` | A view over other models | `.sql` + `.yml` | yes (DDL) | a view | none: no rows move |
| `full` | A table rebuilt from its query on every load | `.sql` + `.yml` | yes | a table | replace the table's contents (`full_replace`) |
| `incremental_by_unique_key` | A table kept up to date by key | `.sql` + `.yml` | yes | a table | rows of the query replace the rows with the same key (`delete_insert_by_key`, or `merge_by_key` where the engine has `MERGE`) |
| `incremental_by_time_range` | A table kept up to date by time | `.sql` + `.yml` | yes | a table | reload from the newest `time_column` value held, less `lookback` |
| `copy` | A table filled with the rows of a model on **another connection** | `.yml` only | yes | a table | full replace, or replace by key when it has a `watermark` |
| `mapped` | A table that already exists and that the tool does not build | `.yml` only | **no** | (exists already) | none |
| `native` | A table the **engine computes** from its own query | `.yml` (text in it, or in a `.native.sql`) | **no** | (computed on read) | none |

## How each operates

| | `view` | `full` | `incremental_by_unique_key` | `incremental_by_time_range` | `copy` | `mapped` | `native` |
|---|---|---|---|---|---|---|---|
| **Has a query** | DuckDB-dialect `SELECT`, lowered for each engine | same | same | same | none: the origin's columns | none | the engine's own dialect, never lowered |
| **Columns** | declared (`project model update` proposes them from the query) | declared | declared | declared | the origin's | declared (`project import` writes them) | declared |
| **Required keys** | | | `unique_key`, `grain` | `time_column`, `grain` | `from` | | `access`, `query` |
| **Deploy (structure)** | creates or alters the view | creates or alters the table, its indexes | same | same | same, plus a staging table | never creates anything | never creates anything |
| **Refresh (data)** | nothing to load | runs the load | runs the load | runs the load | runs the load: read each origin, stage, load | not in a refresh | not in a refresh (only as the origin of a copy) |
| **Lives on** | one or several connections (`connections:`) | same | same | same | the destination connections; the origin must be on others | one or several connections (fan-in) | exactly one connection |
| **Can be read by a query** | yes | yes | yes | yes | yes | yes | yes, on the same connection (inlined as a derived table); an `access: command` cannot be read |
| **Can be a copy origin** | yes | yes | yes | yes | yes | yes | yes |
| **Loads (`loads:`)** | | yes | yes | yes | yes (`default`, and often a `full`) | | |
| **In refresh plans** | no (no load) | yes | yes | yes | yes, except a copy of a native model, which a deploy handles | no | no |
| **Drift** | detected | detected | detected | detected | detected | checked against the database (`project import`, the structure check) | the routines it names (`track_definition`) |
| **Typical use** | a mart over other tables | a small dimension | a fact table with a key | an event table by day | bring a shop system's orders into the warehouse | a source table you read but do not own | `STRING_SPLIT`, a table-valued function, a stored procedure result |

## How a kind is written, and its settings

`kind` is the name of the model kind. A kind with settings is written as a mapping with **one key, the kind's name**, and that kind's settings beneath it; a kind with no settings may be written as a plain value:

```yaml
kind: view                                                  # no settings: a plain value
kind: {full: {}}                                            # the same, as a mapping
kind:
  incremental_by_unique_key:
    unique_key: [order_id]
kind: {copy: {from: pos.orders, unique_key: [order_id]}}    # flow style
```

Exactly one key is allowed under `kind`, and a setting that does not belong to the kind is an error (unknown keys are refused), because each kind's settings are a closed set in `schemas/model.schema.json`. A key such as `kind.copy:` is an ordinary key with a dot in its name; it does not nest and is not supported. A folder's `_dbdatabuild.yml` (or the project file) may give a default `kind` under `defaults:`; a model's own `kind` replaces it whole, never key by key. The form of the first releases, `kind: {type: copy, from: pos.orders}`, is not read: it is an error (DDB-248) that says how to write it now.

The kind names are closed: `view`, `full`, `incremental_by_unique_key`, `incremental_by_time_range`, `copy`, `mapped`, `native`. Closed sets of values are marked.

| Setting | Of the kind | Required | Values | Meaning |
|---|---|---|---|---|
| `unique_key` | `incremental_by_unique_key`; `copy` (an incremental copy) | yes for `incremental_by_unique_key`; for a copy, needed with `watermark` | a list of column names | the rows of a load replace the rows with the same key; checked against `grain` |
| `time_column` | `incremental_by_time_range` | yes | a `DATE` or `TIMESTAMP` column | the column the range is measured on |
| `lookback` | `incremental_by_time_range` | no | a duration such as `3 days` (minutes, hours, days, weeks, months; a `DATE` column takes days, weeks or months) | how far before the newest value a load starts again, for late or changed rows |
| `from` | `copy` | yes | `schema_name.table_name` of a model, mapped model or another copy, on exactly one connection other than the copy's | the origin |
| `slice` | `copy` | no | `column`, `value` (may use `${origin.name}` or `${connection.name}`), `type` (the column's SQL type, when the origin has no such column) | which rows belong to an origin, for a copy from several connections; a load replaces only that origin's rows |
| `watermark` | `copy` | no | `column`, `lookback` | makes a copy incremental: read the rows at or after the newest value the destination holds, less `lookback` (needs `unique_key`) |
| `on_mismatch` | `copy` | no | **closed:** `fail` (default), `skip` | what a deploy does about an origin whose table differs from its declaration: stop, or leave that origin out (never silently). A refresh does not make this check |
| `access` | `native` | no (default `select`) | **closed:** `select`, `command` | `select`: a query can contain it (it is inlined as a derived table). `command`: it can only be run, as the origin of a copy |
| `query` | `native` | yes, here or in a `.native.sql` file beside the definition (not both) | the engine's own text | a single `SELECT` for `select`; one call (`EXEC`, `EXECUTE`, `CALL` or `SELECT`) for `command` |

`view`, `full` and `mapped` take no settings. Settings that belong to the model rather than to its kind are outside `kind`: `columns`, `grain`, `indexes`, `connections`, `loads`, `refresh`, `hooks`, `renames`, `title`, `description`, `tags`, `properties`. A native model also has `reads`, `parameters` and `track_definition` outside `kind`.

**In the metadata** all seven are the same sort of thing: each has a document whose `kind` is the model kind as a plain string and whose settings (`kind_settings`) sit beside it, and the stored table `metadata_current` has the model kind in `model_kind` for every one of them (`view`, `full`, `incremental_by_unique_key`, `incremental_by_time_range`, `copy`, `mapped`, `native`). All seven are `dbdatabuild.model/3` documents (a mapped or native model's has no query, loads, hooks or lineage), their subject kind in `metadata_current.subject_kind` is `model`, and one array, `data.models[]`, lists them in `project compile` and `project show metadata`; the counts (`OK: 12 model(s) valid (3 view, 2 full, 7 mapped)`) include all seven. In the dependency rows (`metadata_dependency`, the views `metadata_upstream` and `metadata_ancestors`, a model document's `upstream[]`) a thing a query reads has a **category** (`depends_on_category`: `model`, `macro` or `unknown`) and, when it is a model, its **model kind** (`depends_on_kind`: any of the seven, so a view is `view` and a mapped model `mapped`; null for a macro or an unknown table). A rule over "all models" reads `metadata_models` (one row per model of any kind); one about built models only says `model_kind NOT IN ('mapped', 'native')`; one about what a query reads says `upstream_kind = 'mapped'` (a macro or an unknown table has a null kind, so write `IS DISTINCT FROM` where that matters).

## The seven in more detail

### `view`

A view over other models. The tool writes the `CREATE`/`ALTER` through a deploy plan and never moves rows. It follows upstream changes: a column added upstream does not appear in the view until the model is updated and deployed. Because it has no load, a refresh does nothing for it.

```yaml
# models/marts/active_customers.yml (beside active_customers.sql)
name: marts.active_customers
kind: view
columns: [...]
```

### `full`

A table whose whole contents are replaced on each load, in one transaction. The simplest table. Good for small models and for anything you can afford to recompute.

### `incremental_by_unique_key`

A table updated by key: each load runs the query, and its rows replace the rows with the same `unique_key` (`unique_key` is checked against `grain`). Rows that stop appearing in the query are **not** removed. Needs `unique_key` and `grain`.

### `incremental_by_time_range`

A table updated by time: a load reads from the newest value of `time_column` already in the table, less a `lookback` (for rows that arrive late or change), and replaces that range. The range comes from the table itself, never from a state table. Needs `time_column`.

Both incremental kinds can declare more loads (`loads:`): a `backfill` over a date range, a `reconcile`, a `full`. A load is any movement of rows into the table; plans (`hourly`, `daily`) choose which loads run when. See `docs/concepts.md` and `docs/research/refresh-plans.md`.

### `copy`

A table filled with the rows of another model that lives on **another connection** (a query always runs on one connection, and the tool never joins across two). No query and no `columns`: both come from the origin. The origin (`from`) may be a model, a mapped model, a native model, or another copy.

```yaml
name: warehouse.orders
kind:
  copy:
    from: pos.orders
    slice: {column: store_id, value: "${origin.store_id}", type: "VARCHAR(10)"}   # fan-in: which rows are an origin's
    unique_key: [order_id]
    watermark: {column: ordered_on, lookback: 7 days}                           # incremental; leave out for a full copy
connections=: [sqlserver, postgres]
```

How a copy runs: for each origin connection, read the rows (`SELECT` of quoted columns, `WHERE watermark >= ?` when incremental) with the origin's read login, write them into a staging table on the destination, load them into the table, then drop the staging table. The origin can be any connection kind that can be read: SQL Server, PostgreSQL, a DuckDB file, an ODBC database or an Arrow Flight SQL server (`docs/operations.md`). A **local copy** (the origin is on the destination's own connection) skips the staging and is an ordinary full-replace load. A copy can also declare a second load that re-reads everything (`full`).

### `mapped`

A table that exists and that the tool does not build or write: a source system's table, a table loaded by another tool. It is declared (`columns`, `grain`, indexes, foreign keys) so that queries can be checked offline and so that drift is found, and it is written from the database's catalog by `dbdatabuild project import` (the planned `project update` will refresh it: OPEN-ITEMS V). It may be on several connections that each hold the same table (a fan-in). It has no loads and is not in a refresh; it is read by queries and copied from by copies.

### Reading the table a replication mapping writes

A mapped model can name the replication mapping of a Sync project in the same workspace that writes its table, in place of its columns:

```yaml
# models/dbo/orders.yml
kind: mapped                        # may be left out: `replication` makes the model mapped
replication: erp-sync/erp/orders    # <sync project>/<replication>/<mapping>
connections: [warehouse]            # the Build connection the model reads the table through
```

The model's name, columns, nullability and grain come from the table the mapping writes, as the Sync project describes it from the mapping's column cache: `dbo.orders` here, with its columns in logical types (`ImportedTypes`, as `project import` writes them) and the mapping's key as the grain. A model that names a mapping writes no `columns`, `grain`, `indexes` or `foreign_keys` (each is DDB-104), and a `name`, or a path under `models/`, that differs from the table is DDB-107. Everything else a mapped model has (`connections`, `title`, `description`, `tags`, `properties`) it keeps. `project import` skips the table, since the Sync project describes it.

The Workspace resolves the reference in the draft that holds the Build project: `workspace.yaml` names the Sync project and its folder, and the replication and the mapping are that project's files. The check of the Build project reports, at the model file (DDB-106), a reference to a project the workspace does not list or that is not a `sync` project, to a replication or mapping that does not exist, to a mapping whose targets name different tables, and to a mapping with no cached columns ("run the Sync project's describe ..."). A column whose type has no logical type is an error naming the column.

The package records each reference in `rendered/replications.json` (format `build-replications/1`): the reference, the Sync project and the package it is published as, the Sync package's target slots, whether the replication is continuous, and the table with its columns and key. A Runner, and the command line outside a workspace, read the models from that record; a model that names a mapping the record does not have is an error saying to publish the project again from the Workspace.

A refresh on a Runner runs the mapping of a periodic replication before the models that read its table, and a failed run skips them; a continuous replication's mapping is not run ([DESIGN.md, 10.7](../DESIGN.md#107-mapping-runs-in-a-refresh)).

Lineage reads the table through the Build connection's slot, and the graph joins it to the node the mapping writes only when the channel binds both slots to the same connection (`docs/lineage.md`). Build's `preflight` compares the two bindings in the run's channel and warns, naming both slots, when they differ, when the Sync package's target slots are not bound, or when the Build slot is not bound; it reads only the names of the connections the channel binds, never an address or a login. It also warns when the Runner would not run a mapping the models read in that channel. Example: `warehouse` bound to `dw-test` and the Sync package's slot `warehouse` bound to `dw-prod` gives "`orders-build`'s slot `warehouse` is bound to `dw-test`, and `erp-sync`'s slot `warehouse` to `dw-prod`: `dbo.orders` would read a table the mapping `erp-sync/erp/orders` does not write. Bind both slots to the same connection."

### `native`

A table the engine computes from its own query: a table-valued function, `STRING_SPLIT`, an engine-native `SELECT`. The text is in the engine's own dialect and is never lowered or transpiled, so it lives on exactly one connection. A query on that connection reads it as a derived table. With `access: command` (a stored procedure or a function call that returns rows, allowed only where the connection sets `allow_native_commands: true`) it can only be the origin of a copy, and the copy is a risky step.

## Checks (`checks:`, format 2 of the model file)

A built model may carry data quality checks, stored with it: in its own `checks:` and in a column's declaration. Each is a `check/1` entry (`id`, `kind`, the kind's keys, `severity: warn|block`, `on_error: alert|block`); the kinds are `not_null`, `unique`, `accepted_values`, `range`, `referential`, `freshness` and `row_count_change`. A file with checks says `schemaVersion: 2` (a file without checks needs no `schemaVersion`; this tool refuses `checks` without it, DDB-623, and an older tool refuses the file as an unknown key).

```yaml
schemaVersion: 2
name: marts.orders
kind: full
columns:
  - {name: order_id, type: INTEGER, nullable: false, checks: [{id: orders_order_id_unique, kind: unique, severity: block}]}   # about this column: no column, no dataset
  - {name: amount, type: "DECIMAL(14, 2)"}
checks:
  - {id: orders_amount_not_negative, kind: range, column: amount, min: 0}
  - {id: orders_row_count_stable, kind: row_count_change, max_decrease_percent: 50}
```

The project loader validates them against the model's columns (a check on a column the model does not declare is DDB-217 at its line; any other problem is DDB-622 with the shared code) and `project show metadata` lists them. Mapped and native models carry none (the tool does not own those tables).

**Running them.** `connection refresh <connection> [plan] --check-results <directory>` evaluates, when the loads have ended, the checks of every model all of whose loads ended `done` (a model that failed, was skipped or did not run was not refreshed, so its checks are left alone), and records each result in the `quality` module of that directory's state database (`DBDATAKIT_BUILD_CHECK_RESULTS` names it when the flag is not given, which is how a runner task turns it on). The refresh's own id is the run id of every result. Each check is one `SELECT` over a read-only connection; a check that fails (with a few sample keys: the model's `unique_key`, else its `grain`) or cannot run is a finding in the output (`data.checks`) and in the state, and does not change how the loads ended or the command's exit code. A `block` check that fails sets a block on the model: the next refresh with `--check-results` does not run the models that read it (their load is recorded `skipped: blocked by check` and names the check; the blocked model itself still loads) until a refresh in which the check passes clears the block. Checks run on SQL Server and PostgreSQL connections; on another engine they are stored and the refresh says they were not evaluated. `project tests run` is not the checks and is untouched.

## Surrogate keys (`keys:`)

A model that owns a surrogate key defines it once, `keys: {customer_key: {from: [source_system, customer_id]}}`; the key's name is the name of a function that queries will call. `from` lists the function's arguments in order (they need not be columns of the model), `method` is `hash` (a 64-bit hash of the normalized business key, the same on every engine) or `key_map` (an integer from a map table of the target, `<owner schema>.<key>_map`, new ones added by the load, never reused: `docs/keys.md`) and `unknown_member: true` makes a call with a NULL argument give the reserved key `0` instead of NULL and adds a row with that key to the owning model (its other columns NULL, or the plainest value of the type where the column cannot be NULL; only a view, a full table or an incremental-by-unique-key table can hold it), and `history`/`version_key` are read and checked. A query calls the key by name, `customer_key(c.source_system, c.customer_id)`, and a call with the wrong number of arguments is refused naming the arguments the key takes. A key part is text, a whole number, a date or a moment: a `TIMESTAMP` column is written to the second, cut and not rounded, so a version key over a `valid_from` is the same on every engine (a `TIMESTAMPTZ` is treated as text). **Keys in pure SQL.** The owning model's query may call the generic `surrogate_key(c.source_system, c.customer_id) AS customer_key` instead: `project model update` infers the definition (the name from the output column, `from` from the argument columns' names; an argument must be a column, and the call must be selected `AS` a name) and writes it into the model's `keys:`, which stays the stored form (`--write`, or after the diff is confirmed; `--check` fails naming the file when the key is not stored yet). Once stored, the call is read as a call of the key's own function, so everything else is the machinery of `keys:`. A key already stored with other arguments is refused, never changed. A model that has no definition file yet gets its keys on the run after its definition exists. A key name is a function of the whole project: two models cannot define the same name, and a name that DuckDB has as a function is refused. A model that calls a key builds for SQL Server, Fabric and PostgreSQL: the lowered query keeps the call (as a `ddb_key_...` marker, so `lowered.sql` is for review, not for DuckDB to run) and each engine's file gets that engine's hash. **Not yet:** the hash text has not run on a real engine.

## Which one do I use?

| You want | Use |
|---|---|
| A query's result, always current, no storage | `view` |
| A small table recomputed every time | `full` |
| A large table that gains and changes rows by key | `incremental_by_unique_key` |
| A large table of events by time | `incremental_by_time_range` |
| Rows from a different database in this one | `copy` |
| To read a table you do not own | `mapped` |
| To read the result of a function or query only the engine can run | `native` |

## Related

* Where the kinds are defined: `DESIGN.md` 6.1, the copy 6.5.2, native 6.5.4, loads 6.6, mapped models 6.5.
* What runs when, and in what order: `docs/concepts.md` (deploy, refresh, refresh plans).
* Origins other than SQL Server and PostgreSQL: `docs/operations.md` (DuckDB, ODBC, Flight SQL) and `docs/research/read-origins.md`.
