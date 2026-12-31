# Release and deployment: where the discussion stands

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
