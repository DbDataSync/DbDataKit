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
- Proposed (owner said "probably"): each deployment is its own namespace in a group; one set of tables belongs to one deployment.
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
