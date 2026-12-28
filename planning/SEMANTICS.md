# SEMANTICS: the semantic layer, the rest

## Goal

What a semantic model publishes is checked, described with types and decimals, carried in Build's metadata, promotable from a saved query and
configurable by form, and Analysis Services sources are bounded and cancellable. How the layer works is `docs/semantic/architecture.md`.

## What exists today

- Semantic models authored in Build projects, published from the Workspace, hosted by the Gateway; the engine registry; semantic SQL; parameters;
  saved queries; run records; the console's model browser, explorer and saved-queries screens; SSAS as a source.
- The Gateway reads the registry for most engines; a few of its old engine switches remain.
- Publish checks every mapped column (`MappedColumns.cs` in the Gateway: one `SELECT <columns> FROM <table> WHERE 1 = 0` per table); its tests ran on
  PostgreSQL, the SQL Server leg was never run.
- `describe` lists each attribute's and measure's type and a saved query's output columns; a measure over a decimal column is Arrow `decimal128` with
  the source's scale (`ArrowRows.cs`).
- Build's project document carries the semantic models (an optional `semantic` key); `project show semantic` says whether a relationship came from a key
  or the file (`origin`, `declared_at` in `SemanticShowCommand.cs`).
- The Gateway's saved-queries screen promotes a saved query to the model entry a person copies (`SavedQueriesPage.tsx`); its Playwright leg (promote,
  paste into a Workspace project, publish) is not written.
- The `semantic:` section of the Gateway's `server.yaml` has a form for scalars only (no hand-set models, no SSAS connections).
- SSAS: no row cap in the DAX text; the executor is synchronous with no timeout from the data source.
- Access rules (`docs/serving-layer.md`): row rules as a semi-join in the plan and column rules (`hide`, `null`, `mask`) apply to semantic requests,
  semantic SQL, saved queries, feeds and entity reads; `ModuleAccessSuite` proves no module bypasses them. Saved queries and REST feeds run the same path
  but have no tests of their own.
- Excel PivotTables over XMLA, the PostgreSQL wire protocol and Quack are not built; the XMLA recording forwarder (`Shared/tools/DbDataKit.Tools.XmlaForwarder`)
  is built and has never run against Excel. Their design is under "Open designs".

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SEMANTICS-1 | The Gateway reads the registry for every engine: the old engine switches retired | none | S | `DbDataGateway.Tests`: every `supported` engine opens a data source, every other is refused naming the note |
| SEMANTICS-2 | The SQL Server leg of the mapped-column check: run `ManagementSemanticTests`' mapped-column cases (a catalog mapping a column the data source lacks) against a SQL Server data source, and fix what it finds | none | S | the cases pass on SQL Server in CI: the refusal names `table.column` and the serving version is unchanged |
| SEMANTICS-6 | The `semantic:` form: hand-set models, the data source of each source and the SSAS connections (secret references) | none | M | vitest: the fields round-trip the sample file; Playwright: save a change and the Gateway applies it without a restart |
| SEMANTICS-7 | The Playwright leg of promoting a saved query into its model (the promote itself is built: `docs/semantic/architecture.md`, "Saved queries"): promote on the Gateway's saved-queries screen, paste the entry into a Workspace build project, publish | none | S | Playwright: promote, paste into a Workspace build project, publish; the promoted query runs with the same rows |
| SEMANTICS-8 | A row cap in the DAX text (`TOPN (n + 1, ...)`) when no `limit` is asked | none | S | the `semantic-ssas` job: a query of a thousand-row table with `limit` 10 returns 10 and `truncated` |
| SEMANTICS-9 | The SSAS executor: asynchronous, one connection per host source, the command timeout from the data source, a role that can write refused at start | none | M | `SsasExecutorGuardTests` and the `semantic-ssas` job: a slow query is cancelled by the timeout; a writing role is refused naming it |
| SEMANTICS-10 | Access-rule tests of their own for saved queries and REST feeds (low priority: they run the same path as a semantic request, which is tested): a saved query and a feed each apply row rules and column rules as the caller | none | S | on SQL Server and PostgreSQL data sources: two callers with different row rules get different rows from the same saved query and the same feed; a hidden column is missing from both and a masked one is masked |

## Needs from other subjects

- The ODBC proxy's SSAS executor (`docs/odbc-proxy.md`, "Analysis Services through the proxy"): under the plan CONTAINERS the Gateway runs in a Linux container, where ADOMD.NET does not run; SSAS is reached through the Windows
  proxy, which runs the SSAS executor (owner, 2026-12-06: ADOMD.NET in the proxy, not a third-party ODBC driver or `OPENQUERY`). SEMANTICS-6, -8
  and -9 build on that executor.

## Open designs

Not scheduled. Each becomes tasks only when the owner schedules it.

### DuckDB type names for an ad hoc table's columns

