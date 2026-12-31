# RELEASES: releases, deployments and one dependency system

**Open design. No tasks, and nothing here is ready to build.** A requirement marked **added** has not been shown to the owner; treat it, like
**proposed**, as unsettled. **Open** has no answer.

## Goal

A set of definitions and their connections is deployed as one unit, the same release can run as several deployments, and releases depend on each
other's models safely. Each of these has one definition and one code path, in place of the several the suite has today.

## What exists today

- A binding (a slot to a connection, per channel) is written before the version that needs it serves, so the serving version picks it up at its next run.
- No operation moves several definitions and their connections as one. The console's releases are an ordered list of promotions that stops at the
  first failure and carries no bindings (`ConsoleReleases`).
- A Build project's copy steps and Sync's replications are two ways to copy data.
- Dependencies are declared in several ways: `depends_on` with an exact version, Build's mapped models, the slots of packages and app manifests.
- "Release" also names the software upgrade format `release/1`.

## Design

Each requirement is **agreed** by the owner, **proposed** in discussion and not answered, **added** while specifying, or **open**.

### Goals

| # | Status | Requirement |
| --- | --- | --- |
| G1 | agreed | A set of definitions and their connection bindings is deployed as one unit. A binding never takes effect for a version it was not deployed with. |
| G2 | agreed | Slots that change together never run as a mix of old and new connections. |
| G3 | agreed | One release can be deployed several times on the same server groups, each deployment on its own version. |
| G4 | agreed | Releases can depend on each other's models and tables, and a change that would break a dependant is refused. |
| G5 | agreed | One definition and one code path for each concept: one copy mechanism, one dependency system, one meaning of "release" and of "deploy". |
| G6 | agreed | Existing designs may change, including Build's rules. The suite is before its first stable release, so no compatibility is kept. |

Not goals now: a permission design (its own later design), a consistent view across continuous copies, continuous transforms, pausing
replication at a target time, and data virtualization.

In a dependency, the **owning deployment** has the shared model and keeps its data, such as `reference-data-eu` with `customers`. A
**dependent deployment** uses it, such as `sales-eu`.

### Examples

These are illustrations; no format is designed.

A release:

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

The workspace file:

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
references:                      # releases of other workspaces (see "References to another workspace")
  reference-data: {git: "https://git.example.com/data/reference.git"}
