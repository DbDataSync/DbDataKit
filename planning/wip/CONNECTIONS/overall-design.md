# Releases, deployments and one dependency graph: overall design

**Draft for review. Not ready to build.** No phase, task or proposal comes from this file until the owner asks for one.

Each section says how sure it is:

- **Agreed:** the owner said so.
- **Proposed:** suggested in the discussion and not yet answered, or answered "probably".
- **Open:** no answer yet.

Names, file contents and screen messages in the examples are illustrations. No format is designed here.

## 1. Why

Agreed.

- A binding is written before the version that needs it is serving, so the old version picks it up at its next run.
- Connections that have to change together cannot be sent together.
- Several definitions and their bindings cannot be deployed as one set.
- Different features do the same job in different ways: two copy mechanisms (Build's and Sync's), several dependency systems, several meanings of "deploy".

The alert connection stays as built.

## 2. Words

| Word | Meaning | Example |
| --- | --- | --- |
| **Release** | What to run: a set of definitions, one version, and the parameters to fill | `sales 2.3.0` |
| **Deployment** | A release with every parameter filled, under a name of its own | `sales-eu`, channel `prod` |
| **Channel** | How far along something is, and nothing else | `dev`, `test`, `prod` |
| **Server group** | Where something runs | `runners-dmz` |
| **Zone** | The security zone a server group belongs to | DMZ, internal |
| **Model instance** | One named set of an entity model's data | `eu`, `team-a` |
| **App instance** | One publication of an app, with its own address and settings | `billing-eu` |
| **Need** | Something a release uses and does not carry | the `customers` model |
| **Offer** | Something a release lets other releases use | `reference-data` offers `customers` |
| **Node** | One thing in the dependency graph: a build model, a sync mapping, an integration task, an entity model | `marts.orders` |

## 3. The release

### 3.1 What it holds

Agreed: a release is the template. It says what runs. It declares one channel, the target Runner and Gateway groups, and the connections as parameters.

```yaml
# illustration: release
schema: release/1
name: sales
version: 2.3.0
includes: [models, masterdata, billing, portal]     # projects of the workspace file
targets:
  public: {kind: gateway}
  jobs:   {kind: runner}
parameters:
  warehouse: {kind: connection}
  crm:       {kind: connection}
needs:
  customers: {kind: build-model, from: reference-data@2.2.0, offer: customers, reads: [id, name, region]}
offers:
  orders: {kind: build-model, project: models, model: sales.orders, columns: [id, customer_id, total, ordered_at]}
```

A release can take definitions from several Workspace projects.

### 3.2 Version

Agreed.

- A release gets **one readable version when it is cut**, before any deployment: `sales 2.3.0`.
- The definitions inside have **no version number of their own**. A content hash identifies each one.
- Beside each hash, people see the build date and the git commit:

  ```
  marts.orders   9f3a12…   built 2026-12-30   commit 4c5e411
  ```

- The console answers "is `orders` the same in 2.2.0 and 2.3.0?" by comparing hashes.

To design: the hash today leaves out a definition's `depends_on`.

### 3.3 Suggested version and change document

Agreed: the console suggests the semantic version from the structural changes, and shows how it got there.

```
sales: suggested 3.0.0 (major), compared with 2.2.0

Change                     Impact          Why
orders.region removed      major           2 reports read it
orders.channel added       minor           new, optional
orders.total expression    you decide      3 reports read it; structure unchanged
daily_load script edited   not classified  you decide
```

- What cannot be classified is listed as such. It is never guessed.
- Choosing a lower number than suggested needs a reason, which is recorded (proposed).
- The document covers the whole release.

Proposed: it is computed on demand while the release is a draft, and committed beside the version when the release is cut. A generated file committed on a draft would go stale and cause merge conflicts.

A deployment shows a second comparison, against **what the target is running**, because a target can be several releases behind. The approver reads that one (proposed).

### 3.4 Workspaces, projects and release files

Agreed.

| Word | Meaning |
| --- | --- |
| **Workspace** | a git repository |
| **Project** | a folder in it, with a kind |
| **Draft branch** | a person's copy being edited |

A file at the root of the repository, like a .NET solution file, marks the folders that are projects. A release file in the workspace takes definitions from any project.

