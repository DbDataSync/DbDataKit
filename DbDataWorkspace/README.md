# DbDataWorkspace

The server where people (and, later, agents) author projects in git workspaces. A workspace is a git repository, and a project is a folder of it with a kind (an app, a Build, Store, Sync, integration or agent project, see [`docs/integrations.md`](../docs/integrations.md), or a project of actions, see [`DbDataKit.Actions`](../Shared/src/DbDataKit.Actions/README.md); a new kind is added by the recipe in "Adding a kind of project"), listed in the workspace's `workspace.yaml` ([below](#workspaces-and-projects)). A **draft** is one person's edits to a whole workspace, a git worktree on its own branch in a folder the server owns, so a draft never changes what is published. The server lists, creates and abandons workspaces, shows their changes, commits, pushes and merges them (the shared library `DbDataKit.Authoring`, which Build serves its workspaces with too), and keeps a record of what was done in its state database. It has no web page of its own: the console it joined shows its screens (Servers, then the Workspace server, then Workspaces).
**Built:** editing a draft's files, commit, push and merge (GP35a); an app project starts as the app template (GP32); builds from a vendored package store and a read-only preview (GP35b, below); the console reads a build and deploys it as the person ([docs/publishing.md](../docs/publishing.md#deploying-a-build-from-the-control-service)), and the Workspace server never calls a Runner or a Gateway. A preview with live data is a preview instance on the Gateway, sent by the console ([docs/apps.md](../docs/apps.md#building-previewing-and-publishing-in-the-workspace-server)). A project can follow a git remote ([below](#a-project-that-follows-a-git-remote)). The builds write the `build` table of the state module.

