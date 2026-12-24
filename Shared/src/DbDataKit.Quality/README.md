# DbDataKit.Quality

The check model of the suite: what a data quality check is, how it is written in a definition and how it is read. **Nothing here evaluates a check**: the evaluator is `DbDataKit.Quality.Evaluation`, the task that runs it and records the results is `DbDataKit.Quality.Runner`, and the results are kept in the state module `quality` (`DbDataKit.State`).

## The model (`check/1`)

A check is `id`, `kind`, the dataset (or entity) it is about, the columns, the kind's parameters, `severity` and `on_error`. There are seven kinds, each with its own parameters. A check written as free SQL is not supported.

| Kind | Takes | Passes when |
| --- | --- | --- |
| `not_null` | `column` or `columns` | no value of the columns is null |
| `unique` | `column` or `columns` | no combination of the columns' values occurs twice |
| `accepted_values` | `column`, `values` | every non-null value is one of `values` |
| `range` | `column`, `min` and/or `max` (numbers, or dates `2026-01-31`) | every non-null value is inside the bounds |
| `referential` | `column`/`columns`, `references: { dataset, column/columns }` | every value has a row in the target dataset |
| `freshness` | `max_age` (`90m`, `6h`, `1d`), `column` optional | the newest data is no older than `max_age`; without a column, the age is measured from the dataset's last successful load |
| `row_count_change` | `max_increase_percent` and/or `max_decrease_percent` | the row count moved less than the limits since the previous successful evaluation; the first evaluation only records the count |

- `severity`: `warn` (default) tells the owner; `block` stops the dependents of the dataset, never its own writers: a Build load into the dataset and a write to a Store entity go on, and the models that read the dataset wait.
- `on_error`: what a check that cannot run does, for example when its connection is down. Its result is `error`, never a pass or a fail; `alert` (default) alerts and does not block, `block` blocks all the same.
- `dataset` is the **lineage identity** of the dataset or entity (`LineageIdentity.Dataset(...).ToString()`, `LineageIdentity.SuiteObject(instance, "entity", name)`), so a result, a lineage node and a block line up. Inside a definition that cannot know its server's id (a model file, a catalog) it is the name the definition uses (an entity, a table); the host turns it into the identity. This library does not reference `DbDataKit.Lineage`: the identity is text of the form `scheme://server/name`.

```yaml
checks:
  - id: orders_customer_present
    kind: not_null
    dataset: orders
    column: customer_id
    severity: block
  - id: orders_fresh
    kind: freshness
    dataset: orders
    max_age: 6h
    on_error: block
  - id: orders_customer_exists
    kind: referential
    dataset: orders
    column: customer_id
    references: { dataset: customers, column: id }
```

## Where it is stored

A check is stored with the dataset it is about, in the section `checks:` of the definition that writes or serves that dataset, so it is published and promoted with that definition:

- a Build model file, format 2 (`schemaVersion: 2`), in the model and in a column's declaration;
- a Sync replication's `task.yaml`, format 2, for the targets it writes;
- a DbDataStore `model`, format 2 (`schemaVersion: 2`);
- a serving data source, `schema: connection/2`;
- a semantic model's catalog.

A format-1 file that has the section is refused naming the file. A standalone file is `schema: check/1` with an optional default `dataset` and `checks`.

A check is written only on a dataset a product writes or serves. A source table that Sync only reads has no checks of its own; check the target Sync writes it into.

Build's project tests (`project tests run`: metadata rules and model tests on given rows) are separate from checks. A check runs on the real data after a load; a project test runs offline before anything is deployed.

## The results

The state module `quality` keeps two tables:

- `check_result`: one row per evaluation, the history for trends. Rows are kept 90 days by default (`QualityModule.HistoryDays`), longer than the state's usual 30 days so a trend covers a quarter; an administrator changes it with the retention settings.
- `check_status`: the latest result of each check, whether it blocks now and since when. A block is read from this table, so it has no retention rule; its row goes only when the check is removed from its definition.

## Reading

`CheckSection.Read(node, file, diagnostics)` reads the section from a node of `DbDataKit.Config.Yaml`; `CheckLoader.Load(text, file)` reads a `check/1` file. Reading is strict: an unknown kind or key (with a suggestion for a near one), a range with `min` above `max`, a referential check that names no target, a severity that is not `warn` or `block`, a check id used twice: each is a diagnostic with the file, line and column. `schemas/check.schema.json` (`CheckSchema.Text()`) is the JSON Schema of the file; it cannot say what the loader checks across keys (min above max, duplicate ids, the column count of a referential check).