```yaml
# illustration: the workspace file
schema: workspace/1
projects:
  models:      {kind: build, path: models}
  replication: {kind: sync,  path: replication}
  masterdata:  {kind: store, path: masterdata}
  billing:     {kind: app,   path: apps/billing}
  portal:      {kind: app,   path: apps/portal}
releases:
  - releases/sales.release.yaml
references:                      # releases of other workspaces (section 3.7)
  reference-data: {git: "https://git.example.com/data/reference.git"}
```

- A draft branch, the history and read access belong to the whole workspace. Building stays per project.
- A reference to another workspace names a released version, never a git branch. It is either built into the release or a need that another deployment owns.
- Cutting a release commits the change list beside the version, and the console keeps a fixed bundle with the built files. The Workspace service calls no other service, so the console fetches the bundle (proposed).

### 3.5 How the files are written

Agreed, for the new formats. An existing format changes when a phase changes it anyway (proposed).

- Each file starts with `schema: name/N`.
- `kind:` says what something is. `type:` is for data types.
- Keys are `snake_case`.
- A reference's key says what it refers to (`connection:`, `deployment:`). Where several types are possible, the value is written `kind:name`, or `kind:name@version`, as definitions write their dependencies today.

`kind:` takes one of two lists, by where it stands (proposed):

| Where | Says what | Values |
| --- | --- | --- |
| a project, in the workspace file | what the folder holds | `build`, `sync`, `store`, `integration`, `app`, `agent`, `action`, as project kinds are named today |
| a need, an offer, a node | what one thing inside a project is | `build-model`, `sync-mapping`, `entity-model`, `semantic-model`, `integration-task`, `app` |

A release's `includes:` names projects, so it repeats no kind.

Names:

1. **Names are keys** when they must be unique within the section and order does not matter. Otherwise the section is a list with `name:`.
2. **One level, one meaning.** Under a section such as `parameters:`, every key is a name, and inside each entry every key is a fixed property. A key such as `default` or `"*"` is allowed where its entry has the same properties and meaning as any other and is only applied differently.
3. **A section either declares or refers.** In a release its keys introduce names. The section of the same name in a deployment refers to them.
4. **A repeated key is an error.**

These rules belong in `docs/formats.md`, which today covers versions only.

### 3.6 What it replaces

Agreed: "release" stops meaning an ordered list of promotions.

Agreed preference: the software upgrade format `release/1` is renamed `dbdatakit-release/1`, so that `release` is free. `release-images` and `release-trust` take the same prefix. An installed suite looks for the old name, so it needs one manual upgrade, or both files are published for one release (open).

`dbdatakit-release` stays a separate format from `downloaded-dependencies/1`: one says what we published, the other what a package build fetches. They should share words (`platform` against `rid`) and the code that downloads, checks and unpacks.

### 3.7 References to another workspace

Proposed.

A reference names a **workspace**, and needs no published address. Most workspaces live only in the Workspace service.

```yaml
# illustration: in the workspace file
references:
  reference-data: {workspace: reference-data}       # on this Workspace server
  vendor-models:  {git: "ssh://git@git.internal/data/vendor.git", credential: "vault:git/vendor#token"}
```

| The other workspace | How it is referenced | Who may |
| --- | --- | --- |
| on the same Workspace server | by its name; the server reads the repository on its own disk | a person with the viewer role on it |
| in a git repository hosted elsewhere | by that repository's address, internal or public, over HTTPS or SSH as the Workspace supports | whoever the login allows |
| on another Workspace server, with no git remote | not supported; give it a remote | |

- **Cutting a release tags the commit** `release/<name>/<version>`, such as `release/reference-data/2.2.0`. For a workspace that follows a git remote, the tag is pushed there.
- **A lock file records the commit and content hash** found the first time. A tag that has moved since then fails with a message.
- **For a need**, only the offers committed at the tag are read: names, kinds and columns.
- **For definitions built into your release**, the source at the tag is read and built.
- The Workspace service calls no other service for any of this.

## 4. The deployment

### 4.1 What it is

Agreed: a deployment has the release's structure with every parameter filled. It says where.