An ad hoc table's column types are the six descriptor types (`docs/semantic/combine.md`, "Registering ad hoc tables"): `columns: [{name: price, type:
"DECIMAL(10,2)"}]` is refused with `schema_invalid`. The owner, 2026-12-03, kept this as built "with a follow-up on the DuckDB type names point".
Open: whether a registration also takes DuckDB's type names, as a sample table file does, each mapped to a descriptor type (`DECIMAL(10,2)` to
`number`), and how each such type's values are checked: in the engine's own code, or by a cast in a database, which the semantic layer may not open
in a serving module.

### One definition for a column of a model and of a semantic model

A column is described twice today. A Build model's file (`models/**/<name>.yml`) gives its physical name, SQL type, nullability, `title`,
`description` and `tags`. The attribute or measure in a semantic file that binds to it gives its logical name, `label`, `synonyms` and aggregation. A
person who adds a column edits both files, and Build's semantic checks report where they disagree (DDB-611 to DDB-617). What overlaps today is in
`docs/semantic/models-and-semantic-models.md`. Built models declare their joins with `foreign_keys:`, and a semantic model reads its relationships
from them. The choice waits until `foreign_keys:` has been used on real projects.

Three ways to unify:

- **U1, two formats with a tighter link.** Both files stay. A column's `title` and `description` are copied into the matching attribute as its
  default `label` and documentation. It is additive and needs no migration. The two-place edit stays, and bindings still repeat `table:` and
  `column:`.
- **U2, a column's semantics in the model, what spans models in the semantic file.** A model column may carry an optional `semantic:` block:
  `attribute` or `measure`, the logical `name`, `synonyms`, `label`, a measure's aggregation and semantics, and `is_time`. The semantic file keeps
  shared dimensions, hierarchies, calendars, segments, role-playing relationships (`x_role`), saved queries and each source's `native` expressions. A
  rename then moves a column's physical and logical facts together, and a model with no `semantic:` works as now. The cost: a second place to write
  an attribute, a larger model schema (loaders, JSON Schema, goldens), and a semantic compiler that reads models. It is additive unless the old
  binding form is later removed. Example: in the retail template, `dim_customer.yml` gives `region` the block `semantic: {attribute: region,
  synonyms: [customer region]}`, and `semantic/sales.yml` no longer binds that column.
- **U3, one definition.** One file kind holds the table, its columns and the whole vocabulary, and the semantic files go. Shared dimensions (one
  `customers` over several sources), measures over more than one model, hierarchies and calendars have no single table to live in, and mapped and
  native models, which Build does not build, still need a semantic home. It is a clean break: every template's and user's `semantic/*.yml`, the
  semantic diagnostics, `ProjectPhysicalLayer`, the catalog loader, the Gateway's semantic data source and the docs change; each old file fails with a message
  naming it, and a test says so.

What stays the same in every option:

- The physical name stays the column's `name`, the same on every connection. The logical name and `synonyms` are kept apart from it, as the catalog
  keeps them now.
- A role, such as `order_date` and `ship_date` reaching one date dimension, stays in the semantic file. A relationship's name is derived from the
  foreign key or given there.
- A semantic source is a connection of the project and takes its `kind` from it, so sources need no change.

Recommendation: U1 now, U2 only when real projects show the two-place edit costing something, and never U3, because what spans models needs a home
of its own.

**Open questions:**

- Is U2 wanted at all, or is U1 enough until projects exist?
- If U2: when the model's `semantic:` and the semantic file both describe a column, which wins? Recommended: the semantic file, with a diagnostic
  when the two contradict, never a silent override.

### Access rules: the rest

- **Lineage draws a rules table.** A rules table is matched to the model it filters by its identity in `GatewayAccess`, but the lineage graph does not
  draw it, so a person reading a model's lineage does not see which table decides its rows. Open: an edge kind of its own, and whether the console's
  graph shows the rules' columns.
- **A `null` rule on an Analysis Services column** is turned into a hide, like a mask, but the publish answer's warning names only masks that became
  hides. Whether the warning also names nulls is undecided (owner, 2026-11-14: Analysis Services has its own row-level security, so it needs more
  careful thought).

### Scope enforcement and relationship cardinality

On hold. A registered table's scope (`session`, `personal`, `shared`, `governed`) is stored, and promotion rules and visibility are not enforced
(`docs/semantic/handoff.md`, section 8). A relationship of a model has no declared cardinality (`x_cardinality`): the catalog schema refuses the key.
Open: whether promotion and visibility of a scope are enforced, and by which service; whether a relationship declares a cardinality and the engine
checks it against the rows.

## Shared areas touched

- `DbDataKit.Serving.Semantic`, `DbDataKit.Semantic*`, the engine registry (`engine/1`), Build's metadata schema, `Shared/web/gateway`.
- `docs/semantic/`, `docs/formats.json` (metadata schema version if bumped), `docs/ui-editors.md`.
