# RELEASES-4: the rename to workspaces, drafts and projects

Built so far (branch backup/releases-4-rename):
- Server: routes /api/v1/workspaces/{workspace}/drafts/{draft}/... (whole workspace) and .../projects/{project}/... (a project's kind calls, builds, previews; file calls inside its folder).
- A project's name is unique in its workspace only; builds are kept under the key workspace/project.
- Operations: draft list|create|abandon|changes|commit|merge|check; inputs name workspace, draft, project.

Not yet: console relay and callers, web packages, tests, docs, the workspace.yaml editor screen, a draft's page spanning its projects.

Choices:
- File calls are served on both the draft (repository paths) and a project of it (paths inside its folder), one operation with an optional project.
  Example: the Files tab of project models in workspace sales reads `.../drafts/ada-fix/projects/models/files/orders.sql`; the workspace file is `.../drafts/ada-fix/files/workspace.yaml`.
- The grant that gives a role in a workspace keeps the identity's scope kind `project`, named by the workspace.