The commands below are those of the program `dbdatakit-workspace`. On an install the program is in the Workspace's container, and a person runs a
command through the host service on that machine: `sudo dbdatakit workspace` followed by the command, such as `sudo dbdatakit workspace project list`
([docs/host-service.md](../docs/host-service.md#other-commands-through-the-console)). A file or folder a command names
is read or written inside the container. The host service runs `server run` itself.

```
dbdatakit-workspace server run [--repo <server directory>] [--listen https://127.0.0.1:7860] [--state-engine sqlserver|postgres --state-connection <connection string>]
dbdatakit-workspace pair --host <console address> --token <token|-> --suite-root sha256:<hex> [--address <https address>] [--name <name>] [--repo <server directory>] [--no-restart]   # the command the console prints (dbdatakit-console setup invite): joins it at the next start; `--no-restart` says the server is restarted by hand
dbdatakit-workspace project create <id> [--title <text>] [--kind app|build|store|sync|integration|action] [--template <name>] [--workspace <name> [--path <folder>]] [--repo <server directory>]   # a project in a workspace, with a first commit
dbdatakit-workspace project add <id> --path <repository folder> [--title <text>] [--kind app|build|store|sync|integration|action] [--template <name>] [--repo <server directory>]   # host a repository that is already on this machine as the workspace <id>, in place; it needs workspace.yaml
dbdatakit-workspace project list [--repo <server directory>]
dbdatakit-workspace draft list [--workspace <id>] [--repo <server directory>]
dbdatakit-workspace state init --topology service|group|install --engine sqlserver|postgres --connection <connection with Password=secret:NAME or env:NAME> [--login <role or user> [--migrate]] [--admin-connection <reference> --apply] [--group <name>] [--settings <file>] [--repo <server directory>]   # writes the state section of server.yaml: the database the server keeps its state in, on SQL Server or PostgreSQL
dbdatakit-workspace state show [--offline] [--engine sqlserver|postgres] [--repo <server directory>]      # the state database: engine, where each setting came from, namespaces, module versions, pending migrations; creates nothing
dbdatakit-workspace state test [--repo <server directory>]                   # opens it read-only and checks rights, engine version and clashes; stops at the first failure with the fix
dbdatakit-workspace state grants [--login <database role or user>] [--migrate] [--repo <server directory>]
dbdatakit-workspace state export --to <directory> [--include-secrets-check] [--repo <server directory>]   # the state as a snapshot; stop the server first
dbdatakit-workspace state import --from <directory> [--migrate-after true|false] [--repo <server directory>]   # into an empty directory's state
dbdatakit-workspace state verify --snapshot <directory> [--db] [--rehash-payloads] [--repo <server directory>]   # the snapshot against itself, or the state against it
dbdatakit-workspace state move --to-engine sqlserver|postgres [--to-connection <string with secret references>] [--yes] [--repo <server directory>]   # offline: export, import into the empty target, verify, then write the new settings
dbdatakit-workspace secret set|list|delete|check [--repo <server directory>] [--recovery]   # the server's own secret store, through the running server (--recovery: the files, server stopped)
dbdatakit-workspace health check [--url <url>] [--repo <server directory>]
```

Merging a draft of a project that has a git remote pushes the draft's branch there, and the person opens the pull request where the remote is hosted;
the Workspace gives the link. A project without a remote is merged in the Workspace, under the author's name.

## Workspaces and projects

A **workspace** is a git repository the server hosts. A **project** is a folder in it with a kind, and the file `workspace.yaml` at the
repository's root lists them (format `workspace/1`, read by `WorkspaceLayout` in `DbDataKit.Authoring`), with the workspace's release files
([Releases](#releases)):

```yaml
schema: workspace/1
projects:
  models: {kind: build, path: models}
  portal: {kind: app, path: apps/portal}
```

- Each project has a name, a kind the server knows and a folder. The folder `.` is the repository's root, and a project there is the workspace's
  only one. No project's folder is inside another's, so each file belongs to one project.
- A repository without `workspace.yaml` is not a workspace. Adding it (`project add`) or cloning it from a remote is refused, and the message
  names the file to add. A hosted workspace whose file stops reading, after a merge say, serves no projects until it is fixed; the list of
  projects names the workspace with the reason.
- A draft is a draft of the whole workspace: one branch, `ws/<owner>-<name>`, holds a person's edits to every project of it, and one commit and
  one merge take them all. Each project of the workspace reaches the same drafts.
- The right to read, and every role a token holds on a project, belong to the workspace: a token scoped to `sales` reads every project of the
  workspace `sales`. A grant names the workspace in the identity's scope kind `project`.
- Checking, building, previewing and the other calls of a kind are done project by project, on the project's folder of the draft.
- A project is named by its workspace and its name. The name is unique in its workspace only: the workspaces `sales` and `finance` may each
  hold a project called `models`, and each is reached through its own workspace.

The routes follow that shape. What belongs to the whole workspace is under the draft; what a kind does is under one project of the draft:

| Route | What it is |
| --- | --- |
| `GET /api/v1/workspaces` | the workspaces hosted and their projects |
| `POST /api/v1/workspaces` | a new workspace: cloned from a git remote, or made with its first project at its root |
| `POST /api/v1/workspaces/{workspace}/projects` | a new project in a workspace |
| `PUT /api/v1/workspaces/{workspace}/remote`, `POST .../fetch` | the workspace's git remote |
| `GET`, `POST /api/v1/workspaces/{workspace}/drafts` | the drafts of the workspace, and a new one |
| `/api/v1/workspaces/{workspace}/drafts/{draft}/...` | the draft's files by their path in the repository, its changes, history, commit, push, pull, merge and events |
| `/api/v1/workspaces/{workspace}/drafts/{draft}/projects/{project}/...` | the project's files by their path in its folder, and the kind's calls: check, tests, builds, previews, samples, the sync designer's calls |

For example, Ada edits `apps/portal/app.yaml` of the workspace `sales` as
`PUT /api/v1/workspaces/sales/drafts/ada-fix/projects/portal/files/app.yaml`, or as
`PUT /api/v1/workspaces/sales/drafts/ada-fix/files/apps/portal/app.yaml`; both write the same file. She builds the portal with
`POST /api/v1/workspaces/sales/drafts/ada-fix/projects/portal/builds` and commits both projects' edits with
`POST /api/v1/workspaces/sales/drafts/ada-fix/commit`.

The operations agents call take the same names: every input names its `workspace` first, a draft is `draft`, and a kind's operations name the
`project`. The draft's operations are `draft list|create|abandon|changes|commit|merge|check`; `file list|read|write|delete` take an optional
`project`, and without one a path is the file's path in the repository.

A project's name is unique in its workspace only, so every address and API value names the workspace and the project apart, never as one
key. A screen's address is `/<workspace>/<project>/<draft>/...`: Ada's draft `ada-fix` of the project `models` of the workspace `sales` opens at
`/sales/models/ada-fix/files`, and the project `orders` of a workspace made with it at its root opens at `/orders/orders/ada-fix/files`. The
console's calls for a project take the same parts: its deploys (`POST /api/deploys`, `deploy create`) name `workspace`, `project` and `draft`, and
its reads and development logins for a project are under `/api/workspace-catalog/{server}/{workspace}/{project}` and
`/api/workspace-dev-logins/{server}/{workspace}/{project}`.

Making a project puts it in a workspace:

- `POST /api/v1/workspaces` (and `project create` with no `--workspace`) makes a workspace of the project's name, with the project at its root.
  For example, `project create orders` makes the repository `projects/orders` with the app template at its root and `workspace.yaml` listing
  `orders: {kind: app, path: .}`.
- `POST /api/v1/workspaces/{workspace}/projects` with a workspace the server does not host makes that workspace, with the project in the folder
  `path` (the project's name by default).
- With a workspace it hosts, the project's template goes into its folder, its line into `workspace.yaml`, and both are committed on the
  workspace's branch. For example, `project create portal --kind app --workspace sales` adds `portal/` to `sales`, beside its `models/`. A
  workspace that follows a git remote changes only by a draft merged there, so this is refused: the person adds the folder and its line in a
  draft.

Removing a project takes it out of its workspace: `DELETE /api/v1/workspaces/{workspace}/projects/{project}` (an administrator's) removes its line
from `workspace.yaml` and its folder, in one commit on the workspace's branch, so the git history keeps both. The project at a workspace's root is
the whole workspace and is not removed, and a workspace that follows a git remote is refused as above: the person removes the folder and its line in
a draft. A draft made before the removal still holds the folder until it is updated from the workspace. For example, an administrator adds
`ledger` to `sales` in the folder `finance/ledger`, then removes it: `sales` has two commits more, and its `workspace.yaml` lists `models` and
`portal` again.

### The screens of a workspace

The Workspaces page has a card for each workspace the server hosts. The card is the editor of its `workspace.yaml`: it lists the workspace's
projects with the kind and folder of each, and an administrator adds a project (a name, a kind and a folder, the name when left empty) or removes
one, asked twice. Below them the card lists the workspace's drafts with their owners, and **New draft** makes one. The form **New project** at the
top makes a project in a new workspace or in one the server hosts.

A draft of a workspace with one project opens on that project's page (`/orders/orders/<draft>/files`). A draft of a workspace with several projects
opens on the draft's page, `/<workspace>/<draft>`: it lists the projects, each opening its own page of the draft, shows the changes of all of them
under the project each file is in (files outside every project's folder, such as `workspace.yaml`, last), and has one **Commit** and one **Merge
into the workspace** that take all of them, with the draft's history beside them. A project's page of such a draft names the other projects and
links back to the draft's page. Why: a draft is one branch, so what is committed and merged is always the whole workspace; the draft's page shows it
that way, and each project's page stays where its kind's tabs are.

Example: Ada opens `ada-fix` of `sales` and lands on `/sales/<draft>`, which lists `models` and `portal`. She opens `models`, adds
`models/NOTES.md`, goes back to the draft's page through **Commit and merge them together**, opens `portal` and edits `apps/portal/app.yaml`. On the
draft's page the Changes tab lists `models/NOTES.md` under `models` and `apps/portal/app.yaml` under `portal`, and one commit takes both.

## Releases

A **release** is a set of a workspace's projects that is deployed as one, under one version number. Each release is a file in the workspace's
repository (format `release/1`, read by `ReleaseFile` in `DbDataKit.Releases`), and the workspace file lists the release files under `releases:`:

```yaml
schema: workspace/1
projects:
  models: {kind: build, path: models}
  masterdata: {kind: store, path: masterdata}
  billing: {kind: app, path: apps/billing}
  portal: {kind: app, path: apps/portal}
releases:
  - releases/sales.release.yaml
```

The release file says which projects the release includes, which service groups and connections a deployment of it must name, and what it lets other
releases use:

```yaml
schema: release/1
name: sales
version: 2.3.0                  # written by the cut
includes: [models, masterdata, billing, portal]
targets:                        # the service groups a deployment names
  public: {kind: gateway}
  jobs: {kind: runner}
parameters:                     # the connections a deployment names
  warehouse: {kind: connection}
  crm: {kind: connection}
needs:                          # written by the cut
  customers:
    kind: build-model
    from: reference-data/reference-data@2.2.0
    offer: customers
    reads: {id: BIGINT, name: VARCHAR, region: VARCHAR}
offers:                         # written by hand
  orders: {kind: build-model, project: models, model: sales.orders, columns: [id, customer_id, total, ordered_at]}
```

What each section holds:

- `name`: the release's name, unique in the workspace: lower-case letters, digits and `-`, at most 40.
- `version`: three numbers, such as `2.3.0`. A person does not write it: cutting the release writes it.
- `includes`: the names of the workspace's projects in the release, at least one. Each must be a project of the workspace file.
- `targets`: each service group a deployment must name, with its kind, `gateway` or `runner`.
- `parameters`: each value a deployment must fill, with its kind. The one kind is `connection`. A table is not a parameter: a definition names
  its tables by logical name, and the deployment gives their physical names.
- `needs`: each definition or table the release reads and does not contain. Cutting the release writes this section. A need has its kind, the
  columns or members the release reads with their types (`reads`), and, when the cut knows them, the cut release that offers it
  (`from: release@version`, or `workspace/release@version` for another workspace) and that release's offer. `any_member` lists the readers of
  the release that may read any member of it, as `<project>/<kind>:<name>` (such as `reports/page:board`, a dashboard with a widget of semantic
  SQL, or `portal/app:portal`, an app with code): a change to any member of the model may break them, not only a change to a member in `reads`.
  A need read only by such readers has no `reads`.
- `offers`: each definition the release lets other releases use, written by hand: its kind, the included project that holds it, its name in that
  project (`model`) and the columns it offers.

A need's and an offer's kind is one of `build-model`, `sync-mapping`, `entity-model`, `semantic-model`, `integration-task` and `app`
(`ReleaseKinds`). Names under `targets`, `parameters`, `needs` and `offers` are lower-case letters, digits, `-` and `_`, at most 64.

Cutting a release writes `version` and `needs` into the release file in one commit and tags that commit. A release cut in another repository, such
as the upstream repository a workspace follows, is a tag there: the workspace takes it as it is, or validates it. A validation that passes makes no
commit. A validation that fails is fixed upstream, where the release is cut again.

The reader is strict, and each problem names the file and the line:

- An unknown key, a key written twice and a name listed twice fail: `sales.release.yaml:6: Key `jobs` appears more than once in this mapping.`
- A project in `includes` that the workspace file does not list fails: `sales.release.yaml:3: 'ledger' is not a project of the workspace file;
  it lists billing, masterdata, models, portal.`
- A kind outside its list fails: `sales.release.yaml:5: 'table' is not a kind of parameter: one of connection.`
- An offer of a project the release does not include fails, naming the offer and the project.
- A path under `releases:` with no file fails naming the workspace file and its line: `workspace.yaml:6: the release file
  'releases/gone.release.yaml' does not exist; add it, or take its line out of 'releases:'.` The workspace itself still reads: the server reads the
  release files only when it works with releases (`WorkspaceLayout.ReadReleases`).
- Two release files with the same `name` fail, naming both files.
- A reader under `any_member` that is not `<project>/<kind>:<name>` fails, naming the need.

### The list of changes and the suggested version

`ReleaseChanges.Compare` (`DbDataKit.Releases`) compares the definitions of a release as its projects build them now with those of the last cut
release, and suggests the next version. Each definition is its node of the dependency graph (`docs/lineage.md`, "The node description"), the hash
of its content and, for a semantic model, the type of each member. Each change is a line that says what changed, where (project, kind, name, table,
column or member), its effect on the version and why:

- Removing a column of a table a definition writes, a member of a model, a table a definition writes, a definition or an offer, or a column of an
  offer, raises the major number. So does changing a column's or a member's type.
- Adding one of them raises the minor number.
- Any other change the nodes show raises the patch number: what a definition reads, the key of a table it writes, the entity models it writes,
  what its runs report, or the definition an offer gives.
- A definition whose content changed while its node did not, such as an edited integration script or app code, raises the patch number and is
  marked "cannot judge", for the person to look at.

Types are compared ignoring case and spaces, by `TypeChanges` (`DbDataKit.Lineage`), the same comparison the compatibility check makes
(`docs/lineage.md`, "The compatibility check"). A change of type that `TypeChanges.Compatible` lists keeps readers working and raises the minor
number; that list is empty, so `int` to `bigint` raises the major number.

The suggested version is the last version raised by the largest effect: the next major number with the others at 0, the next minor number with the
patch at 0, or the next patch number. A release with no change suggests the next patch number, since a version is cut once; the first release
suggests `1.0.0`. For example, after `sales 2.3.0`, dropping `discount` from `orders` and adding `channel` to `customers` gives two lines and
suggests `3.0.0`:

```
column 'channel' added to 'sales.customers' of the build-model 'customers' of 'models': minor, because adding it breaks nothing that reads the release
column 'discount' removed from 'sales.orders' of the build-model 'orders' of 'models': major, because removing it can break what reads it
```

### The needs a release derives

`ReleaseNeeds.Derive` (`DbDataKit.Releases`) works out what a release needs from the nodes of its definitions:

- Each model the release reads and does not contain is one need: a semantic model a dashboard, a report, an app or a semantic model reads, or an
  entity model an app reads. The need lists the members every reader uses, with their types where the reader's build knew them. However many
  readers there are, there is one need for the model. A reader that lists no members, such as a dashboard with a widget of semantic SQL or an app
  with code, may read any member: the need names it beside the members the others use.
- Each table the release reads and no definition of it writes is one need, with the columns every reader reads. A reader that lists no columns of
  the table is named the same way.
- A model or table the release contains or builds is no need. What people saved for themselves on a Gateway is in no release and adds nothing.

For example, three dashboards of the project `reports` over `finance`, reading `revenue` (decimal) and `region` (text) between them, derive one
need of `finance` with those two members; a release that also contains `finance` derives none. Two Build models reading `dbo.customers` of the
slot `crm`, one the columns `id` and `name` and one `id` and `region`, derive one need of that table with `id`, `name` and `region`.

A widget of semantic SQL, or of a saved query, names no members in its page's node (`ViewDefinitions.Uses`), so its page counts as a reader of any member.

## A project that follows a git remote

A project can live in a git repository hosted elsewhere (GitHub, Azure DevOps, GitLab, any git server) and be authored in the Workspace. The Workspace
keeps a checkout of the remote's branch in `projects/<id>/`, and that checkout is only ever the remote's branch: a draft is merged where the remote lives,
through a pull request, never inside the Workspace.

- **Made from a remote.** On the Workspaces page, **New project**, then **From a git remote**: the address, the branch (the remote's default when left
  empty) and the login. The server clones the branch into `projects/<id>/`. The same is `POST /api/v1/workspaces` with `"remote": {"url", "branch", "credential"}`.
- **Given a remote.** On a workspace's card, **Give it a git remote** (an administrator's; `PUT /api/v1/workspaces/{workspace}/remote`). The project and the remote
  are brought together without losing a commit: an empty remote, or one behind the project, is pushed the project's branch; a remote ahead of the project
  moves the project forward; a remote and a project that both have commits the other lacks are refused, and nothing changes. **Stop following the remote**
  (`{"remote": null}`) leaves the project in the Workspace only, and its drafts are merged there again.
- **The remote has moved.** The workspace's card fetches the remote when it opens and says when the remote has new commits; a fetch is answered from
  memory for 30 seconds after the last one (`POST /api/v1/workspaces/{workspace}/fetch`). A fetch that fails is shown on the card with its reason. A draft's
  Changes tab says how many of the project's commits the draft does not have.
- **Updating a draft.** **Update from the project** (the owner's, author role; `POST .../{id}/pull`) fetches the remote and merges its branch into the
  draft. A file both sides changed is left with both texts between `<<<<<<<`, `=======` and `>>>>>>>`, and the Changes tab lists it until the markers are
  gone. The person keeps the text they want, saves and commits; a commit that still holds markers in a listed file is refused. **Undo the update**
  (`POST .../{id}/pull/abort`) puts the draft back as it was. While an update waits, the draft's changes are counted from the commit the update takes in.
- **Merging.** **Merge into the project** (approver) pushes the draft's branch to the remote, the same push as **Push the branch**, and answers the
  page where the pull request is opened (for GitHub, Azure DevOps and GitLab; for another host, the person opens it there). The draft stays; its owner
  abandons it once the pull request is merged.

The login is a `vault:` reference, such as `vault:git/acme#token`, to a secret that holds the token, or `user:token`. The server reads it from the vault
when it connects, with the vault connections in `vaults/` of its volume and its suite certificate, as the Runner and the Gateway read theirs
([docs/vaults.md](../docs/vaults.md)). The token is presented only through git's login callback: it is never in the state, the settings, the remote's address
or the checkout's `.git/config`. Any other kind of reference (`secret:`, `env:`) is refused, and so is an address with a login in it. A remote that needs no
login has none.

Every clone and fetch goes through the outbound list as the operation `git.fetch`, and every push as `git.push`
([Where the Workspace connects](#where-the-workspace-connects)): a remote that is not listed is refused before anything connects, and the message names it.

Example: Ana's team keeps `orders` on GitHub. An administrator adds `https://github.com` to the outbound list and makes the project from
`https://github.com/acme/orders.git`, branch `main`, login `vault:git/acme#token`. Ana makes the draft `titles`, renames a view and commits. Bo pushes a
change to `main` on GitHub; the card says the remote has new commits, and Ana's Changes tab says the project has one commit the draft does not have. Ana
updates the draft; Bo's change and hers both stand. Her approver merges: the branch `ws/ana-titles` reaches GitHub, and the answer links to the page that
opens the pull request.

## A project's two areas: Files and Designer

A draft is edited in two areas, the same two for every kind of project, each with its own address and its own entries in the project's navigation:

- **Files** is the stock editor every kind has: the file tree, each file as the form generated from its format's schema or as YAML in the code editor, and the draft's tabs (Changes, Check, the kind's own tabs, Builds, History). Every file of every project can always be read and changed here. Its addresses are `/:workspace/:project/:draft/files/...` (a file's path after `files/`).
- **Designer** is the kind's own designed screens: pages laid out around what the person authors rather than around files (for a sync project, each replication's page with its tabs and the table mappings with the source and target side by side). A Designer reads and writes the same files of the same draft; it adds no format of its own. Its addresses are `/:workspace/:project/:draft/designer/...`, and its navigation entries are the kind's own (for a sync project, the project's replications and **New replication**).

The person moves between the two by clicking: a file in the Files tree, a replication or a mapping under Designer, or a link one area gives to the other. Nothing is remembered per person and there is no switch to set: the address alone says which area and which place is open, so a reload or a shared link opens the same one. A kind without a Designer shows only Files; a draft of a kind with one opens on its Designer, always: the landing page is fixed by the kind, not a choice stored per person or per draft (a person who wants Files clicks it, or keeps a link to a `files/` address).

Both areas edit one draft: an edit not yet saved in the Designer is still there, not saved, when the person clicks into Files, and the reverse; the draft's chrome (**not saved** with **Save**, the check's count, **Commit…**) is the same in both, and the check runs on the files whichever area changed them. A file the Designer cannot show (it does not parse, or it is of a format version newer than the screens know) is shown in the Designer as a line naming the file with a link that opens it in Files, never as an empty or partial screen. History, diffs and earlier texts of a file are the Files area's (History, Changes, a file's earlier texts); a Designer does not repeat them.

Why: one way to move between designed screens and raw files for every kind, so a person who learned it on one kind knows it on the next, and the stock editor is always there as the fallback for whatever a Designer does not offer yet (a key the screens do not show, a file they cannot read, a part of the project the Designer does not cover yet).

Example: in the sync project `erp-sync`, an engineer opens the draft `add-order-lines` and lands on the Designer, on the replication `erp-to-dw`. On the mapping `customers` she ticks two key columns, then wants `relationshipColumns`, which the Column Mapping tab does not offer: under Files in the navigation she clicks the mapping's file, it opens as a form with her two key columns already in it (not saved), she sets the key in YAML, clicks `customers` under `erp-to-dw` in the Designer's entries and is back on the mapping's Column Mapping tab, saves once and commits.

A kind's Designer is a web package of its own, registered with `@dbdatakit/workspace` (a component, its routes and its navigation entries), built and tested on its own; components any product uses go to `@dbdatakit/shell`. The sync Designer is `@dbdatakit/sync-ui` (`Shared/web/sync-ui`, an npm workspace like `store-ui`): the Sync server's authoring screens of a replication, restored, with everything that watched or operated a running replication left out. Why a package rather than a folder of the Workspace's: the Workspace's own package stays the frame and Files, and a later pass can put the screens that watch a replication beside the authoring ones for the console's Runner pages.

The sync Designer's server calls are answered in the Workspace's own process, from Sync's libraries under `Shared/src/DbDataKit.Sync.*`, so the column picker can ask as the person types. No call opens a database, and none runs a child process. Each is a route of a sync draft, `/api/v1/workspaces/{workspace}/drafts/{draft}/projects/{project}/sync/...`:

| Route | Role | What it answers |
| --- | --- | --- |
| `GET script-slots` | viewer | the script slots a binding can name, each with the levels it binds at (`metadataProvider` binds only at a connection) |
| `POST capabilities` `{"connection"}` | viewer | what the connection's driver offers: its readers, staging providers and writers, their settings, and the key each needs (`SourceKey`, `TargetKey`, `NaturalKey` or `None`). A built-in driver answers from the table `BuiltInDriverCapabilities`, which Sync's tests hold equal to what each driver registers; a driver the draft carries as `drivers/<folder>/driver.yaml` answers what the file declares. A compiled driver is not known offline: the answer is 404 with the reason. |
| `POST inferred-columns` `{"replication", "mapping"}` | viewer | the type each source column would get on the target, and the natural key the SCD Type 2 writer would derive, worked out by the code provisioning and a run use, over the source's columns in `catalog-cache.yaml` |
| `POST bulk-create` `{"replication", "tables": [{"schema", "table"}]}` | author | the mapping files Create mappings makes, one per table, with the columns of both sides from the cache and the columns of the same name paired, plus what would be inferred for each. Nothing is written into the draft: the caller saves the files. |

A question may carry the person's unsaved edits as `"unsaved": {"<path>": "<text>" or null}`, for `catalog-cache.yaml`, files under `config/` and `drivers/<folder>/driver.yaml`. The answer then reads the draft as the person sees it. Example: a cache refreshed and not saved yet goes with `bulk-create` as `"unsaved": {"catalog-cache.yaml": "..."}`, and the files that come back map the columns of the refreshed tables.

In `@dbdatakit/sync-ui`, one module asks these routes: `api/syncApi.ts`, with the hooks of `api/hooks.ts` over it. It sends every unsaved edit of those files with each question, at most 500. The package's test `boundary.test.ts` fails when another module calls a server, or when that module names any other route.

The databases, tables and columns are not a server call: the screens read the draft's `catalog-cache.yaml` in the browser through the Workspace's route that reads a draft's file, a refresh not yet saved included ([docs/authoring-metadata.md](../docs/authoring-metadata.md), "A sync project"). The Workspace server never runs a script a person wrote in its own process. **Test** on the Scripts tab runs the script in the test host, in the Workspace's sandbox, with the packages the server fetched for it and no network ([docs/authoring-metadata.md](../docs/authoring-metadata.md), "A script's test runs in the Workspace's sandbox").

A sync draft's libraries and drivers are installed and removed on the Libraries tab, with Sync's own code in the Workspace's process. Any author of the project installs into any draft of it, the draft of another person included, and the files are written into the draft at once, as **New file** writes: `libraries/<id>/library.csx` and `library.lock`, or `drivers/<id>/driver.yaml` (or `driver.csx` for a compiled driver). The packages are downloaded into the draft's `lib/` folders, which git ignores; a build restores them again for the platform it packages. Each install and removal is written to the management audit in the state (`sync.library.install`, `sync.driver.uninstall` and so on). **Validate** runs on a Runner, as the set's task `library-validate` ([docs/authoring-metadata.md](../docs/authoring-metadata.md#a-librarys-validation-runs-on-a-runner)). The routes are under the sync draft's `sync/`, beside the Designer's, and one more answers the set's lineage from the draft:

| Route | Role | What it does |
| --- | --- | --- |
| `GET libraries` | viewer | the draft's libraries, each with its packages, version and whether its `lib/` folder is restored |
| `POST libraries/install` `{"packages", "version", "id"?}` | author | installs a library at one exact version; a catalog id such as `mysql-connector` stands for its package |
| `POST libraries/sync` `{"id"?}`, `POST libraries/uninstall` `{"id"}` | author | restores one library or all of them; removes one |
| `GET drivers` | viewer | the draft's drivers and the ready-made templates a descriptor driver can start from |
| `POST drivers/install` `{"id", "version", "template"?, "library"?}` or `{"id", "version", "package", "driver_type"}` | author | installs a descriptor driver (from a template, or the minimal one) with its library, or a compiled driver from its package; an id already installed is refused before anything is downloaded |
| `POST drivers/uninstall` `{"id"}` | author | removes a driver |
| `POST lineage` `{"verb": "graph"\|"impact"\|"provenance", "node", "kind", "depth"}` | viewer | the set's lineage graph, or what a node feeds or is fed by |

Example: Ada installs `mysql-connector` 2.4.0 in Ana's draft `add-mart` of `erp-sync`. `libraries/MySqlConnector/library.csx` and `library.lock` show in the draft as changed files, Ana sees them at her next look, and the management audit records Ada's install with the project and the library.

A library installed by a catalog id is written under its package's id, as `dbdatasync library install` writes it. A built-in driver loads its library by the catalog id: the built-in MySQL driver loads `mysql-connector`. To install the library the built-in driver uses, type `mysql-connector` in the form's id field. Example: after Ada's install above, **Validate** on `MySqlConnector` against a MySQL connection says the driver requires `mysql-connector`, and a set that relies on the library loads the catalog's pinned one.

The tab does not warn about compatibility after an install. When an installed version lacks members a built-in driver uses, the first run on a Runner or **Validate** finds it. Example: Ada installs Microsoft.Data.SqlClient 4.0.0, and the tab shows the install; **Validate** against a SQL Server connection reports what the driver misses.

A compiled driver's packages are restored when it is installed. Only a library has **Restore** on the tab: in a new draft of a project whose compiled driver was installed in another draft, install the driver again to restore its packages on the Workspace server.

A sync project's engines come from the suite's engine registry (`DbDataKit.Connections.Descriptor`'s `engines/*.engine.yaml`, read into the web build), one list that the Files area's Sync forms and the Designer's screens both read (`useSyncEngines` of `@dbdatakit/workspace`): as a source the engines whose `sync_source` role is `supported` or `unverified`, as a target those whose `sync_target` is, each with the role's note; a role that is `planned` is shown as planned and not offered, and an engine with no Sync role is not listed. A driver the project carries itself (`drivers/<id>/driver.yaml` or `driver.csx`) is listed as custom and offered as both a source and a target, with the note that what it reads and writes is checked when the draft is checked; once the Workspace answers a connection's capabilities from the driver registry (as the old Sync server did), such a driver is offered only in the roles it has. Example: the new-connection form of Files offers `postgres: source and target` and `flightsql: source`, and a connection naming `flightsql` says under its form that it may be a source and not a target; a project's `drivers/legacy/driver.yaml` that lists readers and no writer is offered as `legacy (custom): source and target`, and the draft's check says it cannot be a target.

The registry is read into the web build, and no server is asked: the console's build is the list. A release that marks `sync_target` of `duckdb` as `supported` makes the console of that release offer DuckDB as a target, whatever version the Workspace or the Runner runs. This holds while the console and the Workspace of an install run the same release; when they can run different ones, a Workspace route answering its own build's registry takes over, so the list follows the server that checks and packages the draft.

The sync Designer's navigation lists the draft's replications and ends with **New replication**, the last entry, which opens a dialog asking only a name and a schedule (the old Replications page's form); the replication is made in the draft and its Overview opens, where the person picks the source's and the target's connections. With no connection in the draft the dialog says so and links to `config/connections/` in Files.

The frame is built (`WorkspacePage.tsx`, `draft.tsx`, `designers.ts` of `@dbdatakit/workspace`): the two areas, their addresses, the navigation and the chrome; the draft's unsaved edits are held by the frame (`useDraft`, `useDraftFile`), and a file's editor in Files saves on its own (the live check of a form) only what was typed in that editor, so an edit made in the Designer stays not saved until **Save**: a look should not save. Example: Ana turns **Enabled** off on a replication's page, then opens its `task.yaml` in Files to look; the form shows `enabled: false` marked not saved and leaves it so, and the check beside the form is about the saved text until she presses Save or types in the form.

What makes, moves or deletes a file writes into the draft at once, as the Files area always did: **New file**, the forms that make a file (New connection and New replication of Sync's set overview, New model, New script), **Move** and **Delete**; a file made only as an unsaved edit is deleted by dropping the edit. The Designer's own edits (a field, **Enabled**, a mapping) are unsaved edits until **Save**. Example: Ana makes the connection `crm` from the set overview in Files, and it is in the draft at once; she then picks `crm` as the source on a replication's Overview, and that change is marked not saved. The navigation always shows the Designer's entries and the Files tree, and a kind's overview cards (Sync's set overview, an integration's package) stay in the Files area.

A kind registers its Designer with `registerDesigner` (a `Navigation` and a `Page` component, the page routing the address after `designer/` itself). An address with only `?tab=<tab>` (where the Runner's screens link back) opens that tab of Files. Sync is the first kind with a Designer, and it covers what lives inside a replication; a sync project's connections and scripts are edited in Files. Its navigation lists the replications and ends with **New replication**. A replication whose files have errors in the draft's check shows the number of errors beside its name; the check reads the saved files. A replication's page (`designer/replications/<name>`) has three tabs:

- **Overview**: the source and target cards side by side the schedule and the tracking settings (`tracking:`). A card's connection is one of the draft's connection files; its database is one the draft's `catalog-cache.yaml` lists for that connection, with the line saying which server and channel read it and when. The tracking modes **Target** and **Both** keep a state table on the target, so they are offered only when the target connection's driver keeps one (`keepsStateTable` of the Workspace's `sync/capabilities`: SQL Server and PostgreSQL); otherwise they are disabled and the card says why. Example: Ana picks the MySQL connection `mart` as the target; Target and Both turn grey, the card says that `mart` (driver MySql) keeps no state table and to choose State only or Default, and a `task.yaml` that already says `mode: target` keeps it shown with that reason as a warning, which the draft's check also refuses.
  Under them are five sub-tabs, each with its own address:
  - **Notes** (the replication's own address): the replication's `notes`, in Markdown.
  - **Pipeline** (`.../overview/pipeline`): the Reader, Staging and Writer stages of `changeProcessing`, each with its kind and settings, and the delete reconciliation (`reconcile:`) under them. The readers are those of the source connection's driver; the staging providers and writers are those of the target connection's driver (the Workspace's `sync/capabilities`).
  - **Provisioning** (`.../overview/provisioning`): what every mapping may do to its target unless the mapping says otherwise (`provisioning:`), and the replication's plan below it, grouped by connection and side.
  - **Custom Transforms** (`.../overview/transforms`): the scripts bound to the replication's slots. The slots are the Workspace's `sync/script-slots`, and the scripts offered are the draft's enabled scripts of each slot.
  - **Bulk Load** (`.../overview/segmenting`): the named segmenting strategies a mapping's reload can use. **Try** in a strategy's editor runs it as it is written over one of the replication's mappings and a column, on the Runner the draft was last published to, and lists every candidate it proposes; nothing of them is kept (`docs/authoring-metadata.md`, "Rows and trials are answered, never kept").
- **Table Mappings** (`.../mappings`): a sidebar of the replication's mappings with the count of mapped columns of each, and **+** for a new one. Its overview lists the tables of the source database from the catalog cache, how many mappings read each, and **Create mappings** for the ticked tables. A mapping's editor has the two sides, each inheriting the replication's connection unless **Override for this table** is on (the database shown is the connection's), and under them the source filter (`filter:` of the source, a SQL predicate the reader adds to its `WHERE` clause), open with **FILTERS APPLIED** when the mapping has one. Under the filter, **Preview rows** shows the first rows of the source (20, 50 or 100), read on the Runner the draft was last published to, with the mapping as the draft has it (unsaved edits included) and the login its channel binds; nothing of them is kept. **Custom query, not a table** on the source side replaces the schema and table with a query (`query:`), edited in a dialog with whether it may be wrapped as a subquery; no row of it is read. Below are eight tabs, each at `.../mappings/<mapping>/<tab>`:
  - **Notes** (`notes`): the mapping's `notes`, in Markdown.
  - **Column Mapping** (`columns`, where the sidebar opens a mapping): **Auto-map by name**, each target column's source column, target type and transform, the primary key, the relationships, and the columns the mapping records of its tables compared with the catalog cache.
  - **Custom Transforms** (`transforms`): the scripts bound to the mapping's slots, each inheriting the replication's binding, else the source connection's.
  - **Bulk Load** (`segmenting`): how the table divides for a reload (`defaultSegmenting:`): the whole table, buckets of a column, a fixed list of ranges or values, or one of the replication's segmenting strategies with this table's column.
  - **Provisioning** (`provisioning`): what the mapping may do to its target, each setting the replication's unless set here, and the mapping's part of the replication's plan. The tab's name carries the number of statements that plan would run.
  - **Pipeline** (`pipeline`): the mapping's own Reader, Staging and Writer in place of the replication's, for Change Processing and for Bulk Load, the natural key of the SCD Type 2 writer, and the mapping's own delete reconciliation.
  - **Diagnostics** (`diagnostics`): **Trace stage timing** (`traceTiming:`), which records how long each stage of a pass took onto the run.
  - **Verify** (`verify`): the mapping's verification checks (`verification:`): a row count, a sum, two statements of your own or a script, each comparing the source and the target.
- **Quality Checks** (`.../checks`): the replication's `checks:`, listed with their kind and severity. **Add check** opens a form for one of the seven kinds, and **Add to the list** puts it in `task.yaml` as an unsaved edit. The draft's check then reads it as a Runner would.

The page's chrome has **Enabled** (it takes effect on a Runner when the set is published), **Save settings** (it saves `task.yaml`) and **Delete**, which asks twice and then removes the replication's folder from the draft. Each change on the page is an unsaved edit of the file it belongs to, written as a change of that value only, so comments and keys the page does not show stay in the file. **Create mappings** asks the Workspace for the files (`sync/bulk-create`, with the draft's unsaved edits) and puts them in the draft as unsaved edits, one per ticked table, named `schema.table`: the columns of the same name are paired, both sides' columns from the cache are recorded, the mapping states no key of its own (the source's key is used), and no target type is written (the target's types are inferred when it is provisioned). A target table the catalog cache does not have gets every source column. The overview then lists what was made: for each mapping, how many target types are inferred and the natural key the SCD Type 2 writer would derive, or why there is none, what could not be captured of a side, and the tables skipped because a mapping of that name exists.

Column Mapping shows a target type nobody set as the type the Workspace infers from the source column (`sync/inferred-columns`, the code provisioning runs), in grey; typing a type writes it into the mapping, and it then stays as typed when the source changes. Example: Ana ticks `dbo.Lines`, which has no primary key, and `dbo.Customers`, keyed on `id`, for a PostgreSQL target, and clicks **Create 2 mappings**. The overview says `dbo.Lines` has 3 target types inferred and no primary key to derive a natural key from, and `dbo.Customers` has the natural key `id`. On `dbo.Lines`, Column Mapping shows `date` in grey as the type of `shipped_on`, and `targetType` is not in the file; on the Pipeline tab the natural key says the table has no primary key, and **Enter it by hand** takes one.

A mapping's editor changes the mapping only when the person changes something on it. Opening a saved mapping leaves its file as it is, so looking at a mapping never marks the draft not saved. Picking a side's table writes that side's columns from the catalog cache into the mapping (`sourceColumns` or `targetColumns`) at once, as an unsaved edit. While nobody has edited the column pairs, picking a table also pairs the columns that have the same name on both sides. A table the catalog cache does not have removes that side's columns from the mapping. Example: Ana opens the saved mapping `dbo.orders`, whose column pairs are empty, and the draft stays saved. She picks `dbo.order_lines` as its source table: `sourceColumns` now lists that table's columns from the cache, the columns with the same name on both sides are paired, and the mapping is marked not saved.

The schedule on the Overview keeps only the settings of the mode it shows, because Sync reads one set of settings for each mode:

- **Continuous**: the replication runs every `frequencySeconds`, and its worker stops after `idleTimeoutSeconds` without a changed row.
- **Periodic**: the replication runs on `cronExpression`.

Switching the mode removes the other mode's settings from `task.yaml`. Switching to Periodic writes the cron expression the replication had, or `*/15 * * * *`. Switching to Continuous writes `frequencySeconds: 60` and no idle timeout. Example: the replication `orders` runs Continuous with `frequencySeconds: 60` and `idleTimeoutSeconds: 120`. Ana switches it to Periodic, and `task.yaml` now has `cronExpression: "*/15 * * * *"` and neither of the other two. When she switches it back to Continuous, the file has `frequencySeconds: 60` and no cron expression, and she types the idle timeout of 120 again if she wants it.

The pickers, the overview and Column Mapping read the catalog cache as the draft holds it. A connection the cache has nothing for shows a line saying so, and its pickers stay empty until its catalog is read into the cache. Three buttons read a database again through the console, which starts the read on a Runner as the person:

- **Refresh catalog** on an endpoint card whose connection is one of the draft's and has nothing in the cache: the whole connection.
- **Refresh** on the Table Mappings overview: the replication's source connection.
- **Refresh** beside each side of a mapping's cached-metadata card: that side's table.

Each opens the channel picker of the Files area's Catalog tab, reads in the channel chosen, and lists the tables and columns added, removed or retyped before anything is replaced ([docs/authoring-metadata.md](../docs/authoring-metadata.md), "The catalog cache"). **Accept** puts the new cache in the draft as an unsaved edit of `catalog-cache.yaml`, which the pickers and Files show at once; **Save** keeps it. Accepting a read does not change any mapping: the cached-metadata card then compares the mapping's own columns with the new cache. Example: on the mapping `dbo.Invoices`, Ana presses **Refresh** beside Source, keeps the channel `dev` and presses **Refresh**. The panel says "1 column added" and lists `App.dbo.Invoices.segment`. She presses **Accept**, and the card now says "the catalog cache has 1 column added (segment)"; she adds the column to the mapping on Column Mapping.

A Runner runs the build that was published, never the draft. The page's rail has **Build and publish…**, a link to the Builds tab of the same draft in Files (`.../files?tab=builds`). There the person makes the build and publishes it from its panel, which deploys it through the console ([docs/publishing.md](../docs/publishing.md), "Publishing from the Builds tab"). The browser's **Back** returns to the replication. A build reads the files the Workspace server holds, so the card says when the draft has edits that are not saved and that the build leaves them out. Example: Ana turns **Enabled** off on `orders`, and the card says "One edit of this draft is not saved, so a build leaves it out." She presses **Save**, then **Build and publish…**, makes the build, stages it on the Runner `plant` in `dev` with `source-db=erp` bound, and presses Back to return to `orders`.

The rail also says what a Runner does not run yet. When the console has deployed a build of the draft to a Runner, the card **Unpublished changes** names that version and channel and counts what came after it: the draft's commits after the commit the build was made from, the unsaved edits of this replication's files, and the unsaved edits of the files every replication uses (connections, scripts, drivers and `catalog-cache.yaml`). The console's deploy record, the build and the draft's history are read through the console; no Runner is asked. Example: version 1 of `plant` is staged on `dev` of the Runner `plant`. Ana turns **Enabled** off on `orders`, and the card says "Version 1 on dev of plant was built before unsaved edits of 1 file of this replication." On `customers` the card does not appear, because that edit is not one of its files.

The Provisioning sub-tab asks the Workspace for the replication's plan (`provisioning-plan`), made from the catalog cache and the draft as the person sees it: the request carries the unsaved edits, as the `sync/` questions do. While the person edits, the plan is asked again once the edits have stayed the same for a moment (300 ms), and the previous plan stays on screen until the new one arrives. The tab says how many unsaved edits the plan includes. The Files area's Provisioning tab asks with the same unsaved edits when the person presses **Plan from the catalog cache**, and says how many it included. **Apply** runs the version on the Runner, so a statement that comes from an unsaved edit is applied only after the edit is saved, built and published. **Plan again** asks again, and a save asks again too. Each statement is shown once, with the mappings that need it, and **Copy** copies a group's statements as a script. **Apply** on a mapping runs the set's task `provision` of the version the console last deployed to a Runner, through the console as the person, as the Files area's Provisioning tab does, and shows the run's outcome and each statement it ran. Without a build of the draft on a Runner the tab says so and offers no **Apply**. Example: Ana opens **Provisioning** on `orders`; the group `target-db · target` shows `CREATE TABLE "public"."orders" ...` for the mapping `orders`, and **Apply** `orders` runs it on the Runner `plant`, which reports "Done: Create the table of orders".

Each mapping named in the replication's plan is a link to that mapping's Provisioning tab, which shows the same plan for that mapping alone, with its settings above it. The plan is the replication's, asked with the draft's unsaved edits, so a mapping that is not saved yet is planned too. The tab's name carries the number of statements, and the number follows each edit. Statements are applied from the replication's Provisioning tab.

The plan of a target table that is missing always holds its `CREATE TABLE`, and says who runs it, as a pass of the run decides:

- **Create target table if missing** is on: the first pass creates the table with that statement.
- The setting is off: a pass does not create the table and fails until it exists. The person applies the statement, creates the table another way, or turns the setting on.

**Alter target columns if missing or changed** is said the same way for an `ALTER TABLE`. Example: Ana creates the mapping `dbo.Lines`, whose target table `dw` does not have, and does not save it. Its Provisioning tab reads **Provisioning 1**, shows the `CREATE TABLE` the target would run and says that a pass does not create the table. She turns on **Create target table if missing**; the tab still reads **Provisioning 1**, now says that the first pass creates the table, and the hint says the mapping's unsaved edits are included. On the replication's Provisioning tab, the name `dbo.Lines` beside that statement opens the same tab.

A query source has no columns in the catalog cache, so the mapping records them itself (`sourceColumns`), as the Runner reads them. When the source is a query, the Column Mapping tab starts with the card **Query columns**, which lists the columns the mapping records. **Describe columns…** opens the channel picker, and **Describe columns** asks the Runner to describe the query in the channel picked, with the login that channel binds; the query is described and never run, so no row comes back. **Use these columns** writes the columns into the mapping as an unsaved edit. While nobody has edited the column pairs, the target's columns of the same name are paired with them. A query that changed is described again. Example: Ana turns on **Custom query, not a table** on `orders`, writes `SELECT id, total FROM dbo.Orders`, and presses **Describe columns** in `dev`. The panel says "2 columns: id int, total decimal(12,2) null"; she presses **Use these columns**, Column Mapping lists `id` and `total`, and **Save mapping** writes both under `sourceColumns`.

Each endpoint card on the Overview has **Test**. It opens the channel picker and runs the Runner's binding test of the card's connection in the channel picked, through the console as the person: the binding, the connection, the login and the connect, each with its state and the Runner's reason. No row comes back, and the draft needs no build. A channel that does not bind the connection's slot cannot be tested. When a channel does not bind it, production as any other (with the production warning), the picker offers **Set up `<connection>` for development**: the console stores the login on the Runner, copies the draft's connection file there and binds the slot in the channel ([docs/authoring-metadata.md](../docs/authoring-metadata.md), "Before anything is published: Set up for development"). The same picker is used by every Refresh button and by **Describe columns**. Example: Ana picks `target-db` as the target and presses **Test**. `dev` does not bind its slot, so the panel offers **Set up target-db for development**; she types the login `dw_dev` and its password, the console binds the slot in `dev`, and the picker then offers `dev` with **Test**.

Below the provisioning plan, the replication's Provisioning sub-tab shows the card **Newest preflight**: the newest run of the set's `preflight` in a channel the draft was published to (the newest deploy first, the others in a picker), read through the console. It shows the run's version, outcome and time, its link on the Runner, and what the run found for each mapping of the replication and for where the replication keeps its state. A mapping's Provisioning tab shows the same card with that mapping's findings only. A preflight runs when a version is served in production, and on **Re-check** on the Runs tab in Files; before the draft is published the card says that no channel has a version with a preflight. Nothing of the run is committed. Example: Ana stages `plant` on `dev` and presses **Re-check** on the Runs tab. On `orders`, the Provisioning sub-tab then says "preflight of version 1, succeeded" with a link to the run, and lists under `orders` the error "The run login of 'target-db' may not UPDATE dw.public.orders."

Example: on `dbo.Lines`, Ana opens **Verify**, clicks **Add check**, names it `rows` and keeps the kind Row count. On **Bulk Load** she picks **Custom: a segmenting strategy**, keeps the replication's strategy `by-month` and types the column `shipped_on`. She presses **Save mapping**: the file has a `verification:` list with the row count and `defaultSegmenting: [{mode: custom, strategyName: by-month, column: shipped_on}]`.

Example: on the replication `orders`, Ana picks the target `dw` and the database `warehouse` on the Overview, opens Table Mappings, ticks `dbo.customers` and `dbo.invoices` and clicks **Create 2 mappings**. Two files appear under `config/replications/orders/table-mappings/` marked not saved; `dbo.invoices` has no key in the source, so on its Column Mapping tab she ticks `invoice_no` under Primary key, presses **Save mapping**, then **Save** in the chrome for the rest.

## Agent projects

A project of kind `agent` holds agent definitions, their instructions, skills and knowledge
([docs/agent-tools.md](../docs/agent-tools.md#agent-projects) lists the folders). Beside the Files area and the Check tab it has:

- **The Conversations tab.** **Run conversations** runs the scripted test conversations of the saved draft and shows each turn: what was said, the
  tools called, the answer, what the model was given and which checks held. No model is called
  ([docs/agent-tools.md](../docs/agent-tools.md#scripted-test-conversations)).
- **A preview under a knowledge file.** It says which agents of the project the typed text reaches, and why.

A new agent project starts with one agent, one instruction for every agent and one conversation that passes.

## Adding a kind of project

A kind of project (the `action` kind of `DbDataKit.Actions` is one; a knowledge project would be another, beside the app, build, store, sync, integration and agent kinds) is one class and one line in
the server: everything else reads the kind from the registry. A kind added this way gets, with no other code, the **New project** choice and
`project create --kind`, a first commit from its template, the Check tab and the check beside an open file, forms for the files it names, a build
and its Builds tab, and publishing from the Builds tab through the console.

1. **The class.** Write an `IProjectKind` (`DbDataKit.Authoring`) in `Shared/src`: in `DbDataKit.Authoring.Server`, or in a library of the kind's
   own that it composes when the kind brings its own reader. It has a `Name` (what the state keeps and what `--kind` and the API say), a `Title`
   and a `Description` for the screens, and `Template`, the files a new project starts with.
2. **The check.** `CheckAsync` reads the draft with the kind's own reader, the same code that reads the files where they are published, and answers
   each finding with a code, the file and the line. A damaged file is a finding, never an exception.
3. **The forms.** `FileSchemas` names the files the Files area shows as forms (a glob such as `steps/*.yaml`, the schema's id, what such a file
   is), and `Schemas` holds the JSON schemas by id; a schema may refer to another by its id. The server serves both with the kinds
   (`GET /api/v1/project-kinds`), and the editor draws the form from the schema with the kind's check beside it. Keep the schema and the reader in
   step with a test that reads a file the schema describes. A schema that is not JSON, or a form that names a schema the kind lacks, stops the
   server's start naming the kind. A kind with knowledge files says which they are in `KnowledgeFilePattern`, a regular expression over a file's
   path that the server serves with the kinds, and the Files area offers the knowledge preview on those files.
4. **The build.** A kind that publishes something sets `Produces` and writes it in `ProduceAsync`, after the server has checked the draft: a Runner
   package (`package.yaml` and `files/`), or Gateway definitions with `ProjectDefinitionFolder.Write` (a folder per definition: its manifest and
   its files).
5. **The publish.** `Publishes` lists where it goes: `ProjectPublishRoute.GatewayDefinition("<definition kind>", ...)` for definitions of a kind
   the Gateway's registry has ([docs/publishing.md](../docs/publishing.md#a-kinds-gateway-definitions)), `runner`/`package` for a package. The
   console deploys by the route and has no code per kind. A definition kind new to the Gateway is added to
   `DefinitionKindNames` and `GatewayDefinitionKinds` (`DbDataKit.State`), from which releases read what they promote; a kind each group keeps as
   its own also goes in its `KeptPerGroup`.
6. **The registration.** Add the kind to `StandardProjectKinds.Create`. It is the one list of kinds: the state keeps any kind's name, and the
   command line's usage, the API and the screens read the kinds from it.
7. **The records.** A new file format gets its entry in `docs/formats.json` and its row in `docs/ui-editors.md` (the editor is the Workspace's Files
   form, `KindFilePanel.tsx`, until the kind has a Designer).
8. **The test.** A test like `WorkspaceRecipeKindTests` registers the kind with the server (`WorkspaceSettings.MoreKinds` adds a kind for a test)
   and proves the template, a finding with its file and line, the build's contents and the deploy of what the build made.

Screens of the kind's own are optional and come after: a Designer is a web package of its own registered with `registerDesigner` (see "A project's
two areas"), which the console's `ServerModule.tsx` registers as it does the sync Designer. A tab or a call that only one kind has (Build's Compare,
Sync's Provisioning) is the kind's own code, not part of the recipe.

Example: the checklist kind of `WorkspaceRecipeKindTests` starts a project with `checklist.yaml` (`name:` and `items:`), shows `checklist.yaml`
and `steps/*.yaml` as forms, finds `CHECKLIST-001` on line 1 of `checklist.yaml` when the name is missing, writes
`artifact/definitions/<project>/manifest` and the steps as files when built, and is published to a Gateway as the definition `checklist/<project>`.

## A table's rows in the grid

A table file of a draft opens in Files in a grid, with **YAML** one click away: `samples/<schema>/<table>.yaml` in a build, store or sync project,
and `seeds/<schema>/<table>.yaml` in a build or store project. The format is `DbDataKit.SampleData`'s table file (its README, "Table files"), and the
grid is `@dbdatakit/data-grid`. A person types in the cells, or copies a range in Excel and pastes it into a cell. Each cell is checked against its
column's type as it changes, and a cell that does not fit is marked and listed under the grid with its row and column. **Save** writes the rows into
the file, one row per line; the columns, the hints for generated rows and the comments outside the rows are kept as they are and are edited in the
YAML.

Where the types come from:

- A build project declares the table (`models/<schema>/<table>.yml`, or `models/<schema>.<table>.yml`): from its `columns`, with its `grain` as the
  key. The line above the grid names the model file and opens it.
- No model declares the table, or the project is a store or sync project: from the file's own `columns` written as `{name, type}`. A column with no
  type is not checked.

Example: Ana opens `samples/staging/customers.yaml` (`columns: [customer_id, name, joined_on]`, no rows yet). She clicks **Add row**, then pastes
three rows copied from a spreadsheet with its header row into the first cell. The grid leaves out the header, shows three rows and marks
`2024-02-30` in **Joined on**: "A date as YYYY-MM-DD." She types `2024-02-29`, the mark goes, and **Save** writes
`- [2, Grace, 2024-02-29]` into the file.

## A store project's sample rows

The **Sample** tab of a store draft shows sample rows for each entity of its models. It runs the draft's `samples/<model>/<entity>.sql` and
`.yaml` files and generates rows for an entity that has neither (`DbDataKit.SampleData`'s README, "Store models"). A person sets **Seed** (1 at first) and
**Scale** (100 at first, from 1 to 10,000) and clicks **Sample**. Each entity shows its table, how many rows it has, where they came from and its first 50 rows in the grid. The
same seed shows the same rows, so a change to a sample file can be compared run to run. Nothing in the draft changes.

The Workspace server makes the rows in its own process, in an in-memory DuckDB that reads only the draft's `models/` and `samples/` and loads no
extension. A sample file that does not load stops the run, and the tab shows the message with the file and line.

Example: the model `mdm` has the entities `territory` and `customer`, and the draft has `samples/mdm/territory.yaml` with two rows. Ana opens
**Sample**, sets the scale to 20 and clicks **Sample**. `mdm.territory` shows its two rows "from samples/mdm/territory.yaml", and `mdm.customer`
shows "20 rows, generated from its attributes".

## A sync project's sample source tables

The **Sample** tab of a sync draft shows sample rows for the source tables of one replication. Each table that a mapping of the replication reads
is filled from `samples/<schema>/<table>.sql` or `.yaml`, with the schema and table as `catalog-cache.yaml` spells them, and a table with
neither gets generated rows (`DbDataKit.SampleData`'s README, "Sync projects"). A person picks the **Replication**, sets **Seed** and **Scale** as
on a store project's Sample tab, and clicks **Sample**. Each table shows how many rows it has, where they came from, the connection it is read on,
the mappings that read it and its first 50 rows in the grid. Nothing in the draft changes.

The replication then runs on those rows, and **Target rows** shows each target table after the run: its row count and first 50 rows, the mappings
that write it, why a pass failed, and what of the mappings the run left out. Source filters and column expressions run in DuckDB, and one DuckDB
refuses is left out. Scripts, hooks, relationship columns and a writer other than `ChangeApply` or `DeleteInsert` are always left out. The run is on two DuckDB files in a temporary folder, so no database is opened
(`DbDataKit.SampleData`'s README, "Sync projects").

The columns, types and key of each table come from the draft's `catalog-cache.yaml`, so no database is opened. A draft without the file is asked to
refresh the catalog of the replication's source connection first. Two mappings that read one table share its rows. A mapping that reads a query, or
more than one source, has no table to fill; the tab lists it under "Not sampled".

Example: the replication `orders` reads `dbo.orders` and `dbo.customers` on the connection `crm`, and the draft has `samples/dbo/customers.yaml`
with two rows. Ana opens **Sample**, picks `orders`, sets the scale to 20 and clicks **Sample**. `dbo.customers` shows its two rows "from
samples/dbo/customers.yaml", and `dbo.orders` shows "20 rows, generated from its columns". Under **Target rows**, `public.customers` holds her
two rows and `public.orders` holds 20 rows. A mapping with the filter `status = 'open'` gives only the open ones.

## A project's seeds

A seed is the rows of a reference table that a project keeps in `seeds/<schema>/<table>.yaml` or `.sql` and that every deploy loads, the same in
each channel. After a load, the table holds exactly the seed's rows: new keys are inserted, changed rows are updated and other keys are deleted
(`DbDataKit.SampleData`'s README, "Seeds"). The **Seeds** tab of a build or store draft shows them. It is in the row of tabs under Files, with
**Changes** and **History**.

The tab lists each seed with its table, its file, how many rows it has, its key and its delete guard, then its first 50 rows in the grid. In a build
project it also names the connections the seed is loaded on, which are those of the mapped model the seed fills. Clicking the file opens it in
Files: a `.yaml` seed in the grid with **YAML** one click away, a `.sql` seed in the file editor. **Preview** runs the seeds again after a file was
saved.

Where a seed's table comes from:

- A build project: a mapped model (`models/<schema>/<table>.yml`), so `seeds/raw/customers.yaml` fills `raw.customers`.
- A store project: an entity of a model, so `seeds/mdm/territory.yaml` fills the entity `territory` of `models/mdm.yaml`. A seed whose folder names
  no model of the draft is listed as an error.

The Workspace server runs the seeds in its own process, as a deploy runs them, in an in-memory DuckDB that reads only the draft's `seeds/` and
`models/`. It writes nothing and does not open a target. The seeds run with no time limit, as the Sample tab's rows do, because a seed reads only
the draft's own files; a file under `seeds/` over 10 MB gets a warning. Build's engine calls have a time limit ("How long Build's engine may run", below). A seed a deploy would refuse is shown with its message, file and line, for example
two rows with the same key: "seeds/mdm/territory.yaml, lines 3 and 4 ...". Edits not yet saved are left out of the run, and the tab says how many
there are.

**Add seed** (author) lists the tables of the model that have a key and no seed. The person picks one and a form: its rows in the grid (`.yaml`,
written with the table's columns and no rows) or a query (`.sql`). The file is written into the draft and opens in Files.

What a deploy would load:

- A store project: the tab shows the Deploy tab's form without the contract. **Dry run** builds the draft, has the console deploy the build to a
  Runner's channel, and runs the model's task `deploy` there with `dry_run`, which changes no table. The result lists each seed with the rows the load would insert, update and delete in that channel.
- A build project: the tab says that the count is not offered. A build project's seeds are loaded by the task `seeds` of its operations package, and
  this Workspace does not build that package yet.

Example: the store model `mdm` has the entities `territory` and `customer`. Ana opens **Seeds**, picks `mdm.territory` and clicks **Add seed**. The
draft gets `seeds/mdm/territory.yaml` with `columns: [code, name]` and `rows: []`, and the file opens in the grid. She types two rows, saves and
clicks **Preview**: the seed shows "2 rows, key code; a load may delete at most 50% of its rows (the default)". She types `dev` in **Channel** and
clicks **Dry run**: the row for `mdm.territory` shows 2 inserted, 0 updated and 0 deleted.

## A build project's tests

The **Tests** tab of a build project runs the draft's tests (`tests/metadata/*.sql` and `tests/models/*.yml`) on the saved files: **Run tests** is the operation `test run`, the same one an integration's tests use, and an agent's `test_run_on_workspace`. It needs no build, no Runner and no database. The Workspace runs the tests in its own process with Build's engine, on an in-memory DuckDB that cannot read a file or reach the network; a model test gives its own rows.

Each test shows whether it passed, failed, warned (a test of severity `warning` does not fail the run) or could not run. A failing or warning test shows the rows that violate it, the first 10 of each, and a button opens its file. A project with errors runs no test and shows the findings.

Example: the model test of `marts.orders` expects a total of 41.00 and the model gives 40.00. **Run tests** says "7 of 8 test(s) passed, 1 failed", and under the failing test a table holds the row the model returned that the test did not expect, with `amount` 40.00.

## A build project's support matrix

The **Support** tab of a build project answers how each engine of the draft's connections supports each construct of DuckDB's SQL (native, translated, approximated, emulated, unsupported or unverified), with the matrix's notes. It is the operation `matrix show`, made from the same catalog as Build's page [`reference/matrix.md`](../DbDataBuild/docs/reference/matrix.md), and the tab links that page for the whole matrix and the rewrites. A connection whose engine Build builds nothing for, such as an Oracle source, is named as not in the matrix.

Example: a project with one connection `warehouse` of engine `postgres` shows one column, `postgres`.

## How long Build's engine may run

The Workspace server runs Build's engine in its own process for a build project: the check, compile, the compiled text of one model, sample runs,
lineage, import from the catalog cache, the packages it publishes and the offline project commands. Each call has a time limit, 120 seconds unless
`build_time_limit_seconds` in `server.yaml` sets another: a whole number of seconds from 5 to 3600. Any other value stops the start and names the
file and the line.

When a call runs past the limit, the server answers the request at once with "Build took too long", and the draft's check or compile shows it as an
error with exit code 124. The engine checks the limit between its steps and stops at its next one. What a call made after the limit is thrown away,
and the draft does not change. To give a large project more time, an administrator raises `build_time_limit_seconds` and restarts the server.

Example: `server.yaml` has `build_time_limit_seconds: 300`. Ana clicks **Check** on a draft with 2,000 models, and the check runs for 200 seconds and
shows its findings. With the default of 120 seconds, the same check is answered after 120 seconds: "Build took too long: the call ran past this
server's limit of 120 seconds and was stopped."

## Reading a database while authoring

The Workspace holds no login of a customer database and never opens one. What a project's databases hold is read on a Runner, as a task run as the person who asked, with the login a channel binds to the project's slot: discovery of databases, schemas, tables and columns, a query's columns, the connection test, and each package's `preflight` before it is served in production. Before anything is published, **Set up for development** binds a slot in a non-production channel on the Runner with a login the person types once (it is sent to the Runner and kept nowhere in the Workspace). What discovery finds is committed in the draft as `catalog-cache.yaml` with the channel and Runner group it was read from, refreshed only on request with the difference shown, and read offline by the pickers and the draft's check; no row, sample, value statistic, login or address is kept. The design, with what is built and examples: [docs/authoring-metadata.md](../docs/authoring-metadata.md).

## The secrets of a project's connections

The **Secrets** tab of a draft (Files area) lists every secret reference the draft's definitions name, where a deploy of the project bound it on a Runner, and whether that Runner holds it. It reads the references from the draft's YAML and JSON files, the unsaved edits included; the files under `rendered/` and the docs are left out, and a comment line names none. The browser asks the console for the project's deploys and asks each Runner they went to for its secrets overview (`GET /api/v1/secrets/overview`, through the console's relay as the signed-in person). The Workspace server is never asked whether a secret exists, because it does not hold one.

Each line is one reference with the files and lines that name it, then one row per Runner and channel the project was deployed to:

- **held by the Runner**: the Runner's store holds the `secret:` name.
- **missing on the Runner**: the reference is a `secret:` name the Runner's store does not hold, so a run that uses it fails. Set it in the slot's binding on the Runner's Packages screen, or with `sudo dbdatakit runner secret set <name>` on the Runner's machine.
- **outside the Runner's store**: the reference is `env:`, `file:` or `dpapi:`, which the Runner resolves on its own machine and cannot report on.
- **not known**: the Runner did not answer, or the person is not an administrator of it (the overview needs that role there); the row says which.
- **not deployed to a Runner yet**: no deploy of the project went to a Runner.

A row also says what on the Runner uses the reference ("bound for `erp-sync/orders`"), or "not bound there" when that Runner's binding gives the slot another connection. Lines that need somebody come first: missing, then not known, outside and held.

Example: the sync project `erp-sync` names `secret:dbdatakit:sync:connection:source-db` and `secret:dbdatakit:sync:connection:target-db` in its two connections and `env:SFTP_KEY` in its SFTP connection, and was deployed to the Runner `plant` in `prod`. The tab shows `target-db` first, "plant, erp-sync in prod: bound for erp-sync/orders; missing on the Runner", then `env:SFTP_KEY` as outside the store, then `source-db` as held.

A `Secret` parameter of a reader, writer or script in the sync Designer offers the draft's `secret:` references as choices, each with its state on the Runner. A reference the draft does not name yet can still be typed.

## Where the Workspace connects

The Workspace's outbound list names the places the Workspace server's own process may connect to: the package sources and the git remotes of the projects. The list is the line `outbound:` of the server's settings file, `workspace.yaml` (see [The server's settings](#the-servers-settings)). An administrator edits it in the console, on the Workspace's page of projects (the card **Outbound list**), in the console's configuration repository, or with a command for a scripted install:

```
sudo dbdatakit workspace outbound set https://api.nuget.org https://nuget.example.com ssh://github.com
sudo dbdatakit workspace outbound show
sudo dbdatakit workspace outbound clear      # no list: the server connects anywhere
```

- The server has no list: it connects anywhere.
- The list is empty (`outbound set --none`): the server connects only to the destinations it adds itself.
- The list names destinations: the server connects only to them and to the destinations it adds itself. A call to any other address, such as a Runner's, fails before it connects. The server logs a warning and writes an entry to the management audit in its state with the command `outbound.refused`, the host and port, and the operation (for example `refused: git.push`). The line never holds the address's path, query or login.
- An entry that is not valid is refused with a message naming it, and nothing is stored.

A change is used at once when it is saved on the screen or arrives from the console's repository. The server reads its list again every 10 seconds, so a change made with the command is used within that time. `outbound_refresh_seconds` in `server.yaml` changes the interval: a whole number of seconds from 1 to 3600. Any other value stops the start and names the file and the line. Each change made on the server is recorded in the name of the person who made it, for the console to take into its repository, and is an entry in the management audit with the command `outbound.set`.

The list is not read from `server.yaml`. A `server.yaml` that still has an `outbound:` line stops the start, and the message says where the list is edited now; remove the line after setting the list with `outbound set`.

The list is not read from the server's state either: a list an earlier release kept there is not used, so set it again in `workspace.yaml`.

When a project follows a git remote, the server clones, fetches and pushes it only when the remote is listed (`git.fetch`, `git.push`). An entry is `scheme://host[:port]`; the full form is in [`DbDataKit.Outbound`](../Shared/src/DbDataKit.Outbound/README.md).

The server restores NuGet packages in its own process, for an integration and for a Sync set's libraries and drivers, and every restore goes through the list as the operation `nuget.restore`. To allow nuget.org, add `https://api.nuget.org`. A package source that is not listed is refused before anything connects, and the check or the install names the refused address. Bun, which an app's build starts, opens its own connections, and the list does not limit them.

The server adds the destinations it needs for its own work to its own checks, so they need no entry:

- the console it joined (`join-request.yaml`), from the join on;
- the telemetry endpoint of the `telemetry:` section, when telemetry is on.

They are never stored in the list, and the card shows them labelled "added by the service".

## The server's settings

The settings a person chooses for the Workspace server are one file, `workspace.yaml`, in the server's configuration folder in the console's configuration repository. The console's repository keeps it in `servers/<instance id>/workspace.yaml` and sends it to the server, which keeps a copy in its volume and reads it from there. The server so runs with its settings while the console is down. How the console sends a server's configuration folder, and how a conflict between a change on the server and one in the repository is shown, is in [the console's README](../DbDataKit/README.md).

```yaml
schema: workspace-settings/1
outbound:
  - https://api.nuget.org
  - ssh://github.com
logs:
  level: warning
```

- `schema` is `workspace-settings/1`. Another value is refused and names the file.
- `outbound` is the server's outbound list ([Where the Workspace connects](#where-the-workspace-connects)). No line: the server connects anywhere. An empty list: it connects only to what it adds itself.
- `logs` is the level the server writes its log at and the days it keeps it (`level`, `keep_days`; [docs/error-handling.md](../docs/error-handling.md#the-log-a-service-keeps)). An administrator sets it on the console's Logs page under Keep, and the server reads it again each time the folder arrives, without a restart. No section: `information` and 14 days.

The file is read strictly: an unknown key, a list that is not a list, or an entry that is not a destination is refused with the file and the line. A configuration folder the console sends with such a file, or with any file other than `workspace.yaml`, is refused, and the server keeps the copy it had. A file edited by hand on the server shows on the console as a change no one recorded.

## The server's directory

`server.yaml`, the join request and the startup logs are in the data folder. The other paths below are in the volume, `DBDATAKIT_VOLUME_WORKSPACE` (`/volume` in the image), or in the same folder when that is not set ([docs/configuration.md](../docs/configuration.md#the-workspace)).

| Path | What |
| --- | --- |
| `server.yaml` | the `state:` section (engine and connection of the SQL Server or PostgreSQL database the server keeps its state in; `DBDATAKIT_STATE_WORKSPACE_ENGINE` and `DBDATAKIT_STATE_WORKSPACE_CONNECTION` win over it, and a server with SQLite or nothing named does not start), `build_time_limit_seconds` (how long one call of Build's engine may run: [How long Build's engine may run](#how-long-builds-engine-may-run)), `runner_platform` (the platform the Runners run on, `linux-x64` or `win-x64`, when it is not this machine's: a Sync project's driver libraries and an integration's native libraries are taken for it; any other value stops the start and names the line) and the `apps:` section (how an app is built: `packageStore`, `allowedPackages`, `packageStoreSha256`, `isolation: required\|auto`, `buildTimeoutSeconds`, `bun`; a server with no `packageStore` does not build, and a build runs only the pinned Bun, which the image carries in `bun/` beside the program: [docs/apps.md](../docs/apps.md#where-the-bun-that-builds-an-app-comes-from)) |
| `projects/<id>/` | a project the server made (a git repository); a project added by path stays where it is |
| `workspaces/<project>/<id>/` and `<id>.json` | a workspace's worktree and the record that says whose it is (the layout Build's server has always had; `DbDataKit.Authoring`) |
| `workspaces/<project>/<id>.scratch/` | the draft's scratch folder: files the server makes for the draft that are not the project's, such as the sample data of a build project (`sample-data.duckdb`, which Build's engine writes from the project's `samples/`); outside the worktree, so no commit of the draft takes them, and removed when the draft is abandoned or merged |
| `builds/<project>/<id>/` | a build: `app/` (the built folder) or `artifact/`, and `result.json` |
| `builds/.objects/` | each file of every build's `artifact/`, once, under its SHA-256: a build's files are hard links to these, so a native library every build carries takes its space once ([docs/integrations.md](../docs/integrations.md#a-native-library-is-stored-once)) |
| `secrets/` | the server's own secret store and its key ring: the password of its state login and of its certificate |
| `tls.pfx`, `tls.cer` | the server's self-signed certificate; the console pins it when the server joins |

`DBDATAKIT_DATA_WORKSPACE` (or the folder `workspace` under `DBDATAKIT_DATA`) names the directory for every command; the service's own is `%ProgramData%\DbDataKit\workspace` (`/var/lib/dbdatakit/workspace`).

## The state module `workspace`

Kept per service in the state database (`DbDataKit.State`, `WorkspaceModule`): `project` (id, kind, repository folder), `workspace` (the drafts that exist now), `workspace_event` (created, committed, pushed, updated, merged, abandoned, with who; kept a year), and `build` (kept 90 days). Version 2 of the module drops the table `publisher_key`, which an earlier version used for its publisher keys. Version 3 adds a project's git remote to `project`: its address, its branch and the reference to its login (`remote_url`, `remote_branch`, `remote_credential`), never a login itself. The retention rules are the shared job's.

## The management API

Every call needs the console's suite certificate and a token it issued; the roles are the suite's (`DbDataKit.Web`). A role a call needs in a project is a role the person
holds on the whole server or in that project.

These calls of the screens run the Workspace's operations: a workspace's drafts (list, make, abandon), a draft's files (list, read, write, delete), its
commit and its check. The operation checks the role, as it does for an agent's call ([docs/agent-tools.md](../docs/agent-tools.md#who-may-run-an-operation)).
A call without the role answers 403 with the operation's sentence, such as "'file write' needs 'author' on project 'orders', and bo holds viewer
there. Nothing ran.", and the management audit in the state records the refusal ([docs/configuration.md](../docs/configuration.md#where-each-dbdatakit-service-keeps-its-audit)). `admin` holds every role, on these calls and on the others. A refusal the operation does not classify (a draft name that is not valid or
is taken, a file that is not text) answers 422 with its sentence, and a file over 1 MiB answers 413; nothing is written in either case.

| Call | Role |
| --- | --- |
| `GET /api/v1/info` | any |
| `GET /api/v1/project-kinds` | viewer (the kinds of project, what each publishes as and to which product; plan 33 SC20a) |
| `GET .../{project}/check` (under `/api/v1/workspaces/{workspace}/drafts/{draft}/projects`) | viewer (the project of the draft checked by its kind's validators: diagnostics with file and line) |
| `POST .../{project}/conversations/test` `{path?}`, `POST .../{project}/knowledge/preview` `{path, content?}` | viewer (an agent project's scripted conversations, and which agents a knowledge file reaches; nothing is changed) |
| `GET /api/v1/workspaces` | viewer (a token scoped to some workspaces lists those and their projects) |
| `POST /api/v1/workspaces` `{id, title?, kind?, template?}` or `{id, remote}` | admin (a workspace with its first project at its root; `remote`: `{url, branch?, credential?}`, cloned through the outbound list) |
| `POST /api/v1/workspaces/{workspace}/projects` `{id, title?, kind?, template?, path?}` | admin (a project in the workspace, which is made when the server does not host it) |
| `DELETE /api/v1/workspaces/{workspace}/projects/{project}` | admin (the project's line in `workspace.yaml` and its folder removed in one commit; not the project at the root, not in a workspace that follows a git remote) |
| `GET /api/v1/workspaces/{workspace}/projects/{project}` | viewer (one project's record) |
| `PUT /api/v1/workspaces/{workspace}/remote` `{remote}` | admin (gives the workspace a git remote, changes it, or takes it away with `null`) |
| `POST /api/v1/workspaces/{workspace}/fetch` | viewer (fetches the workspace's remote; answered from memory within 30 seconds of the last fetch) |
| `GET\|POST /api/v1/workspaces/{workspace}/drafts`, `DELETE .../{draft}` | viewer; author to make one; the owner abandons theirs |
| `GET .../{draft}/files`, `GET .../{draft}/files/{path}`, `GET .../{draft}/changes`, `GET .../{draft}/history`, `GET .../{draft}/events` | viewer (the files also under `.../{draft}/projects/{project}/files`, by their path in the project's folder) |
| `PUT .../files/{path}` `{content}`, `DELETE .../files/{path}`, `POST .../move` `{from, to}` | author, the owner (text files of at most 1 MiB, a larger one answered 413; a path stays inside the draft and never names `.git`; saves are not history, the commit is) |
| `POST .../{project}/recordings` `{path, content}` | author, the owner: a Runner's recording of a run added to the draft's tests; the path is under `tests/`, and the text must read as an `http-recording/1` file that holds no credential ([Recordings of a run](../docs/integrations.md#recordings-of-a-run)) |
| `POST .../{draft}/commit`, `POST .../{draft}/push` | author, the owner |
| `POST .../{draft}/pull`, `POST .../{draft}/pull/abort` | author, the owner (the draft updated from its workspace's branch, from the remote first; undone) |
| `POST .../{draft}/merge` | approver (a workspace that follows a git remote is pushed to and answers the pull request's page; never merged here) |
| `POST .../{project}/sync-sample` `{replication, seed?, scale?, limit?}` | viewer (a sync draft's sample source tables of one replication, typed by its `catalog-cache.yaml`: each table's file, connection, mappings, row count and first `limit` rows (50; 1 to 500); `scale` 1 to 10,000 (100); nothing is written) |
| `POST .../{project}/seeds` `{limit?}` | viewer (a build or store draft's seeds run as a deploy runs them: the tables a seed can fill, each seed's rows, at most `limit` of them (50; 1 to 500), and its delete guard; nothing is written) |
| `GET .../{project}/builds/{build}/contents`, `GET .../{project}/builds/{build}/files/{sha256}` | viewer (what a build holds to send, its record and each file by hash: what the console reads to deploy it) |
| `GET /api/v1/operations` | viewer (the Workspace's operations, with their roles, traits and schemas: what the console offers to agents) |
| `POST /api/v1/operations/{noun}/{verb}` | the needs the operation lists: a role on the whole server, or in the workspace its `workspace` input names (a person's call; the console's own token is refused) |
| `GET /api/v1/state` and the maintenance calls | the shared state API (`DbDataKit.State.Api`) |

A build of a project whose kind produces something to publish (`build`, `sync`, `store`, `integration`) is the kind's check followed by its artifact in `builds/<project>/<id>/artifact/` (`package.yaml` and `files/` for a Runner, `models/` for a Gateway); the console deploys it to a Runner or a Gateway as the person (`POST /api/deploys`). The calls that sent a build, ran its tasks, read a Gateway's catalog or kept publisher keys answer `410 Gone` with the console's call to use instead ([docs/publishing.md](../docs/publishing.md#deploying-a-build-from-the-control-service)).

The `integration` kind is a manifest (`package.yaml`), job classes in `src/*.csx` (or `.cs` files with a `.csproj` for a compiled project), and test scripts in `tests/`. The server checks and builds it in its own process with the build code of `dbdatakit-runner package build`, with no .NET SDK and no program started, and it runs none of the integration's code. The tests are not run by the server: they run the integration's code, which runs only in the Workspace's sandbox, and the sandbox is not built yet. The packages come from nuget.org and are kept in `integration-cache` in the server's folder; see [`docs/integrations.md`](../docs/integrations.md#through-the-workspace).

The `sync` kind is checked and packaged in the server's own process with Sync's packaging library (`DbDataKit.Sync.Packaging`); the server does not need `dbdatasync`. The check reads every file of the draft with the readers a Runner uses, compiles and runs nothing, and reads no secret. The package holds a task per replication, the set's own manual tasks (`provision`, `preflight`, `preview`, `try-strategy`, `discover`, `describe`, `library-validate`) and the libraries the set's connections need, restored for the platform the Workspace server runs on, or for the one `runner_platform` in `server.yaml` names. It accepts the Sync runtime of the Workspace server's own release line: a Workspace server of version 2026.12.3 makes packages that need `dbdatasync-runtime` 2026.12.x, and a Runner whose channel has only `dbdatasync-runtime` 2026.11.4 refuses the version and names the runtime it needs. Install the Workspace and the Runners of an install from the same release. The Scripts tab's list and the Provisioning tab's plan are read with Sync's own code in the same process, from the draft in place. Example: Ana builds the draft `add-order-lines` of `erp-sync`, whose target is SQL Server, on a Workspace server that runs on Linux; the build's package carries Microsoft.Data.SqlClient for `linux-x64`, and a Runner on Linux runs it.

The operations are the life of a project from a draft to a build: `project list|create`, `draft list|create|abandon|changes|commit|merge|check`,
`file list|read|write|delete`, `recording add` and `build start|show` (`WorkspaceOperations` in `DbDataKit.Authoring.Server`). They do the same work as the routes
above and record a draft's events the same way; each call is written to the management audit in the state as the person's (`file.write`, the workspace as its
target, the file's path in its details, `ok` or the refusal). The console offers them to an outside agent on its MCP endpoint as `file_write_on_workspace` and so on, and sends a call here once
the person approved it ([docs/agent-tools.md](../docs/agent-tools.md#the-workspaces-tools)). Example: `POST /api/v1/operations/file/write` with
`{"workspace":"territories","draft":"<draft id>","project":"territories","path":"models/regions.yaml","content":"..."}` writes the file as the
person the token names, and is refused with "A draft is its owner's." when the draft is someone else's.

The console relays an explicit table of these (`ServerProducts.WorkspaceRoutes` in `DbDataKit.Server`: 80 routes, each with its role, checked at the relay against what the person holds, in the route's workspace too, and by the server again), not the whole API. A route the table leaves out is refused at the console (403) for everyone, so a screen that calls it fails; the test `WorkspaceRelayTableTests` in `DbDataKit.Server.Tests` builds a Workspace server and fails when a route it maps is neither in the table nor listed there as one the console does not relay (`/api/v1/info`, one project's record, a move of the state, and the operations, which the console runs itself for its agents). The relay does not check the role of a call the server answers with an operation (`ServerProducts.WorkspaceOperationRoutes`): it forwards the call, and the operation refuses it with its own sentence.

## Build and test

From this folder: `dotnet build`, then `dotnet test --project tests/DbDataWorkspace.Tests` (xunit v3). The server tests start real servers, each with its state in a database of its own on the run's engine (`DBDATAKIT_TEST_STATE_ENGINE`: `postgres` by default, or `mssql`; `Shared/src/DbDataKit.Testing.State`). Start the engines with `testenv/testenv.sh up mssql postgres`, then `eval "$(testenv/testenv.sh env dbdatakit)"`; `DBDATAKIT_TEST_REQUIRE_POSTGRES=true` makes a missing engine a failure, not a skip. The module's own convention, layout and retention tests are `WorkspaceStoreTests` in `DbDataKit.State.Tests`.
