# Lineage across the suite

Every dependency and data flow in the suite can be traced both ways: **downstream, for impact** (what reads this column, table, measure or entity, and what breaks if it changes) and **upstream, for provenance** (where a number or a row came from). The library is `DbDataKit.Lineage` (README beside the code); the graph view's choice of library is in [lineage-graph-view.md](lineage-graph-view.md).

The first version follows these rules:

- **Best effort.** Column level wherever a product knows it, table level where column level is too complicated or unavailable. **A gap is shown as a gap, never filled by a guess.**
- Manual lineage entries, export to OpenLineage and tracing a value back from a result are later features, not built. The model maps onto OpenLineage so export is an addition, not a redesign.

## What each product contributes

| Product | What goes in the graph | Built |
| --- | --- | --- |
| DbDataBuild | the model graph; column lineage from query analysis (`QueryAnalyzer`, the same facts as the metadata documents' `columns[].lineage`); native models and copies at table level; a key edge from a surrogate key's column in its owner to each column that holds the key; semantic members bound to columns; each model as a node of the dependency graph, in the package's `nodes` section; last load of each model from the tracking tables | `BuildLineage` (design, nodes, semantic `binds`, runs) |
| DbDataSync | each replication's table mapping as `replicates` edges and column mappings as column edges, and each mapping as a node of the dependency graph: the design graph is written into the replication set's package (`lineage/design.json`) at publish and read by the Runner, and `dbdatasync lineage` builds it offline; a drain's runs are the Runner's run lineage | `SyncLineage` |
| DbDataRunner | the deployment graph of its group: package, version, channel, group, instance, runtime, and the runs that name a version; the outside systems the tasks read from and wrote to (what a task reports with `run.Lineage`, kept in the runner module's `task_lineage`): a job node under its package and an `external_system` node for each `external://<kind>/<name>` line | `RunnerDeploymentLineage`, `TaskLineageStore`, `ExternalSystemLineage` |
| DbDataGateway | its data sources and the tables they serve, with a per-table summary of reads (count, last read, readers: never per query); the semantic models it serves, their members bound to the columns they read, and `serves` edges to the model and the data source | `GatewayLineageGraph`, `GatewayLineage`, `TableReadStore` |
| DbDataStore | each model's entities as tables with their columns, a serving node for the model, written into the model's deploy package (`lineage/design.json`) and read by the Runner; what feeds an entity is shown as unknown (people and apps write it); documents, extractions and promotions are not built (the Store has none yet) | `EntityModelLineage`, `ModelDeployPackage` |
| apps, dashboards, reports | consumers with `reads` edges: a dashboard or report from the semantic model it depends on, an app instance from the tables of the Store model it is bound to (emitted by the Gateway that publishes them, one node for each channel they are published in, with the property `channel`); each semantic model, app and page (a dashboard or a report) as a node of the dependency graph, written by the Workspace's build into the version the Gateway serves ([Nodes of what a Gateway serves](#nodes-of-what-a-gateway-serves)) | `GatewayLineageGraph`, `GatewayNodes`, `GatewayDefinitionNodes` |

## The model

**Nodes** (`NodeKind`): `dataset` (a table or view, a file, a Store entity, an extracted table), `column`, `job` (a replication, a load, a copy, an extraction), `semantic_member`, `serving` (a data source, a feed, a semantic package), `consumer` (an app, a dashboard, a report, an agent action), `external_system` (a system outside the suite a task reads from or writes to: `external://<kind>/<name>`, `ExternalSystemLineage`, laid by the runner's lineage route from what tasks report; additive, written `externalsystem` on the wire like the other kinds) and `deployment` (its `deployment` property says package, version, channel, group, instance, runtime or run). A node says when its upstream is unknown (`UnknownUpstream`), so "nothing flows here" and "we do not know" are different.

**Edges** (`EdgeKind`, running upstream to downstream, each at `column` or `table` granularity, and naming the node of the definition it belongs to when its product knows it: `node`, additive on the wire): `replicates` (source to target through a Sync replication), `derives` (upstream columns to a Build model's column, with the transform as detail; a key edge, detail `key` or `key as <column>`, from a surrogate key's column in its owner to a column that holds it; table level for a native model), `copies` (a Build copy's origin to its table), `binds` (a column to a semantic measure or dimension), `serves` (a dataset or semantic model to a data source or feed), `extracts` (a document to its extracted tables), `reads` (a consumer to what it queries), `promotes` (an ad hoc table to the Store entity made from it), `deploys` (package to versions, a version to the channel that serves it, a channel to the instance that holds it, a group or runtime to its instances) and `runs` (a deployed version to a run that named it).

**Confidence**: each edge is `declared` (written in a definition), `derived` (computed, as Build's analysis does) or `observed` (seen in a run).

**Two layers.** Design lineage comes from definitions and is replaced whole when a definition changes. Run lineage (`EdgeRun`: when, outcome, rows) is attached to design edges, only along an existing design edge; its history follows the server's retention of other run detail (the `lineage` module's retention rule removes older runs). The graph refuses a missing end, a self edge and a cycle, naming them.

## Identity

The same table must be one node everywhere. `LineageIdentity.Dataset(connection, schema, table)` gives the OpenLineage-shaped `namespace` (`engine://server`) and `name` (`database.schema.table`) from a `connection/1` definition: host lower-cased, the machine's own names one, the engine's default port left out, SQL Server's `tcp:` and `host,port` read, a named instance part of the server, names folded by the dialect's case rule, a DuckDB file by its path. Columns add the column name. A connection with no login in the environment gets a placeholder host of its own name so nothing joins wrongly. The engine's default port is the registry's `DefaultPort`, which for a built-in engine is its usual port from `EnginePorts` (`DbDataKit.Dialect.Abstractions`), the one list of the engines' ports.

The suite's own objects (a served data source or semantic model, a measure, an entity model, a dashboard, a Runner's package, version, instance or task) are named by the deployment that runs or serves them, with `LineageIdentity.SuiteObject`:

- An object a project defines is `dbdatakit://<deployment>/<kind>/<project>/<name>`, such as `dbdatakit://sales-eu/build-model/sales-dw/fct_orders` or the task `dbdatakit://runner-9c4e/task/orders/pull` (the package is the task's project).
- An object of no project is `dbdatakit://<deployment>/<kind>/<name>`, such as the data source `dbdatakit://gateway-1/data-source/dwh` or the package node `dbdatakit://runner-9c4e/package/integration/orders`.
- A package holds no deployment, so it names a node of its own project as `<project>/<kind>:<name>` (`LineageIdentity.PackageReference`), such as the measure `sales-dw/semantic:retail_sales/sales.net_amount` in Build's `lineage/design.json`. When a Runner lays a channel's active version in its graph, `PackageLineage.Resolve` names each such node in the deployment that serves it.

Deployments do not exist yet, so each service group and channel is an implicit deployment (`LineageIdentity.ImplicitDeployment`). A group is named there by its instance id (`runner-<guid>`, `gateway-<guid>`), not by its name, so two Runner groups both named `main` keep their own nodes; a Runner's group and instance nodes show the name. An object that belongs to no channel is in its service group's: a Gateway's data sources and app instances, and a Runner's deployment and task nodes use the group's id alone (`dbdatakit://gateway-1/data-source/dwh`). An object of one channel is in `<group>~<channel>`: a served entity model and a served semantic model with its measures (`prod`), a dashboard or report the Gateway serves in `test` is `dbdatakit://gateway-1~test/dashboard/sales`, and a package's design lineage as the Runner's `prod` serves it names its members in `runner-9c4e~prod`. A deployment's name has no `~`, and neither does a group's or a channel's, so an implicit deployment never names a real one.

The ids of the earlier scheme, `suite://<instance>/<kind>/<name>`, are refused wherever they are read, naming the file or the record (`LineageSchemes.IsRetired`): a `package-lineage/1` file (the Runner leaves that package's lineage out and says why in `problems`), a `check/1` file's `dataset`, a knowledge item's subject, a graph kept in the `lineage` module, a task's kept lineage line (left out and named in `problems`) and a stored quality result (reading it fails, naming the check). Build the package again, or write the file again, with the new ids.

## The node description

A node is one definition: a Build model, a replication mapping, an integration task, an entity model, a semantic model, an app or a page (a dashboard or a report). Its kind is one of `NodeKinds` (`DbDataKit.Lineage`): `build-model`, `sync-mapping`, `integration-task`, `entity-model`, `semantic-model`, `app` and `page`; each kind's build and a release file take the names from there. Each kind's build works out the node's description, and the author never types it. A Runner package carries the descriptions of its definitions in the `nodes` section of its `lineage/design.json` (`package-lineage/1`, `PackageLineage.Write`, `PackageNode`). Build writes them, one per model; a Sync package one per mapping; and a Store model's deploy package one for its model. A semantic model, an app and a page are published to a Gateway group and have no Runner package: each version carries a `lineage/design.json` of its own with its one node ([Nodes of what a Gateway serves](#nodes-of-what-a-gateway-serves)).

| Field | What it holds |
| --- | --- |
| `key` | project, kind and name; the section is keyed by `<kind>:<name>` under the file's `project`, and the deployment is added where the package runs |
| `reads` | each table it reads, by its package-lineage id (`engine://@<slot>/schema.table`), with the columns it reads; each entity model it reads, as `<project>/entity-model:<name>` with its attributes; in a node published to a Gateway, each semantic model or entity model of that Gateway it reads, as `semantic-model:<name>` or `entity-model:<name>`, with the members it uses and, where the build knows them, their `types` |
| `writes` | each table it writes, by the same id, with the shape it needs: columns, their types as the target engine names them, and the key; each entity model it writes through the model's web service calls, named as it is read |
| `reports` | the job its runs are recorded under, what is expected of it (`expected_every`, `max_runtime`, `max_lag`, as `JobExpectation` has them), and the id of the `freshness` check on a table it writes; each is left out when the definition says nothing |

For example, the node of the Build model `marts.fct_events` of the package `sales`, built on the slot `sqlserver` and loaded by the refresh plan `hourly`:

```json
{
  "project": "sales",
  "nodes": {
    "build-model:marts.fct_events": {
      "reads": { "sqlserver://@sqlserver/staging.events": { "columns": ["amount", "event_id", "event_ts"] } },
      "writes": { "sqlserver://@sqlserver/marts.fct_events": { "columns": { "event_id": "bigint", "event_ts": "datetime2(6)", "amount": "decimal(14, 2)" }, "key": ["event_id"] } },
      "reports": { "job": "sqlserver-hourly" }
    }
  }
}
```

Each edge of the graph into a model's table or one of its columns names the model's node (`"node": "sales/build-model:marts.fct_events"`), so every table edge of the file is inside one node's reads and writes. A key edge names no node, since calling a key reads no table. How Build fills a node (`BuildLineage.Describe`):

- There is a node for every model the project builds and for every native model; a mapped model is a table the project reads, not a node.
- Its writes are the model's table on each connection it is built for, with the columns its file declares (a copy's are its origin's) and their types as Build's type table writes them for the connection's engine (the declared type for an engine Build does not build on), and its key: the unique key, or the grain when it has none.
- Its reads are the tables an edge into its table comes from, each with the columns the query analysis's column edges take from it. A mapped model that no column edge names, such as one a `COUNT(*)` reads, is read with all its declared columns.
- Its reports name the task of the first refresh plan that loads it (`<connection>-<plan>`, in the order connections and plans are published), that plan's `expected_every` when it declares one, and the id of the model's `freshness` check (`check/1`) when it has one.

A Sync package (`ReplicationSetPackage`) has one node for each mapping of each enabled replication, `sync-mapping:<replication>/<mapping>`, in the project named like the package. For example, the mapping `lines` of the replication `orders`, which copies two columns of `dbo.OrderLines` from the connection `crm` (SQL Server) into `public.order_lines` on the connection `dwh` (PostgreSQL):

```json
{
  "project": "sales",
  "nodes": {
    "sync-mapping:orders/lines": {
      "reads": { "sqlserver://@crm/dbo.OrderLines": { "columns": ["Id", "Note"] } },
      "writes": { "postgres://@dwh/public.order_lines": { "columns": { "id": "bigint", "note": "varchar(50)" }, "key": ["id"] } },
      "reports": { "job": "orders" }
    }
  }
}
```

- A table is named by the slot its connection becomes (`@crm`), so the Runner names it with the connection the channel binds to the slot, which is the identity a run of the task reports. A table is in the database of that connection, so the id names no database of its own.
- Its reads are each source table with the columns the mapping copies: the columns it lists, or every column of its source column cache when it lists none. A table joined by a relationship the columns use is read too, with the columns taken from it and the join keys. A source that is a hand-written query has no table in the node, since the configuration does not name the tables it reads.
- Its writes are each target table with the columns, key and types as the target engine names them, worked out from the repository as a run that creates the table would: the cached source columns read by the source's dialect and written by the target's (a column's chosen type as it is), with the columns the writer adds (`Snapshot`, `Scd2`). For a driver whose dialect is not known offline, or a type with no translation, the column takes the type the mapping's target column cache holds; a column with neither is left out.
- Its reports name the task the replication becomes (the job its runs are recorded under).
- Each edge of the mapping names its node, including the edges from a joined table.

A Store model's deploy package (`ModelDeployPackage`) has one node, `entity-model:<name>`, in the project named like the package (`model-<name>`). For example, the node of the model `sales`, with one entity `territory` that points at an entity of the model `people`:

```json
{
  "project": "model-sales",
  "nodes": {
    "entity-model:sales": {
      "reads": { "model-people/entity-model:people": { "attributes": ["person.id"] } },
      "writes": { "storage://@storage/sales.territory": { "columns": { "code": "VARCHAR(10)", "manager": "VARCHAR(20)" }, "key": ["code"] } },
      "reports": {}
    }
  }
}
```

- Its writes are the model's entity tables (`EntityModelLineage`) on the slot `storage`, with the attributes as columns and the entity's key. The tables are the model's own copy, in the schema named like the model. The package does not know which engine the slot will be bound to, so the slot's name stands for the engine in the table ids and the columns carry the types as the model declares them. The Runner names the tables with the connection the channel binds to `storage`.
- Its reads are the other entity models its references name, as `model-<name>/entity-model:<name>`, with each attribute a reference names (`<entity>.<attribute>`). A reference that names no attribute points at that model's key, which the file does not hold, so it adds none.
- Its reports are the id of the model's `freshness` check when it has one. A model has no job: people and applications write its rows.

The graph beside the node has each entity table with its columns and a serving node `model-<name>/entity-model:<name>`, which the Runner names `dbdatakit://<group>~<channel>/entity-model/model-<name>/<name>`. Each table's `serves` edge names the node.

The node names its tables and their shape. It does not list structure changes: each kind's planner works those out against the live tables. How fresh a node's data is comes from its `freshness` check: the check names its column and its `MaxAge`, and `CheckEvaluator` reads `MAX(column)`, or the last load's time when no column is named. What a node's runs report is the shared run model of `DbDataKit.Monitoring`: the last `RunRecord` and its outcome, and the `HealthFinding`s of `HealthEvaluator`.

A file whose `nodes` section is not this shape is refused, naming the file and the place, as the rest of the file is.

### Nodes of what a Gateway serves

The Workspace's build works out the node of each semantic model, app and page it publishes to a Gateway (`GatewayNodes`, `GatewayBuildNodes`), and the version carries it as `lineage/design.json`:

- A Build project's build writes one file per semantic model and per page in its models folder, under `lineage/semantic-model/<name>.json` and `lineage/page/<name>.json`. The deploy sends each as the file `lineage/design.json` of its version.
- An app project's build writes `lineage/design.json` into the built app, so it is one of the files of the app's package. The app's host serves it with the app's other files; it names only what the manifest lists.

The file is a `package-lineage/1` document with an empty graph and one node, in the project the build publishes (the project's name as a package name takes it, `sales-dw`):

- **A semantic model**, `semantic-model:<name>`, reads each table of its catalog by the data source that serves it. The data source is the model's slot, and the table id is `engine://@<data source>/schema.table` with the engine `gateway.json` gives the data source. Its columns are the physical columns its measures, its attributes and its relationships use; a table none of them uses is read with every column the catalog declares for it. A member bound through an expression that is not a column name, such as `amount - cost`, may read any column of its table, so that table is read with no columns listed. A source the model is not published over, such as an Analysis Services source, has no table in the node. The model writes nothing and reports nothing, since it is served and never run.
- **A page**, `page:<name>`, reads each semantic model its widgets query, with the members they use: the fields a widget encodes (a group's levels included), the attributes and measures its filters name, or the `measures`, `attributes` and `filters` of a request written out in the page (`ViewDefinitions.Uses`). It also reads each Store model a `store` query reads, with the `entity.column` of the columns it outputs and filters on. A widget of semantic SQL may ask for any member of its model, so that model's read lists no members. A page that does not load gets no node, and the Gateway refuses it at publish.
- **An app**, `app:<name>`, reads each semantic model and each entity model its manifest lists (`semantic`, `models`). An app of views alone (no `entry`) reads of each semantic model the members its dashboards and reports use, as a page does. An app with code may ask a listed model for any member, so its reads list none, and neither do its entity model reads, because the manifest grants an entity whole. It writes each entity model with an entity it may write or propose a change to, since both go through the model's web service calls.

A read lists the members it uses as `attributes`. A read with no members listed may use any member of the model. Where the Build project that publishes a page also builds the semantic model the page reads, the read gives each member's type under `types`, as the model's catalog declares it (`integer`, `number`, `string`, `boolean`, `date`, `datetime`). A read of a model of another project, and an app's reads, have no `types`. Every node that reads a model lists its members this way, so a release's need of the model can be the union of its readers' members.

A node published to a Gateway names what it reads of that Gateway by the definition's kind and name, `semantic-model:sales` or `entity-model:territories`, as the Gateway's registry names a dependency. A page, an app or a semantic model reads the definitions of its own channel. A semantic model's name is unique in a channel of a Gateway group, so `semantic-model:sales` names exactly one model there.

For example, the semantic model `sales` of the Build project `sales-dw`, whose measure `orders.total` (a `number`) sums `amount` of `mart.fct_orders` on the data source `warehouse` (PostgreSQL), and the dashboard `orders_overview` of the same project, whose widgets show `orders.total` by `customers.region`:

```json
{
  "project": "sales-dw",
  "nodes": {
    "semantic-model:sales": {
      "reads": { "postgres://@warehouse/mart.fct_orders": { "columns": ["amount"] } },
      "writes": {},
      "reports": {}
    }
  }
}
```

```json
{
  "project": "sales-dw",
  "nodes": {
    "page:orders_overview": {
      "reads": {
        "semantic-model:sales": {
          "attributes": ["customers.region", "orders.total"],
          "types": { "customers.region": "string", "orders.total": "number" }
        }
      },
      "writes": {},
      "reports": {}
    }
  }
}
```

And the app `orders` of the app project `orders-app`, an app with code that lists `sales` and writes the entity `territory` of the Store model `territories`:

```json
{
  "project": "orders-app",
  "nodes": {
    "app:orders": {
      "reads": { "entity-model:territories": { "attributes": [] }, "semantic-model:sales": { "attributes": [] } },
      "writes": { "entity-model:territories": {} },
      "reports": {}
    }
  }
}
```

The Gateway's lineage lists the nodes of the versions each channel serves in `definitions` (`GatewayDefinitionNodes`), as a Runner lists those of its packages. Each node is in its channel's implicit deployment, such as `dbdatakit://gateway-1a2b~prod/semantic-model/sales-dw/sales`. The Gateway names what each node names:

- A table of a slot is named by the data source of the same name (`ServingSlots.DataSourceOf`), under the identity the Gateway's graph gives that data source's tables. A slot the Gateway has no data source for is named in the definition's own scope, `engine://@<slot>@<kind>.<name>@<group>~<channel>/schema.table`, so it joins no other table, and `problems` says so.
- `semantic-model:<name>` is the semantic model of that name in the reader's channel, `dbdatakit://<group>~<channel>/semantic-model/<project>/<name>` (`LineageIdentity.SemanticModel`).
- The Gateway's graph names the semantic model it serves by the same id, with the project its version's node gives and the channel `prod` it serves from, so one model has one id in the graph and in `definitions`, and the console joins them on it. A model whose version carries no node has no project: `dbdatakit://<group>~<channel>/semantic-model/<name>`, in the graph and in every read of it alike. Such a model is one set up in the Gateway's configuration, or a version published before its build wrote a node.
- `entity-model:<name>` is the node of the model's package in production, `dbdatakit://<group>~prod/entity-model/model-<name>/<name>`, where the Gateway serves entity models.

A version published before its build wrote a node has none. A file that does not read is left out, and `problems` names the version and why.

### Nodes in the Runner's graph

The Runner's lineage lists the nodes of the versions each channel serves in `definitions`, beside the graph's tables and edges (`LineageJson.WriteDefinitions`). Each has its `id` (`dbdatakit://<group>~<channel>/<kind>/<project>/<name>`), its `project`, `kind` and `name`, and its `reads`, `writes` and `reports` as the package has them, with each table and entity model named by the id the graph gives it (`PackageLineage.ResolveNodes`). The edges keep running from table to table and name their node, so a node groups edges and adds none.

Two nodes are joined where their resolved table ids are the same, and nothing else links them. For example, the Sync package `erp-copy` writes `staging.orders` on the slot `warehouse` and the Build package `sales-dw` reads it through the same slot. With both slots bound to one connection in `prod`, the two nodes `dbdatakit://runner-9c4e~prod/sync-mapping/erp-copy/erp/orders` and `dbdatakit://runner-9c4e~prod/build-model/sales-dw/fct_orders` name one table. Bound to two connections, they name two tables and are not joined. A slot that no channel binds is said in the answer's `problems`, and its tables keep the slot's name scoped to the package and the deployment: `erp-copy` leaving `warehouse` unbound in `prod` names `postgres://@warehouse@erp-copy@runner-9c4e~prod/staging.orders`. Two packages that leave a slot of one name unbound therefore name two tables and are not joined; they join once each channel binds the slot to the same connection. A Build model that names the replication mapping writing its table (`replication: erp-copy/erp/orders`, `DbDataBuild/docs/models.md`) is joined the same way: its node reads the table through the Build connection's slot, the reference is not part of the node, and Build's `preflight` warns, naming both slots, when the channel binds them to different connections.

A package whose lineage is left out of the graph, such as one the Runner cannot read, adds no node.

## The compatibility check

A move that changes what a channel serves (a publish, an activation, a switch or a rollback of a Runner package) is checked against the nodes that read what the package writes. A column the new version no longer writes, or writes with another type, is a finding when another node reads it; each finding names the reader (its kind, name and project), the table and the column (`CompatibilityCheck`, `DbDataKit.Lineage`). A reader that lists no columns of a table reads all of it, so every changed column of that table is a finding for it. An entity-model read names `<entity>.<attribute>`, matched against the model's own node. The reader's kind does not matter: a Build model, a Sync mapping, a semantic model, an app or a page is a reader the same way. Types are compared as the nodes write them, ignoring case and spaces (`NUMERIC(18, 2)` is `numeric(18,2)`), by `TypeChanges` (`DbDataKit.Lineage`). `TypeChanges.Compatible` lists the changes of type that keep a reader working, which the check does not count and a release's list of changes does not count as breaking ([DbDataWorkspace/README.md](../DbDataWorkspace/README.md#the-list-of-changes-and-the-suggested-version)). The list is empty, so every other type is a change: `int` to `bigint` is a finding for a reader of the column. A page or an app that reads a semantic model a change breaks is a finding too, through that model (`via`, the model it reads through), for a move and for a step alike: the model's node does not say which of its members reads which column, so every node that reads the model is named.

A step that takes columns away from tables is checked the same way: Build's `apply_plan` and a Store model's contract give the columns they drop, rename away or retype (`ContractedColumn`), in place of nodes before and after. Each reader of such a column is a finding, and a reader of the Store model's attribute too. A finding holds the step until the person confirms each reader (`CompatibilityCheck.Hold`): by its node id, by `<name>@<channel>`, or by its name for every channel; a server that did not give its nodes is a line of the warning, confirmed as `server:<name>`. The confirmations are recorded where the step records them: Build's `consumers_allowed` in the apply's document, and the console's audit (`build.contract.allow_consumer`). How the console asks for each step: [publishing.md](publishing.md#a-build-plan-that-drops-a-column-a-gateway-serves).

The check only looks at what channels serve. A Workspace project is not checked while it is authored, and a Sync run that changes a target table as it provisions it does not ask the check.

For example, `erp-copy` version 2 stops copying `amount` to `staging.orders`, and `sales-dw`'s model `fct_orders` reads `amount`. Publishing version 2 to serve in `prod` is held: the Runner answers 409, code `compatibility`, with the warning "Serving this version of 'erp-copy' in 'prod' would break what other definitions read: the build-model 'fct_orders' of 'sales-dw' (dbdatakit://runner-9c4e~prod/build-model/sales-dw/fct_orders) reads 'amount' of 'dw.staging.orders', which the change removes." and the `findings`. Sent again with `confirm_compatibility: true`, it is served, and the confirmation is kept in the Runner's audit (`runner.package.compatibility`, with the findings) and in the version's note. A version 3 that drops `updated_at`, which no node reads, is served with no warning. Nothing that can work is refused: a finding holds the move until a person confirms it.

Where each move is checked:

- **On the Runner.** The Runner checks every move against the nodes of every package and channel its group serves (`RunnerCompatibility`, `DbDataKit.Runner`): before is what the channel serves now, after is the version the move serves, both resolved by the channel's bindings. A publish to serve, an activation, a switch and a rollback are held until `confirm_compatibility: true`. A publish to stage is not held: the version is stored with a hold that names what it breaks, so it waits for an administrator's activation (which is checked again) in place of activating by itself. A staged version that would activate by itself is checked again at that moment, once every runner is ready, so a reader published while it was staged holds it the same way; with no finding it activates as before. `POST /api/v1/definitions/integration/{name}/compatibility` (a viewer's) answers the same check without the move: the body names the `act` (`publish` with the `manifest` and `artifacts`, `activate`, `switch` with the `version`, `rollback`) and the `channel`, and the answer has the package's nodes `before` and `after`, the `findings` and the `problems`.
- **In the console.** A Runner group linked with Gateway groups has readers the Runner cannot see: their semantic models, apps, dashboards and reports. Before the console relays a move to such a Runner (from a screen, a deploy or a promotion), it asks the Runner's `compatibility` route what the move changes, reads the nodes each linked Gateway group serves (`GET /api/v1/lineage`, its `definitions`) through the relay as the person, and checks them (`ConsoleCompatibility`). A finding holds the move the same way; a Gateway group that does not answer is a line of the warning, not a refusal, so the person can still go ahead. Confirmed, the console keeps the confirmation in its audit (`compatibility.confirm`) and in the note of the move, and sends the move on with `confirm_compatibility: true`, so the Runner keeps its own. A console action confirms for all the moves it makes: `confirmCompatibility` in `POST /api/promotions`, `POST /api/deploys` and `POST /api/deploys/{id}/activate`, and `confirm_compatibility` of the tools `deploy_create` and `deploy_activate`.

The Runner's Packages screen shows a held move's findings in the activation, switch and rollback dialogs and the Promote dialog, with **Go ahead anyway**, which sends the move again confirmed; a staged version shows the hold it waits behind.

### Models a Gateway serves

A change to a semantic model or an entity model that a Gateway serves in `prod` is checked member by member (`GatewayModelMoves`, `MemberCompatibility`). A member is a semantic model's measure or attribute, or an entity model's `entity.column`. It counts when the new version drops it or gives it another type, and something uses it:

- **A published definition** (a page, an app or a semantic model) whose node names the member, or names no members, is a finding in `findings`, as for a column.
- **A dashboard, report or query a person saved** is counted per member. `saved_readers` has one entry for each member, with the count of each type, the list of the items and a sentence such as "'revenue' is used by 40 saved user dashboards and 3 saved queries, and the change removes it from the semantic model 'finance': ...". The sentence names the first 20 items and counts the rest. Only an administrator is told who owns each item.

The checked calls are a publish that serves, an activation, a switch, a rollback and a retirement, through the management API, the definitions API, the operations and the console. The Gateway answers 409, code `compatibility`, and changes nothing. Sent again with `confirm_compatibility: true` (`?confirm_compatibility=true` on a `DELETE`, `confirmCompatibility` in the input of `semantic-model publish`, `rollback` and `remove`), the change goes ahead and the confirmation is kept in the Gateway's audit (`management.compatibility_confirm`). A console deploy or promotion that was confirmed confirms these calls too. The Models page shows the warning with **Go ahead anyway**. A publish to stage is not checked; activating the staged version is.

The Gateway records the members when an item is saved: a dashboard's or report's are those its widgets use (`ViewDefinitions.Uses`), a query's are its attributes, measures, filter names and the attributes its parameters are for. An item whose members cannot be read from its text, such as a widget of semantic SQL, counts for every member of its model. An item saved before the Gateway recorded members is counted once it is saved again. Saved items are in no release, so they add nothing to a release's `needs`.

An item whose member is gone says so when it is opened. A dashboard or report answers with the `problem` "'revenue' of the semantic model 'finance' is gone.", which is also the refusal when it is drawn. A saved query opens with its text and the same `problem`.


## Where it lives

- **Each server owns the lineage of its own objects**, builds it from its definitions and runs, and serves it: `GET /api/v1/lineage` on a Runner (the packages it runs, with what was left out in `problems`) and on a Gateway, viewer role, in one strict wire form (`LineageJson`; a document of another shape or with an unknown kind is refused saying where). The wire carries design lineage and, optionally, `definitions` (from a Runner and a Gateway) and `runs` (the newest `EdgeRun` of each edge: `LineageJson.WriteRuns`); a Runner and a Gateway send them, the console joins them (the newest per edge) and the Lineage page marks a failed run on its line red, an overdue one amber and the others green. A run may say `late` (additive): the server worked out with the shared rule `Overdue` of `DbDataKit.Monitoring` (`LineageFreshness.Mark`, from an expectation of how often the edge runs) that the edge is overdue; a replication that loops with a frequency is late after two passes, the Gateway sends the last read of a table as a run of its `serves` edge and has no expectation.
- **The packages' design lineage on the Runner** (G18): Build and Sync have no server; the graph their servers served travels with the package. Build's `project publish`, Sync's `package publish` and a Store model's deploy package write `lineage/design.json` (`PackageLineage`, format `package-lineage/1`): Build's models, their column edges and semantic members with each table named by its slot (host `@<slot>`, since a Build project's addresses come from the logins of the environment it runs in), Sync's replications and their column edges the same way (the slot each connection becomes), a Store model's entity tables on the slot `storage`, and each definition as a node ([The node description](#the-node-description)). `dbdatasync lineage` and the Workspace's sync tools show the same replications by the identity of the repository's connections, which they have and a package does not. The Runner's `GET /api/v1/lineage` lays the file of each channel's active version beside the deployment, names a slot's tables by the connection the channel binds to the slot (`PackageLineage.Resolve`; a read slot the channel leaves unbound takes its production channel's binding, as a run does; another unbound slot is said in `problems` and its tables keep the slot's name), lists the nodes of those versions in `definitions` ([Nodes in the Runner's graph](#nodes-in-the-runners-graph)), and sends as `runs` the newest run of each task that reported writing a table (`run.Lineage`), along the edges into the table and its columns (`PackageLineage.Runs`). A package without the file (published before) shows its deployment only.
- **Commands** on the shared surface: `DbDataKit.Lineage.Cli` gives the `lineage` noun (`graph [--kind]`, `impact <node> [--depth]`, `provenance <node> [--depth]`, each with a declared schema, so also `--format json`). It is mounted on Build's server command line, the Runner's, the Gateway's (over its local channel, so the names of a table's readers are in the answer) and on Sync's command line, over the replications of its repository (offline; the runs are the running server's).
- **The Gateway's graph** (G08, G11b): a `serving` node for each data source and each served semantic model; a `serves` edge from a table to the data source that serves it (*observed* when statements read it, *derived* when a served model names it); for each measure and attribute of a served model a `semantic_member` node, a `binds` edge from the column it reads (the table, with the expression as the detail, when the catalog's column is an expression) and a `serves` edge to the model. The model is in production's implicit deployment with the project its version's node gives (`dbdatakit://<group>~prod/semantic-model/<project>/<model>`, [Nodes of what a Gateway serves](#nodes-of-what-a-gateway-serves)), and its member nodes beside it (`dbdatakit://<group>~prod/semantic/<project>/<model>/<member>`, the form Build's design lineage gives a member in a Runner's channel), so Build's node for a measure and the Gateway's are two nodes that meet on the column they are bound from, and a measure's path from the source table through the Sync replication and the Build model to the Gateway is a path of that column. A served entity model is a `serving` node named as a Runner names the node of the model's package, `dbdatakit://<group>~prod/entity-model/model-<name>/<name>` (the Gateway serves entity models from `prod`), and each entity's table `serves` it. The tables of a data source are not listed in the graph (that would read the database on every call): a data source shows the tables something read or modelled. **The run summary** of a table is on its node as properties (`reads`, `last_read`, `reader_count`, `readers` for an administrator): counted from the statement text by a scanner (`SqlTableReferences`), kept in the Gateway's state module `table_reads` as one row per table and reader (never a record per query, which belongs to the Gateway's activity), under the 30 days of run detail the Gateway keeps.
- **Queries** (`LineageQueries`): `Impact`, `Provenance` (breadth-first, by distance, bounded; `Truncated` says it stopped with more to follow), `Path` (the shortest chain, null when data does not flow that way), and the `Gaps` reached, so agents ask "what would break if I drop this column" with the same answers the console gives.
- **The console joins** (`ConsoleLineage`): `GET /api/lineage` asks every reachable Runner and Gateway through the relay as the signed-in person, keeps an answer 30 seconds (`?refresh=true` asks again), joins the graphs by identity and returns it with the `definitions` the servers sent and what each server said (its size, its problems, or why it gave none). One thing is joined by more than identity: a served entity model. A Runner that runs the model's package and a Gateway that serves the model are in different groups, so their ids differ in the group only, such as `dbdatakit://runner-9c4e~prod/entity-model/model-territories/territories` and `dbdatakit://gateway-1a2b~prod/entity-model/model-territories/territories`. Where a Runner and a Gateway name the same channel, project and model, the console shows one node under the Runner's id (the first in order when several Runner groups run the package), fed by the tables of all of them. A package published under a name other than `model-<name>` does not join. A failing server is named and left out; graphs that together would make data flow in a circle are said, not hidden. `?node=&direction=downstream|upstream&depth=` is impact or provenance across all servers.
- **Check results on the graph** (plan 23a FQ16, `LineageQuality`): `GET /api/lineage` on the console also asks the servers that evaluate checks (`ConsoleQuality`) and puts the status of a dataset's checks on its node as properties (`check_status` is the worst of `blocked`, `fail`, `error`, `pass`; `check_count`, `check_failing`, `check_blocking`, `check_blocking_ids`, `check_blocked_since`), matched by the dataset's lineage identity (a result for a dataset the graph does not have is left out). The answer's `blocks` lists, for each blocked node, its checks, since when, and what its block stops: the nodes downstream of it by the same impact walk, columns left out (a warn check stops nothing, D7). `DbDataKit.Monitoring` has the matching rule `HealthRule.CheckFailed` (`HealthEvaluator.EvaluateChecks`, over `CheckReading`; `QualityHealth.Findings(store)` reads the `quality` module with it): an error for a failing check that blocks, a warning for one that only warns or could not run.
- **Descriptions and owners on a node** (`LineageDescriptions`): a node can carry the `description` and `owner` a person wrote once in the definition, so a catalog never asks for the text twice. A node without a description has none (never an empty string), a long one is cut at 1,000 characters, and `Undescribed` lists the nodes that still need one. The emitters do not fill them yet.
- **A store** (`LineageStore`, the `lineage` state module: nodes and edges keyed by hashes of their identities, a version per owner, runs; SQLite, SQL Server, PostgreSQL) exists in the library and is tested (`Replace` changes the stored design only when it changed, `AddRun` lays a run along an edge, `PruneRuns` removes the runs older than a time, `LatestRuns` reads the newest run of each edge). No server keeps its graph there: each builds its graph on request.

## Visualizations

A line that holds key edges says so (`key`, `key as order_date_key`, or `derives (3), key` when it also holds other column edges).

The **Lineage** page of the console (`/lineage`) draws the joined graph with `LineageGraphView` in `@dbdatakit/visuals` (React Flow laid out by dagre). It starts at table level and a dataset opens to its columns; a search by name or id selects a node and marks what feeds it on one side and what it feeds on the other, with the rest dimmed. Below the graph, **Nodes** lists each definition that runs with its deployment, the job its runs are recorded under, the tables it reads with their columns, and the tables it writes with their columns, types and key. A table two nodes name is one card; with a card selected, the list holds only the nodes that read or write it, and a table in the list selects its card. Servers are listed above the graph with what they left out. Unknown upstream and table-level edges are drawn apart from known and column-level ones, and every view has a list form and the commands' JSON.

## What lineage keeps

- The run lineage of an edge is kept as long as the server keeps the run's detail; lineage has no retention setting of its own.
- The Gateway records its run lineage as one summary per served table, never per query. To see each query, read the Gateway's activity log.
- Tracing a value back from a result or a visual is not built.
- The graph view uses React Flow laid out by dagre; ELK can be loaded later if a view needs it ([lineage-graph-view.md](lineage-graph-view.md)).
