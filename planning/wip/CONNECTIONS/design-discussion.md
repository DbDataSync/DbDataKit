# Release and deployment: where the discussion stands

**Working notes, not a design.** Nothing here is ready to build. No task or proposal comes from this file until the owner asks for one.

Agreed by the owner:
- A **release** defines what (versions) and declares parameters: one channel, target Runner and Gateway groups, connections. A **deployment** is the release with every parameter filled.
- Approval sits on the deployment.
- "Release" changes meaning from today's list of promotions.
- A deployment keeps a copy of what it sent.

- A release has one readable version, given when it is cut; its items are identified by hash and have no version of their own.
- Channels are lifecycle stages only; where something runs is a server group, which belongs to a zone.
- The version bump is suggested from structural changes, and the release lists those changes and how the suggestion was reached.

Proposed, not answered: the change document is computed on demand while drafting, and committed to the release project when the release is cut.

Open: where releases are authored and stored (proposed: a release project in the Workspace, its cut bundle kept by the console); whether model instance data is separate per channel.

## Later agreements and proposals

- Owner: model instances are unique to their channel unless a binding says otherwise; EU and US are separate deployments, on the same server groups, possibly on different releases.
- Agreed (owner, on reading the draft): each deployment is its own namespace in a group.
- Proposed: a release declares what it offers and what it needs; a deployment binds each need to a providing deployment; compatibility is checked column by column, in both directions. Question put to the owner: declared offers, or everything available?
- Scenarios still to work through: Build warehouse deployments, shared Build and entity models, slim dev/test (`planning/CHANNELS.md`, open design), then app instances.
- Owner: logical schema must be separate from physical schema in Build and semantic models, perhaps through semantic models with database views or synonyms; consider DuckDB queries over the tables (no planning task found for that).
- Owner: a need may be filled by a definition the deployment provides, so it can be shared or owned.
- Owner: writes to another deployment's shared model go through that model's definition and web service calls; binding it with write enabled approves the access.
- Owner: slim dev/test starts with limits (PostgreSQL one database, SQL Server one server), loosened later by virtualization.
- Owner: agrees things should be marked open to sharing, unsure whether on the release or the deployment. Lineage and integrity checks matter.
- Owner: yes, the release says what can be shared; the deployment says who may use it and whether they may write.
- Owner: search code, docs and plans for competing definitions before going on (`overlap-map.md`). App instances are still to discuss.

## Preferences, not yet final

- `release/1` (the software upgrade manifest) to become `dbdatakit-release/1`; `release-images` and `release-trust` to take the same prefix if they also describe software releases. Nothing is renamed yet.

## Owner, after the overlap search

- Any existing design may change, Build's rules especially.
- This is a dependency system. Permissions are not decided and are a separate matter; earlier lines here about who may use or write are not a permission design.
- Table names are filled in at deployment, not while running.
- Tracking, staging and position tables are not barriers: each needs a scoped name or a column.
- Process: settle the overall direction; write a plan that lays out everything; give it ordered high-level phases without tasks; rewrite or remove conflicting tasks; then for one phase at a time, write tasks, implement, and reassess.
- Owner: a deployment decides what structural change is required. A back fill or reload is only ever recommended. Changing a column's expression must never reprocess a table's history by itself.
- Owner: an app per team is a deployment per team into a portal; shared data comes from the portal's deployment, and each team's own data is in schema or column instances depending on how it is bound. Sees no reason for two instances of one definition in a deployment, except perhaps sync or integration jobs with different parameters.
- Proposed: one instance of each definition per deployment; a release with several apps and a portal or navigation set is the "suite"; shared-table (column) data is owned by one deployment that the team deployments need.
- Open: the same pipeline over many connections, as a list parameter or a deployment each.
- Owner: a shared deployment owns the shared tables; another deployment reaches them through the shared definition under an instance name, which implies no ownership. The risk is sharing a name by accident. Proposed: warn at approval when the name is in use, or has rows and no user.
- Owner: still to discuss before the plan: Sync fan-out to several targets, parallel replication from several sources to targets, and how Build's copy relates to Sync, including a Sync step inside a Build task's dependency order. Proposed: a Build copy can use Sync's readers and writers as a load inside Build's graph.
- Owner: yes, everything in Build. No consistent view across copied tables for now; a consistent commit would be a later feature of how the engine reads and writes, and a timed quiesce before a build another. A run that needs exact timing uses a non-continuous copy and leaves continuous items out. This replaces the proposed "wait until caught up".
- Open: how continuous copies and refreshes are monitored; one way of handling connections and drivers across Build.
- Raised, not decided: whether integrations and entity models belong in the same engine, for lineage and shared capabilities, to avoid reworking later.
- Proposed: one dependency graph with several executors, each kind of node declaring what it reads and writes, its structural changes and its status.
- Owner: Sync stays; Build drops its copy steps and refers to Sync mappings. This replaces "everything in Build". Order and feature support to be settled; removing copy first is an acceptable short loss.
- Agreed: workspace (git repository), project (typed folder, marked in a solution-like file), draft branch.
- Agreed: the document rules (fixed keys; name: introduces; other names are references, typed) and the default app path /-/apps/<deployment>/<app>/; host names only as set.
- Agreed: format rules (schema: name/N, kind for what something is, names as keys where unique, one meaning per level; default and "*" allowed as ordinary keys).