```yaml
# illustration: deployment
schema: deployment/1
name: sales-eu
release: sales@2.3.0
channel: prod
targets:
  public: {group: gateway-dmz}
  jobs:   {group: runners-internal}
parameters:
  warehouse: {connection: sql-prod-eu}
  crm:       {connection: crm-eu}
needs:
  customers: {deployment: reference-data-eu}
includes:
  masterdata: {instances: {ledger: [eu]}}      # ledger is an entity model of this store project
```

Agreed: one channel for the whole deployment. Its parts can go to groups in different zones.

### 4.2 Everyday operations

| Operation | What happens |
| --- | --- |
| **Promote** | A deployment of the same release in another channel, with other values |
| **Upgrade** | The deployment moves to a newer release |
| **Cut over** | A new revision of the deployment with a connection changed, applied to every slot at once |
| **Roll back** | The previous revision is deployed again |

- A new deployment starts from the last one in that channel and group, so only what differs is typed (proposed).
- Deploying one definition creates a one-item deployment, so there is one path underneath (proposed).

### 4.3 Approval and what is kept

Agreed: **approval sits on the deployment.** Approving a release, if ever added, would only say its contents are fit to ship.

Agreed: a deployment **keeps a copy of what it sent**, including each connection definition. Rolling back then does not pick up later edits. Secret values stay in the vault, so a password can rotate without a deployment.

### 4.4 Switching

Agreed. **The requirement is that connections never mismatch:** slots that change together never run as a mix of old and new.

- A run or a request takes all its connections from one revision of the deployment, chosen when it starts.
- Every target group ends on the same revision. If a group cannot switch, the groups already switched go back.

Agreed, and not a hard requirement: every group prepares while the old release serves, new runs are held, all groups switch, then runs resume. Groups switch moments apart, not at one instant.

Table changes made while preparing are not undone by a failed switch or a rollback, so they need to be additive until the switch (the expand step, then the contract step).

## 5. Channels, zones and instances

Agreed: three separate questions, three separate answers.

| Question | Answered by |
| --- | --- |
| How far along is it? | the channel |
| Where does it run? | the server group, which belongs to a zone |
| Whose data is it? | the model instance |

A channel name never carries a zone, region or customer. The publishing docs' example channels `live-eu` and `test-us` would change.

## 6. Names inside a server group

Agreed: **each deployment is its own namespace** in a server group.

Agreed requirement behind it: `eu` and `us` run on the same server groups and may be on different releases.

| Deployment | Channel | Release | The model is |
| --- | --- | --- | --- |
| `sales-eu` | `prod` | 2.4.0 | `sales-eu` / `ledger` |
| `sales-us` | `prod` | 2.3.0 | `sales-us` / `ledger` |
| `sales-test` | `test` | 2.5.0 | `sales-test` / `ledger` |

- Nothing inside a release is renamed: a report that reads `ledger` gets its own deployment's `ledger`. Renaming would also break publisher signatures.
- From outside, a caller says which deployment: in URLs, SQL schema names and agent tools.
- Cost: definitions are served by kind, name and channel today, so this changes how Gateways and Runners identify almost everything. Each deployment loads its own copy.

Agreed: **one instance of each definition per deployment.** An app per team is a deployment per team. A suite of apps is one release holding several apps and a portal or navigation set, so no new layer of app authoring is needed. The one exception is section 11.

## 7. Dependencies between releases

This is a dependency system. Permissions are a separate matter and are not designed here.

### 7.1 Needs and offers

Agreed.

- The **release** says what can be shared.
- The **deployment** fills each need by naming the deployment that owns it.
- A need can be filled two ways: by **another deployment** that owns it (shared), or by a **definition the deployment supplies** (owned).

```
sales-eu        needs customers  ->  reference-data-eu   (shared)
sales-sandbox   needs customers  ->  its own definition  (owned)
```

**Words.** The **owning deployment** has the shared model and keeps its data (`reference-data-eu`, with `customers`). A **dependent deployment** uses it (`sales-eu`).

Agreed: **dependents follow the owner.** When the owning deployment's connection changes, every dependent deployment moves in the same switch. If one cannot reach the new place, the change is refused.

### 7.2 Compatibility

Agreed.

Compatible means **everything the dependent deployment reads is still there, with a type that still works.** Version numbers do not decide it.

