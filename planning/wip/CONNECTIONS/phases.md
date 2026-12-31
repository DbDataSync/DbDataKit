# Releases and deployments: phases

**Draft for review. Not ready to build.** No task comes from this file until the owner asks for one. The design is in `overall-design.md`.

The task lists below come from each subject's task rows, some read in full. A subject's other text may hold more overlaps, so each phase starts by
reading its subjects again.

## 1. Fix at once

These are faults whatever the design says. Both come from reading the code, so a worker first confirms each with a test.

| Fault | What it means today |
| --- | --- |
| Releasing through the console's releases runs no preflight | a release can switch in a version whose connections or privileges are wrong |
| An app deploy ignores the chosen channel | an app meant for another channel is published to production |

## 2. Phases

Each phase leaves the suite working.

| # | Phase | What you can do after it | Needs |
| --- | --- | --- | --- |
| 1 | **Words and file rules.** The format rules go into `docs/formats.md`. `release/1` is renamed `dbdatakit-release/1`. The keys that identify a deployment, a definition and a graph node are settled, before any format is designed. | nothing new; the later phases have names and keys to build on | |
| 2 | **Workspaces and projects.** Several projects in one repository, listed in a workspace file. "Draft branch" replaces the other use of "workspace". | keep the models, replications and apps of one solution in one repository | 1 |
| 3 | **Releases.** The release file, cutting a release, the fixed bundle, the suggested version and the change list. | see exactly what a version holds and what changed in it | 2 |
| 4 | **Deployments.** A deployment fills in a release, gets its own namespace, is approved once and switches without mixing connections. Build and Sync use the shared connection code. | deploy one release as `sales-eu` and `sales-us` to the same groups | 3 |
| 5 | **Dependencies and instances.** Needs and offers, column-level checks, table parameters, logical and physical names, model instances. | share a model or a table between deployments, and be stopped before breaking one | 4, permission design |
| 6 | **Apps in deployments.** A deployment creates its app instances; trusted code is approved with it. | deploy an app per team into a portal | 4 |
| 7 | **Sync and Build.** Sync gains what Build's copy does and runs one mapping as a step. Build refers to mappings, and its copy steps are removed. Lists of sources with column binding follow. | run one replication from many sites, in order with the models built on it | 4 |
| 8 | **One dependency graph.** Models, mappings, integrations and entity models in one graph, with one status view and freshness. | see what depends on what, and how old its data is | 5, 7 |

Later, each with its own design: slim dev and test environments, continuous transforms, restrictions on instance names, a consistent commit across
continuous copies.

**Why namespaces sit in phase 4.** A namespace changes the key of nearly everything a Gateway and a Runner store. Adding deployments first and
namespaces later would change those keys twice.

**Permissions** get a design of their own before phase 5, because a write binding needs a right on the deployment that provides the model.

**Phase 7 can move earlier.** Sync's missing features do not depend on releases. Only progress kept for each deployment waits for phase 4.

## 3. Existing work

### 3.1 Rewrite before the phases start

| Work | Why | Phase |
| --- | --- | --- |
| `CONNECTIONS.md`, "Direction" | a channel fills a slot; in the design a deployment does | 4 |
| `CHANNELS-4` and the open design "How a test refresh reads the models it does not build" | becomes slim dev and test | later |
| `MASTERDATA-4` (instances) | instances are defined again | 5 |
| `AGENTS-6` (held) | adds a model binding and a promotion rule that deployments replace | 4 |
| `PUBLISHING-2`, `-3`, `-7` | publish routes, the approver's signature and who activates a version all change | 3, 4 |
| `PUBLISHING` open design "An approval chain across groups" | one approval covers several groups | 4 |
| `AGENTTOOLS-38`, and the publishing part of `AGENTTOOLS-8` | they make operations of the deploy flows being replaced | 4 |
| `DATAQUALITY-5` (hold a version until its check passes) | a second way of holding back a switch | 4 |
| `SEEDS` open designs about instances; `SAMPLEDATA-5` | seeds and sample data become choices of a deployment | 4, 5 |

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
`SECURITYREVIEW` and `REPORTCATALOGS` are about other things. `SAMPLEDATA-13` moves Sync's engine into a shared library, which helps phase 7.
`CODECLEANUP` can continue; its comment cleanup of Build and Sync is wasted where phase 7 rewrites the code.
