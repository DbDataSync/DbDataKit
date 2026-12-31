# What already claims the same ground as releases and deployments

**Working notes, not a design.** Nothing here is ready to build. No task or proposal comes from this file until the owner asks for one.

From four searches of docs, plans and code on `dev`, 2026-12-31. Nothing was run, so collisions are read from the code, not tested. `S/` is `Shared/src/`.

## 1. Written rules the design would reverse

| Rule | Where | Against |
| --- | --- | --- |
| No automatic change categorization | `DbDataBuild/DESIGN.md:25,29` | the suggested version bump |
| Schema and object names are not parameters ("to be revisited") | `DbDataBuild/DESIGN.md:30,358` | logical and physical names |
| The SQL that runs is exactly the committed text | `DbDataBuild/DESIGN.md:547` | names filled in per deployment |
| No cross-project meshes | `DbDataBuild/DESIGN.md:29` | needs and offers |
| The physical column name is the same on every connection (open design) | `planning/SEMANTICS.md:87` | logical and physical names |
| Entity models are served from production only; a test app can write production data | `docs/publishing.md:682` | model instances unique to a channel |
| Data source `grants` and row and column rules live in the definition | `docs/serving-layer.md:236-244` | the deployment says who may use it |
| Build never joins across two connections; the DuckDB sandbox refuses `ATTACH` | `DbDataBuild/DESIGN.md:293`, `S/DbDataKit.Connections.DuckDb` | virtualization |
| Seeds are the same in every channel and own their table | `planning/SEEDS.md` | per-deployment instance data |

## 2. Safety points

- Views and synonyms get past the guard on pass-through SQL to a ruled table (`docs/serving-layer.md:390`), and a second model over a ruled table gets only a warning.
- Entity writes need the server role `author`, which is not per model (`GroupStoreApi.cs:189`).
- A Build, Sync or Runner read of another deployment's tables is controlled only by database logins.
- `ContractGuard` names only consumers and semantic members, so another deployment's Build model or replication would not be reported. Sync renames and retypes columns with no guard call.

## 3. Two deployments in one database would collide

Sync's position log (`S/DbDataKit.Sync.Drivers.Abstractions/TargetPositionLog.cs:44`) and trigger shadow tables; Build's tracking tables, staging tables and apply lock; Runner checkpoints (`package, channel, task`).

## 4. Existing things to extend, not duplicate

| New idea | What exists |
| --- | --- |
| Release | The console's releases (replace). `PromoteWithDependencies`: an atomic set within one group and channel |
| Items by hash | `definition_version.hash`, the content store (`HEAD`/`PUT artifacts/{sha}`). The hash leaves out `depends_on` |
| Readable version | `ReleaseVersion` (semver); runtime packages already use a version range (`VersionRange`) |
| Needs | `depends_on` (exact pin, one group and channel; promotion copies version numbers that differ between groups); definition and connection slots with read or write; Build's mapped models; app manifests (models with write, semantic, runner tasks, egress); integration package slots |
| Change document | `MappedModelImport` changes, Build's `ColumnDiff` and plan, Store's expand and contract, data source `DefinitionChanges`, `ContractGuard` |
| Logical names | Semantic catalog (`source`, `expression`); Store's `schema` input; Sync's channel binding rewriting the database; `bindings.yaml` |
| Parameters | Build's `${connection.x}` scopes, task inputs, agent model slots, the embeddings slot, seed `seed` and `scale` |
| Approval | release, trusted code version, app bytes and egress, Build plan digest, Store contract plan hash, elevated action grants, agent approvals |
| Slim test | CHANNELS' open design (its option 1 copies into a second database; a one-database PostgreSQL limit points to option 5 and renaming), `reads_from` |
| Signing | The signer signs definition messages only; a signed bundle needs a new type, and renaming definitions breaks signatures |

## 5. Words already taken

- **Release:** the console's releases, `release/1`, `release-images`, `release-trust`, "release channel".
- **Deployment:** the console's Deployments screen, `api/lineage/deployments`, a lineage node kind, Build's `deploy` lane, a Store model's `deploy` task.
- **Contract:** expand and contract, job API versions. **Shared:** saved views and queries. **Compatibility:** suite generations, format versions, state migrations.
- **Instance:** app instance, model instance, server instance.

## 6. Faults noticed, not confirmed by running

- A Store reference to another model appears not to be checked on write (`S/DbDataKit.Store/ModelWriter.cs:298,370`).
- `RunnerOperations.cs:86` describes `depends_on` as `name@range`; activation accepts only `kind:name@number`.
- `docs/publishing.md:679` says "a compatible version"; the code needs the exact one. `docs/publishing.md:13` and `:531` are stale on bindings and version keys.

## 7. Not searched

Build's renderer and hook paths, most screens, report catalogs, subscriptions' delivery, the combine engine's internals, and anything by running it.