- `sales` was built against `reference-data 2.2.0` and reads `id`, `name`, `region`.
- `reference-data 3.0.0` removes `fax`. `sales` still works.
- `reference-data 4.0.0` removes `region`. The console refuses the upgrade while `sales-eu` depends on it.

The check runs both ways: deploying a dependent deployment against what the owning deployment runs, and upgrading an owning deployment against every dependent deployment. If two consumers need incompatible shapes, the owning side runs as two deployments. A column that keeps its name and type and **changes meaning** is not detected.

Build's mapped models already declare a table's columns, so a need is written that way.

**Table parameters.** Agreed direction: where an integration depends on a table's structure, the parameter's type is that structure. The deployment fills it with a connection and a table name, and it is checked like any need.

```yaml
# illustration: in the integration project
slots:
  orders:
    kind: table
    access: write
    columns:
      id:         {type: bigint}
      total:      {type: "decimal(12,2)"}
      ordered_at: {type: timestamp}
# in the deployment
parameters:
  orders: {connection: warehouse, table: staging.orders}
```

The table can belong to another deployment or be one nobody here owns. The structure also gives the integration's node its reads, writes and lineage.

### 7.3 Writing to a shared model

Agreed: a dependent deployment writes through the shared definition and its web service calls, so the owner's rules and history apply. It does not write through its own definitions.

Said by the owner, for the permission design: binding a need with writes enabled is the act that approves the access. Open for that design: who may do it.

### 7.4 Lineage and integrity

Agreed: both matter. Proposed: lineage crosses deployments, and integrity checks repeat on a schedule, because a table or view can be changed directly.

## 8. Logical and physical names

Agreed.

- A definition uses a **logical name**. The deployment decides the **physical** one.
- Physical names are **filled in during deployment, never while running**, so the SQL that was approved is the SQL that runs.
- Semantic models with database views or synonyms may be the way, where the semantic models do not already cover it.

```
logical:   sales.orders
sales-eu:  sales_eu.orders
sales-us:  sales_us.orders
```

Today semantic models give dimensions and measures logical names, and a table is still named literally (`dbo.fact_sales`). A build model's name is its schema and table.

Proposed:

- Semantic models name the model, and Build substitutes the physical name when it plans.
- Native SQL runs as written, so it needs a placeholder for a name.
- Views and synonyms give outside readers a stable name. PostgreSQL has views and no synonyms.
- Flight SQL, and a PostgreSQL endpoint if built, need a stated rule for the schema names a tool sees.

Noted for the permission work: the Gateway refuses pass-through SQL that names a protected table, and a view over that table gets past the check.

Tables that record progress are not barriers. Each needs a scoped name or a column: Sync's position log and trigger tables, Build's tracking tables, staging tables and apply lock, and Runner checkpoints. Example: `eu` and `us` reading one source into one database would otherwise share a position row, and one could make the other skip changes.

## 9. Model instances

### 9.1 Rules

Agreed.

- Isolation decides the rule, so it is the same for `schema`, `connection` and `column`.
- **Every instance is named in the deployment, for its channel.**
- **Its data is separate per channel.** A binding can change that on purpose.

| Storage | What a deployment supplies |
| --- | --- |
| `schema` | a connection and instance names (`ledger__eu`) |
| `connection` | each instance and its connection |
| `column` | the instance name its rows carry |

Because a Store model in two channels would produce the same table names, only the connection separates them. Before approval, the console checks whether another channel already uses the same database and schema (proposed).

### 9.2 Shared definitions

Agreed: **one shared deployment owns the tables.** Another deployment reaches them through the shared definition, under an instance name it supplies. The name implies no ownership.

```
portal          owns entity model  team-tasks   (column instances)
team-a deploy   needs team-tasks, instance name "a"
team-b deploy   needs team-tasks, instance name "b"
```

Agreed: warnings are the default, shown before approval:

> Instance `a` of `team-tasks` is already used by `team-a` in `prod`. Deploying shares its data.

> No deployment uses instance `c`, and rows exist under it. This deployment will see them.

The approver confirms, and the confirmation is recorded, so the same deployment is not asked again until something changes. A later version may let a shared definition restrict names: a pattern, a fixed list, or a single deployment for each name.

The console warns and does not refuse, because sharing can be intended. It cannot see a caller that writes through the API with a name of its own.

