# Releases and deployments: phases and existing work

**Draft for review. Not ready to build.** No task comes from this file until the owner asks for one. The requirements are in `specification.md`.

The task lists below come from each subject's task rows, some read in full. A subject's other text may hold more overlaps, so each phase starts by
reading its subjects again.

The phases and the faults to fix at once are in `specification.md`, section 12. The tables below use its phase numbers.

## 3. Existing work

### 3.1 Rewrite before the phases start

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

### 3.2 Hold until its phase, then adjust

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

### 3.3 Can continue now

`TRUST`, `OPENBAO`, the container subjects, `KERBEROS`, `ODBCPROXY`, `CERTIFICATES`, `ALERTING`, `IDENTITY`, `CI`, `WINDOWSVM`,
`SECURITYREVIEW` and `REPORTCATALOGS` are about other things. `SAMPLEDATA-13` moves Sync's engine into a shared library, which helps phase 4.
`CODECLEANUP` can continue; its comment cleanup of Build and Sync is wasted where phase 4 rewrites the code.
