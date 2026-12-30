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