### 9.3 What a deployment does to instances

Proposed.

| Instance | Effect |
| --- | --- |
| New | its tables are created |
| Existing | migrated; preflight and the change list report each one |
| Dropped from the deployment | stops being served; its data is never deleted |
| Connection changed | points at different data; nothing is moved |

`column` differs: one table change reaches every instance, a failed migration affects all of them, and it has no foreign keys. It stays unless that causes problems.

Today a Gateway serves only a model's `default` copy, and a model with instances cannot be published to a group.

## 10. Apps

Agreed.

**A deployment creates its app instances.** The release holds the app; the deployment supplies what differs.

```yaml
# illustration: deployment
schema: deployment/1
name: team-a
release: team-tasks-app@1.2.0
channel: prod
includes:
  tasks: {title: Team A tasks, settings: {theme: blue}}
needs:
  portal:     {deployment: portal-prod}
  team-tasks: {deployment: portal-prod, instance: a}
```

- **Identity**, what other things refer to: the deployment and app names, `team-a` / `tasks`.
- **Default address:** `/-/apps/team-a/tasks/`, from the identity by that one rule. Nothing else is mapped implicitly.
- **Host name:** a subdomain or domain exists only where an administrator sets it.
- An app changes only when its deployment does.
- An app per team is a deployment per team into a portal. Shared data comes from the portal's deployment.
- Previews stay outside deployments: short-lived copies for trying a draft branch.
- An administrator sets host names, such as `tasks.example.com` pointing to `team-a` / `tasks`. A release cannot claim one.
- Approving a trusted app's exact code is part of approving the deployment, so there is one approval. The approver needs the right to trust the app.

Today releases move neither app instances nor app approvals, an app deploy goes straight to production, and an unpinned instance moves as soon as an app is published.

## 11. Several sources in one deployment

Agreed in outline, for a later phase: a connection parameter can take a **list**, for one pipeline run against many sources, such as the databases of 40 physical sites.

```yaml
# illustration: in the deployment
parameters:
  site:                        # one database at each physical location
    sources:
      s001: {connection: site-001}
      s002: {connection: site-002}
```

- A **distinguishing column** holds the instance name, and is part of the key.
- **Columns are bound at deployment.** The preflight reads each source once and records how every column is filled. Running never polls metadata or guesses.
- **Optional columns** are declared with a default, so a source that lacks a new column, or removed one, still works.
- A source that later drops a required column fails alone; it is re-bound with approval. A new column is ignored until a re-bind.
- Early phases use single connections and column binding, and keys and progress allow for a source name from the start. A deployment per source works meanwhile.

## 12. Structure changes and data changes

Agreed, for the whole suite: a deployment **determines** what structural change is required. A back fill or reload is only **recommended**. Changing a column's expression never reprocesses a table's history by itself.

| Change | Structure | Existing data |
| --- | --- | --- |
| Column added | required | back fill recommended |
| Column type changed | required | reload recommended where it cannot convert in place |
| Column expression changed | none | back fill recommended; nothing runs |

- A person chooses a data action and its range, and approves it (proposed).
- A skipped back fill is recorded, so a reader can see the history is mixed and from when (proposed).
- Rolling back restores the old expression and does not recalculate rows written since.

## 13. One dependency graph

Agreed: **one graph, and several ways of running a node.**

| Node | How it runs | Lineage |
| --- | --- | --- |
| Build model | SQL in the database | worked out from the SQL |
| Sync mapping | Sync's readers and writers | from its mappings |
| Integration task | the author's code, sandboxed | what it declares |
| Entity model | served by the Gateway, written by people | a source for others |

Every node says what it **reads**, what it **writes**, what **structural change** a deployment needs, and its **status**. That gives one lineage, one schedule, one change list and one monitoring view.

This description is designed first, with all four kinds in mind. Kinds then move in phase by phase, and integrations and entity models can come last without changing earlier work.

### 13.1 Status and freshness

Agreed.

- Every node reports when it ran and how it ended.
- A continuous node also reports that it is alive and how far behind it is.
- A node may report a **max value of its data**, as freshness.

