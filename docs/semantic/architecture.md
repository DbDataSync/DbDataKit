# The semantic layer in the suite

How semantic models are authored, deployed, served and governed across the products. The model and query formats are in [core.md](core.md), [catalog.md](catalog.md), [query.md](query.md) and [semantic-sql.md](semantic-sql.md); this page is about where each part lives. In the suite the thing is called a **semantic model** (files under `semantic/`); "catalog" stays the word for a database's catalog. In documentation about Power BI or SSAS, say "Power BI semantic model" or "suite semantic model" where both appear.

The engine came from QueryIntentSpec (QIS) and is now part of this repository. It is an engine, not a contract with the old repository: its documents, schemas and fixtures are the starting point of these docs and tests and change deliberately, with their fixtures, in the same commit.

```
sources -> DbDataSync -> warehouse -> DbDataBuild -> marts + metadata -> semantic layer -> agents, BI, console
         (replicate)               (model, deploy,                       on the serving layer   (Flight SQL, semantic SQL)
                                    refresh, test)                       (the Gateway)
```

## Where models live: Build projects (R1)

- A Build project has a `semantic/` folder (`semantic/**/*.yml`, schema `DbDataBuild/schemas/semantic.schema.json`). A file is a catalog written **without its physical layer**: datasets name Build models, not physical tables.
- **The physical layer is generated, never written.** `DbDataBuild.Semantic` builds, per model and connection, a table (physical name = the model's name, columns and logical types from its definition, key = its `grain`) and instantiates the relationships per connection; the engine's `CatalogLoader` reads the result. `project show semantic` lists the sources, what every attribute and measure is bound to, the generated tables, relationships and hierarchies; each relationship says where it came from (`origin`: `foreign_key`, with `declared_at` naming the file and line of the key, or `file`). Build's project metadata document carries the semantic models under its optional `semantic` key.
- **Compile checks it.** `project compile` validates the semantic files against the model graph (`DbDataBuild.Semantic/SemanticProject.cs`): a column renamed in a model breaks the compile at the semantic file's line.
- **Data checks are Build tests.** `SemanticChecks` generates one SELECT per hierarchy level pair (a member with two parents) and two per relationship (orphan keys; a one side that is not unique), so a broken hierarchy shows when the data changes. A calendar is a Build template, not a hand-kept table.
- **Measures stay in the semantic files.** Build validates them and does not own them. A source Build does not model (SSAS, a database nobody imported) may still be declared by hand in a semantic file.
- A built model can declare `foreign_keys:` as a mapped model does; they are checked by a generated test and never created in the database, and the semantic model reads its relationships from them (J29, decided by the owner).

## Serving: the serving layer hosts, Build deploys (R2, R2a)

**One connection, two views.** A warehouse is a target for Build and a source for Gateway; it is defined once, in the Build project (`connection/1`: engine, server, database, TLS, and Build's read and write logins, kept apart).

- **The console deploys it.** A deploy of a Build project's build to a Gateway sends the data source documents the model reads (`connection/2`, read-only, with no login: the login is kept on the Gateway, bound by its administrator) and then the model, over the Gateway's shared publish route, as the signed-in person and signed with the console's publisher key (`POST /api/deploys`, `GatewayDefinitionsPublish`; `GatewayDeployTests`, `ManagementWorkspacePublishTests`).
- **Ownership is split by concern.** Where the server is and how to log in to read belong to Build. The serving policy (`extensions.gateway`: limits, statement classifier, pass-through, batch size, compression) is part of the definition Build publishes (plan 13c D19, 2026-11-09): the connection file authors it and a republish replaces it whole; who may use the data source is the definition's `grants`. Two fields are not part of any definition, `allow_writes` and `allowed_directories`: a publish replaces the whole file on the Gateway, so a published data source is read-only; editing a published data source on the Gateway is not supported.
- **An existing data source is not taken over silently**: a publish that finds one stops and returns the call that adopts it (`POST /api/v1/data-sources/{name}/adopt`); after that Build manages its connection fields.
- **The publisher is the console**, calling as the signed-in person, who needs the Gateway's publisher role: the console may create data sources and models and change or remove only those it made, and map models only to data sources it made. The Gateway's audit records the person.
- **The package.** A semantic package is the compiled catalog with its physical layer, source to data source. The Gateway (`PUT/GET/DELETE /api/v1/semantic-models/{name}`, `POST .../rollback`) loads it, checks it with a test query per data source, switches to it atomically, keeps the earlier versions under `semantic-models/` of its data directory and reloads them at start. A package that fails leaves the old one serving.
- **Semantic queries are Flight SQL queries.** `DbDataKit.Serving.Semantic` (`services.WithSemantic(models)`) wraps a serving host's core services. A request on the source `semantic:<model>` (`x-datasource`) is JSON when the text starts with `{`, otherwise semantic SQL. The answer is an Arrow table with `qis.*` schema metadata (status, request hash, level, warnings, remaining, resolved, descriptor). Every source scan goes to the host's own `IServingQueries` **as the caller**, so access rules, the read-only classifier, limits and the failure model are the host's. `{"kind":"describe"}`, `{"kind":"members"}` and `EXPLAIN ...` are statements on the model source; there is no custom Flight action. `describe` lists each attribute's and measure's type and each saved query's output columns. Decimals stay decimals: a measure over a decimal column is Arrow `decimal128` with the source's scale (`ArrowRows`), so 38 digits round-trip through Flight. The Gateway reads a `semantic:` section of `server.yaml` (models, sources, combine limits) and applies a changed file without a restart; a catalog that does not load keeps the old model serving.
- **Source executors** are `DbDataKit.Semantic.Connections` (an `ISourceExecutor` over `DbDataKit.Connections`) and `DbDataKit.Semantic.Ssas` (Windows; other systems report `dax_execution_unavailable`). **SSAS is a supported source**; its DAX path runs against a real Analysis Services in the `semantic-ssas` CI job. Its connection is the server account's, so a data source's access rules do not reach it.
- **The combine** (union, spread, rollup, allocate, transforms, totals) runs in DuckDB, sandboxed like `Connections.DuckDb`. Limits are set by `semantic.combine` (`memory_mb` 1024, `timeout_seconds` 60, `max_input_rows` 5,000,000); a stop is answered as Flight `ResourceExhausted`.

## The packages (R3)

| Package | Holds | Used by |
| --- | --- | --- |
| `DbDataKit.Semantic.Abstractions` | requests, results, descriptors, errors, `ISourceExecutor`, Arrow rows | everyone |
| `DbDataKit.Semantic` | catalog, validator, planner, emitters (T-SQL, PostgreSQL, DuckDB, DAX through `Ssas`), combine, sandbox, semantic SQL (`Sql/`), authoring format | Gateway, Build |
| `DbDataKit.Semantic.Connections` | executor over the shared connections | serving hosts |
| `DbDataKit.Semantic.Ssas` | the DAX executor | Gateway on Windows |
| `DbDataKit.Semantic.Extraction` | spreadsheet extraction | uploads, agents |
| `DbDataKit.Semantic.Cli` | the `semantic describe\|query\|explain\|members` noun | the Gateway's command surface |
| `DbDataKit.Serving.Semantic` | the semantic module of a serving host | Gateway |

Emitters write through `ISqlDialect`; the fixtures run on real SQL Server and PostgreSQL from `testenv/`.

## Agents and the console (R4)

An agent asks a published model through the Gateway's `mcp` module (`semantic_model_describe`, `semantic_model_query`, `semantic_model_explain`, `semantic_model_members`), as the person whose MCP client token it holds ([agent-tools.md](../agent-tools.md#mcp-clients)). A person at a terminal uses `semantic describe|query|explain|members` of `dbdatakit-gateway` or `dbdatabuild`. The command asks for the credential when it runs: a personal access token or an access token of the identity home, or, for `dbdatakit-gateway` with `--user`, that user's password. At a terminal the prompt hides what is typed; piped standard input is read as the credential. The credential is never a flag, an environment variable or a setting, and the command is refused, naming the variable, while `DBDATAKIT_GATEWAY_PASSWORD` or `DBDATAKIT_GATEWAY_TOKEN` is set. The console has no semantic module of its own yet: the Gateway's **Models** screen lists the published models and their versions (it does not show a model's dimensions and measures), and a dashboard widget can carry a semantic request that the Gateway's `views` module runs as the viewer, but no screen browses a model or runs and explains a query (plan 14a, group SL-C). Build's own docs for authoring and publishing are [DbDataBuild/docs/semantic-models.md](../../DbDataBuild/docs/semantic-models.md); the Gateway's are in its README, section "Semantic queries". QIS scopes map onto the suite's: `session` and `personal` are per-user state, `shared` needs an owner's approval, and **`governed` means committed to the Build project**, so versioning and review are the project's.

## One engine registry (R5)

`DbDataKit.Connections.Descriptor` holds `engine/1` descriptors (`engines/*.engine.yaml`, nine built in: ansi, sqlserver, postgres, mysql, oracle, duckdb, fabric, odbc, flightsql): dialect, provider, catalog reader and a status per role (Sync source, Sync target, Build target, Build origin, Gateway source, semantic emitter, master data store: `supported`, `unverified`, `planned`, `no`; the last three need a note). `EngineRegistry` refuses a set that lacks a descriptor for a dialect, repeats an id or alias, or names an unknown role, with the file and line. [docs/engine-support.md](../engine-support.md) is generated from it by `EngineSupportTableTests`, which fails when the checked-in file differs. The products' own engine enums and README tables do not read it yet (plan 14a SL02 to SL05), and three of its role statuses are older than the code (PostgreSQL as a Gateway source and as a semantic emitter, PostgreSQL as a master data store: plan 14a SL01).

## Semantic SQL (R6)

A subset of DuckDB SQL with `MEASURE()`, translated to and from the JSON request, one canonical text per request; see [semantic-sql.md](semantic-sql.md). `FROM` names the semantic model, conformed dimensions are top-level structures, facts are namespaces, and anything outside the subset is refused with a named code.

## Decisions

- Semantic models are authored and deployed by Build and hosted by the serving layer; the Gateway never authors.
- The engine is a shared library, integrated before any semantic SQL work.
- Name: "semantic model".
- Ad hoc data (registrations, bindings, value maps) and extraction are not in the first release: governed semantic queries come first. The engine has them, the serving module does not serve them.
- SSAS is a supported source.
- Protocols: Postgres wire before Quack; XMLA with the MDX work; Quack waits for a published DuckDB server specification. Since 2026-11-09 the owner has deferred MDX, XMLA and every extra protocol as low priority. See plans 14 and 14a for what is left.

## Rules that hold

- A package is validated against the live catalog before it serves; a mismatch is refused with the table, or the table and column, named (a test query per data source, an empty `SELECT` on every table a source's facts and joins name, and one empty `SELECT` of the plain columns its bindings and measures name; plan 14a SL06).
- Identity is part of every cache and saved-result key, or one user's numbers reach another. (No semantic result cache exists today; the rule binds the first one.)
- Build keeps three query compilers apart: Build writes table SQL, the semantic engine writes aggregate-query SQL over Build's tables, the serving layer writes none.
- The federated combine must not take the service down: limits today, a child process if they prove too soft.


## Saved queries, run records and the explorer

- **Two owners of a saved query.** A saved query belongs to a model (published with it in its catalog's `queries:`, run as the caller) or to a person
  (kept in the Gateway's state, shared with a person, a group or everyone, with its history and a promote to the model: the Gateway's saved-queries
  screen shows the model entry the person copies into the project's `queries:`, which compiles and publishes with the model). It is a query, never a
  procedure: it has parameters and returns rows, and changes nothing.
- **A person's saved queries are keyed by email or UPN** from the identity home (trimmed, lower case), not by the display name, which two people may
  share; `user:` grantees are emails or UPNs. A caller the home does not know (a pass-through or Windows sign-in) is keyed by its name in the same form,
  which is as exact as that name is. The display name as of the last save is kept beside the key and shown beside the email. Run records key their
  caller the same way.
- **Where the API lives.** A person's saved queries are the Gateway's management API, `/api/v1/my/queries`, as `/api/v1/my/views` is for a person's
  dashboards: saving needs no query to run, and the console already relays it.
- **Who may browse a model.** A read route returns a model's catalog to anyone who may query the model (Viewer and up on the Gateway), without
  connection strings or secrets; publishing and the full definition stay an administrator's or a publisher's.
- **A run record per query**: the request, its hash, the status, the warnings, the plan text, timings and the caller, **never rows**, kept 30 days, and
  the count of refusals by `unsupported` reason code (what the engine does not do yet, measured).
- **The explorer runs through one route**, `POST /api/v1/my/runs` (`{model, sql | request, parameters?, explain?, limit?}`, viewer role, as the person
  the console's token names, through the same semantic module as every protocol, so access, limits and the run record apply), behind one client
  function so a REST listener can replace it. Dashboards' widgets still run through the views module's preview.
- **The explorer's matrix and chart are the server renderer's.** The explorer does not build a matrix or a chart from rows in the browser: it asks the
  Gateway, which hands the result and a view document of the closed subset of `presentation.md` to `ViewRenderer`, the code a dashboard widget goes
  through, so the two can never disagree on a cell (totals, rollups, formats and refused encodings are the engine's). A run with `keep: true` or a
  `view` keeps its result ten minutes (32 per instance) and answers `result_id`; `POST /api/v1/my/runs/{result_id}/render` draws the kept result again
  as another view, for its owner only, running nothing; a result that is gone is `410 result_gone` and the client runs again. A refused view is a 200
  whose `rendered_view` says `failed` with the engine's errors.
- **A column the renderer cannot read does not fail the explorer**: the run answers the table with a notice `view_unavailable` naming the column and
  its type ("matrix and chart are unavailable: column X has type Y"). The client keeps no second rule set for views: its only check is that each
  required encoding slot is filled, and an engine error is shown with its code, its path and its message. A replay (`POST /api/v1/my/runs/{id}/replay`)
  takes `keep` and `view` like a run and shares its code; an administrator replaying someone else's record runs and draws with their own access.
- **The registry describes the built-in engines.** An engine a person adds without a rebuild (a Sync driver written in YAML) is outside the registry
  and shown as custom.

## What is not built

The work left is in [planning/SEMANTICS.md](../../planning/SEMANTICS.md): the Gateway reading the registry for every engine, the SQL Server leg of the mapped-column check, the form of the `semantic:` settings and the SSAS executor's hardening are its tasks. The design of MDX and XMLA for Excel PivotTables, the PostgreSQL wire protocol, Quack and Entra tokens for Power Query (low priority, owner 2026-11-09, not scheduled) is written down in its "Open designs": the MDX Excel sends translated into semantic requests with Excel's recorded traffic as the specification, XMLA over HTTPS, semantic SQL only on the PostgreSQL wire with flat member names and `pg_catalog` emulated tool by tool.