```

A deployment of the release:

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

### Concepts and identity

| # | Status | Requirement |
| --- | --- | --- |
| C1 | agreed | A **workspace** is a git repository. A **project** is a folder in it with a kind. A **draft branch** is a person's copy being edited. |
| C2 | agreed | A **release** is a set of definitions under one version, with the parameters to fill: one channel, target server groups, connections, needs. |
| C3 | agreed | A **deployment** is a release with every parameter filled, under its own name. It says where; the release says what. |
| C4 | agreed | A **channel** says how far along something is. A **server group** says where it runs and belongs to a zone. A **model instance** says whose data it is. A channel name carries no zone, region or customer. |
| C5 | agreed | Each deployment is its own namespace in a server group. Definitions inside a release are not renamed. |
| C6 | agreed | One instance of each definition per deployment. Model instances and lists of sources are the ways to have several sets of data. |
| C7 | added | A deployment name is unique in the install. Its channel does not change; promoting makes a different deployment. |
| C8 | added | A deployment has numbered **revisions**. Upgrading, changing a connection and rolling back each make a new revision; rolling back copies an earlier one. |

#### Keys (all added, except where C5 and C6 give them)

| What | Identified by |
| --- | --- |
| A workspace | its name on the Workspace server |
| A project | workspace and project name |
| A release | workspace, release name, version; written `workspace/release@version` where the workspace differs |
| A definition in a release | project, kind and name, with its content hash |
| A definition being served | deployment, project, kind and name |
| A dependency graph node | deployment, project, kind and name |
| Progress (Sync position log, trigger tables, PostgreSQL replication slots, Build tracking and staging tables, apply lock, Runner checkpoints) | today's key plus the deployment name and the identity of the server it was read from; with a list of sources, plus the source name |

Added: a deployment name is lowercase letters, digits and hyphens, at most 40 characters. A console that manages several Workspace servers must give each
workspace a name that is unique in the install.

### Workspaces and releases

| # | Status | Requirement |
| --- | --- | --- |
| W1 | agreed | A workspace file at the repository root names the projects: name, kind, path. Project kinds are `build`, `sync`, `store`, `integration`, `app`, `agent`, `action`. |
| W2 | agreed | A draft branch, history and read access belong to the whole workspace. Building is per project. |
| R1 | agreed | A release file in a workspace names the projects it includes and declares targets, parameters, needs and offers. |
| R2 | agreed | A release gets one readable semantic version when it is **cut**, before any deployment. Its definitions have no version number of their own; a content hash identifies each, shown with build date and git commit. |
| R3 | proposed | The definition hash covers `depends_on`; today it does not. |
| R4 | agreed | The console suggests the version from structural changes and shows each change, its impact and the reason. What cannot be classified is listed as such. |
| R5 | proposed | A lower version than suggested needs a recorded reason. |
| R6 | added | The change list is computed on demand while drafting. Cutting stores it with the tag and the bundle and needs no commit, because a workspace that follows a remote changes only by pull request. |
| R7 | proposed | Cutting produces a fixed bundle with the built files, kept by the console. The Workspace service calls no other service, so the console fetches the bundle. |
| R8 | added | A release is cut only from merged content, which the Workspace builds for the cut, and a version that exists is never cut again. |
| R9 | agreed | Today's console releases (an ordered list of promotions) are replaced. |
| R10 | agreed | The software upgrade format `release/1` is renamed `dbdatakit-release/1`; `release-images` and `release-trust` take the same prefix. |

#### References to another workspace (all proposed)

- A workspace file's `references:` names each referenced workspace: by name on the same Workspace server (the person needs the viewer role on
  it), or by git address and a `vault:` credential when it is hosted elsewhere. A workspace on another Workspace server with no git remote cannot
  be referenced.
- Cutting tags the commit `release/<name>/<version>` and pushes the tag when the workspace follows a remote. A lock file records the commit and
  content hash; a moved tag fails.
- For a need, only the offers committed at the tag are read. For definitions built into the release, the source at the tag is built.

### File formats

| # | Status | Requirement |
| --- | --- | --- |
| F1 | agreed | New formats start with `schema: name/N`; `kind:` says what something is and `type:` is for data types; keys are `snake_case`. |
| F2 | agreed | Names are keys where they are unique in the section and order does not matter; otherwise a list with `name:`. Under a section, every key is a name and every key inside an entry is a fixed property. `default` and `"*"` are allowed as ordinary entries. |
| F3 | agreed | A section declares (release) or refers (deployment). A repeated key is an error. References name their type by the key, or as `kind:name` and `kind:name@version`. |
| F4 | proposed | `kind:` of a project is a project kind (W1). `kind:` of a need, offer or node is `build-model`, `sync-mapping`, `entity-model`, `semantic-model`, `integration-task` or `app`; of a target, `gateway` or `runner`; of a parameter, `connection` or `table`. |
| F7 | added | A plain list of references is allowed where nothing hangs on the entry, such as a release's `includes`. A build file of kind `sync-mapping` is a build model file and keeps that format's version line. Each new format is listed as open, and versioned from 1, until the owner marks it stable. |
| F5 | agreed | Each format is listed in `docs/formats.json`, and each has an editor screen or a stated reason for none (repository rules). |
| F6 | agreed | A deployment is kept in the console's configuration repository and edited through a console screen. |

Fields (added, from the examples; no format is designed):

| File | Sections |
| --- | --- |
| `workspace/1` | `projects` (name: kind, path), `releases` (paths), `references` (name: workspace, or git and credential) |
| `release/1` | `name`, `version`, `includes` (project names), `targets` (name: kind `gateway` or `runner`), `parameters` (name: kind `connection` or `table`), `needs` (name: kind, from, offer, reads), `offers` (name: kind, project, model, columns) |
| `deployment/1` | `name`, `release`, `channel`, `targets` (group), `parameters` (connection; table; sources), `needs` (deployment), `includes` (per project: instances, app title and settings) |

### Deployments

| # | Status | Requirement |
| --- | --- | --- |
| D1 | agreed | Approval is on the deployment. |
| D2 | agreed | A deployment keeps a copy of what it sent, connection definitions included. Secret values stay in the vault. |
| D13 | agreed | A connection file on a Runner with the same name as one a deployment sends does not override it: the deployment is refused and says why. The console's configuration is authoritative. |
| D14 | added | A Runner keeps connection copies for each deployment and revision. A changed login uses a new vault path, so an earlier revision keeps its own. |
| D15 | added | A parameter may take a different value for each target group, because zones have their own vaults and a read login differs from a write login. |
| D16 | added | A deployment may set each task's schedule and inputs, so two deployments of one release need not run at the same time. |
| D17 | added | Until the permission design, approving a deployment needs the administrator role on every target group. |
| D3 | agreed | A run or a request takes all its connections from one revision, chosen when it starts. |
| D4 | agreed | Every target group ends on the same revision; if one cannot switch, those switched go back. |
| D5 | agreed, not a hard requirement | Every group prepares while the old revision serves; new runs are held; all groups switch; runs resume. Groups switch moments apart. |
| D6 | agreed | Table changes made while preparing are not undone, so they are additive until the switch (expand, then contract). |
| D7 | proposed | A new deployment starts from the last one in that channel and group. Deploying one definition makes a one-item deployment. |
| D8 | proposed | The approver reads a second comparison, against what the target is running. |
| D9 | added | Revision states: `draft`, `approved`, `preparing`, `switching`, `reverting`, `stuck`, `active`, `failed`, `superseded`. A failed revision leaves the previous one active. |
| D10 | added | A preflight runs for every target during preparing, in every channel. An error stops the revision until the approver confirms it. |
| D11 | added | Retiring a deployment stops serving and scheduling it. Its data is never deleted. Objects it made on a source (replication slots, triggers, change tables) are listed, and their removal is offered as statements to approve. |
| D18 | added | The console records each step of a switch and resumes after a restart. A prepared group keeps new runs held until the console tells it to switch or abandon, or an administrator abandons on that group; a hold never expires into a mix. |
| D19 | added | Continuous mappings stop at a batch boundary for a switch. A run that outlasts the time limit abandons the switch, and writes to shared models are held until every group has switched. |
| D12 | open | Which of today's approvals the deployment approval absorbs: releases, trusted code, app bytes, Build plan digest, Store contract plan, action grants. Some statements depend on the live target and cannot be approved at the cut. |

### Dependencies

| # | Status | Requirement |
| --- | --- | --- |
| P1 | agreed | The release says what can be shared (offers) and what it needs. The deployment fills each need: another deployment (shared), or a definition the deployment supplies (owned). |
| P8 | agreed | **Dependents follow the owner.** When the owning deployment changes where a shared model is (connection, database, schema or instance), every dependent deployment moves in the same switch. If one cannot reach the new place, the change is refused. |
| P2 | agreed | Compatible means everything the dependent deployment reads is still there with a type that still works. Versions do not decide. |
| P3 | agreed | Checked both ways: deploying a dependent deployment, and upgrading an owning deployment against every dependent deployment. |
| P9 | agreed | An administrator may confirm a change past a broken dependency, such as a rollback in an incident; the affected dependents are listed and the confirmation recorded. A rollback drops no column (D6). A column the earlier release does not fill is kept in its table with no new values. |
| P10 | open | What a view, a semantic model or a table rebuilt whole keeps of a column the earlier release does not have. |
| P4 | agreed | Where an integration depends on a table's structure, the parameter's kind is that structure; the deployment fills a connection and a table name, and it is checked like a need. |
| P5 | agreed | A dependent deployment writes to a shared model through the shared definition and its web service calls. Binding a need with writes enabled is the act that approves access; who may do that belongs to the permission design. |
| P6 | proposed | Lineage crosses deployments. Integrity checks repeat on a schedule. |
| P11 | agreed | A replication whose source or target server changes stops and asks: **continue** or **reload**, chosen for each mapping. |
| P7 | added | An owning deployment cannot be retired, or lose an offer, while a dependent deployment needs it. |

### Names and instances

| # | Status | Requirement |
| --- | --- | --- |
| N1 | agreed | A definition uses a logical name. The deployment decides the physical name, filled in during deployment, never while running. |
| N2 | agreed | Semantic models, with database views or synonyms, may be the way where they do not already cover it. |
| N3 | proposed | Semantic models name the model; Build substitutes the physical name when it plans; native SQL uses a placeholder. |
| N4 | added | The approver sees the result with physical names filled in. Its signature covers the deployment, the revision and `depends_on`. |
| N5 | open | Which service fills the names in and signs the result. |
| I1 | agreed | Every model instance is named in the deployment, for its channel, and its data is separate per channel unless a binding changes that. |
| I2 | agreed | Shared tables (`column` mode) are owned by one shared deployment. Another deployment supplies an instance name, which implies no ownership. |
| I3 | agreed | The console warns, and records the confirmation, when an instance name is already used or has rows and no user. |
| I4 | proposed | A new instance gets tables; an existing one is migrated; a dropped one stops being served and keeps its data; a changed connection moves nothing. |

### Apps

| # | Status | Requirement |
| --- | --- | --- |
| A1 | agreed | A deployment creates its app instances and supplies their title and settings. An app changes only when its deployment does. |
| A2 | agreed | Default address `/-/apps/<deployment>/<app>/`. A subdomain or domain exists only where an administrator sets it. |
| A3 | agreed | Previews stay outside deployments. Approving a trusted app's exact code is part of approving the deployment. |
| A4 | open | How app roles follow the new names, and which deployment a task started by an app runs in. |

### Build and Sync

| # | Status | Requirement |
| --- | --- | --- |
| B1 | agreed | Sync stays a project kind with its own copy definition and editor. Build's copy steps are removed; a build file of kind `sync-mapping` refers to one mapping of a sync project of the same workspace. |
| B2 | agreed | A scheduled mapping runs at its place in the build's dependency order and a failure stops what depends on it. A continuous mapping is depended on and not run. |
| B3 | agreed | Build stays batch. |
| B4 | agreed | Sync gains many sources into one table (with a column saying whose rows are whose), one source to several targets, skip or fill for a source that does not match, and Build copy's readers. Removing Build's copy before Sync has all of these is acceptable for a short period. |
| B5 | agreed | Build and Sync use the shared connection and driver code. |
| B6 | proposed | Progress is kept for each source and target pair. |
| B7 | agreed, a later phase | A connection parameter can take a list of sources in one deployment, each with an instance name in a distinguishing column that is part of the key. Columns are bound at deployment; running never polls metadata. Optional columns have declared defaults. |
| S1 | agreed | A deployment determines the structural changes. A back fill or reload is only recommended. A changed column expression never reprocesses history by itself. |
| S2 | proposed | A person approves a data action and its range; a skipped back fill is recorded. |

### One dependency graph

| # | Status | Requirement |
| --- | --- | --- |
| O1 | agreed | One graph; each kind of node runs its own way: build model, sync mapping, integration task, entity model. |
| O2 | agreed | Each node states what it reads, what it writes, its structural changes and its status. The description is designed first for all four kinds. |
| O3 | agreed | Every node reports when it ran and how it ended; a continuous one that it is alive and how far behind; a node may report a max value of its data as freshness. |
| O4 | proposed | A model takes its inputs' freshness. |

### Slim dev and test (a later design)

Agreed: start with limits (PostgreSQL one database, SQL Server one server). A test deployment builds what changed and reads the rest from the `prod`
deployment, as a need another deployment fills. Loosened later by virtualization.

## Phases

The owner agreed this order. The "Done when" of each phase is added and not yet agreed.

| # | Phase | Done when |
| --- | --- | --- |
| 1 | Words, file rules, keys and the node description (O2); `release/1` renamed | `docs/formats.md` states F1 to F3; the keys under "Keys" and the node description are written down |
| 2 | Workspaces and projects | one repository holds two projects of different kinds, each edited, checked and built |
| 3 | The dependency system: one way to declare what a definition reads, needs and offers; column-level checks (P2); lineage across projects and referenced workspaces | a change that removes a column another project reads is refused, naming the reader; no second dependency mechanism is left for what it covers |
| 4 | Sync and Build | a build runs a scheduled mapping in order, and no Build copy step remains |
| 5 | Releases | a release is cut, and shows its contents, suggested version and changes |
| 6 | Deployments: each a namespace for every kind, apps included; approval; the kept copy. Releases are self-contained and each deployment has its own database. Today's Releases screen is removed. | one release runs as two deployments on one group, on different versions |
| 7 | Switching together and cutover | a connection change across a Gateway group and a Runner group takes effect as one, and resumes after the console restarts |
| 8 | Dependencies between deployments (filling needs, checks against what runs, dependents following), logical and physical names, model instances | an upgrade that removes a column another deployment reads is refused; two deployments share one database |
| 9 | Apps in portals across deployments | two team deployments serve the same app into one portal |
| 10 | One view of the graph, with status and freshness for every kind | one view shows all four kinds with status and freshness |

- Before deployments exist, phase 3 checks against what a channel serves, as `depends_on` does today. Phase 8 moves that check to deployments.
- A permission design comes before phase 8.
- Sync's new features (B4) can start beside phase 1.
- Phase 4 finds a mapping in another package of the same Runner group and channel. Phase 6 replaces that lookup.
- Phase 6 replaces `bindings.yaml`, which changes `docs/architecture.md` and needs the owner's approval.

Faults to fix at once, each confirmed by a test first:

- A release, and `POST /api/promotions`, stage a Runner package with no hold, so it runs no preflight and skips a required trial run, and the item is
  marked done before the version serves.
- Every Gateway deploy that is not a preview goes to production, whatever `channel` says.

## Existing work

### Rewrite before the phases start

| Work | Why | Phase |
| --- | --- | --- |
| `LINEAGE-1`, `MASTERDATA-3`, `RUNNER-8` | they extend lineage, which the dependency system defines | 3 |
| `CONNECTIONS.md`, "Direction" | a channel fills a slot; in the design a deployment does, and Build and Sync's move to the shared code comes earlier | 4, 6 |
| `CHANNELS-4` and the open design "How a test refresh reads the models it does not build" | becomes slim dev and test | later |
| `MASTERDATA-4` (instances) | instances are defined again | 8 |
| `AGENTS-6` (held) | adds a model binding and a promotion rule that deployments replace | 6 |
| `PUBLISHING-2`, `-3`, `-7` | publish routes, the approver's signature and who activates a version all change | 5, 6 |
| `PUBLISHING` open design "An approval chain across groups" | one approval covers several groups | 6 |
| `AGENTTOOLS-38`, and the publishing part of `AGENTTOOLS-8` | they make operations of the deploy flows being replaced | 6 |
| `DATAQUALITY-5` (hold a version until its check passes) | a second way of holding back a switch | 6 |
| `CONFIG` and `docs/architecture.md`, "One source of configuration" | deployments replace `bindings.yaml` | 6 |
| `APPHOSTING` host bindings | they name app instances, which gain a deployment | 6 |
| `BACKUPRESTORE` | release bundles and deployments must be in the backup set | 5, 6 |
| `SEEDS` open designs about instances; `SAMPLEDATA-5` | seeds and sample data become choices of a deployment | 6, 8 |

### Hold until its phase, then adjust

| Work | What to adjust |
| --- | --- |
| `PUBLISHING-1` (apps stored by file hash) | design it together with the release bundle |
| `CLI-9` | waits on `PUBLISHING-2` |
| `SYNC-5`, `BUILD-1` | progress and tracking are kept for each deployment |
| `DATAQUALITY-4` | freshness belongs to the graph node |
| `SEMANTICS-6` | the data source of each semantic source overlaps logical names |
| `ACTIONS-2` to `-4`, `SUBSCRIPTIONS-1`, the knowledge tasks | they refer to definitions by names that gain a deployment |
| `SYNC-1`, `SYNC-3` | their channel bindings and deploy addresses change |
| `TRUSTZONES-9` | a task publishes a definition outside any deployment; decide whether that stays |

### Can continue now

`TRUST`, `OPENBAO`, the container subjects, `KERBEROS`, `ODBCPROXY`, `CERTIFICATES`, `ALERTING`, `IDENTITY`, `CI`, `WINDOWSVM`,
`SECURITYREVIEW` and `REPORTCATALOGS` are about other things. `SAMPLEDATA-13` moves Sync's engine into a shared library, which helps phase 4.
`CODECLEANUP` can continue; its comment cleanup of Build and Sync is wasted where phase 4 rewrites the code.

## Open questions

Requirements D12, A4, N5 and P10, and:

- Permissions.
- What follows names that change: subscriptions, knowledge subjects, roles, the console's Deployments screen.
- Agent model bindings and the evaluation gate as parameters and checks.
- Seeds and sample data as deployment parameters.
- Whether `column` mode stays.
- Where these settings live once a deployment replaces a channel's binding: `reads_from`, the confirmation of a production connection,
  `run_without_sandbox`, `require_trial_run` and evaluation minimums.
- What moves with the new keys: knowledge items, conversations and evaluations, alert channels, paused tasks, after-run triggers and run requests.
- Calls between groups that are not linked, as when one deployment's Gateway group and Runner group are in different zones.
- How `release-images` is renamed when an installed host reads only its current name.
- Keeping and backing up release bundles and deployments.

## Tasks

None. Tasks are written one phase at a time, when the owner asks.

## Proposed decisions

None.