```
load_orders (integration)   ran 2026-12-31 02:00   data up to 2026-12-30 23:41
copy orders (continuous)    alive, 4 s behind      data up to 2026-12-31 10:15:07
marts.orders (build)        ran 2026-12-31 03:00   data up to 2026-12-30 23:41
```

The third line, a model taking its inputs' freshness, is proposed.

## 14. Build and Sync

Agreed. Sync stays a project type, with one copy definition and one editor: its own. **Build's copy steps are removed**, and a Build project refers to Sync mappings.

```yaml
# illustration: a file of the build project, in place of a copy step
name: staging.orders
kind: sync-mapping
project: replication             # a sync project of the same workspace
mapping: pos-orders
```

- The reference names **one mapping**, not a whole replication.
- **Scheduled mapping:** the build runs it at its place in the dependency order and waits. A failure stops what depends on it.
- **Continuous mapping:** the build depends on it and does not run it. It reads what has arrived and reports how fresh it is.
- No consistent view across tables is promised. A run that needs exact timing uses a scheduled mapping and leaves continuous items out. A consistent commit on the target, or pausing replication at a target time, would be later features.
- Build stays batch. Continuous transforms would be a later design of their own.
- Connections and drivers are handled one way, using the shared code.

### 14.1 What has to be built or checked

| Need | Today |
| --- | --- |
| Run one mapping as a step inside a build's order | the Runner can only start a whole task after another ends |
| Many sources into one table, with a column saying whose rows are whose | Build's `slice`; Sync's file format allows several sources, not confirmed to run |
| One source to several targets, in parallel | not confirmed |
| Skip or fill a source that does not match | Build's `on_mismatch`; section 11 |
| Read from DuckDB files, ODBC and Arrow Flight | Build copies do; Sync's readers not checked |

Proposed: progress is kept for each source and target pair, so one failure does not stop the rest.

### 14.2 Order

To settle with the phases. Once Sync has these, nothing is lost. Removing Build's copy first is an acceptable loss for a short period (owner); a whole Sync task can run before a build in the meantime.

## 15. Slim dev and test environments

Agreed: start with limits and loosen them later.

- PostgreSQL: one database. SQL Server: one server.
- A test deployment builds what changed and reads the rest from the `prod` deployment. This is a need filled by another deployment.

```
sales-test:  marts.orders (changed)     built in test
             marts.customers (same)     read from sales-prod
```

The open design in `planning/CHANNELS.md` recommends copying into a second database. A one-database limit points to schemas side by side, which needs section 8.

Data virtualization could remove the limits later. Semantic queries already combine results from several sources in DuckDB by fetching rows. No task for virtualized SQL over tables was found.

## 16. Existing rules that change

Agreed: any of these may change. The list is in `overlap-map.md`. The main ones:

- Build: no automatic change categorization (kept in the sense of section 12), names are not parameters, no cross-project dependencies, never join across connections.
- Entity models are served from production only, so a test app can write production data. This conflicts with section 9.
- Data source grants travel inside the definition. For the permission design.
- Seeds are the same in every channel and own their table.

## 17. Open questions

1. Whether Build's copy is removed before Sync has all of its features (section 14.2).
2. App instances: how roles follow the new names, and which deployment a task started by an app runs in.
3. Which of today's approvals the deployment approval absorbs: releases, trusted code, app bytes, Build plan, Store contract, action grants. Statements depend on the live target, so they cannot all be approved when a release is cut.
4. Permissions, as a design of its own.
5. What follows names that change: subscriptions, knowledge subjects, roles, the console's Deployments screen.
6. Agent model bindings and the evaluation gate as parameters and checks.
7. Seeds and sample data as deployment parameters.

## 18. How the work goes

Agreed.

1. Settle the overall direction (this document).
2. Lay out high-level phases, in order, without tasks.
3. Before starting, rewrite or remove existing tasks that conflict or overlap, and decide what to fix at once.
4. For one phase at a time: write its tasks, implement, then reassess before the next.

## 19. Related working notes

- `deployment-inventory.md`: how deploys, releases, bindings and instances work today.
- `overlap-map.md`: what already claims the same ground, and faults noticed.
- `open-decisions.md`: choices from earlier merged work that wait for the owner.
- `design-discussion.md`: the running record.
- `phases.md`: the proposed phases and the existing work they touch.
