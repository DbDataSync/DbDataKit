# What already claims the same ground as releases and deployments

**Working notes, not a design.** Nothing here is ready to build. No task or proposal comes from this file until the owner asks for one.

First pass, 2026-12-31: docs, subject files, format names and a few code declarations on `dev`. "Read" means the doc or declaration was read; nothing was run.

| New idea | What exists | Kind of clash | What the design has to do |
| --- | --- | --- | --- |
| Release (a definition of what) | The console's releases: ordered promotions (`Releases.cs`) | same name, other meaning (owner: change it) | replace it |
| | The `release/1` format: the manifest of a software upgrade (`DbDataKit.Update.Abstractions`, `docs/formats.json`) | **same format name** | name the new format something else |
| Deployment | A "deploy": one build to one server, with its record (`ConsoleDeploys`, `DeploysModule`) | same word, narrower | absorb it |
| | Lineage's "deployment graph" of a Runner group | wording | align |
| Needs and offers | `depends_on` on a definition version: a move is refused when the dependency is not active in the channel; a version can be pinned (`DefinitionPublisher`) | **second dependency system** | extend it, or replace it |
| | A definition's slots (a `semantic-model` names its data sources) and a Runner package's connection slots | already "needs" of one kind | make them one kind of parameter |
| | Build's **mapped model**: a table Build reads and does not build, declared with its columns | **already a column-level need** | a need should be declared this way |
| Compatibility | `ContractGuard` (what reads a column before it is dropped or retyped), and the console's check before `apply_plan` | part of the check | extend; one place decides what is breaking |
| | Store's expand and contract steps; "contract" also means a runtime-contract version and SANDBOX-18's job API | same word | do not call an interface a "contract" |
| Offered and shared | `access` sections and grants on data sources, app roles, service accounts | **second permission system** | express grants with these |
| Logical and physical names | Build: the model's name is its schema and table. Semantic catalog: `source: dbo.fact_sales` with `x_source`. Semantic files already bind by model name (`docs/semantic/models-and-semantic-models.md`). SEMANTICS has an open design on the catalog and semantic files | partly logical | one naming rule across Build, semantic and Store |
| | Store model instances name schemas `<model>__<instance>` | another naming scheme | fold into the deployment's rule |
| Namespace per deployment | Definitions are keyed (kind, name, channel) (`DefinitionsModule`); app instances and previews give one app several names; `bindings/1` is keyed by channel | **changes the key of almost everything** | decide before any format |
| Slim dev/test | `reads_from` (a channel reads production's binding); CHANNELS' open design; CHANNELS-4 lineage for overrides | same need, two mechanisms | one mechanism |
| Querying across tables (virtualization) | The semantic **combine** runs in DuckDB over rows fetched from each source (`docs/semantic/combine.md`); `Connections.DuckDb`; semantic SQL is a DuckDB subset; the Gateway has no PostgreSQL protocol (`pgwire`, parked in PARKED) | partial engine exists; it moves rows, it does not push joins down | decide whether virtualization extends combine |
| SQL endpoints | Arrow Flight SQL is built; PostgreSQL protocol is not. Both would show schema names to outside tools | namespace shows up here | decide the schema names a tool sees |
| Offers as documentation | Lineage nodes and `LineageIdentity.Dataset(connection, schema, table)`: identity is **physical** | logical names would split or merge nodes | lineage needs both names |

## Not yet searched

- The code behind each row, beyond the declarations named.
- Build's lowering: how hard it is to substitute physical names, and native models.
- DbDataSync: how a replication names its target tables.
- Console, Workspace and Gateway screens.
- Agent projects, knowledge, subscriptions, report catalogs, Actions.
- Flight SQL's catalog and schema listing in code.
