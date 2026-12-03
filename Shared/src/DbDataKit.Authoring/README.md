# DbDataKit.Authoring

Authoring workspaces for any kind of project (plan 22a, GP30). A **workspace** is one person's draft of a project: a git worktree on a branch `ws/<owner>-<name>` in a folder the server owns, so a draft never changes what the scheduler, the deploys or an app's published version read. The library knows nothing of what a project is; it needs a git repository and a folder.

| Part | What it does |
| --- | --- |
| `Workspaces` | the store: `Create`, `List`, `Find`, `Abandon`, `RootOf`. A record `<id>.json` beside the worktree folder says whose it is (`workspaces/<project>/<id>` and `<id>.json` in the server's directory; unchanged from the Build server that first had it) |
| `WorkspaceApi.Map` | the calls of the management API that the host's operations do not answer, the same for every kind: `POST .../{id}/move`, `GET .../changes`, `GET .../history`, `GET .../file-history/{path}`, `GET .../file-at/{sha}/{path}`, `POST .../push`, `POST .../merge`. The Workspace server answers the other calls of a draft (the list, making and abandoning one, its files and its commit) with its operations (`WorkspaceScreenRoutes` in `DbDataKit.Authoring.Server`) |
| `WorkspaceFiles` | the file commands (GP35a): list, read, write, move, delete in a draft's folder. A path is relative with `/`, and is refused when it could leave the folder or touch git: absolute, a drive or `\`, a control character, an empty, `.` or `..` part, any part named `.git`, a place through a symbolic link. Files are UTF-8 text of at most 1 MiB, at most 5000 in a draft |
| `IAuthoringProjects` | what the host tells the calls: which projects it serves (`AuthoringProject`: id, checkout, git remote) and the login for a remote |
| `WorkspaceApiOptions` | the mail domain of a commit's author, and a hook called before a workspace's folder goes (a process that has it open lets go) |
| `IProjectKind`, `ProjectKinds` | a kind of project as a row (plan 33 SC20a): name, title, template files, `CheckAsync` (the diagnostics of the product's own validators), `Publishes` (what, to which product), `Buildable`. The registry is the host's (`StandardProjectKinds` in `DbDataKit.Authoring.Server`) |

Roles of these calls (`ManagementAuthorization`): changes and history are a viewer's. Moving a file and pushing need the author role, and only the owner moves a file in or pushes their own draft. A move tells the host through `WorkspaceApiOptions.Changed` as `file-moved`. Merging needs the approver role. A project with a git remote is pushed to and never merged inside the server; one without is merged in the author's name. A merge that conflicts changes nothing and answers 409 with the files.

The Workspace server (`DbDataWorkspace`) maps these calls beside its operations. The tests (`DbDataKit.Authoring.Tests`) map both on an app project a bare host serves from its folder, and check a draft from its making to its merge or push.
