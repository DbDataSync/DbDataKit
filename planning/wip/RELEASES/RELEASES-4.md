# RELEASES-4: the Workspace's screens for a workspace of several projects

Built so far: the server's `DELETE /api/v1/workspaces/{workspace}/projects/{project}` (relayed, admin), the Workspaces page grouped by workspace
(projects listed, added, removed; drafts), the draft's page across projects at `/<workspace>/<draft>` with one commit and one merge, vitest.

Left: Playwright story, docs (README, ui-editors row, release notes), subject file.

Choices:
- A draft of a workspace with one project opens on that project's page, as before; with several, on the draft's page across them.
  Example: Ada opens `ada-fix` of `orders` and lands on `/orders/orders/<draft>/files`; she opens `ada-fix` of `sales` and lands on `/sales/<draft>`.
- Removing a project removes its line and its folder in one commit on the workspace's branch; the project at the root and a workspace that follows a
  git remote are refused.
