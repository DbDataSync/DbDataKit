# Releases and deployments: phases

**Draft for review. Not ready to build.** No task comes from this file until the owner asks for one. The design is in `overall-design.md`.

The task lists below come from each subject's task rows, some read in full. A subject's other text may hold more overlaps, so each phase starts by
reading its subjects again.

## 1. Fix at once

Both come from reading the code. A worker confirms each with a test first.

**Releasing runs no preflight.** A preflight is the read-only check that a package can work on the connections a channel binds.

- Ana deploys a build to `prod` from the Builds tab. The version is staged and held, the preflight runs, and a missing table such as `marts.dim_region` stops it until Ana confirms.
- Bo releases the same package from `test` to `prod` with the console's releases. The version is promoted and serves with no preflight (`ConsoleReleases.ItemRunner`), so the missing table shows at the first run.
- The check that every slot is bound still applies to both.
- `docs/publishing.md` promises the preflight for a deploy, and says nothing about releases.

**An API call for an app ignores its channel.** `POST /api/deploys` with `"channel": "test"` and no preview publishes the app to production
(`PUT /api/v1/apps/{name}`) and does not refuse the request. The screen offers a channel only for previews, so only a script or an agent can do
this. The fix is to refuse the channel with a message. This is the smaller of the two.

## 2. Phases

The owner agreed this order. Each phase leaves the suite working.

| # | Phase | What you can do after it | Needs |
| --- | --- | --- | --- |
| 1 | **Words and file rules.** The format rules go into `docs/formats.md`. `release/1` is renamed `dbdatakit-release/1`. The keys that identify a deployment, a definition and a graph node are settled, before any format is designed. | nothing new; the later phases have names and keys to build on | |
| 2 | **Workspaces and projects.** Several projects in one repository, listed in a workspace file. "Draft branch" replaces the other use of "workspace". | keep the models and replications of one solution in one repository | 1 |
| 3 | **Sync and Build.** Both use the shared connection code. Sync gains what Build's copy does and runs one mapping as a step. A build project refers to mappings, and Build's copy steps are removed. | run a replication in order with the models built on it | 2 |
| 4 | **Releases.** The release file, cutting a release, the bundle, the suggested version and change list, and references to other workspaces. | see what a version holds and what changed in it | 2 |
| 5 | **Deployments.** A deployment fills in a release, gets its own namespace, is approved once and switches without mixing connections. | deploy one release as `sales-eu` and `sales-us` to the same groups | 4 |
| 6 | **Dependencies and instances.** Needs and offers, column-level checks, table parameters, logical and physical names, model instances. | share a model or a table between deployments, and be stopped before breaking one | 5, permission design |
| 7 | **Apps in deployments.** A deployment creates its app instances. | deploy an app per team into a portal | 5 |
| 8 | **One dependency graph.** Models, mappings, integrations and entity models, with one status view and freshness. | see what depends on what, and how old its data is | 3, 6 |

**Sync's missing features** (many sources into one table, one source to many targets, the other readers) depend on no other phase and can start
beside phase 1. Running a mapping from a build needs phase 2, because both projects are then in one workspace.

Lists of sources with column binding follow once phase 5 has deployments to hold them.

Later, each with its own design: slim dev and test environments, continuous transforms, restrictions on instance names, a consistent commit across
continuous copies.

**Why namespaces sit with deployments.** A namespace changes the key of nearly everything a Gateway and a Runner store. Adding deployments first
and namespaces later would change those keys twice. Phase 3 keys its progress with room for the deployment's name.

**Permissions** get a design of their own before phase 6, because a write binding needs a right on the deployment that provides the model.

## 3. Existing work

### 3.1 Rewrite before the phases start

| Work | Why | Phase |
| --- | --- | --- |
| `CONNECTIONS.md`, "Direction" | a channel fills a slot; in the design a deployment does, and Build and Sync's move to the shared code comes earlier | 3, 5 |
| `CHANNELS-4` and the open design "How a test refresh reads the models it does not build" | becomes slim dev and test | later |
| `MASTERDATA-4` (instances) | instances are defined again | 6 |
| `AGENTS-6` (held) | adds a model binding and a promotion rule that deployments replace | 5 |
| `PUBLISHING-2`, `-3`, `-7` | publish routes, the approver's signature and who activates a version all change | 4, 5 |
| `PUBLISHING` open design "An approval chain across groups" | one approval covers several groups | 5 |
| `AGENTTOOLS-38`, and the publishing part of `AGENTTOOLS-8` | they make operations of the deploy flows being replaced | 5 |
| `DATAQUALITY-5` (hold a version until its check passes) | a second way of holding back a switch | 5 |
| `SEEDS` open designs about instances; `SAMPLEDATA-5` | seeds and sample data become choices of a deployment | 5, 6 |

### 3.2 Hold until its phase, then adjust

| Work | What to adjust |
| --- | --- |
| `PUBLISHING-1` (apps stored by file hash) | design it together with the release bundle |
| `CLI-9` | waits on `PUBLISHING-2` |
| `SYNC-5`, `BUILD-1` | progress and tracking are kept for each deployment |
| `LINEAGE-1`, `MASTERDATA-3`, `RUNNER-8`, `DATAQUALITY-4` | lineage and freshness belong to the graph node |
| `SEMANTICS-6` | the data source of each semantic source overlaps logical names |
| `ACTIONS-2` to `-4`, `SUBSCRIPTIONS-1`, the knowledge tasks | they refer to definitions by names that gain a deployment |
| `SYNC-1`, `SYNC-3` | their channel bindings and deploy addresses change |
| `TRUSTZONES-9` | a task publishes a definition outside any deployment; decide whether that stays |

### 3.3 Can continue now

`TRUST`, `OPENBAO`, the container subjects, `KERBEROS`, `ODBCPROXY`, `CERTIFICATES`, `ALERTING`, `IDENTITY`, `BACKUPRESTORE`, `CI`, `WINDOWSVM`,
`SECURITYREVIEW` and `REPORTCATALOGS` are about other things. `SAMPLEDATA-13` moves Sync's engine into a shared library, which helps phase 3.
`CODECLEANUP` can continue; its comment cleanup of Build and Sync is wasted where phase 3 rewrites the code.
