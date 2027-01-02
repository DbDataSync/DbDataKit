# RELEASES: releases, deployments and one dependency system

**Open design. The owner has started the foundational tasks of phases 1 and 2, phase 3's tasks, and the tasks of phases 4 to 6 ([Tasks](#tasks)); the rest is not ready to build.** A requirement marked **added** has not been shown to the owner; treat it, like
**proposed**, as unsettled. **Open** has no answer.

## Goal

Today, the database tables, Build models, entity models, Sync replications, apps and connection settings of one solution reach the servers one at a time. This subject makes them one
unit:

- A set of definitions of any kind (Build models, replications, entity models, apps and the rest) and the database connections they use is deployed
  together.
- The same set can be deployed several times, such as once for the EU and once for the US.
- One set can depend on the Build models, entity models and tables of another, and a change that would break the dependent one is shown to its approver, confirmed and recorded.

Each of these features has one design and one code path, in place of the several the suite has today.

## Terms

| Term | Meaning here |
| --- | --- |
| **Definition** | One thing a person authors and the suite runs or serves: a Build model, a Sync replication mapping, a Store entity model, a semantic model, an integration, an app, a page (a dashboard or a report), an agent, an action |
| **Entity model** | A Store's model of master data: entities, their attributes and rules, with the tables it keeps and the web service calls that write them |
| **Semantic model** | Named measures and dimensions over tables, which the Gateway queries for dashboards and reports |
| **Build model** | One SQL file of a Build project that creates and fills one table or view |
| **Shared model** | A Build model, entity model or semantic model, with its database tables where it has them, that a release lets other releases use |
| **Connection slot** | A connection a definition needs, under a name, with no address: "a SQL Server database I write to, called `warehouse`" |
| **Binding** | The connection that fills a slot in one place |
| **Channel** | A lifecycle stage from the install's channels list, such as `dev`, `test` or `prod` ([Channels and the lifecycle](#channels-and-the-lifecycle)) |
| **Service group** | A Runner group or a Gateway group: the instances of one kind of service that share their configuration and state database (`docs/architecture.md`, "Terms"). Each group belongs to a zone, such as the DMZ |
| **Release** | A list of definitions under one version number, and the choices still to be made to run them |
| **Cut** (a release) | Fix a release's content and give it its version. A version never changes after it is cut |
| **Bundle** | The stored copy of a cut release, with its built files |
| **Deployment** | A release with every choice made (channel, service groups, connections), under a name such as `sales-eu` |
| **Revision** | One numbered state of a deployment. Upgrading it, choosing another connection for a slot and rolling back each make a revision. An edit to a named connection does not make a revision (requirement D14) |
| **Switch** | The moment a service group stops using a deployment's old revision and starts using the new one |
| **Model instance** | One named set of an entity model's data, such as the rows or tables of `eu` |
| **App instance** | One published copy of an app, with its own address and settings |
| **Need**, **offer** | A need is a definition or database table a release uses and does not contain, such as another release's Build model. An offer is a definition it lets other releases use |
| **Owning deployment** | The deployment whose database holds a shared model's database tables, such as `reference-data-eu` with `customers` |
| **Dependent deployment** | A deployment that reads or writes a shared model another deployment owns, such as `sales-eu` |
| **Replication mapping** | One Sync mapping: the rows of one source table copied into one target table. It runs **scheduled** (a run starts, copies and ends) or **continuous** (a process keeps copying new changes) |
| **Dependency graph** | Every definition of any kind that reads or writes data, linked by what each one reads from the others |

"Target" means two things in the suite. In a release and a deployment, `targets` are the **service groups** to deploy to. In Sync, the target is the
**database a replication writes**. This file says "target database" for the second.

## What exists today

- A binding is kept per channel, in the `bindings.yaml` file of each Runner and Gateway and in the console's copy of it, and is written before the
  version that needs it starts serving. The version already serving picks the new connection up at its next run.
- No operation moves several definitions of different kinds, with their connections, as one. Within one service group and one channel,
  `PromoteWithDependencies` and `RollbackWithDependencies` (`DefinitionPublisher`) move a definition and the dependencies it pins in one transaction.
  The console's releases are an ordered list of promotions from one channel to another, which stops at the first failure and carries no bindings
  (`ConsoleReleases`). They also promote action versions and approve them.
- A Build project's copy steps and Sync's replications are two separate ways to copy rows from one database to another.
- What a definition needs from another is declared in several ways: `depends_on` with an exact version number, Build's mapped models (database tables a
  Build project reads and does not build), the connection slots of Runner package manifests, and the Store models, semantic models and Runner tasks an
  app manifest lists.
- A Gateway data source's address is part of its version, so it already changes and rolls back with the version. A Runner connection is outside the
  version, so it stays as it is when the version changes or rolls back.
- On a Runner, a file `connections/<name>.yaml` in the Runner's own folder answers before a copy the console sent under the same name (the
  connection list marks the copy `shadowed_by_file`). Requirement D13 reverses this.
- An app instance in any channel currently reads and writes production's Store data, because the Gateway serves each entity model from production only;
  saving the instance warns where a production instance uses the same data. A task that an app instance or its preview starts runs in a production
  channel whatever the instance's channel. The rule under [Channels and the lifecycle](#channels-and-the-lifecycle) that a test deployment never
  writes production's data reverses this, and requirement A4 depends on it.
- A connection copy on a Runner is kept by name. Replacing it changes every slot bound to that name, in every channel, at once. Going back to an
  earlier version of a definition does not bring back its earlier bindings or copies.
- An app instance follows its channel unless it is pinned: publishing or promoting an app version moves every unpinned instance of that channel at
  once. A trusted app also needs an approval of its exact files on each Gateway group, which a console release does not carry. Host names are a
  file of the Gateway's configuration folder (`gateway/host-bindings.yaml`) that names instances.
- A Gateway currently serves only the `default` copy of an entity model and refuses an app bound to another copy, and a model with instances cannot
  be published to a group (`docs/apps.md`).
- A Build project's refresh package and its operations package are two deploys; when the second is refused, the first stays.
- A preview of an app and a **Try** of a replication each currently need a console deploy of the draft's build (`ConsoleDeploys`). The console's
  deploy records are a third record of what went where, beside the console's releases and each server's own definition events.
- Requirements C1 and W1 reverse the meanings of two words. The Workspace server hosts a workspace as a git repository whose `workspace.yaml`
  lists its projects, each a folder, with one draft of the whole workspace, and its routes, operations and MCP tools use those words
  (`DbDataWorkspace/README.md`, "Workspaces and projects"), as do its screens' addresses (`/<workspace>/<project>/<draft>/...`), its Workspaces
  page (a card per workspace with its projects and drafts) and the console's deploys.
- Several words this design uses are already taken in the suite:
  - **Release:** the console's releases; the suite's own release files `dbdatakit-release/1`, `dbdatakit-release-images/3` and `dbdatakit-release-trust/1`; "release channel", which
    the code and `docs/channel-bindings.md` use for a channel (`ReleaseChannelNames`, `ReleaseChannelList`, the title of the `channels` format).
  - **Deployment:** the console's Deployments screen and `/api/lineage/deployments`, and the lineage node type `deployment` (`DeploymentLineage`).
  - **Deploy:** the console's deploy records and the operations `deploy list`, `create`, `handover`, `binding-test`, `activate` and `contract`;
    Build's deploy plan; a Store model's deploy task.
  - **Contract:** the expand-then-contract rule of shared structures, and the versions of the job API. **Shared:** saved views and queries.
    **Compatibility:** suite generations, format versions and state migrations. **Instance:** an app instance, a model instance, and an instance of a
    service group.

## Design

Each requirement is **agreed** by the owner, **proposed** in discussion and not answered, **added** while specifying, or **open**.

### Goals

| # | Status | Requirement |
| --- | --- | --- |
| G1 | agreed | A set of definitions and the bindings of their connection slots is deployed as one unit. A binding, the named connection that fills a slot, never takes effect for a version of a definition of any kind it was not deployed with. An edit to a named connection itself does not change a binding (requirement D14). |
| G2 | agreed | When a deployment's new revision fills its slots with other connections, the old and new choices never run as a mix: no run or request uses the old connection for some slots and the new connection for others. How an edit to a named connection avoids a mix is open ([Other open questions](#other-open-questions)). |
| G3 | agreed | One release can be deployed several times on the same service groups, each deployment on its own release version. |
| G4 | agreed | A release can depend on another release's Build models, entity models and tables. A change that would break the dependent one is a finding the approver sees, naming what breaks; it goes ahead only when confirmed, and the confirmation is recorded (decision 3). |
| G5 | agreed | One design and one code path for each feature: one way to copy data between databases, one way to declare dependencies, one meaning of "release" and of "deploy". |
| G6 | agreed | Existing designs may change, including Build's rules. The suite is before its first stable release, so old file formats of any kind and old commands are not kept working. |

This design does not include, and a later design would be needed for:

- **Permissions**: who may read, write, deploy or approve.
- **Transactional consistency across replicated tables.** Each table is replicated on its own, so a query may see a continuously replicated
  `order_lines` row before its `orders` row has arrived. Making rows that belong to one source transaction appear together in the target database is
  not part of this design.
- **Continuous SQL transforms**: recalculating a Build model's database table as replicated rows arrive. Build models are calculated in runs.
- **Pausing a continuous replication at a chosen time**, so that a Build project's run reads the target database as it was at that moment.
- **Querying across databases**: one SQL query over tables that are on different servers.

### Channels and the lifecycle

A **channel** is the lifecycle stage a deployment is at: whether what it runs is being built, being tested or in use. The service groups a deployment
names say where it runs, and its model instances say whose data it holds.

| What a channel is today, and stays | Status |
| --- | --- |
| The install lists its channels on the console's **Settings, Channels** page (the lifecycle `lifecycles/default.yaml`). A new install has `dev`, `test` and `prod`. | built |
| Each channel has a **kind** (`development`, `test` or `production`) and names the channels it **may read**. More than one channel may be production. Rules about production ask the kind, never the channel's name. | built |
| Two defaults still go by name: a publish, a read or a delivery message without a channel goes to `prod`, and a preview, a draft's run or a Runner command-line install without one goes to `dev`. | built; the lifecycle has to define the default channel instead |

How one change to the `sales` solution goes from an author to production:

| Step | What happens | Channel | Status |
| --- | --- | --- | --- |
| 1. Edit | A person changes projects on a draft branch. They build, check, preview an app and try a replication with a row limit. No release is cut. The preview and the **Try** belong to a development deployment that follows a branch head of the workspace, and take their connections from it ([decision 1](#decide-before-any-phase)). | a channel that is not production, normally `dev` | editing, building and checking are built; a preview and a **Try** currently need a console deploy of the draft's build; the development deployment is agreed (decision 1); a Build project's test target is not built |
| 2. Merge | The draft branch is merged. Previews of it are removed. | none | built |
| 3. Cut | `sales 2.4.0` is cut. A release has no channel: the same version goes to every stage. | none | agreed |
| 4. Test | The deployment `sales-test` is upgraded to 2.4.0, approved and switched. Its preflight runs, and people test it against its own data. | `test` | agreed |
| 5. Release to production | The deployment `sales-eu` is upgraded to the same `sales 2.4.0`, approved and switched. `sales-us` moves when its owner chooses. | `prod` | agreed |
| 6. Fix or go back | A fix is a new release, `2.4.1`, taken through steps 4 and 5. A deployment can also go back to its previous revision at once. | the deployment's | agreed |

- **A deployment has one channel and keeps it.** "Promoting" means upgrading the deployment of the next stage to the same release. It does not copy a
  version from channel to channel, as promotion does today (proposed).
- **One release can be in several stages and places at once**, such as 2.4.0 in `sales-test` and `sales-eu` while `sales-us` runs 2.3.0.
- **A test deployment never writes production's data** unless a person fills a connection or a model instance with production's and confirms the warning
  (agreed). This reverses today's rule for Store data ([What exists today](#what-exists-today)).
- **Reading production from a test deployment.** Today a channel that binds no connection for a read slot uses the connection its production channel
  binds. With several production deployments, "production's connection" is no longer one thing. A test deployment fills every connection slot
  itself, and reads a production deployment's data through that deployment's services, such as an entity model's web service calls or the Gateway's
  Flight SQL (requirement P8). A slim deployment reads it through an owned link
  ([Slim dev and test environments](#slim-dev-and-test-environments-a-later-design)).

#### The lifecycle definition

One definition, the **lifecycle**, names the channels and says how a release version may move between them. It replaces the channels list.
Built: `lifecycles/default.yaml` (`lifecycle/1`) with each channel's `kind` and `may_read`, the Channels page, the `channels show` and `channels set`
operations and the orphans view (`docs/publishing.md`, "The lifecycle"); an old `channels.yaml` is refused naming the file. Not built: `requires`.

The lifecycle says nothing yet about how versions move. Its order matters in one place: a task an app starts for an app
instance the Gateway does not know runs in `prod` when `prod` is production, and otherwise in the list's first production channel. Other rules that
depend on the channel are set elsewhere: which channels a Runner group serves (`runner.yaml`), the requirement of a trial run before production (the
Runner group setting `require_trial_run` in `runner.yaml`), and the minimum evaluation score of an agent per channel (`evaluation.minimums` in the
console's `agent-policy.yml`).

```yaml
# illustration: lifecycles/default.yaml
schema: lifecycle/1
name: default
channels:
  dev:  {kind: development, may_read: [prod]}
  test: {kind: test, may_read: [prod]}
  prod:
    kind: production
    requires:
      - {kind: run, channel: test}     # this release version ran in test
      - {kind: run, mode: trial}       # and had a row-limited trial run
```

A channel answers three questions, each with one property, so that a new rule is a new value of one of them (`kind` and `may_read` built, `requires` proposed):

| Question | Property | Values |
| --- | --- | --- |
| What sort of stage is it? | `kind` | a fixed list, each with defined behaviour: `development`, `test`, `production` |
| What must be true before a deployment here takes a release version? | `requires` | a list of conditions of fixed kinds; today one kind, `run`: this release version has run |
| Which other channels' data may a deployment here read? | `may_read` | channel names of the same lifecycle, whose data a deployment here reads without a warning. Writing another channel's data is the person's choice: the console warns, the person confirms, and the confirmation is recorded |

- `kind` replaces `production: true` (built). Screens and rules ask the kind, never the channel's name. The example channels of `docs/publishing.md`,
  such as `live-eu` and `test-us`, name a region, which requirement C4 rules out, so they change.
- `may_read` replaces `reads_from` (built). It only allows a read: a deployment reads another deployment's data through that deployment's services
  (requirement P8), and fills each of its own connection slots itself. Today's `reads_from` also supplies the connection when a channel binds none,
  which a deployment, with every choice made, does not need.
- `may_read`, and a test deployment that fills every connection slot itself, revise the approved `reads_from` rule (`docs/publishing.md`, "The
  lifecycle"): a read slot a non-production channel leaves unbound falls back to the binding of the first production channel its `may_read` names,
  with the read login only (built as a bridge, so today's behaviour stays). Phase 6 removes that fallback: `DefinitionPublisher.ResolveSlots`, `RunnerSlotResolver`'s fallback,
  `TaskStart.ReadLoginOnlySlots`, and the text that describes it in `docs/publishing.md` and `docs/channel-bindings.md` ("A read slot reads
  production when its channel leaves it unbound").
- A `run` condition can be narrowed by two optional properties. `channel`: the run was in that channel, where an active deployment of the version
  counts. `mode`: `full`, the default, or `trial`, a run of the version's replications with a row limit that keeps no position.
- A condition that is not met is a finding the approver sees; the approver confirms, and the confirmation is recorded (decision 3).
- Later conditions, such as a minimum evaluation score, a waiting time or an approval count, are new kinds under `requires`, with no format change.
- Today a minimum evaluation score warns, and the person confirms the warning to promote (`docs/agent-tools.md`); every `requires` condition warns
  the same way ([decision 3](#decide-before-any-phase)).

What each kind does, taken from the rules that ask about production today (`docs/publishing.md`, "The channels list"):

| Behaviour | `development` | `test` | `production` |
| --- | --- | --- | --- |
| Draft branches are tried here when no channel is named (today: the channel named `dev`) | yes | no | no |
| A version runs its preflight and, where the Runner group requires one, a trial run before it serves | no | no | yes |
| The console holds a version staged here until someone serves it | no | no | yes |
| App previews may run here | yes | yes | no |
| An app instance may have its own host name | yes, with a warning the approver confirms | yes, with a warning the approver confirms | yes |
| A task an app starts runs here, whatever the app instance's channel | no | no | yes |
| Naming a production connection for a slot that sends or writes warns in the approval view, and the confirmation is stored with the revision (decision 4) | yes | yes | not applicable |
| Recording a run warns, and a catalog read warns and is the default | no | no | yes |
| The development-login, binding-test and deploy-run answers carry the flag `production` | no | no | yes |

#### One lifecycle now, built for several

| # | Status | Requirement |
| --- | --- | --- |
| L1 | built | An install starts with one lifecycle, named `default`. |
| L2 | agreed | Everything stored allows for several lifecycles: every file, definition, table, database join and unique key that would otherwise need more detail or restructuring later. Files allow for them from phase 1; stored records are re-keyed in phase 6, where a record carries its deployment and so its lifecycle, together with CHANNELS' stable channel id (owner: the deferral is fine). Until then an install has one lifecycle. |
| L3 | added | A channel is identified by its lifecycle and its name, so two lifecycles may each have a `prod` with its own rules. Each lifecycle is a file of its own, `lifecycles/<name>.yaml`. |
| L4 | agreed | A deployment names its lifecycle and channel. `may_read` and `requires` refer to channels of the same lifecycle, so a condition on `test` is met only in that lifecycle's `test`. A Runner group or Gateway group lists the lifecycle and channel pairs it serves. |
| L5 | built | While there is one lifecycle, screens and commands do not ask for it. |

L3 is designed together with CHANNELS' open design "A stable id for each channel", which keys the same tables and files by an id, with the name as
its label. Designed apart, they would re-key the same records twice. The **Settings, Channels** page's list of what is left under a channel that is
off the list, with its operations `channel-orphan list`, `move` and `remove`, is part of that design: it lists what is left under a channel, or a
lifecycle, that is gone.

What names a channel today, and so has to name its lifecycle too. This list comes from a search of the code and is not complete:

- **Files:** `channels.yaml`, the `bindings.yaml` and `bindings.yml` binding files, `runner.yaml`, the agent policy's evaluation minimums.
- **Definitions:** what each channel serves, has staged and holds, and each instance's status (`definition_serving`, `definition_staged_hold`,
  `definition_activation_hold`, `definition_instance_status`, `definition_event`).
- **Runner records:** task, trigger, lineage and progress records (checkpoints, state values, idempotency keys, results).
- **Gateway and console records:** knowledge items, search indexes and verified queries, agent conversations and evaluations, subscriptions,
  messages, alert rules, deploy records.
- **Addresses and calls:** API routes and command inputs that take a channel.
- **Still to check:** whether publisher signatures and build records name a channel.

### Examples

These are illustrations; no file format is designed.

A release:

```yaml
# illustration: release
schema: release/1
name: sales
version: 2.3.0
includes: [models, masterdata, billing, portal]     # projects of the workspace file
targets:                                            # service groups a deployment must name
  public: {kind: gateway}
  jobs:   {kind: runner}
parameters:                                         # connections a deployment must name
  warehouse: {kind: connection}
  crm:       {kind: connection}
needs:                                              # a Build model owned by another release
  customers: {kind: build-model, from: reference-data@2.2.0, offer: customers, reads: [id, name, region]}
offers:                                             # a Build model other releases may use
  orders: {kind: build-model, project: models, model: sales.orders, columns: [id, customer_id, total, ordered_at]}
```

The workspace file, at the root of the git repository:

```yaml
# illustration: the workspace file
schema: workspace/1
projects:
  models:      {kind: build, path: models}
  replication: {kind: sync,  path: replication}
  masterdata:  {kind: store, path: masterdata}
  billing:     {kind: app,   path: apps/billing}
  portal:      {kind: app,   path: apps/portal}
releases:
  - releases/sales.release.yaml
references:                      # other workspaces whose releases this one may use
  reference-data: {workspace: reference-data}
```

A deployment of the release:

```yaml
# illustration: deployment
schema: deployment/1
name: sales-eu
release: sales@2.3.0
lifecycle: default
channel: prod
targets:
  public: {group: gateway-dmz}
  jobs:   {group: runners-internal}
parameters:
  warehouse: {connection: sql-prod-eu}
  crm:       {connection: crm-eu}
needs:
  customers: {deployment: reference-data-eu}
includes:
  masterdata: {instances: {ledger: [eu]}}      # ledger is an entity model of the masterdata project
```

### Concepts and identity

| # | Status | Requirement |
| --- | --- | --- |
| C1 | agreed | Built (`DbDataWorkspace/README.md`, "Workspaces and projects"). A **workspace** is a git repository. A **project** is a folder in it with a kind. A **draft branch** is the git branch on which a person's uncommitted and unmerged edits are kept. |
| C2 | agreed | A **release** is a set of definitions of any kind under one release version, with the choices a deployment must make: its channel, the service groups, the connections, and what fills each need. A release itself has no channel. |
| C3 | agreed | A **deployment** is a release with every choice made, under its own name. The release says what runs; the deployment says where. |
| C4 | agreed | A **channel** says how far along something is. A **service group** says where it runs. A **model instance** says whose data it is. A channel name carries no zone, region or customer. |
| C5 | agreed | Each deployment is its own namespace in a service group: `sales-eu` and `sales-us` can each have an entity model called `ledger`. The definitions of every kind inside a release are not renamed. |
| C6 | agreed | A deployment holds one copy of each definition of any kind. Several sets of data come from entity model instances, or from a list of source databases in one Sync replication (requirement B7). |
| C7 | added | A deployment name is unique in the install. A deployment's channel does not change; moving a release from `test` to `prod` is done by a second deployment. |
| C8 | added | A deployment has numbered revisions. Upgrading to a new release, choosing another connection for a slot and rolling back each make a new revision; rolling back copies an earlier one. An edit to a named connection does not make a revision (requirement D14). |

Today a Gateway group can run several named instances of one app in one channel, such as `billing-eu` and `billing-us` in `prod`
(`docs/apps.md`, "Addresses"). Under requirement C6 they become two deployments. Whether a replication or an integration task may have several copies
in one deployment, each with its own parameters, is open.

#### How things are identified

All of these are added, except the deployment in the keys of what runs and what is served, which requirements C5 and C6 give.

| What | Identified by |
| --- | --- |
| A workspace | its name on the Workspace server |
| A project | workspace and project name |
| A release | workspace, release name and version; written `workspace/release@version` where the workspace differs |
| A definition of any kind in a release | project, kind and name, with a hash of its content |
| A definition of any kind that a server is running or serving | deployment, project, kind and name |
| A node of the dependency graph | deployment, project, kind and name |
| A record of how far a replication or build has got (Sync's position log, trigger tables and PostgreSQL replication slots; Build's tracking tables, staging tables and apply lock; Runner checkpoints) | what identifies it today, plus the deployment name and the identity of the server it was read from; for a replication with several source databases, plus the source's name |

A deployment name is lowercase letters, digits and hyphens, at most 40 characters. A console that manages several Workspace servers needs each
workspace's name to be unique in the install. Both are added.

### Workspaces and releases

| # | Status | Requirement |
| --- | --- | --- |
| W1 | agreed | Built (`workspace.yaml`, `workspace/1`). A workspace file at the root of the repository lists the projects: name, kind and folder. Project kinds are `build`, `sync`, `store`, `integration`, `app`, `agent` and `action`. |
| W2 | agreed | Built (`DbDataWorkspace/README.md`, "Workspaces and projects"). A draft branch, the git history and the right to read belong to the whole workspace. Building is done project by project. |
| R1 | agreed | A release file in a workspace lists the projects it includes, and declares the service groups, connections and needs a deployment must fill, and what it offers. |
| R2 | agreed | A release gets one semantic version when it is cut, before any deployment. The definitions inside, of every kind, have no version number of their own; a hash of each one's content identifies it, shown with its build date and git commit. |
| R3 | proposed | Until phase 8, a definition's content hash covers its `depends_on`; today it does not. From phase 8 a definition declares none, and a release's `needs` are covered by the release. |
| R4 | agreed | The console suggests the release's version number from the changes to the structure of its definitions (such as a column removed from a Build or entity model), and lists each change, its effect on the number and why. A change it cannot judge, such as an edited script, is listed as such. |
| R5 | proposed | Choosing a lower version number than the suggested one needs a recorded reason. |
| R6 | added | The list of changes is calculated whenever it is looked at while the release is being drafted. Cutting stores it with the release's git tag and bundle, and needs no commit, because a workspace kept on a hosted git server changes only by pull request. |
| R7 | proposed | Cutting produces a bundle with the built files, kept by the console. The Workspace service never calls another service, so the console fetches the bundle from it. |
| R8 | added | A release is cut only from content merged into the workspace's main branch, which the Workspace builds for the cut. A version that exists is never cut again. |
| R9 | agreed | Today's console releases (ordered lists of promotions) are replaced by these releases. |
| R10 | agreed | Built. The file that describes a new version of the suite's software is `dbdatakit-release/1`, and the release's image list and trust file are `dbdatakit-release-images/3` and `dbdatakit-release-trust/1`, so `release/1` is free for a release of a workspace. |

#### References to another workspace (all proposed)

A release can use a release from another workspace. No published web address is needed. A reference names a released version, never a git branch.

- The workspace file's `references:` lists each other workspace: by its name when it is on the same Workspace server (the person needs the right to
  read it), or by its git address and a `vault:` secret reference for the login when it is hosted elsewhere. A workspace on a different Workspace
  server that has no git remote cannot be referenced.
- Cutting a release tags its git commit `release/<name>/<version>`, and pushes the tag when the workspace is kept on a hosted git server. The
  workspace that refers to it keeps a lock file with the commit and content hash it first found, and fails if the tag has moved since.
- To check a need, only the offers recorded at the tag are read. To include the other workspace's definitions of any kind in a release, its source at the tag is
  built.

### File formats

| # | Status | Requirement |
| --- | --- | --- |
| F1 | agreed | Each new file format of this design (workspace, release, deployment) starts with `schema: name/N`. The key `kind:` says what something is; the key `type:` is used only for data types. Keys are written in `snake_case`. Stated in [docs/formats.md](../docs/formats.md#rules-for-a-new-file-format). |
| F2 | agreed | Where the entries of a section need unique names and their order does not matter, the names are the keys. Otherwise the section is a list whose entries have `name:`. Under a section, every key is a name, and every key inside an entry is a fixed property. `default` and `"*"` are allowed as ordinary entries. Stated in [docs/formats.md](../docs/formats.md#rules-for-a-new-file-format). |
| F3 | agreed | A section of a release introduces names; the section of the same name in a deployment refers to them. A repeated key is an error. A reference says what kind of thing it points at, by its key (`connection:`) or as `kind:name` and `kind:name@version`. Stated in [docs/formats.md](../docs/formats.md#rules-for-a-new-file-format). |
| F4 | proposed | The values of `kind:` are: for a project, a project kind (requirement W1); for a need, an offer or a graph node, `build-model`, `sync-mapping`, `entity-model`, `semantic-model`, `integration-task` or `app`; for a definition a deployment holds, also `agent` and `action` (decision 7); for a service group, `gateway` or `runner`; for a parameter, `connection` or `table`. |
| F5 | agreed | Each new file format is listed in `docs/formats.json`, and each has a screen that edits it or a written reason for having none (both are existing repository rules). |
| F6 | agreed | A deployment is kept in the console's configuration repository and edited on a console screen. The repository holds only approved deployments, one file per deployment, and each approved revision is a commit. Drafts and the progress of a switch are console state. Each service group reports the revision it runs, and the console shows where a group differs from what was approved. A service group takes only a revision whose approval signed it (requirement N4), so a deployment file changed in the repository without an approval is shown as a difference and does not take effect (decision 5). |
| F7 | added | A plain list of names is allowed where an entry has no properties, such as a release's `includes`. A Build model file that refers to a replication mapping keeps the Build model file format. Each new format in the table below starts at version 1 and may change in place until the owner marks it stable. |
| F8 | agreed | The new workspace file takes the schema name `workspace/1`. The Workspace server's own settings file (`workspace.yaml` in its configuration folder, `workspace-settings` in `docs/formats.json`) is `schema: workspace-settings/N` (built), so `workspace/1` is free. |

An existing format changes to these rules when a phase changes it for another reason (proposed).

Every format this design adds or renames, with its version rule and its editor (added). Requirement F5 applies to each: an entry in
`docs/formats.json` and a row in `docs/ui-editors.md` when it is built.

| Format | What it is | Version rule | Editor screen | Phase |
| --- | --- | --- | --- | --- |
| `workspace/1` | the workspace file at the root of a workspace's repository | starts at 1, open, changes in place until marked stable; then a change is the next number with its own entry | a Workspace screen that lists, adds and removes projects | 2 |
| `release/1` | a release file in a workspace | as `workspace/1` | a Workspace screen for the release, with the suggested version and the list of changes (requirement R4) | 5 |
| `deployment/1` | a deployment, in the console's configuration repository (requirement F6) | as `workspace/1` | a console screen (requirement F6) | 6 |
| `lifecycle/1` | a lifecycle, `lifecycles/<name>.yaml`; replaces `channels/1` | as `workspace/1`; a `channels.yaml` found after the change fails with a message naming the file | the console's **Settings, Channels** page, which grows into the lifecycle's editor | 1 |
| the references lock file | the commit and content hash of each release of another workspace, first found at its tag | as `workspace/1` | none: the Workspace writes it when it first reads a tag, and a person never edits it | 5 |
| the release bundle | the stored copy of a cut release: its built files, the list of changes and the content hashes | as `workspace/1`; a bundle is never changed after it is cut, so a new version of the format applies to bundles cut after it | none: it is written once, when the release is cut; the release screen shows it read-only | 5 |
| the stored list of changes | the structure changes of a release and their effect on its version number, kept with the bundle and the git tag (requirement R6) | as the bundle, of which it is a part | none: it is calculated; the release screen shows it | 5 |
| `package-lineage/1` gains a `nodes` section | a Runner package's design lineage and its node descriptions ([The node description](#the-node-description)) | open, changing in place until marked stable | none: each kind's build computes it, and each kind's editor shows the node's reads and writes read-only | 1 (written down), 3 (built) |

In every new format the `schema:` line and the rules F1 to F3 stay the same across versions, so a reader can always tell which format and version a
file is before reading the rest.

The sections of each file (added, from the examples):

| File | Sections |
| --- | --- |
| `workspace/1` | `projects` (name: kind, path), `releases` (file paths), `references` (name: workspace, or git address and credential) |
| `release/1` | `name`, `version`, `includes` (project names), `targets` (name: kind `gateway` or `runner`), `parameters` (name: kind `connection`), `needs` (name: kind, from, offer, columns read), `offers` (name: kind, project, model, columns) |
| `deployment/1` | `name`, `release`, `lifecycle`, `channel`, `targets` (service group), `parameters` (a connection for each; a list of source connections where requirement B7 allows one), `tables` (the physical schema and name of each table the release's definitions name by logical name, in its connection's database, requirement N1), `needs` (owning deployment), `includes` (per project: model instances; app title and settings) |

### Deployments

| # | Status | Requirement |
| --- | --- | --- |
| D1 | agreed | A person approves a deployment revision before it takes effect. |
| D2 | agreed | A deployment keeps a copy of everything it sent, including each database connection's settings. Passwords and other secret values stay in the vault and are not copied. |
| D3 | agreed | A run of a task, or a request to a server, takes the connection named for every slot from one deployment revision, chosen when it starts. |
| D4 | agreed | Every service group of a deployment ends on the same revision. If one group cannot switch, the groups already switched go back to the old revision. |
| D5 | agreed, not a hard requirement | A change across several service groups goes in steps: every group prepares the new revision while the old one keeps serving; new runs are held; all groups switch; held runs start. The groups switch moments apart, not at one instant. |
| D6 | agreed | A database table change made while preparing is not undone if the switch fails or is rolled back. Such changes therefore only add (a new column, a new table) until the switch; removing the old column or table is a step taken afterwards. |
| D7 | proposed | A new deployment starts as a copy of the last one in the same channel and service group, so only what differs is typed. Deploying a single definition of any kind, such as one app, makes a deployment that holds only that definition. |
| D8 | proposed | The approver is shown the changes compared with what the service groups are running now, which may be several releases behind the previous release. |
| D9 | added | A revision is in one of these states: `draft`, `approved`, `preparing`, `switching`, `reverting` (going back after a failed switch), `stuck` (needs a person), `active`, `failed`, `superseded`. A failed revision leaves the previous one active. |
| D10 | added | The approval view includes a preflight from every service group: a read-only check that the connections are reachable and have the tables and rights needed, made before anything is sent (D12). It runs in every channel. An error is a finding the approver confirms (decision 3). |
| D11 | added | Retiring a deployment stops its serving and its scheduled runs. Its data is never deleted. Objects it made in a source database, such as replication slots, triggers and change tables, are listed, with the SQL to remove them offered for approval. |
| D12 | agreed | One deployment approval replaces all six of today's separate approvals: console releases, trusted code, app files and addresses, a Build plan, a Store contract change (removing or retyping columns) and action grants. The approval view is built before anything is sent: the checks of database structure, and the SQL of Build plans and Store contract changes, are worked out by reading the live database. |
| D13 | agreed | A connection file on a Runner's own disk with the same name as a connection the deployment sends does not override it: the deployment is refused and says why. The console's configuration decides. |
| D14 | agreed | A deployment refers to a named connection; it does not hold a connection of its own. Changing a named connection, such as its login, changes it for every deployment that uses it. The copy of requirement D2 is a record of what was sent. There is no copy of a connection per deployment or revision. |
| D15 | added | A connection parameter may have a different value for each service group, because each zone has its own vault, and reading and writing use different logins. |
| D16 | added | A deployment may set each task's schedule and inputs, so that two deployments of one release need not run at the same time. |
| D17 | added | Until there is a permission design, approving a deployment needs the administrator role on every service group it names. |
| D18 | added | The console records each step of a switch, and resumes it after a restart. A service group that has prepared keeps holding new runs until the console tells it to switch or give up, or an administrator tells that group to give up. The hold never expires by itself into a mix of old and new. |
| D19 | added | For a switch, a continuous replication stops at the end of a batch of rows. A run that does not finish within a time limit cancels the switch. Writes to shared entity models are held until every service group has switched. |
| D20 | agreed | A connection is production's while an active deployment in a channel of kind `production` uses it. When a deployment that is not production names such a connection for a slot that sends or writes, the approval view warns and names the production deployments that use it, such as "also used by `sales-eu` (production)". The approver confirms, and the confirmation is stored with the revision. The warning looks at which connection a slot names; it does not look at the connection's own settings ([Other open questions](#other-open-questions)). A revision takes effect only through approval (D1), and a service group takes only a revision whose approval signed it (N4), so a deployment file changed in the repository without an approval is shown as a difference and does not take effect. Today's run-time backstops (the Runner refusing a run, the console refusing a message) and the confirmations kept on each server are not carried into deployments. `may_read` only narrows what a screen offers without a warning, and never refuses (decision 4). |
| D21 | agreed | A deployment's approval includes the changes to the signed trust policy that the deployment needs, such as a service group allowed to read a connection's secret. The approval view lists them, and approving signs them in the same step, with the fresh passkey sign-in and, for a change that widens access, the second administrator's approval that the signer will ask for (`docs/suite-trust.md`, "Planned changes"). The approver needs the right to sign the policy (decision 8). |

Also agreed: one deployment's groups may be in different zones. Because passwords stay in the vault (requirement D2), a password
can change without a deployment. Approving a release, if that is ever added, would only say that its contents are fit to ship; the approval that
makes something run is the deployment's. The connections the console sends for alert rules keep being sent as they are today, outside
deployments.

### Dependencies

| # | Status | Requirement |
| --- | --- | --- |
| P1 | agreed | A release lists what it offers and what it needs. A deployment fills each need with another deployment that owns the shared model (shared), or with a model or table of its own (owned). |
| P2 | agreed | A change is compatible when every table column, or other member, that the dependent deployment reads is still there with a type that still works. Version numbers do not decide. |
| P12 | added | A column that keeps its name and type and changes its meaning is not detected. When two dependent deployments need shapes that cannot both be kept, the owning release runs as two deployments. A need lists its columns the way a Build mapped model declares them today. |
| P3 | agreed | Compatibility is checked when a dependent deployment is deployed, and when an owning deployment is upgraded, against every deployment that depends on it. |
| P4 | agreed | An integration declares each database table it reads or writes by logical name and structure, as every other kind does (N1), and marks it owned or external. The deployment's planner creates and changes an owned table; an external table, such as a vendor application's staging table, is only checked against the structure. The deployment fills in the physical name, and the Runner gives the task the resolved name when its run starts, through the connection API its code uses (`database/1`). Tables are not parameters of a release; only connections are (owner: the release no longer declares an integration's table as a parameter). |
| P5 | agreed | A dependent deployment writes to a shared entity model through that model's web service calls, so the owner's validation rules and history apply. Enabling writes when filling the need is what approves the access; who may do that belongs to the permission design. |
| P6 | proposed | Lineage (which columns are built from which) is followed from one deployment into another. Checks that needed tables and columns still exist also run on a schedule, because someone can change a table directly in the database. |
| P7 | added | Retiring an owning deployment, or removing an offered shared model, while another deployment needs it is a finding that names the dependent deployments; the approver confirms, and the confirmation is recorded (decision 3). |
| P8 | agreed | **No copied connections.** A deployment never holds a connection to another deployment's data. It reads or writes that data through a service: an entity model's web service calls, the Gateway's Flight SQL or a semantic model, and a join across sources is a semantic model's. A slim deployment that reads another deployment's table does so through an owned link ([Slim dev and test environments](#slim-dev-and-test-environments-a-later-design); [decision 2](#decide-before-any-phase)). |
| P9 | agreed | An administrator may confirm a change although it breaks a dependency, such as a rollback during an incident. The affected deployments are listed and the confirmation is recorded. A rollback drops no database column (requirement D6): a column the earlier release does not fill stays in its table and receives no new values. |
| P10 | open | What happens to such a column in a database view, a semantic model, or a table that Build recreates from scratch on each run. |
| P11 | agreed | When a deployment revision points a replication at a different source or target server, the replication stops and asks, for each mapping: **continue** from the recorded position (the new server holds the same data and history), or **reload** the table. |

### Names and instances

| # | Status | Requirement |
| --- | --- | --- |
| N1 | agreed | A definition of any kind refers to database tables by logical names. The deployment decides the physical database names, which are filled in during deployment and never while a query or task runs. |
| N2 | agreed | Semantic models, with database views or synonyms, may be the way to give tables logical names, where semantic models do not already do it. |
| N3 | proposed | Semantic models name the Build model rather than the table. Build puts the physical name in when it plans. SQL written for one database engine marks the place for the name. |
| N4 | added | The approver sees the SQL with the physical names filled in. The signature on the deployed definitions of every kind covers the deployment, the revision and the declared dependencies. |
| N5 | open | Which service fills the physical names in and signs the result. |
| N6 | added | PostgreSQL has views and no synonyms. Flight SQL, and a PostgreSQL endpoint if one is built, need a stated rule for the schema names a tool sees. |
| I1 | agreed | A deployment names every instance of each entity model it contains, for its channel. The instance's data is separate from other channels' data unless a binding deliberately points them at the same data. |
| I2 | agreed | An entity model can keep several instances' rows in the same tables, told apart by an instance column (the model's `column` storage). Those tables belong to one owning deployment. A dependent deployment chooses the instance name it reads and writes, which gives it no ownership of those rows. |
| I3 | agreed | The console warns, and records the approver's confirmation, when a chosen instance name is already used by another deployment, or has rows and no deployment using it. |
| I4 | proposed | On a new revision: a new instance gets its tables; an existing one has its tables changed; an instance left out stops being served and keeps its data; pointing an instance at another connection moves no data. |
| I5 | proposed | Before approval, the console checks whether another deployment already uses the same database and schema for an entity model, since two deployments of one model would otherwise make the same table names. |

The `column` storage has costs of its own: one table change reaches every instance, a failed change affects all of them, and its tables have no
foreign keys. A later version may let a shared entity model restrict the instance names a dependent deployment may choose (a pattern, a fixed list,
or one deployment for each name). The console warns and does not refuse a shared name, because sharing can be intended; it cannot see a caller that
writes through the web service calls with a name of its own.

### Apps

| # | Status | Requirement |
| --- | --- | --- |
| A1 | agreed | A deployment creates the app instances of the apps in its release, and gives their titles and settings. An app instance changes only when its deployment gets a new revision. |
| A2 | agreed | An app instance's default address is the path `/-/apps/<deployment>/<app>/` on the Gateway. A subdomain or domain reaches it only where an administrator sets one up. This replaces today's `/-/apps/<instance>/`. It changes `docs/architecture.md` ("an app instance is at `/-/apps/<instance>/`", under "Planned architecture changes") and the rule that an instance's name is its own, chosen by the person who makes it (`docs/apps.md`, "Addresses"); both changes need the owner's approval when the phase that builds A2 lands. |
| A3 | agreed | An app preview (a short-lived copy for trying unmerged changes) and a draft's runs belong to a development deployment that follows a branch head, and take their connections from it ([decision 1](#decide-before-any-phase)). This reverses the earlier rule of this row that previews stay outside deployments. Approving the exact code of an app that needs that approval is part of approving the deployment. |
| A4 | open | How an app's roles follow the new per-deployment names, and which deployment a task started by an app runs in. |
| A6 | added | An administrator binds host names, such as `tasks.example.com` to the app `tasks` of the deployment `team-a`; a release cannot claim one. The person who approves a deployment with a trusted app needs the right to trust it. |
| A7 | proposed | A suite of apps is one release that holds several apps and a portal or a navigation set, so no other layer of app authoring is needed. |
| A5 | open | How the path `/-/apps/<deployment>/<app>/` sits beside a portal's mount paths, such as `/-/apps/hub/reports/` for the instance mounted at `reports` in the portal `hub`: `/-/apps/sales-eu/billing/` could be the app `billing` of the deployment `sales-eu` or the mount path `billing` of a portal `sales-eu`. Today a preview is at `/-/apps/<instance>/`: a preview named `team-a` serves every path under `/-/apps/team-a/`, which includes the address of the app `tasks` of a deployment `team-a`. A preview now belongs to a development deployment (requirement A3), and whether its address becomes that deployment's `/-/apps/<deployment>/<app>/` is part of this point. |

### Build and Sync

| # | Status | Requirement |
| --- | --- | --- |
| B1 | agreed | Sync projects remain, with their own replication files and editor. Build's copy steps are removed. In their place, a Build model file refers to one replication mapping of a Sync project in the same workspace. |
| B2 | agreed | A Build project's run **runs** a scheduled replication mapping it refers to, at its place in the dependency order, and a failed copy stops the Build models that depend on it. It does **not run** a continuous mapping: it reads whatever rows have arrived. |
| B3 | agreed | Build models are calculated in runs; there is no continuous calculation. |
| B4 | agreed | Sync gains what Build's copy does and Sync may lack: many source databases into one table (with a column saying which source each row came from), one source into several target databases, skipping or filling in a source whose tables do not match, and reading from Arrow Flight and from Windows-only ODBC drivers through the ODBC proxy (RELEASES-5). Reading DuckDB files in a production replication and a general ODBC source on Linux are not needed: Sync reads and writes DuckDB files for sample runs (a sync project's Sample tab; Sync's DuckDB driver writes into a file). Removing Build's copy before Sync has all of these is acceptable for a short time. |
| B5 | agreed | Build and Sync open database connections through the suite's shared connection code. |
| B6 | agreed | A replication keeps its progress separately for each pair of source and target database, so that one failing pair does not stop the others. |
| B7 | agreed | One connection parameter of a replication can take a list of source databases, such as one per physical site. Each has a name, stored in a column that is part of the table's key. How each source's columns are filled is decided and stored at deployment, so the running replication does not keep re-reading the source's structure. A column can declare a default for sources that lack it. Many sources into one table is built, with each source's connection named in the mapping (`DbDataSync/docs/replication-concepts.md`, "Many sources into one table"); what is left is the deployment's list parameter that names them. |
| S1 | agreed | A deployment works out which table structure changes are needed. Recalculating or reloading existing rows is only recommended. Changing how a column is calculated never recalculates the table's existing rows by itself. |
| S2 | proposed | A person chooses and approves any recalculation or reload, with its range of rows. When one is skipped, the deployment records that older rows were calculated the old way. |

| Change | Table structure | Existing rows |
| --- | --- | --- |
| A column is added | changed | recalculating them is recommended |
| A column's type changes | changed | a reload is recommended where the type cannot be converted in place |
| A column's expression changes | unchanged | recalculating them is recommended; nothing runs by itself |

Going back to an earlier revision restores the old expression and does not recalculate rows written since.

What Sync has today of what requirement B4 asks: a Build step cannot run one mapping inside its order (the Runner can only start a whole task
after another ends). Many sources into one table is built (`DbDataSync/docs/replication-concepts.md`, "Many sources into one table"). One source
into several target databases is not confirmed (RELEASES-8). Skipping or filling a source that does not match is Build's `on_mismatch` today
(RELEASES-7). Sync reads Arrow Flight through the shared client, tested only against a fake server, and reads a source behind the ODBC proxy through
the connection the Runner opens. Until a Build project's run can run one mapping, a Runner trigger can run a whole Sync task before the build starts.

How Sync does what B4 asks (answered by the owner):

- **Many sources into one table.** A mapping's source slot is mapped to a list parameter of the release (B7). The deployment names each source
  connection, such as `store_017`, and fills in the physical table name for each one separately, since each source database may name its table
  differently (N1). The mapping declares a source column, such as `sourceColumn: {name: store_id, type: varchar(10)}`; each row gets its source's
  name there, and the column joins the table's key. Each pass replaces only that source's rows, with `DbDataKit.Transfer`'s replace by scope. This
  takes the place of Build's `slice`.
- **One source into several targets.** Each pair of source and target runs as its own unit with its own progress (B6), so a failing target does
  not stop the others. A change reader that other readers can read after it, such as SQL Server change tracking or CDC, feeds any number of targets.
  A reader that consumes the changes as it reads them, such as a PostgreSQL logical slot that advances, would lose changes for the other targets,
  and a mapping that uses one with several targets is refused, naming the mapping.
- **A source that does not match.** `on_mismatch: fail` (the default) or `skip` on the mapping. Each source is checked at preflight and when a
  run starts, not on every pass: `fail` stops at that source and names it, `skip` leaves it out with a warning and the others go on. A mapped
  column may declare a default, which fills it for a source that lacks the column (B7).

### One dependency graph

| # | Status | Requirement |
| --- | --- | --- |
| O1 | agreed | Build models, replication mappings, integration tasks and entity models are nodes of one dependency graph. Each kind keeps its own way of running: SQL, Sync's copying, the author's code, and the Gateway's web service calls. Semantic models and apps are nodes too: semantic models only read; apps read, and write entity models through their web service calls. |
| O2 | agreed | Each node states which database tables or entity models it reads and writes, the shape of each table it writes, and its current status; its structure changes are worked out from that shape at preflight. This description is designed for all six kinds before any of them is moved onto it. |
| O3 | agreed | Every node reports when it last ran and how that ended. A continuous replication also reports that its process is alive and how far behind the source it is. A node may report the highest value of a date or time column of its data, as how fresh the data is. |
| O4 | proposed | A Build model reports the freshness of the data it was calculated from. |

Whether integration tasks and entity models run in the same engine as the other kinds, for lineage and shared features, is open.

#### The node description

A node is one definition: a Build model, a replication mapping, an integration task, an entity model, a semantic model or an app. What a node
holds (`key`, `reads`, `writes`, `reports`), how a package carries it (the `nodes` section of `package-lineage/1`) and how Build fills it are in
`docs/lineage.md`, "The node description"; the ids of the suite's objects and the implicit deployments are in its "Identity". Semantic models, apps, dashboards and reports are published to Gateway groups and have no Runner package;
the Workspace's build of each writes its node into `lineage/design.json` among the published version's files, in the same `nodes` section, and the Gateway serves those nodes (built: `docs/lineage.md`, "Nodes of what a Gateway serves"). An integration task declares its tables by
logical name and structure, owned or external, like every other kind (requirement P4), and its build writes them into its node.

The node does not list structure changes. Each kind's planner computes the steps at preflight and approval
(requirements D10, D12), against the live tables, in the shape of `StructureStep` (`DbDataKit.Schema`): object, description, SQL text, risk
(`safe`, `risky`, `destructive`) and reasons. `StructureStep`'s other fields (`IsTrack`, `HashAfter`, `ShapeSource`, `Expect`) record Build's tracked
shapes and stay Build's.

The answer a node reports (requirement O3) is the shared run model of `DbDataKit.Monitoring`: the last `RunRecord` and its `RunOutcome`, a
`LagReading` for a continuous replication, and the `HealthFinding`s of `HealthEvaluator` (overdue, slow, running too long, failed, lagging, a failed
check). `LineageFreshness` already marks an edge late with the same `Overdue` rule. The lineage library has a second, smaller `RunOutcome`
(succeeded or failed) on `EdgeRun`; a node uses the one of `DbDataKit.Monitoring`. The age of served data that DATAQUALITY-4 reports is the result
of the node's `freshness` check.

##### The key, from today's identities

| Kind | Today's identity | Key |
| --- | --- | --- |
| Build model | built: the node `<package>/build-model:<name>` in the `nodes` section of the package's `lineage/design.json` | project: the Build project (today the package name); kind `build-model`; name: the model's name |
| Replication mapping | built: the node `<package>/sync-mapping:<replication>/<mapping>` in the `nodes` section of the package's `lineage/design.json` | project: the Sync project (today the replication set's package); kind `sync-mapping`; name `<replication>/<mapping>` |
| Entity model | built: the node `model-<name>/entity-model:<name>` in the `nodes` section of the Store model's deploy package, which the Runner names `dbdatakit://<group>~<channel>/entity-model/model-<name>/<name>` with the group's instance id (`docs/lineage.md`, "Identity") | project: the Store project; kind `entity-model`; name: the model's name |
| Integration task | `dbdatakit://<runner group>/task/<package>/<task>`, of kind `task` (`RunnerDeploymentLineage`, `ExternalSystemLineage`) | project: the integration project (today the package); kind `integration-task`; name: the task's name |

- How a package names a node (`<project>/<kind>:<name>`), the traced graph's ids (`dbdatakit://<deployment>/<kind>/<project>/<name>`) and the
  implicit deployment each caller passes until phase 6 are built (`docs/lineage.md`, "Identity").
- The server instance id and the Runner group leave the key. Where a node runs is a fact of its deployment, as "How things are identified" says.
- Phase 6 replaces the deployment nodes of `DeploymentIds` and the implicit deployments, and gives every caller its deployment. The Runner and the Gateway then both name a served entity model by its deployment, the ids match exactly, and the console's join of
  entity-model nodes by channel, project and name (`ConsoleLineage`, `docs/lineage.md`) is deleted.

##### Two halves: the logical node and the physical graph

- **In the package, the logical node.** The package holds only what is the same for every deployment of a release. A Build model of release 1.4
  reads `@erp/dbo.orders` and writes `@dw/sales.fct_orders`: `@erp` and `@dw` are connection slots, not servers, because release 1.4 may run in
  `sales-eu` and `sales-us` against different servers. Only the build can work this out, since only it reads the definition (Build's SQL, a
  mapping's tables).
- **Per deployment, the physical graph.** When a revision is approved, its slots are bound to connections, and the Runner resolves each node
  against those bindings: `@erp` becomes `mssql://erp-prod-01/ERP`, and from phase 8 `sales.fct_orders` becomes the physical name, such as
  `sales_eu.fct_orders` (requirement N1). The traced graph is this resolved one. The Runner does this today per channel, when a version becomes
  active (`RunnerDeploymentLineage`, `PackageLineage.Resolve` with the channel's bindings); a deployment takes the channel's place in phase 6.
- **At run time, the two meet.** Each run reports what it actually touched (`run.Lineage`) under the same resolved names, so its edges, status
  and freshness land on the deployment's physical nodes.
- A record of a replication's or a build's progress keeps the key "How things are identified" gives it. The node key does not change it.

The graph keeps its table-to-table edges, and each edge says which definition it belongs to. A view that draws definitions as boxes gathers them
from the edges.

##### Where each field comes from today

| Kind | Reads and writes | Structure steps | Reports | Missing |
| --- | --- | --- | --- | --- |
| Build model | `BuildLineage.Design`: `derives` edges from each table a query reads, a native model's `reads:`, a copy's origin; column edges from the query analysis; the model's table and its columns (`build-model/2`) | `StructurePlanner`, through `Build.Planning/Planner.cs`; a mapped model's changes are `MappedModelImport.Compare` | Build's tracking tables (`LoadStatus`); the Runner records one run per refresh plan task | a node per model; a `RunRecord` per model |
| Replication mapping | `SyncLineage.Design` over the mapping file (`sync-mapping-config/1`); column edges only where the mapping lists columns; in a package, tables by their slot | `ProvisioningStep` (`Sync.Drivers.Abstractions`: title, command text, rationale, scope), from `MappingProvisioner` and `Create`/`AlterTargetTablePlanner`; includes source-side steps, such as turning on change tracking | the Runner's run of the Sync task; `SyncRunHistory` exists, but nothing builds it since the Sync server was removed | a risk on each step; a lag reading (the type exists and nothing produces it) |
| Entity model | `EntityModelLineage.Design`: a table per entity, a column per attribute, a serving node; the reads of another model happen only while a row is written (`ModelWriter.OtherModels`) | `ModelStorage.PlanExpand` (`StorageStatement`) and `PlanContract` (`ContractStep`): object, description and text, with no risk | nothing per model: writes are requests, not runs | the description in the package (`ModelDeployPackage` writes no lineage); declared reads of other models |
| Integration task | per task, connection slots with `access: read` or `write` (`ConnectionSlot`, `package/1`); after a run, the tables it reported (`run.Lineage`, kept in `task_lineage`) | none today; under requirement P4 the planner creates and changes an owned table, and only checks an external one | the Runner's run of the task | declared tables (requirement P4; INTEGRATIONS has no design for them) |
| Semantic model | the catalog's `source`; Build's semantic members (`binds` edges); its node in its version's `lineage/design.json` (`GatewayNodes.SemanticModel`) | none | none: it is served, not run | none |
| App | the app manifest's entity models, semantic models and tasks, with `read`, `write`, `change request`; its node in its package's `lineage/design.json` (`GatewayNodes.App`) | none | none | none |

Build and Sync describe theirs in `lineage/design.json`; the Store only on the Gateway (`GatewayLineage`); an integration only after a run. So
the description extends `package-lineage/1` and adds no second graph. The definition formats (`build-model/2`, `sync-mapping-config/1`, `model/2`,
`package/1`) do not carry it. `ContractGuard` (replaced in phase 3) and the deployment nodes of `DeploymentIds` (`DeploymentLineage.cs`) and `RunnerDeploymentLineage`
(replaced in phase 6) keep working until then.

##### Example

Two packages, shown as YAML (the file is JSON, like `package-lineage/1`). The Build model file also refers to the mapping (requirement B1), so the
Build project's run runs the mapping before the model (B2). That link stays in the model file and is not part of the node.

```yaml
# illustration: the package of the Sync project erp-copy
nodes:
  sync-mapping:erp/orders:
    reads:
      "sqlserver://@erp/dbo.orders": { columns: [order_id, customer_id, amount, updated_at] }
    writes:
      "postgres://@warehouse/staging.orders":
        columns: { order_id: bigint, customer_id: bigint, amount: "numeric(18,2)", updated_at: timestamptz }
        key: [order_id]
    reports: { job: erp, expected_every: 15m, freshness: staging_orders_fresh }

# illustration: the package of the Build project sales-dw
nodes:
  build-model:fct_orders:
    reads:
      "postgres://@warehouse/staging.orders":
        columns: [order_id, customer_id, amount]
    writes:
      "postgres://@warehouse/mart.fct_orders":
        columns: { order_id: bigint, customer_id: bigint, amount: "numeric(18,2)" }
        key: [order_id]
    reports: { job: daily, expected_every: 1d }
```

Deployed as `sales-eu`, the nodes are `dbdatakit://sales-eu/sync-mapping/erp-copy/erp/orders` and
`dbdatakit://sales-eu/build-model/sales-dw/fct_orders`. The mapping writes `staging.orders` through the connection the release calls `warehouse`,
and `fct_orders` reads `staging.orders` through the same connection. The same connection and the same logical table are the link between a
replication and a Build model, and the graph joins the two nodes at that table's id; no separate check links them. If the two projects used
different connections, there would be no link. If a later mapping stops copying `amount`, the phase 3 check finds `amount` in `fct_orders`' reads
and names `sales-dw`.

The mapping's `freshness` check is an illustration. Today only built Build models carry `check/1` checks (`DbDataBuild/DESIGN.md`, QF9), so a check
on a replication mapping needs DATAQUALITY's design.

### Slim dev and test environments (a later design)

A slim deployment that reads a table of another deployment needs a link between them: a database view, an external table, or a shared link
definition. The link is owned, and rebuilt when either side changes. Its design is part of this section, because slim deployments are a special
case that exists to copy less data (decision 2, agreed).

This design covers, and is meant to make possible, dev and test deployments that are slim or partly virtualized. It carries forward the open design
of CHANNELS, "How a test refresh reads the models it does not build, and where Build's test target is", and replaces it and CHANNELS-4's approach.

A slim dev or test deployment builds only the tables that changed, and reads the unchanged ones from the `prod` deployment. It is for testing a
change to a warehouse end to end with what uses it (a semantic model, an entity model, an app) without rebuilding the warehouse. For a new model
`fact_returns` in `dw`, the test refresh builds `fact_returns` and its dependents into the test deployment's tables and reads the unchanged
`dim_customer` and `dim_date` from `dw`, as dbt's `--defer` does. A sample build is an option of each run, for fast iteration. This is the original
intent of plan 21, "Channels, previews and sandboxed writes", decision 2 (2026-10-27).

| What | Status |
| --- | --- |
| It starts with limits, loosened later: on PostgreSQL both deployments use one database, and on SQL Server one server, because a query cannot otherwise join their tables. | agreed |
| On SQL Server, a view in the test database in place of a three-part name (`dw_test.sales.customers` as a view over `dw.sales.customers`) lets a test refresh read production's unchanged models where they are. | agreed (owner, 2026-12-28) |
| Copying production's tables into the test deployment's database is allowed, but never automatic and not always in full: a person chooses which tables are copied and how much, such as with a filter or a sample. | agreed (owner, 2026-12-28) |
| Fully virtual environments, such as SQLMesh's views over tables named by a hash of their definition, are not used. A DBA must be able to tell from a table's name which environments it serves. This holds for the physical names of requirement N1 too: they are readable and name the deployment. | agreed (plan 21, decision 2); its application to N1 is added |
| How PostgreSQL reads production. While both deployments use one database (the first row), only schemas beside production's fit at first. `postgres_fdw` with Kerberos delegation, so that no password is stored in the database, and copies into another database are for when that limit is loosened. Also open: who makes the views, and how a test refresh knows which tables are views and which are copies. | open (owner, 2026-12-28) |
| A slim deployment reads models of its own release from production, so it is not a need: a need is something the release does not contain. It needs a word of its own, so that "need" is not stretched to cover it. The working notes called it "a need filled by another deployment"; this row revises that. | added |
| The table a slim deployment builds in place of production's is a lineage node of its own, marked with its deployment. CHANNELS-4 marks it with the channel. | added |

Under every option, Build's conformance suite on SQL Server and PostgreSQL shows that a test refresh leaves production's tables unchanged.

**The partly virtualized direction.** The owner asked to consider DuckDB queries over the tables. Data virtualization could remove the limits of
the first row later. Semantic queries already combine results from several sources in DuckDB by fetching rows. No planning task for virtualized SQL
over tables was found, and Build's DuckDB sandbox currently refuses `ATTACH` ([Written rules this design reverses](#written-rules-this-design-reverses)).

Terms used below: a *mapped model* is a table Build reads and does not build; a *native model* is written in the engine's own SQL, which Build
runs as written; Build *lowers* every other model, turning it into the engine's SQL; Build's *tracking tables* record what each refresh built.

**Why it is hard today.** A Build refresh writes and reads through one connection: the slot `warehouse`, with its read and write logins
(`DBDATAKIT_BUILD_WAREHOUSE_READ` and `_WRITE`, each a whole connection string the Runner resolves from the binding). Build never joins across two
connections. On SQL Server a query can read another database on the same server by a three-part name, which Build does not write today. On
PostgreSQL a query cannot read another database without an extension (`postgres_fdw` or `dblink`). Every slot a Build package declares is a write
slot (`Shared/src/DbDataKit.Build.Commands/Runner/ProjectPublish.cs:146`; a slot that says no `access` is a write slot), so a test channel binds
each one itself and none inherits production's binding: binding `warehouse` in `test` to a database `dw_test` moves the reads there too.

**The starting points CHANNELS took.** The owner folded the former task on Build's channel targets into CHANNELS' open design on 2026-12-28:

- A Runner task makes the target `dw_test`. It declares `ddl`, and starts only after one approval of its exact statements on `task run`
  (`docs/publishing.md`, "Runs of a deployed build").
- The console puts a copy of the target's connection on the Runner, its login a `vault:` reference (`RunnerChannelConnections.PutCopyAsync`), and
  binds the write slot in `test` to it (`BindAsync`). No login value is sent: `SendLoginAsync` is not used.
- A test-channel version then runs with that binding, and builds only the changed models and their dependents.

**Making `dw_test`.** `CREATE DATABASE` needs a server-level right (`CREATE ANY DATABASE` on SQL Server, `CREATEDB` on PostgreSQL) that the write
login lacks. The task connects before `dw_test` exists, so it cannot open the slot `warehouse` that `test` binds to `dw_test`. It declares a slot of
its own, `warehouse_server`, which `test` binds to a connection on the same server (database `master` on SQL Server, `postgres` on PostgreSQL) whose
login is `vault:warehouse-server-admin`, an account with that right. On PostgreSQL `CREATE DATABASE` cannot run inside a transaction, so the task
runs it alone. When a later statement fails, the database is left, and the task's next run finds it there. An administrator who would rather not
give a Runner that login makes `dw_test` by hand, and the task then makes only its schemas, with the write login.

**How the target became a separate database.** The first design of test targets, in plan 21, put a test refresh's tables in a schema beside
production's (`<schema>_<channel>`), a separate file on DuckDB, and a schema made by hand on Oracle. The CHANNELS review of 2026-12-26 made the
target a Runner task whose statements a person approves, and gave the test channel's write slot a connection of its own. Because a Build connection
points at a database and the models name their own schemas (`sales.customers`), that second connection keeps writes out of production only when it
points at another database. Nobody chose a database over schemas; the PostgreSQL problem comes from that step.

**The options, as CHANNELS left them.** The scenario: Ana changes the model `orders` of the project `shop`, whose target is the connection
`warehouse` (database `dw`). `orders` reads the unchanged model `customers` and the mapped model `products`; `order_totals` reads `orders`.

| Option | A test refresh reads | A test refresh writes | Same on both engines | What can go wrong |
| --- | --- | --- | --- | --- |
| 1. Copy in: a second database; the unchanged and mapped models are copied in from production through a read slot | production, with the read login | `dw_test` | yes | each refresh copies the unchanged tables in full |
| 2. Schemas on PostgreSQL, a second database read by three-part names on SQL Server | production in place | schemas in `dw`, or `dw_test` | no | two behaviours to keep correct; option 5's costs on PostgreSQL |
| 3. Build every model into a second database | production's sources in full | `dw_test` | yes | as long as production's refresh; a mapped model such as `products` is not in `dw_test`, so it still needs a copy step as in option 1, or production's table rebuilt in `dw_test` by hand |
| 4. `postgres_fdw` | production through the extension | `dw_test` | no | a password kept in the database, outside the vault, and reads outside the shared connection code: against the rules for secrets and connections, so it needs an architecture decision first, and an administrator of each database sets it up |
| 5. Schemas beside production's on both engines (`sales__test` beside `sales`), each reference renamed per deployment | production in place | schemas in `dw` | yes | see below |
| 6. A Sync replication keeps the unchanged tables current in a second database | `dw_test` | `dw_test` | yes | a second project; copying only changed rows needs change tracking on `dw` |
| 7. An administrator restores a copy of production as `dw_test`, outside the suite | `dw_test` | `dw_test` | yes | as old as its last restore; holds all of production's data |

Option 1 is new work in Build: a second slot for production's target, declared `access: read`, which `test` leaves unbound so that it reads
production with the read login and warns; a copy step the refresh generates for each unchanged model and each mapped model a changed model reads,
with that read slot as its origin; and the task that makes `dw_test`. The read slot and the copy step open their connections through the Runner's
call `ResolveConnection`, which a task on hosted connections cannot call, so this step moves with Build's runs at the SANDBOX step for hosted
connections. For the login to stay out of `dw`, `dw_test` needs an account of its own (a new `vault:` reference) with no rights in `dw`; with
production's account, only the SQL Build writes keeps it out.

Option 6 needs the replication's tables listed by hand, or generated from the Build project's unchanged and mapped models, which is new work. Copying
only changed rows needs change tracking on `dw`'s tables, turned on by its administrator (on PostgreSQL, `wal_level = logical`, which needs a restart),
or a column that only grows; a model that Build rebuilds in full on every refresh is copied whole each time. It suits large tables once change
tracking is on. A team that restores copies (option 7) can still point a test deployment at a restored `dw_test`, and copies then bring its unchanged
tables up to date.

Option 5's costs: a native model is never lowered, so the rename cannot reach it and it writes where its SQL says; Build's tracking tables are
shared with production unless they are renamed too; the write login needs the right to create schemas; on PostgreSQL a name is at most 63
characters, so a suffix can make a name too long; the tables take production's backups and space.

CHANNELS recommended option 1, the only one that builds only the changed models with no second project, no restore and the same behaviour on both
engines. Two things in this design change that: the agreed one-database limit on PostgreSQL points to schemas side by side (options 2 and 5), which
need logical and physical names (requirement N1); and option 1's copies are Build copy steps, which requirement B1 removes, so a copy would be a
Sync mapping (option 6).

## Phases

The owner agreed this order. The "Done when" of each phase is added and not yet agreed.

No phase starts, and no task is written for one, until the owner says so. This holds after the open decisions are answered too: answering them
does not start a phase.

| # | Phase | Done when |
| --- | --- | --- |
| 1 | Words, file format rules, the identifying keys and the description of a graph node (requirement O2); the lifecycle file (requirements L1, L3 to L5); `release/1` renamed and the Workspace server's settings file moved off `workspace/N` (requirements R10 and F8, built) | `docs/formats.md` states requirements F1 to F3; the keys and the node description are written down |
| 2 | Workspaces and projects | one repository holds two projects of different kinds, each edited, checked and built |
| 3 | Dependencies: one way to declare what a definition reads, needs and offers; column-level compatibility checks; lineage across projects of every kind, and across workspaces where their nodes share a channel's tables | a change that removes a column another project (of any kind) reads is a warning naming the project that reads it, and goes ahead only when confirmed; no second dependency mechanism is left for what this one covers |
| 4 | Sync and Build | a Build project's run runs a scheduled replication mapping in order, and no Build copy step remains |
| 5 | Releases, and lineage through references to another workspace's release (its lock file) | a release is cut, and shows its contents, suggested version and changes |
| 6 | Deployments: each is its own namespace for every kind of definition, and every stored record that names a channel is re-keyed by deployment, which names its lifecycle (requirement L2), apps, agents and actions included; approval, with the trust policy changes a deployment needs (requirement D21); the kept copy. A release has no needs yet, and each deployment has its own database. Today's Releases screen is removed. | one release runs as two deployments on one service group, on different versions |
| 7 | Switching several service groups together | a revision that fills a slot with another connection, across a Gateway group and a Runner group, takes effect as one, and completes after a console restart |
| 8 | Dependencies between deployments (filling needs, checking against what runs, compatibility checks against dependents), logical and physical names, model instances | an upgrade that removes a column another deployment reads warns, naming that deployment, and goes ahead only when confirmed; two deployments share one database |
| 9 | Apps in portals across deployments | two team deployments serve the same app into one portal |
| 10 | One status view of the dependency graph | one view shows all six kinds of node with status and freshness |

- Before deployments exist, phase 3 checks compatibility against what a channel serves, where `depends_on` is checked today. It is the only compatibility check in phase 3: no static check runs in the Workspace over a workspace's projects before publish. Phase 8 moves
  that check to deployments and removes `depends_on`: inside a release, definitions ship together as one set, so they need no version pins between
  them, and a need from another deployment is a `needs` entry: a logical table with its columns (P12), or another deployment's definition by
  kind and name (the kinds F4 lists for a need), such as a dashboard in `sales-eu` that uses the semantic model `finance` of `finance-prod`. An
  agent or a skill is never a need: it ships in the release that runs it. `needs` is then the one way a definition says what it depends on;
  `depends_on`, Build's mapped models and the other declarations listed under "Today" fold into it.
- A rules table a model's access rules read is a normal dependency: a table a node of the same deployment produces (an entity model, a
  Build model), or a `needs` entry of another deployment, checked as any other. It has no check of its own.
- A need of another deployment's semantic model is structural, as a table's is: it names the model and the members it uses with their types
  (measure `revenue`, decimal; attribute `region`, text). The cut derives it from the nodes of the release's definitions, one need per model:
  the union of the members every dashboard, report, app and semantic model of the release reads, however many there are. The deployment
  checks that one need against what the other deployment serves, and a member it drops or retypes is a warning naming the deployment that
  needs it. A member that keeps its name and type and changes its meaning is not detected (P12).
- A permission design is needed before phase 8.
- The new Sync features (requirement B4) can start beside phase 1.
- In phase 4, a Build project's run finds a replication mapping in another published Runner package (the Sync project's) in the same Runner group and channel. Phase 6 replaces that lookup.
- Phase 6 replaces the `bindings.yaml` files with deployments. That changes three passages of files only the owner changes, so each needs the
  owner's approval: `docs/architecture.md`, "One source of configuration" and the planned "One connection system" ("the connection and login the
  channel binding gives"), and `CLAUDE.md`, "Follow the planned architecture" ("a Runner's channel binding").
- Phase 6 keeps a deployment's drafts and the progress of a switch as console state (requirement F6). That differs from the sentence of
  `docs/architecture.md`, "One source of configuration", "Every setting a person chooses is authored, versioned and backed up in the console's
  configuration repository": a draft is not yet a chosen setting, and the approved deployment is in the repository. The sentence changes with the
  owner's approval when phase 6 lands.

Phase 3 builds [the node description](#the-node-description) in two pieces of work. The first is built. The second waits on INTEGRATIONS' design for declaring a task's tables and has no task row yet.

- **The description in the code.** `DbDataKit.Lineage` gains the node types and the `nodes` section of `package-lineage/1`, with a describer for
  each kind that builds a package today:
  - Build: from its lineage, metadata and mapped models (built).
  - Sync: from its mappings and their column caches (built).
  - The Store: from its model. `ModelDeployPackage` writes the file for the first time, so a published Store model's package shows its entities
    in the console's graph.

  The `docs/formats.json` entry and the `docs/ui-editors.md` row change with it. Done when: a test builds a project of each kind and finds every
  table edge of its `lineage/design.json` inside one node's reads and writes, and a published Store model's package shows its entities in the
  console's graph.
- **Integration tasks.** Each task declares its tables by logical name and structure, owned or external (requirement P4), and its build writes
  them into its node. A table the task reports writing (`run.Lineage`) that it did not declare is a `HealthFinding` on the task, under a new
  `HealthRule`. It needs INTEGRATIONS' design for declaring a task's tables. Done when: a test package declares its tables and its node lists
  them; a test run that writes an undeclared table produces the finding, naming the table and the task.

## Existing work

This triage came from each subject's task rows and open designs, some read in full. Each phase starts by reading its subjects again.

### Rewrite before the phases start

| Work | Why | Phase |
| --- | --- | --- |
| `LINEAGE-1` | it extends lineage, which the dependency system defines: its OpenLineage export maps a node's reads and writes, and its manual entry takes the same shape. The apps host's own graph is rewritten with it; the Store's design lineage is part of phase 3's node description work | now: the node description is written |
| `CONNECTIONS.md`, "Direction" | it has a channel fill a connection slot ("a connection is set ... after it is deployed"), where in this design a deployment does, and it now disagrees with this subject; Build and Sync also move to the shared connection code earlier | 4, 6 |
| `CHANNELS-4` (held on this subject) | its approach is replaced by [Slim dev and test environments](#slim-dev-and-test-environments-a-later-design), which also carries forward CHANNELS' open design "How a test refresh reads the models it does not build" | later |
| `docs/publishing.md`, "How channels are used", the item "Build's test target is made on purpose, never automatically" | it gives a Runner task that makes `dw_test`, and a binding of the test channel's write slot, as the direction, which [Slim dev and test environments](#slim-dev-and-test-environments-a-later-design) replaces | later |
| CHANNELS' open design "A stable id for each channel", and the **Settings, Channels** page's list of what is left under a channel off the list | they re-key the same records as requirement L3, and are designed with it; stored records are re-keyed in phase 6 (requirement L2) | 6 |
| CHANNELS' open design "The tabs that run a deployed build, when a draft goes to several channels" | the Runs, Provisioning and Deploy tabs act on the newest deploy of a draft, which becomes a deployment | 6 |
| `MASTERDATA-4` (model instances) | model instances are defined again | 8 |
| `AGENTS-6` (queued, not started) | it adds an agent model binding and a promotion rule that deployments replace | 6 |
| `PUBLISHING-2`, `-3`, `-7` | publishing routes, the approver's signature and who activates a version all change | 5, 6 |
| `PUBLISHING-5` (`blocked_by_check` refuses a publish or promotion) | a second way of holding back a version, like `DATAQUALITY-5` | 6 |
| `PUBLISHING` open design "An approval chain across groups" | one approval covers several service groups | 6 |
| `AGENTTOOLS-38`, the publishing part of `AGENTTOOLS-8`, and `AGENTTOOLS-9` (the Runner's channels and slot bindings as operations) | they make agent operations of the deploy actions, channels and bindings being replaced | 6 |
| `ACTIONS-3` (an action principal and its grants per channel) and `ACTIONS-4` (adds a `deploy approve` operation) | grants per channel gain a deployment, and a separate approval of an action is against requirements D1 and D12 | 6 |
| `DATAQUALITY-5` (hold a new version until its data quality check passes) | a second way of holding back a switch | 6 |
| `CONFIG` and `docs/architecture.md`, "One source of configuration" | deployments replace the `bindings.yaml` files | 6 |
| `APPHOSTING` host bindings (which host name reaches which app instance), and the rule that an instance's name is its own | app instances gain a deployment, and requirement A2 makes the deployment part of the address | 6 |
| `PAGEFORMAT-6` (the portal home at `/-/apps/<portal>/`) | a portal's address follows requirement A2, and open point A5 | 6, 9 |
| `BACKUPRESTORE` | release bundles and deployments must be backed up | 5, 6 |
| `SEEDS` open designs about model instances, `SEEDS-4` (a build project's planned seed changes against a channel), `SEEDS-9` (a seed load's tracking record); `SAMPLEDATA-5` | reference data and sample data become choices of a deployment, and their records are kept per deployment | 6, 8 |

### Hold until its phase, then adjust

| Work | What to adjust |
| --- | --- |
| `PUBLISHING-1` (apps stored by file hash) | design it together with the release bundle |
| `PUBLISHING-4` (prune screens) | what a prune may remove depends on the revisions a deployment can go back to |
| `PAGEFORMAT-11` (a **Publish** button on the console's Views page) | a second way to publish, beside deployments |
| `CLI-9` | it waits on `PUBLISHING-2` |
| `SYNC-5`, `BUILD-1` | replication and build progress records are kept for each deployment |
| `DATAQUALITY-4` | the age of served data is the result of the node's `freshness` check |
| `DATAQUALITY-3` (checks by a Runner task over a read slot), `DATAQUALITY-6` (scheduled re-checks) | the read slot is filled by a deployment, and scheduled checks overlap requirements P6 and O3 |
| `SEMANTICS-6` | the data source each semantic source reads overlaps logical names |
| `ACTIONS-2`, `SUBSCRIPTIONS-1`, `KNOWLEDGE-3`, `KNOWLEDGE-4`, `KNOWLEDGE-12` | they refer to definitions, or bind slots, by names that gain a deployment |
| `AGENTS-2` (model providers and usage per channel) | whether the console's `bindings.yml` (delivery and model slots) stays keyed by channel once deployments replace `bindings.yaml` |
| `MASTERDATA-7` (a picker of drafts per channel and preview) | drafts are kept per deployment |
| `RUNNER-1` (a concurrency limit per connection copy) | deployments share a named connection (requirement D14), so the limit counts the runs of every deployment that uses it |
| `SYNC-1`, `SYNC-3` | how their connection slots are bound, and their deploy addresses, change |
| `TRUSTZONES-9` | a Runner task publishes a definition outside any deployment; decide whether that stays |
| `REPORTCATALOGS-2`, `-3` | `REPORTCATALOGS-2` binds its slots in `bindings.yaml`, keeps snapshots per channel, and is built in the same pull request as `TRUSTZONES-9` |
| `INTEGRATIONS` (open designs) | the project kind `integration` and the node kind `integration-task`; an integration declares its tables by logical name, owned or external (requirement P4) |
| `AUTHORING`, `SYNCAUTHORING`, `WORKSPACEISOLATION` | phase 2 changes what a workspace and a project are, and the console fetches release bundles from the Workspace (requirement R7). A reference to a workspace hosted elsewhere carries a `vault:` login, while the Workspace service handles no secret |
| `BUILD` (beyond `BUILD-1`) | phase 4 removes Build's copy steps, and requirement N1 lets a deployment fill in the physical name of a table Build declares by logical name |

### Can continue, and must allow for this design

| Subject | What to allow for |
| --- | --- |
| `TRUST`, `OPENBAO` | the signed policy says which group may read which secret (`read_secrets`). A deployment that gives a service group a connection whose secret it cannot yet read (requirement D15) needs a policy change, which its approval signs (decision 8, requirement D21), and the new calls (the console fetching a bundle, prepare, switch and give up) need rules in the policy |
| `ALERTING` | alert rules are filed by channel, and deployments need alerts of their own: a switch that is stuck, a hold, a group on the wrong revision |
| `IDENTITY` | roles that name app instances (requirement A4), and the open design "Where user-defined roles and action principals live" |

### Can continue now

The container subjects, `KERBEROS`, `ODBCPROXY`, `CERTIFICATES`, `CI`, `WINDOWSVM`, `SECURITYREVIEW`, `FABRICSERVING`, `CODEQUALITY`, `DEADCODE`,
`DOCSREVIEW`, `NAMING` and `TESTING` are about other things. `NAMING` and phase 1 both choose words, so each reads the other's list. `TESTING`'s
browser story of the Releases screen, `releases.spec.ts`, goes when phase 6 removes the screen. `SANDBOX` can continue; its hosted connections check
each call against the binding of the run's channel, which phase 6 makes the deployment's. Sync's engine is the shared library `DbDataKit.Sync.Engine`,
which phase 4 can call. `CLI` beyond `CLI-9` removes the command lines of Build, Sync and the Store, as this design expects. `RUNNER` beyond `RUNNER-1`,
`AGENTS` beyond `AGENTS-2` and `AGENTS-6`, and `KNOWLEDGE` beyond the tasks above can continue. `CODECLEANUP` can continue; its
comment cleanup of Build and Sync code is wasted where phase 4 rewrites that code.

### Built code that the phases replace

- **Today's console releases** (requirement R9): the operations `release list`, `show`, `create`, `approve`, `start`, `resume` and `abandon`
  (`ReleaseOperations`) and their agent tools, `dbdatakit-console release list|show`, `ReleasesController` and the state module `releases`
  (`ReleaseStore`), `POST /api/promotions` (`PromotionsController`, `ConsolePromotions`), the Releases screen (`ReleasesPage.tsx`) with its story
  `releases.spec.ts`, the Release rows of `docs/ui-editors.md`, and the release operations in `AGENTTOOLS`. Console releases also promote action
  versions and approve them: a release cannot take an action through two groups at once, because the approval needs the version on its source, and
  it activates an action under the approver's name, even when someone else starts the release.
- **The channels list** (requirement L1 onward): the operations `channels show` and `channels set` and `channel-orphan list`, `move` and `remove`
  (`ConsoleChannels`), `GET /api/channels`, `ReleaseChannelList` and `ReleaseChannelNames`, and `scripts/check_production_channel.py`. Built: the
  operations and the console's copy into `servers/<instance id>/` carry `lifecycles/default.yaml`, and rules ask the kind `production`. Left for
  phase 6: the orphans list naming a lifecycle and channel (added).

## What the design meets in the suite

From searches of the docs, the planning subjects and the code. Nothing was run, so the collisions below are read from the code. These
were not searched: Build's renderer and hook paths, most screens, report catalogs, the delivery of subscriptions, and the internals of the combine
engine.

### Written rules this design reverses

| Rule | Where | Reversed by |
| --- | --- | --- |
| No automatic change categorization | `DbDataBuild/DESIGN.md`, principle 9 and "Non-goals" | R4 (the suggested version) |
| No virtual environments | `DbDataBuild/DESIGN.md`, principle 9 and "Non-goals" | in part, by slim environments, which read production's unchanged tables where they are; fully virtual environments stay out ([Slim dev and test environments](#slim-dev-and-test-environments-a-later-design)) |
| The SQL that runs is exactly the committed text | `DbDataBuild/DESIGN.md:547`, "Parameters and placeholders" | N1 (physical names filled in for each deployment) |
| Schema and object names are not parameters; rendered SQL uses each model's declared names | `DbDataBuild/DESIGN.md`, "Object names are fixed" | N1, N3 |
| No cross-project meshes | `DbDataBuild/DESIGN.md`, "Non-goals" | needs and offers (P1) |
| Build never joins across two connections, and the DuckDB sandbox refuses `ATTACH` | `DbDataBuild/DESIGN.md`, copies; `DbDataKit.Connections.DuckDb` | slim environments, later |
| The physical column name is the same on every connection | `planning/SEMANTICS.md`, an open design | N1 |
| The Gateway serves each entity model from production only, so a test app writes production's data | `docs/publishing.md`, "How channels are used" | I1 and the rule on writing production's data |
| A release is a sequence, not a transaction | `docs/publishing.md`, "How channels are used" | G1, D4 |
| A data source's `grants` and row and column rules travel in the definition | `docs/serving-layer.md` | the permission design |
| Reference data is the same in every channel and owns its table | `planning/SEEDS.md` | reference data as a choice of a deployment (open) |

### Safety points

- A view or a synonym over a table with access rules gets past the Gateway's check of pass-through SQL, which looks for the table's name
  (`docs/serving-layer.md`), and a second model over such a table gets only a warning. Logical names by views (requirement N2) add more of these.
- Writing an entity model needs the server role `author`, which is not per model (`GroupStoreApi`). Requirement P5's enabling of writes per need is
  not yet enforced anywhere.
- A read by Build, Sync or a Runner task of another deployment's tables is controlled only by the database login.
- `ContractGuard` names only consumers and semantic model members, so another deployment's Build model or replication would not be reported. Sync
  renames and retypes columns without asking it.

### What collides when two deployments share a database

- Sync's position log (`TargetPositionLog`) and trigger shadow tables, Build's tracking tables, staging tables and apply lock, and Runner checkpoints
  (kept by package, channel and task) are keyed so that two deployments on one database would share them. The keys of
  [How things are identified](#how-things-are-identified) add the deployment.
- Sync's position key is the project's connection name, database and table (`WatermarkKey`). Binding the slot to another server keeps the key, so
  the old server's position is applied to the new one; requirement P11 makes the replication stop and ask.
- A PostgreSQL replication slot is one per source table by default (`PgLogicalSlotStatement.DefaultSlotName`). With `advanceSlot` on, one reader
  discards changes another has not read.
- A replication slot that is no longer read stays and fills the source's disk, because no code removes it (`PostgresProvisioner`); triggers and
  shadow tables stay too. Requirement D11 lists them for removal.
- Build's apply lock is per tracking schema (`ApplyEngine`). Adding the deployment to the lock's key removes its protection where two deployments
  change the same table.
- An activation waits 10 minutes by default for runs in flight and then gives up (`PackageActivator`), and a busy continuous replication stops only
  when paused or idle. Requirement D19's time limit and drain build on this.

### Existing code to reuse, extend or differ from

| This design's idea | What exists | Reuse, extend or differ, and why |
| --- | --- | --- |
| A release | the console's releases (`ReleaseStore`, `ConsoleReleases`) | differ and replace (R9): they are a sequence of promotions without bindings, and cannot go back |
| Moving several definitions as one | `PromoteWithDependencies` and `RollbackWithDependencies` (`DefinitionPublisher`) | extend: they are atomic within one service group and one channel; a switch spans groups |
| A definition's content hash | `definition_version.hash` and the content store (`HEAD` and `PUT artifacts/{sha}`) | reuse; until phase 8, extend a definition's hash to cover its `depends_on`, and from phase 8 a release's `needs` are covered by the release (R3) |
| A release's version | `ReleaseVersion` (semantic versions) and `VersionRange`, which runtime packages already use | reuse |
| Needs | `depends_on` (an exact version, in one group and channel), the read and write access of definition and connection slots, Build's mapped models (`MappedModelImport`), app manifests, integration package slots | extend the mapped model's column list as the way a need is written (P12); `needs` replaces `depends_on`, which is removed in phase 8 |
| The list of changes, and compatibility | `MappedModelImport`'s changes, Build's `ColumnDiff` and plan, the Store's expand and contract, a data source's `DefinitionChanges`, `ContractGuard` and the expand-then-contract rule of `docs/publishing.md` | extend into one check over the dependency graph (P2, P3, D6), so that each kind does not keep its own |
| Logical names | the semantic catalog (`source`, `expression`), the Store's `schema` input, Sync's channel binding that rewrites the database, `bindings.yaml` | extend the semantic catalog (N2, N3); the bindings are replaced |
| Parameters | Build's `${connection.x}` scopes, task inputs, agent model slots, the `embeddings` slot, a seed's `seed` and `scale` | reuse: a release's parameters name these |
| Approval | console releases, trusted code versions, an app's files and outbound hosts, a Build plan's digest, a Store contract plan's hash, elevated action grants, agent approvals | replaced by one deployment approval (D12); agent approvals, which approve one action of an agent while it runs, stay |
| What went where | the console's deploy records (`ConsoleDeploys`, `build-record/1`) and the lineage node type `deployment` (`DeploymentLineage`) | differ: a deploy records one build sent to one target; a deployment revision records the whole set |
| The kept copy of a connection | `ConnectionCopyVersion` (a hash of the definition's text) | reuse for D2 and D14 |
| Signing | the signer signs one definition's message (`DefinitionSigning.Message`) | extend: a signed bundle, or a signature that names the deployment and revision, is a new message type (N4, N5); renaming definitions would break today's signatures |
| A node's status | the shared run model `DbDataKit.Monitoring` | reuse for O3 |
| A node's reads and writes | `package-lineage/1`, `BuildLineage`, `SyncLineage`, `EntityModelLineage`, `JobExpectation`, `check/1` kind `freshness` | extend, as [The node description](#the-node-description) says |
| Slim environments | CHANNELS' options, now under [Slim dev and test environments](#slim-dev-and-test-environments-a-later-design), and `reads_from` | carried forward; `reads_from` is replaced by `may_read` |
| Many sources into one table | Build's `slice` and `on_mismatch` | move into Sync (B4, B7), since Build's copy steps go (B1) |

## Open questions

### Decide before any phase

These questions decide the shape of the design, so they are answered before any phase starts. The owner answered all eight; each says what was
agreed.

1. **How unreleased work runs once deployments hold the bindings.** Answered by the owner: option A, the draft path is a development deployment.
   Agreed, in the words of that option: "It names no release version, only the workspace's branch head. It has no approval and no switch, and
   fills connections like any other deployment. Drafts and previews take their connections from it. There's one mechanism for connections, and a
   connection that writes to production still warns and needs confirmation." This reverses requirement A3's earlier rule that previews stay
   outside deployments.
   Suggested, not agreed: drafts and previews also take their model instances from it, a preview is the app of such a deployment, and "tried
   here when no channel is named" becomes the workspace's default development deployment.
2. **Changes that span deployments.** Answered: no new unit. One app release deployed several times is upgraded by a new revision of each
   deployment. A named connection is changed once, for every deployment that uses it (requirement D14). The one case left, a slim deployment that
   reads a table of another deployment, needs a link between them, such as a view, an external table or a shared link definition, owned and
   rebuilt when either side changes; it is designed with [slim dev and test environments](#slim-dev-and-test-environments-a-later-design).
3. **Refuse or warn.** Answered: one rule. A failed check is a finding the approver sees, naming what breaks and for whom; the approver
   confirms, and the confirmation is recorded with the affected deployments. Only what cannot work is refused, such as a dependent that cannot reach
   the new database or a connection file that would override the console's (D13). This covers G4, P3, P7, the `requires` conditions, D10, I3,
   writing production's data, and the rules of the kind table that can work outside production, such as an app instance's own host name. Who may
   confirm is left to the permission design.
4. **What makes a connection production's.** Answered, in requirement D20: a connection is production's while an active deployment in a channel
   of kind `production` uses it. Naming one for a slot that sends or writes warns in the approval view, and the approver's confirmation is stored
   with the revision. A deployment file changed without an approval does not take effect.
5. **What the deployment file in the configuration repository is.** Answered, in requirement F6: the repository holds only approved deployments,
   one file per deployment, and each approved revision is a commit. Drafts and the progress of a switch are console state. Keeping drafts as console
   state differs from `docs/architecture.md`'s "Every setting a person chooses is authored, versioned and backed up in the console's configuration
   repository": a draft is not yet a chosen setting, and the approved deployment is in the repository. That sentence changes with the owner's
   approval when phase 6 lands ([Phases](#phases)).
6. **Whether the release or the deployment names the lifecycle.** Answered: the deployment names it (requirement L4). One app used by several
   business units can follow different lifecycles, because their regulations and controls differ. A `requires` condition names a channel of its own
   lifecycle: `{kind: run, channel: test}` in the lifecycle `default` is met by a deployment in `default`'s `test`, never by one in another
   lifecycle's `test`.
7. **Whether agents and actions deploy through deployments from phase 6.** Answered: they join deployments in phase 6, like every other kind,
   and their kinds are in F4. An agent's AI model and its evaluation minimum become choices and checks of the deployment, and today's separate deploy
   paths for agents and actions go.
8. **Whether a deployment's approval includes the trust policy change it needs.** Answered, in requirement D21: it does. Approving signs the
   policy changes in the same step, and the approver needs the right to sign the policy.

### Other open questions

Requirements D12, A4, A5, N5 and P10, and:

- **Which of the channel rules set elsewhere today move into the lifecycle:** channels a service group serves and the trial run requirement. An
  agent's evaluation minimum is checked in the deployment (decision 7); whether the minimum is set in the lifecycle's `requires` or in the
  deployment is open.
- **An edit to a named connection** (requirement D14), such as a new server address or login, does not make a revision. How the edit reaches every
  service group that uses the connection without a mix of old and new settings within one run, and whether such an edit is approved, is open. The
  production warning of decision 4 (requirement D20) looks at which connection a slot names; it does not look at the connection's settings.
- **Permissions**, as a design of its own.
- **Features that refer to a definition of any kind by name**, which now needs a deployment: report subscriptions, knowledge items about a subject, roles, and
  the console's Deployments screen (the lineage view of what is deployed).
- **Agents:** answered by decision 7: the AI model an agent uses and the evaluation score it must reach are choices and checks of a deployment.
- **Reference data and sample data** (the Store's and Build's seeds): whether a deployment chooses them.
- **Whether entity models keep the `column` storage** (several instances in shared tables).
- **Settings that are kept with a channel's binding today** and need a new place: `production_confirmed` (replaced by the confirmation stored with a revision, decision 4) and `run_without_sandbox`. Settings keyed by channel elsewhere need one too: the `channels` of a Runner group and
  `require_trial_run` in `runner.yaml`, and `evaluation.minimums` in the console's `agent-policy.yml`.
- **Stored records filed by channel or package** that the new keys move: knowledge items and their search index, agent conversations and
  evaluations, alert channels, paused tasks, triggers that start a task after another, and requests to run a task.
- **Service groups that are not linked**, as when a deployment's Gateway group and Runner group are in different zones.
- **`dbdatakit-release` and `downloaded-dependencies/1`.** `dbdatakit-release` stays a format apart from
  `downloaded-dependencies/1` (what we publish, against what a package build fetches); they share words, such as `platform` against `rid`, and the
  code that downloads, checks and unpacks.
- **Format rules against the examples.** `includes` is a list in a release and a mapping in a deployment, and `settings: {theme: blue}` has free
  keys, which requirement F2 does not cover.
- **A release's parameters** have no outbound hosts yet.
- **A dependent deployment that writes to a shared entity model on another Gateway group** (requirement P5) needs a call between Gateway groups that
  the suite does not have.
- **Keeping and backing up** release bundles and deployments. Bundles are content kept by the console, so they are in the backup set before phase 5
  ships; which store keeps them is open.
- **Terms.** Cut, switch, need, offer and bundle are general words given a special meaning. Phase 1 chooses names that carry their meaning alone.

### Open points from the reviews

Each point is open. Where a point says what to do, that is a review's suggestion and is not agreed.

First loads:
- How a first load works, in Sync and in general. Today a replication's first load is an action of its own: a single-source mapping queues a
  Bulk Load batch, and a new source of a mapping of several sources loads inside the regular pass. The direction to decide and
  design: "first load" may disappear as a concept, leaving a back fill followed by change processing, both started by a person and neither
  automatic, bound together only by recording the current change position before the back fill reads.

Switching:
- Requirement D3 lets a run keep its revision and D6 makes changes additive until the switch, so runs in flight could finish on the old revision
  while new ones start. Which cases need a drain (the same node writing the same table or progress record), and which may overlap, is open; D19
  cancels the switch when a long run does not finish.
- Only the service groups and nodes whose content or bindings changed need to take part in a switch; a title change need not pause replication.
- The hold of D18 never expires, so a console outage between "all prepared" and "switch" stops new runs of that deployment. Bound it to that window
  and alert on it.
- Service groups switch moments apart (D5). A request between groups, such as a run request in a Gateway's outbox, carries its revision, and the
  receiver's rule when the revision differs is open.
- Removing the old column or table after a switch (D6) is in no state of D9 and no phase. It is the point after which going back at once no longer
  works, so it is an approved step that marks the previous revision as no longer restorable.

Identity:
- A deployment names its release as `sales@2.3.0`, with no workspace, which is ambiguous once two workspaces have a `sales`. A workspace hosted
  elsewhere, with no name on a Workspace server, needs an identity too.
- A deployment name appears in addresses, schema names and progress keys, so it cannot be renamed. The rule that turns it into a SQL name is open:
  `sales-eu` and `sales_eu` would both become `sales_eu`, and PostgreSQL names are at most 63 bytes.
- Requirement I1 has the owning deployment name every instance, while I2 lets a dependent deployment choose one; where the list of a shared model's
  instances is defined is open.
- D7's one-definition deployment needs a release per definition, or a deployment of part of a release; neither is defined.

One mechanism each (requirement G5):
- `needs.from: reference-data@2.2.0` in the release example and P2 ("version numbers do not decide"): the version is what the need was checked
  against when cut, a lock rather than a constraint.
- The columns a release reads could be derived at the cut from each node's description (O2), in place of typing them under `needs`. Answered in
  part: the description carries each node's read columns, so the cut can derive them. Whether `needs` in `release/1` still lists columns is
  decided with `release/1` in phase 5.
- A deployment and a model instance can both separate the EU from the US. The rule for choosing: a deployment where the copies upgrade on their own,
  an instance where several sets of data share one version.
- Including another workspace's definitions in a release is a third way to get a model, beside a shared and an owned need.
- A replication mapping is started by its own schedule (D16), by a Build project's run (B2), and by a Runner trigger after another task. Whether
  ordering across kinds is a Runner plan over the graph is open.
- A version waits before it serves on `requires`, the preflight, the approval, `require_trial_run`, the evaluation minimum, `DATAQUALITY-5` and
  `PUBLISHING-5`. Each could be either a `requires` condition or part of the preflight.

Fit with the rest of the suite:
- A reference to a workspace hosted elsewhere carries a `vault:` login, and the Workspace service handles no secret. Which service reads it and
  fetches the tag is open.
- Stored records are re-keyed in phase 6, by deployment and so by lifecycle, together with CHANNELS' stable channel id (requirement L2, answered by
  the owner). A table of each stored record, keyed by channel today and by what afterwards, comes first.
- Two Runner targets in one release need each project or task assigned to one of them; the example's `targets` does not assign them. A Gateway
  group has one linked Runner group, which limits the pairs a deployment may name.
- A release includes every project its projects refer to in the workspace, such as the Sync project a Build model refers to (B1), or its cut fails.
- Requirement W2 gives the right to read to the whole workspace, which is a permission in a design that leaves permissions out.
- Requirement I1's "for its channel" is left over: a deployment has one channel.

Gaps:
- Failure and going back: what removes the columns and tables a failed revision added; rows written under the new revision before going back; going
  back after an approved reload (S2).
- Permissions: phase 6 already decides who approves, who confirms, W2's right to read and P5's enabling of writes. The stopgap for each is written
  in one place.
- Records: "recorded" appears in several requirements with no single record. Whether the deployment's revisions replace today's three records of
  what went where (deploys, releases and each server's events) is open.
- Promotion copies no data: the same bundle is deployed again with other values. A main screen of release version by channel and deployment is not
  yet named.
- A title change of an app is a revision with an approval (A1). Requirement A4 is answered before phase 6, which includes apps.

Phasing:
- Phase 1 holds a document and the lifecycle file; stored records are re-keyed in phase 6 (requirement L2, answered by the owner). Its "Done when"
  covers only the document, and no phase says where `requires` and `may_read` are enforced. Splitting it: the words, format rules and keys; then
  the lifecycle file with its enforcement.
- Phase 3 checks against what a channel serves, which phase 6 replaces.
- Phase 6 re-keys every record, adds the deployment file, approval, the kept copy and apps, and removes `bindings.yaml` and the Releases screen.
  Between phases 6 and 8, links between things published separately stop working unless they are in one release. Splitting it, adapter first: every
  channel and group pair becomes an implicit deployment with the new keys and nothing visible changes; then the deployment file, approval, the kept
  copy and the end of `bindings.yaml`; then apps.
- Between phases 6 and 7, G2 and D4 do not hold across groups. Either a phase 6 deployment names one group of each kind, or the mix is accepted for
  that time.
- The status of a deployment: the revision each group runs, stuck switches and holds are needed by phases 6 and 7, not phase 10.
- Work with no phase: the draft path (decision 1), retiring (D11), schedules (D16), scheduled checks (P6), the permission design, and a
  deployment's list of source connections (B7).
- "Rewrite before the phases start" lists subjects for late phases, such as `MASTERDATA-4` and `SEEDS`. Holding them with a pointer to this subject,
  and rewriting each when its phase is written, would leave for now only what would be built soon in a direction this design reverses:
  `CONNECTIONS.md`, "Direction", `PUBLISHING-2`, `-3` and `-7`, and the planned text of `docs/architecture.md`.

## Tasks

Tasks are written one phase at a time, and only when the owner says that phase starts, even once every open decision is answered. The owner has
started these foundational tasks of phases 1 and 2, phase 3's tasks and the tasks of phases 4 to 6 (the key scheme and the describers of Build, Sync and the Store are built). The part of phase 3 that waits on INTEGRATIONS
(integration tasks) has no row yet.

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| RELEASES-5 | Build reads an `odbc` connection with an `odbc_proxy` section (requirement B5; `CONNECTIONS.md`, "Direction"), as Sync does (`DbDataRunner/README.md`, "How a Sync set's tasks open their connections"). Built: Build and Sync make every database connection with the shared providers, Sync's `ChannelBoundConnection` and Build's own DuckDB and ODBC openers are gone, `scripts/check_shared_connections.py` holds it, and Sync reads a source behind the ODBC proxy through the connection the Runner opens. Left: Build's project files accept the `odbc_proxy` section (they refuse it, naming the file); in a Runner task Build asks the Runner for such a slot as a database connection (it has no login in the environment the Runner writes) and reads a mapped model's catalog through the database connection API, with parameters written as `@name`; outside a Runner task opening it fails naming the connection. | none | M | a Build test reads a mapped model's catalog through an `odbc` connection with an `odbc_proxy` section, over a connection a fake Runner opens, and `project model update` compares the model with it; outside a Runner task, opening the connection fails naming it |
| RELEASES-7 | Sync's `on_mismatch` (`fail`, `skip`) and a mapped column's default for a source that lacks it, checked per source at preflight and when a run starts | none | M | a test: a source missing a column stops the run naming it with `fail`, is left out with a warning with `skip`, and is loaded with the default when one is declared |
| RELEASES-8 | Sync runs one source into several targets, each pair with its own progress (B6); a reader that consumes changes as it reads (a PostgreSQL logical slot that advances) is refused with several targets, naming the mapping | none | M | a test replicates one source into two targets, a failing target does not stop the other, SQL Server change tracking feeds both, and a mapping with an advancing logical slot and two targets is refused naming it |
| RELEASES-15 | `ContractGuard` goes. Build's apply (`BuildContractGuard`, `ConsoleDeployRuns`) and the Store's contract plan (`ContractPlans.CheckConsumers`, `ModelContractJob.cs`) ask the compatibility check (`CompatibilityCheck`, `docs/lineage.md`, "The compatibility check"). Its readers are the nodes of every kind in every channel the group serves, semantic models, apps, dashboards and reports included (the `definitions` of a Gateway's lineage, `GatewayDefinitionNodes`), which the console gathers from the linked Gateway groups through the relay, in place of the Gateway graph `ContractGuard` reads today. A finding is a warning that the person confirms with today's allowance inputs (`--allow-consumer`, `ApplyPlanContract.AllowInput`, `ContractPlans.AllowField`), which now also take a node, and the confirmation is recorded where it is today. `ContractGuard`'s tests, which use the Gateway's consumer nodes of dashboards, reports and app instances, pass on the new check before `ContractGuard.cs` is deleted, in this task. These callers and texts change with it: `GatewayLineage.cs`, which marks its consumer nodes with `ContractGuard.ChannelProperty`; `ModelContractJob.cs`; `GatewayLineageClient.cs` and `GatewayLineageClientTests.cs`; `GatewayLineageTests.cs`; `DbDataBuild/DESIGN.md`; the READMEs of `DbDataKit.Lineage`, `DbDataKit.DataModel.Runner` and `DbDataKit.Serving.Notify`; `DbDataBuild/docs/progress/OPEN-ITEMS.md`; `docs/publishing.md`'s 409 answer with `consumers_refused` and its `gateway:<name>` allowance; the two mentions in `planning/TRUSTZONES.md`; and the safety point in `planning/RELEASES.md` about `ContractGuard`. Replaces `ContractGuard`, `ContractConsumer` and `ContractVerdict`. | none | L | `ContractGuard`'s tests, moved to the new check, pass; a test of Build's apply that drops a column a Sync or Build node of the same Runner group reads warns naming that node's project, and goes ahead with the allowance; no source file names the type `ContractGuard` |
| RELEASES-19 | Saved user work is a reader. When a person saves a dashboard or report of their own (`page/1`, `GatewayViews`) or a query (`SavedQueryStore`, `GatewayUserQueries`) on a Gateway, the Gateway records the semantic-model and entity-model members it uses (a page's are what `ViewDefinitions.Uses` gives, as a published page's node lists them, `docs/lineage.md`, "Nodes of what a Gateway serves"). The compatibility check counts them as readers aggregated per model and member: a move that drops or retypes `revenue` of `finance` warns "`revenue` is used by 40 saved user dashboards and 3 saved queries" with a list of them, and goes ahead once confirmed, like any other finding; saved user work never holds a move on its own. A saved item whose member is gone fails when it is opened with a message naming the model and the member. Saved user work is in no release, so it adds nothing to a release's `needs`. | none | M | a test saves two user dashboards and a query using `revenue`, publishes a `finance` version without it, and gets one warning counting them; once confirmed, opening a dashboard says `revenue` of `finance` is gone |
| RELEASES-18 | A table is always in its connection's database. Sync's replication endpoints and mappings lose their `database` field (`EndpointResolution`, `TableSpec.Database`): a table in another database of the same server, such as `reporting.dbo.Orders` beside the connection `crm`, is reached through a connection slot of its own, bound in each channel like any other, so a channel that binds `crm` to a test server never reads a production `reporting` database. A mapping file that names a database fails, naming the file and the mapping (open format `sync-mapping-config`, changed in place). The lineage id form with a typed database (`engine://@slot/<database>/schema.table`, `PackageLineage.Resolve`) goes with it, and a deployment's `tables` gives a schema and a name only. | none | M | a test loads a mapping with a `database` field and gets the error naming the file and mapping; a test replicates from two slots bound to two databases of one SQL Server; `docs/lineage.md` has no database form |
| RELEASES-20 | A run of a Sync replication's task can be limited to named mappings. `DrainInput` gains `mappings` (a list of mapping names of the replication), which narrows `run_all`: with `run_all` and `mappings`, the run makes one pass of each named mapping, with the holds and the gate set aside as `run_all` sets them aside today, and ends. `mappings` without `run_all` is refused, so there is one way to ask for a pass now. A name the replication does not have fails the run naming it. A mapping of a `Continuous` replication is refused, naming the mapping and the replication, because its own worker keeps it current. The run is a run of the replication's own task, so it uses that task's checkpoints and moves the same positions as a scheduled pass. When a run of the task is already going, the new run waits in the task's queue and starts when it ends, as any run of the task does today. | RELEASES-18 | S | a `DbDataKit.Sync.Engine.Tests` test drains a `Periodic` replication of two mappings with `run_all` and `mappings: [orders]`, and only `orders`' position moves; an unknown name, `mappings` without `run_all`, and a mapping of a `Continuous` replication each fail naming the mapping |
| RELEASES-21 | A run can start a task of another package served in its own Runner group and channel, and wait for its end. The socket gains one call (`runner_v1.proto`), and `DbDataKit.Jobs` gives a job `Run.StartTaskAsync(package, task, inputs)`, which returns the started run's id and outcome. What a package may start is derived from what it depends on, with no list written by hand: the Runner reads, from the published package, the replication mappings its Build models refer to (RELEASES-22), and allows a start of that replication's task with those mappings only. Any other start is refused, naming the package and the task, and so is a package or task not served in the caller's channel. The started run records the run that started it, and the Runner's run history and `run show` name the parent. Cancelling the parent cancels the child. The child's `TriggerDepth` is the parent's plus one, so the guard of `TriggerOptions.MaxChainDepth` bounds a chain of starts as it bounds a chain of triggers. A parent that waits lends its run slot to its child, so a group with one run slot (`DbDataKit.Runner.Limits`) does not deadlock. A sandboxed run cannot make the call: only an engine package (Build's) has mappings to start, and author code in the sandbox is refused, so no SANDBOX step is needed. | RELEASES-22 | M | a `DbDataKit.Runner.Execution.Tests` test: a package whose published files refer to a mapping starts that replication's task in the same channel and gets its outcome; a start of another task, of a package not served in that channel, and from a sandboxed run are each refused naming them; cancelling the parent cancels the child; a group of one run slot finishes parent and child; a chain past `MaxChainDepth` is refused |
| RELEASES-22 | A Build model file refers to one replication mapping of a Sync project in the same workspace (requirement B1). The open format `build-model/2` changes in place: a model names `replication: <sync project>/<replication>/<mapping>` and is then a table Build reads and does not build, like a mapped model. Its schema, table and columns come from the mapping's target as the Sync project describes it (the mapping's column cache), so they are written once; a mapping with no cached columns is an error naming it and saying to run the Sync project's describe. The model names the Build connection it reads the table through, as a mapped model does (`connections`). The Workspace's check of a build project (`InProcessBuildEngine`) resolves the reference through `workspace.yaml` (`WorkspaceLayout`) in the same draft; a reference to a project that is not a `sync` project, or to a mapping that does not exist, is an error naming the model file. The published package records each reference (Sync project, replication, mapping, the mapping's target slot) in `rendered/`. Build's lineage (`BuildLineage`) reads the table through the Build connection's slot, and the graph joins the Build node and the mapping's node at that table only when the channel binds the Build slot and the mapping's target slot to the same connection (`docs/lineage.md`, "Nodes in the Runner's graph"); the reference itself is not part of the node. Build's `preflight` task compares the two bindings and warns, naming both slots, when they differ, since the model would then read a table the mapping does not write. The Build project's model editor in the Workspace offers the mappings of the workspace's Sync projects, and its `docs/ui-editors.md` row says so. | none | M | a `DbDataKit.Authoring.Tests` test checks a workspace with a Sync project and a Build project whose model refers to one of its mappings: the check passes, the model's columns are the mapping's, and the package's `rendered/` records the reference; a reference to a missing mapping fails naming the model file; a `DbDataKit.Build.Runner` test of `preflight` warns naming both slots when they are bound to different connections |
| RELEASES-23 | A Build project's run runs the scheduled mappings its models refer to, in dependency order (requirement B2). The refresh plan (`RefreshPlanBuilder`, `rendered/<connection>/loads.yml`) gets a step for each mapping of a `Periodic` replication that a loaded model reads, ordered before those models; a mapping of a `Continuous` replication gets no step, and its readers read the rows that have arrived. `RefreshJob` runs the step by starting the Sync package's replication task with `run_all` and `mappings` (RELEASES-20, RELEASES-21), found in the same Runner group and channel. When the replication's own run is already going, the step waits for it to end and then for its own run, so the model reads rows at least as new as the start of the step. A failed mapping run ends the step `failed`, and the plan's `on_failure` applies as for any load: the default `continue` skips what reads the table with `skipped: upstream failed`. Build's `preflight` task reports a referred mapping whose Sync package is not served in the channel, naming the package and the mapping. DESIGN.md's refresh section and `docs/publishing.md`, "Runs of a deployed build", describe it. | RELEASES-20, RELEASES-21, RELEASES-22 | M | a test with both runtimes on a test Runner publishes a Sync package and a Build package in one channel and runs the refresh: the mapping's run ends before the model that reads its table starts; with the replication's own run already going, the step waits and then runs the mapping; a failing mapping skips that model naming the mapping; a model reading a `Continuous` replication's table runs with no mapping run |
| RELEASES-24 | Build's copy tests and the template `fan_in_fan_out` move onto replication mappings. Each copy conformance test that has a counterpart in Sync (a copy of one origin, an incremental copy by watermark, a fan-in copy with a slice and `on_mismatch`, a copy into several targets) is written again as a Sync mapping and a Build model that refers to it, and passes on RELEASES-23's path beside the old test. `fan_in_fan_out` becomes a workspace with a Sync project whose mapping fills one table from the shops' databases (its fan-in, with the source column in place of the slice) and into both targets, and a Build project whose models refer to it; it keeps its fan-in. The template's README walks the new cycle. | RELEASES-23, RELEASES-7, RELEASES-8 | M | the new conformance tests pass on SQL Server and PostgreSQL beside the old copy tests; the unit test that takes every template through `new`, `validate`, `sample` and `test` passes for the new `fan_in_fan_out` |
| RELEASES-25 | Build's copy steps go (requirement B1). Deleted: `kind: copy` with `slice`, `on_mismatch`, `unique_key` and `watermark` under it, local copies (a copy on its origin's own connection, which a model that selects from the table replaces), the `${origin.*}` scope, transfer steps, staging tables, `CopyOriginCheck`, the copy part of `loads.yml` and of `BuildLineage`, the old copy tests that RELEASES-24 wrote again, and the copy diagnostics (retired in `DiagnosticCatalog`, never reused). A model file with `copy:` fails, naming the file and saying to refer to a replication mapping (a clean break of the open format `build-model/2`), and the release notes say so. DESIGN.md 6.5.2, 6.5.4 and 6.6.4, `DbDataBuild/docs/operations.md` and `OPEN-ITEMS.md` change with it. Why not now: RELEASES-5 reads a copy origin through the ODBC proxy, and that code is being changed; the copy code can go only once RELEASES-5 has merged with its new "Done when" (below). | RELEASES-24, RELEASES-5 | M | a unit test loads a model with `copy:` and gets the error naming the file; no source file under `Shared/src/DbDataKit.Build.*` names `IsCopy` |
| RELEASES-26 | The release file and the workspace file's `releases:` section. A new shared library, `Shared/src/DbDataKit.Releases`, reads a release file (`schema: release/1`): `name`, `includes` (project names of the workspace file), `targets` (name: kind `gateway` or `runner`), `parameters` (name: kind `connection`) and `offers`, by rules F1 to F3; whether the file has a `version` is RELEASES-P3 and whether it has `needs` is RELEASES-P4. `workspace/1` gains `releases:` (file paths), changed in place (open format). A project named in `includes` that the workspace file does not list, a repeated key, a path under `releases:` with no file, and a kind outside F4's list (RELEASES-P8) each fail naming the file and the line. `docs/formats.json` gains the entry `workspace-release` (the id `release` is the suite's own `dbdatakit-release`); its `docs/ui-editors.md` row names RELEASES-30's screen. | RELEASES-P3, RELEASES-P4, RELEASES-P8 | M | a `DbDataKit.Releases.Tests` test reads `Shared/tests/DbDataKit.Releases.Tests/examples/sales.release.yaml`; each error case fails naming the file and the line; `scripts/check_formats.py` passes |
| RELEASES-27 | The list of changes and the suggested version (requirement R4). `DbDataKit.Releases` compares the nodes of the release's projects as built now with the nodes of the last cut release: a column removed from a node's `writes`, a column whose type changed, a column added, a node added or removed, an offer changed. The Workspace reads the last release's nodes from its own copy of that release's bundle (RELEASES-29), and builds the included projects at the release's tag when the copy is gone; it never asks the console. Each change is a line with what changed, where (project, kind, name, column), its effect on the version and why, by the rules of RELEASES-P5. A change whose effect the nodes cannot show, such as an edited integration script or app code, is listed as "cannot judge". The suggested version is the last version raised by the largest effect; the first release suggests `1.0.0`. | RELEASES-26, RELEASES-P5 | M | a unit test over two sets of nodes: a column removed from a Build model's writes suggests the next major version and names the column; an added column suggests the next minor; an edited integration task with unchanged nodes is listed "cannot judge" |
| RELEASES-28 | The needs a release derives at the cut. For each semantic model the release reads and does not contain, the cut derives one need: the model and the members it uses with their types, the union of what every dashboard, report, app and semantic model of the release reads of it (their nodes' reads), however many there are. What a need says when one reader may ask for any member (semantic SQL, an app with code) is RELEASES-P12. Saved user work is in no release and adds nothing. The tables the release reads and does not build are derived the same way if RELEASES-P4's answer is "derived". The derived needs are part of what the release screen and the bundle show. | RELEASES-26, RELEASES-P4, RELEASES-P12 | S | a unit test: a release with three dashboards over `finance`, reading `revenue` (decimal) and `region` (text) between them, derives one need of `finance` with those two members; a release that contains `finance` derives none |
| RELEASES-29 | Cutting a release on the Workspace server. A person cuts from the workspace's main branch (RELEASES-P6); the Workspace builds each included project at that commit, refuses a version that was cut before, marks the commit with a git tag (its form: RELEASES-P11), and writes the bundle: the built files, the list of changes (RELEASES-27), the derived needs (RELEASES-28) and each definition's content hash (requirement R2; whether the hash covers `depends_on` is RELEASES-P7). It keeps its own copy of each bundle it cut, for RELEASES-27's comparison. A version lower than the suggested one is allowed with a warning and a reason the person gives, recorded with the cut. A project that another included project refers to and the release leaves out, such as the Sync project of RELEASES-22's reference, is RELEASES-P9. The cut is a route under the workspace and the Workspace operations `release cut`, `release list` and `release show` (a line each in `golden/mcp-tools.txt`). The console offers a Workspace operation with the suffix `_on_workspace`, so its tools are `release_cut_on_workspace`, `release_list_on_workspace` and `release_show_on_workspace`, apart from the console's own `release_list` and `release_show` until RELEASES-48 removes those. The bundle gets its entry in `docs/formats.json` and a `docs/ui-editors.md` row that says `none (written once at the cut; the release screen shows it)`. `DbDataWorkspace/README.md` describes it. | RELEASES-27, RELEASES-28, RELEASES-P6, RELEASES-P7, RELEASES-P9, RELEASES-P11 | M | a `DbDataWorkspace.Tests` test cuts `sales 1.0.0` and `1.1.0` of a workspace with a Build and a Sync project: the tag exists, the bundle holds both projects' files, the list of changes of 1.1.0 names the column added, cutting 1.1.0 again is refused, and cutting `1.0.1` after `1.1.0` was suggested warns and records the reason |
| RELEASES-30 | The release screen in the Workspace: it edits a release file (includes, targets, parameters, offers), shows the suggested version, the list of changes with each line's effect and reason, and the derived needs while the release is drafted, cuts it, and lists the cut versions read-only. The Workspaces page lists a workspace's releases. A browser story covers it. | RELEASES-29 | M | a browser story drafts a release, sees the suggested version and a change that removes a column, cuts it, and finds it in the list |
| RELEASES-31 | The console keeps the bundles (requirement R7, RELEASES-P6): it fetches a cut release's bundle from the Workspace through the relay, as it fetches a build's files today (`.../builds/{b}/contents`), keeps it where RELEASES-P6 says, and lists the releases of each workspace; the bundles are in the backup set (`BACKUPRESTORE`). The Workspace never calls another service. | RELEASES-29, RELEASES-P6 | M | a console test fetches the bundle of a cut release, lists it, and a backup and restore of the console keeps it |
| RELEASES-32 | Sync's provisioning plans give their steps in `StructureStep`'s shape (`planning/RELEASES.md`, "The node description"). `ProvisioningStep` keeps its `Scope` and carries a `StructureStep` of `DbDataKit.Schema` in place of its title, command text and rationale; `ReplicationProvisioningStep` keeps its `Id`, `Scope`, `Side`, `Automatic` and `ContributingMappings` and carries the `StructureStep` the same way. Each step gets a risk and its reason: creating a table or adding a column is `safe`; changing a column's type, and a source-side step such as turning on change tracking, creating a replication slot or a trigger, is `risky`; dropping a column or a table is `destructive`. `IsTrack`, `HashAfter`, `ShapeSource` and `Expect` stay empty. `MappingProvisioner`, the drivers' provisioners, `ProvisionJob`, `SetPreflight` and the Workspace's Provisioning tab keep their tests passing on the new fields. Starts after RELEASES-7 and RELEASES-18, which change `MappingProvisioner.cs` and `SetPreflight.cs`. | RELEASES-7, RELEASES-18 | M | the provisioner tests of every Sync driver pass; a test finds the risk `risky` on turning on SQL Server change tracking and `destructive` on a drop; `ProvisioningStep` and `ReplicationProvisioningStep` have no `Title`, `CommandText` or `Rationale` of their own |
| RELEASES-33 | The Store's plans give their steps in `StructureStep`'s shape: `ModelStorage.PlanExpand` and `PlanContract` return `StructureStep`, with creating a schema, a table or a nullable column `safe`, making a column required `risky` (with the null check as its reason) and dropping a column `destructive`. `ContractStep`'s `NullCheck`, `Table` and `DroppedColumn` stay on a Store record that carries the `StructureStep`. The contract plan's hash covers the same text as before, so an approved plan's hash still matches. `StorageStatement` is deleted once the Store's tests pass on the new type. | none | M | the Store's storage and contract tests pass on the new type; a test finds `destructive` on a dropped column; no source file names `StorageStatement` |
| RELEASES-34 | The deployment file `deployment/1`. `Shared/src/DbDataKit.Deployments` reads it: `name`, `release`, `lifecycle`, `channel`, `targets` (a service group for each target of the release), `parameters` (a named connection for each; one per service group is RELEASES-P15's D15) and `includes`; `needs` and `tables` are refused until phase 8, naming the line. A release is named as RELEASES-P16 says. The name rule (RELEASES-P15) and a channel that is not in the named lifecycle each fail naming the file and line. Checked against the release's bundle: a target or parameter the release does not declare, and one the deployment leaves unfilled, each fail naming it. A need the bundle derived is not filled before phase 8: the deployment lists it read-only. `docs/formats.json` gains `deployment/1`; its `docs/ui-editors.md` row names RELEASES-36's screen. | RELEASES-29, RELEASES-P15, RELEASES-P16 | S | a `DbDataKit.Deployments.Tests` test reads `Shared/tests/DbDataKit.Deployments.Tests/examples/sales-eu.deployment.yaml` against its release's bundle; each error case fails naming the file and line |
| RELEASES-35 | The console keeps deployments (requirements D1 and F6; C7, C8 and D17 under RELEASES-P15). A draft revision is console state, in a new state module `deployments`; approving it writes the deployment's file in the console's configuration repository as a commit, one file per deployment, and the revision becomes `approved`. Approving needs the administrator role on every service group the deployment names. Every confirmation the approval view asks for (later rows add them) is stored with the revision. A need the release derived is listed in the approval view as a warning that it is not checked before phase 8; the approver confirms, and the confirmation is stored. A file changed in the repository without an approval is shown as a difference and does not take effect. Operations `deployment list`, `show`, `draft`, `approve` and `rollback` (rolling back copies an earlier revision into a new draft), each a line of the console's tool list. The sentence of `docs/architecture.md`, "One source of configuration", about every chosen setting being in the repository changes with the owner's approval when this lands. | RELEASES-34, RELEASES-31, RELEASES-P15 | M | a console test drafts `sales-eu` revision 1, approves it with the warning for its derived need confirmed, finds one commit with the file, drafts and approves revision 2, rolls back to a revision 3 equal to 1; a person without the administrator role on one named group cannot approve |
| RELEASES-36 | The console's deployment screen: a list of deployments with each one's channel, release version and revision state; a draft editor that fills targets, parameters and includes from the release's declarations; the revision history with each revision's confirmations. A browser story covers it. | RELEASES-35 | M | a browser story drafts a deployment of a cut release, fills its slots, approves it and sees revision 1 |
| RELEASES-37 | The definitions module is keyed by deployment, with a stable channel id (requirement L2; CHANNELS' open design "A stable id for each channel"). The six `definition_*` tables of every Runner and Gateway group key by deployment, kind and name; a deployment names its lifecycle and channel by the channel's id, with the name as its label (form: RELEASES-P13). The old layout is a clean break: a service that finds it says which module and asks the administrator to publish again, with no migration. Adapter: until RELEASES-48, a version published or promoted to a channel by today's routes goes into that group and channel's implicit deployment (`LineageIdentity.ImplicitDeployment`), so nothing visible changes. Adapter removed by RELEASES-48. The Channels page's list of what is left under a channel off the list names the lifecycle and channel. | RELEASES-P13 | L (one module, shared by Runner and Gateway groups, whose tables change together) | `DbDataKit.State.Tests` on the three engines: two deployments on one group each serve their own version of `sales-dw`; today's publish to `prod` lands in the implicit deployment; renaming a channel changes its label and keeps its versions' events; the old layout fails naming the module |
| RELEASES-38 | The Runner's records are keyed by deployment: runs, triggers (after another run), paused tasks, requests to run a task, progress (checkpoints, state values, idempotency keys, results) and task lineage, from the table the session writes first. Until RELEASES-48, today's channel routes use the implicit deployment of RELEASES-37. RELEASES-21's parent run keeps its place. | RELEASES-37, RELEASES-21 | M | a Runner test runs the task `refresh` of one package in two deployments on one group, and each has its own checkpoint and run history |
| RELEASES-39 | A Runner group serves a deployment revision (requirements C5, D3, D13). The console sends the group an approved revision: the package versions from the release's bundle and the named connection for each slot. The Runner serves them under the deployment, and a run takes every slot from the one revision current when it starts. A connection file on the Runner's disk with the name of a connection the revision sends refuses the revision, naming the file (D13). Adapter: a channel's versions that no deployment holds keep their bindings in `bindings.yaml`. Adapter removed by RELEASES-42. | RELEASES-31, RELEASES-35, RELEASES-38, RELEASES-P14 | L (the serving path of the Runner, which cannot be split without two paths serving one version) | a Runner test serves `sales 1.0.0` as `sales-test` and `sales 1.1.0` as `sales-eu` on one group, each run uses its own deployment's connections, and a local connection file with a sent name refuses the revision naming the file |
| RELEASES-40 | A Gateway group serves a deployment revision, as RELEASES-39 does for a Runner: data sources, semantic models, dashboards, reports and entity models (one instance each until phase 8) are served under the deployment. Apps are not part of this row. Adapter: a channel's definitions that no deployment holds keep `gateway/bindings.yaml`. Adapter removed by RELEASES-42. | RELEASES-31, RELEASES-35, RELEASES-37, RELEASES-P14 | M | a Gateway test serves the semantic model `finance` in two deployments on one group, each querying its own data source |
| RELEASES-41 | The development deployment (decision 1): a deployment with no release version that follows a branch head of a workspace, with no approval and no switch, and fills its connections like any other. Drafts' runs and a **Try** of a replication take their connections from it, in place of a console deploy of the draft's build into a channel (`ConsoleDeploys`). App previews are not part of this row; they follow the apps rows. A connection that writes to production warns and needs confirmation, as for any deployment. | RELEASES-39, RELEASES-40, RELEASES-P18 | M | a console test runs a **Try** of a draft's replication through the workspace's development deployment, with its connections, and no console deploy record is made |
| RELEASES-42 | `bindings.yaml` and the read-slot fallback go: `definition-bindings/1` on Runners and Gateways, `DefinitionPublisher.ResolveSlots`' fallback, `RunnerSlotResolver`'s fallback and `TaskStart.ReadLoginOnlySlots`, with their text in `docs/publishing.md` and `docs/channel-bindings.md`. This removes the adapter of RELEASES-39 and the adapter of RELEASES-40. A `bindings.yaml` found in a configuration folder fails, naming the file. `production_confirmed` is replaced by the confirmation stored with a revision (RELEASES-44), and `run_without_sandbox` moves as RELEASES-P19 says. The passages of `docs/architecture.md` ("One source of configuration", "One connection system") and `CLAUDE.md` ("Follow the planned architecture") that name a channel binding change with the owner's approval. Why not now: drafts bind through `bindings.yaml` until the development deployment exists (RELEASES-41), and app previews until the apps rows exist; this row waits for both. | RELEASES-39, RELEASES-40, RELEASES-41, RELEASES-44, RELEASES-P19, RELEASES-P20 | M | the Runner's and the Gateway's tests of slot resolution pass on deployments alone; a configuration folder with `bindings.yaml` fails naming the file; no source file names `ReadLoginOnlySlots` |
| RELEASES-43 | Lineage names objects by their deployment. `LineageIdentity.ImplicitDeployment` and the deployment nodes of `DeploymentIds` (`DeploymentLineage.cs`) are replaced; `RunnerDeploymentLineage` resolves each package's nodes by the bindings of the deployment's revision; the Gateway names what it serves by its deployment; `RunnerCompatibility` and `ConsoleCompatibility` check a move against the nodes of every deployment the group serves. The Runner and the Gateway then name a served entity model by the same id, and `ConsoleLineage`'s join of entity-model nodes by channel, project and name is deleted. `docs/lineage.md`, "Identity", changes with it. An object still in an implicit deployment (RELEASES-48's kinds) keeps its `<group>~<channel>` id until its kind joins deployments. | RELEASES-39, RELEASES-40 | M | a console lineage test finds one node `dbdatakit://sales-eu/entity-model/masterdata/ledger` fed by a Runner and a Gateway with no join; `ConsoleServedModelLineageTests`' join case is gone; `DeploymentIds` is deleted |
| RELEASES-44 | The production connection warning (requirement D20, decision 4): the approval view lists each slot that sends or writes and names a connection an active production deployment uses, with those deployments ("also used by `sales-eu` (production)"); the approver confirms, and the confirmation is stored with the revision. It never refuses. | RELEASES-35, RELEASES-39 | S | a console test drafts `sales-test` with the write slot on `sql-prod-eu`, which active `sales-eu` uses, sees the warning naming `sales-eu`, approves with the confirmation, and finds it on the revision |
| RELEASES-45 | The preflight in the approval view (D10, under RELEASES-P15): before anything is sent, every service group the revision names runs a read-only preflight in every channel: each connection is reachable and has the tables and rights needed, and each kind's planner gives its structure steps in `StructureStep`'s shape against the live tables (Build's planner, RELEASES-32, RELEASES-33). An error is a finding the approver confirms (decision 3). | RELEASES-32, RELEASES-33, RELEASES-35, RELEASES-39, RELEASES-40, RELEASES-P15 | M | a console test drafts a revision whose Build model adds a column and whose connection is unreachable on one group; the approval view shows the `safe` step and the unreachable connection as a finding, and approving needs its confirmation |
| RELEASES-46 | The kept copy (requirements D2, D14): a revision records what it sent to each service group, each connection's settings by their `ConnectionCopyVersion` hash, and no secret value. An edit to a named connection makes no revision. | RELEASES-39, RELEASES-40 | S | a console test approves a revision and reads back the settings of each connection it sent by their hash; no secret value is in the record |
| RELEASES-47 | Build's run finds a referred mapping in its own deployment: RELEASES-23's lookup of the Sync package in the same group and channel becomes a lookup in the same deployment, and RELEASES-21's allowed starts are the deployment's. A Build model whose mapping is not in its own deployment fails its run naming the mapping and the Sync project, since nothing fills it before phase 8's needs; the cut's warning of RELEASES-P9 said so beforehand. | RELEASES-23, RELEASES-39, RELEASES-P9 | S | a test with two deployments of one release on one group: each Build run starts its own deployment's mapping run; a deployment whose release left the Sync project out fails the run naming the mapping |
| RELEASES-48 | Today's console releases and promotions stop moving what deployments serve (requirement R9), and the implicit deployments go for those kinds: Runner packages, and the Gateway's data sources, semantic models, dashboards, reports and entity models. Publishing or promoting one of them to a channel outside a deployment is refused, naming the deployment screen. This removes the adapter of RELEASES-37 for those kinds. Agents, skills, actions and apps keep the implicit deployment until their own rows exist, and the last of those rows removes what is left of it. Agents, skills, actions and apps keep being promoted and approved by console releases (`docs/publishing.md`, "Promotion between groups") until their own rows exist; the Releases screen, `ReleaseOperations`, `dbdatakit-console release list\|show`, `ReleasesController`, the state module `releases` (`ReleaseStore`), `POST /api/promotions` (`PromotionsController`, `ConsolePromotions`), the story `releases.spec.ts`, the Release rows of `docs/ui-editors.md` and AGENTTOOLS' release operations offer only those kinds, and are deleted by the row that moves the last of them. The docs that describe promotion describe upgrading the next stage's deployment for the other kinds. Why not now: until deployments serve on both kinds of group (RELEASES-39, RELEASES-40), promotion is the only way a version reaches `prod`. | RELEASES-39, RELEASES-40, RELEASES-41 | M | a console test upgrades `sales-test` and then `sales-eu` to the same release version; promoting a Runner package to a channel is refused naming the deployment screen; promoting an action still works |

## Proposed decisions

### RELEASES-P3: The release file has no version; the cut gives it (awaiting the owner)

Ana cuts `sales 2.4.0` from a workspace kept on a hosted git server, where `main` changes only by pull request. The illustration of `release/1`
has `version: 2.3.0` in the file, while requirement R2 gives the version at the cut and R6 says a cut needs no commit. RELEASES-26 reads the file.

- Option A (recommended): the file has no `version`. The version is given at the cut and kept in the tag and the bundle. A cut on a hosted
  workspace is one step.
- Option B: the file carries the version, and the cut commits it. Every cut on a hosted workspace then needs a pull request first.

### RELEASES-P4: The cut derives the tables a release needs (awaiting the owner)

`sales` reads the table `customers`, which it does not build, with the columns `id`, `name` and `region`. The owner has already answered that a
need of a semantic model is derived at the cut, one per model. RELEASES-26 and RELEASES-28 need the same answer for tables.

- Option A (recommended): the cut derives one need per table, with the union of the columns the release's nodes read. The nodes already carry the
  columns, so each fact is written once and `needs` stays one system. What a release offers to others is still written in the file, because it is
  a choice.
- Option B: the release file lists each table it needs and its columns under `needs`, written by hand.

### RELEASES-P5: A removed or retyped column raises the major number of the suggested version (awaiting the owner)

After `sales 2.3.0`, a change drops `discount` from `orders` and adds `channel` to `customers`. RELEASES-27 suggests the next version and says why.

- Option A (recommended): removing a column or member, changing its type, or removing a node or an offer raises the major number; adding one raises
  the minor number; any other change of content raises the patch number; a change the nodes cannot judge, such as an edited script, raises the
  patch number and is marked for the person to look at. The example suggests `3.0.0`.
- Option B: another rule, which the owner states.

### RELEASES-P6: A cut starts from the main branch, and the console keeps bundles in a state module of its own (awaiting the owner)

The console has no store for files; each Runner and Gateway group has its own (`artifacts/{sha}`). RELEASES-29 cuts and RELEASES-31 keeps the
bundle.

- Option A (recommended): a cut is made only from the head of the workspace's main branch. The console fetches the bundle and keeps its files by
  hash in a new state module, which the backup of its state covers. The Workspace stays an authoring service that never calls another.
- Option B: the console keeps bundles in its configuration repository, a git repository that grows with every cut's built files.
- Option C: the bundle stays on the Workspace, and the console fetches it at each deployment.

### RELEASES-P7: A definition's content hash covers its `depends_on` until phase 8 (awaiting the owner)

`depends_on` is still in `DbDataKit.State`. Two versions of the Build model `orders` have the same text and pin different versions of
`customers`. RELEASES-29 writes each definition's content hash into the bundle (requirement R3 is proposed).

- Option A (recommended): the hash covers `depends_on`, so the two are two contents and a hash always names what will run.
- Option B: the hash covers the text only, so the two share one hash.

### RELEASES-P8: The values of `kind:` are F4's list (awaiting the owner)

A release's `needs` and `offers` name kinds, and RELEASES-26 refuses a kind it does not know. Requirement F4 (proposed) lists them: for a need, an
offer or a graph node `build-model`, `sync-mapping`, `entity-model`, `semantic-model`, `integration-task` or `app`; for a definition a deployment
holds, also `agent` and `action`; for a service group `gateway` or `runner`; for a parameter `connection` or `table`.

- Option A (recommended): accept F4 as written.
- Option B: change the list, as the owner states.

### RELEASES-P9: A release that leaves out a project its projects refer to is a warning (awaiting the owner)

`sales` includes the Build project `models`, whose model refers to a mapping of the Sync project `replication` (RELEASES-22), and leaves
`replication` out. The owner has said a dependency is "either internal to the deployment (entity model, build model), or external to the
deployment and checked the same as any other dependency." RELEASES-29 cuts, and RELEASES-47 runs the model in a deployment.

- Option A (recommended): the cut warns, naming both projects, and records the person's confirmation. The mapping is then an external dependency,
  which another deployment fills from phase 8; until then a run of the model fails, naming the mapping. Leaving the project out can work once
  phase 8 fills it, so it is not refused.
- Option B: the cut fails, naming both projects.

### RELEASES-P10: References to another workspace start with workspaces on the same Workspace server (awaiting the owner)

`sales` uses the Build model `customers` of the workspace `reference-data`, released as 2.2.0 on the same Workspace server. Everything under
"References to another workspace" is proposed, and which service reads the `vault:` login of a workspace hosted elsewhere is open, while the
Workspace service handles no secret. Phase 5's lineage through references waits for this answer.

- Option A (recommended): accept the proposal now for a workspace on the same Workspace server (by name, with the person's right to read it, a
  tag per release and a lock file), and design a workspace hosted elsewhere when the service that reads its login is chosen.
- Option B: design both now.

### RELEASES-P11: A cut tags its commit `release/<name>/<version>` (awaiting the owner)

Cutting `sales 2.4.0` marks its commit, so the Workspace can build the release again and another workspace's lock file can notice if the mark
moves. The tag's form is in the proposed section "References to another workspace". RELEASES-29 makes it.

- Option A (recommended): `release/<name>/<version>`, such as `release/sales/2.4.0`, pushed to the remote when the workspace follows one. It names
  the release and its version and cannot clash with a branch.
- Option B: another form, as the owner states.

### RELEASES-P12: A need names the members its readers use, and says when one reader may use any (awaiting the owner)

`sales` has two dashboards over the semantic model `finance` that read `revenue` and `region`, and a widget of semantic SQL that may ask for any
member of `finance`. RELEASES-28 derives one need of `finance`.

- Option A (recommended): the need lists `revenue` and `region` and says that one reader may read any member. A change to another member of
  `finance` warns that it may break that reader, so the check stays exact for the readers it can see.
- Option B: the need lists no members, and any change to `finance` warns.

### RELEASES-P13: State tables carry a channel id, and files carry the channel's name (awaiting the owner)

An administrator renames the channel `test` to `qa`. Today every record keyed by `test` is left under the old name. RELEASES-37 keys the
definitions module by deployment and gives each channel a stable id (CHANNELS' open design "A stable id for each channel").

- Option A (recommended): state tables carry an id for each channel; files people edit (`lifecycles/<name>.yaml`, deployment files) carry the
  name, and the console rewrites its own files in the rename's commit. People read and edit the files, and the tables are what a rename must not
  leave behind.
- Option B: files carry the id too.

### RELEASES-P14: Until phase 7, a deployment names one group of each kind and warns that they switch apart (awaiting the owner)

`sales-eu` names the Runner group `runners-internal` and the Gateway group `gateway-dmz`. Until phase 7 each takes a new revision on its own, so
for a moment one serves the old revision and the other the new one, which requirements G2 and D4 rule out. RELEASES-39 and RELEASES-40 serve
revisions.

- Option A (recommended): a deployment names at most one Runner group and one Gateway group until phase 7, and the approval view warns that they
  switch apart; the approver confirms, and the confirmation is recorded.
- Option B: accept the moment of difference with no warning.

### RELEASES-P15: The added requirements of phase 6 are accepted as written (awaiting the owner)

Phase 6's rows use requirements that were added while specifying and never shown to the owner. RELEASES-34, RELEASES-35 and RELEASES-45 use them:

- C7: a deployment name is unique in the install, and a deployment's channel never changes.
- C8: a deployment has numbered revisions; upgrading, choosing another connection for a slot and rolling back each make one.
- D9: a revision's states, of which phase 6 uses `draft`, `approved`, `active`, `failed` and `superseded`.
- D10: the approval view includes a read-only preflight from every service group.
- D15: a connection parameter may name a different connection for each service group, because each zone has its own vault.
- D17: until there is a permission design, approving needs the administrator role on every service group the deployment names.
- A deployment name is lowercase letters, digits and hyphens, at most 40 characters.

- Option A (recommended): accept each as written. None refuses what can work.
- Option B: change some of them, as the owner states.

### RELEASES-P16: A deployment names its release with its workspace (awaiting the owner)

Two workspaces each have a release called `sales`, and a deployment says `release: sales@2.3.0`. RELEASES-34 reads the deployment file.

- Option A (recommended): a deployment always names the workspace, as `sales-app/sales@2.3.0`, so the name never changes meaning when a second
  workspace appears.
- Option B: it names the workspace only where two workspaces share a release name.

### RELEASES-P17: The signer signs each deployment revision (awaiting the owner)

A service group takes only a revision whose approval signed it (requirement N4, added), and which service signs is open (N5). The rows for one
approval in place of today's six (D12) and for the trust policy changes in the approval (D21) wait for this answer.

- Option A (recommended): the signer signs one message per revision, naming the deployment, the revision and each definition's content hash,
  when the console asks after the approval, in the same step as the trust policy changes. The signer already holds the keys and signs the policy.
- Option B: the console signs the revision.

### RELEASES-P18: The development deployment comes in phase 6 (awaiting the owner)

Decision 1 makes the draft path a development deployment, and no phase builds it. When `bindings.yaml` goes (RELEASES-42), a **Try** of a draft's
replication has no other place to take its connections from.

- Option A (recommended): build it in phase 6 (RELEASES-41), so one mechanism gives every run its connections.
- Option B: keep `bindings.yaml` for drafts until a later phase.

### RELEASES-P19: Running a version outside the sandbox is a choice stored with the deployment's revision (awaiting the owner)

Today an administrator allows version 4 of a package to run outside the sandbox in `test` with `run_without_sandbox` in `bindings.yaml`.
RELEASES-42 removes that file.

- Option A (recommended): the choice is stored with the deployment's revision, shown in the approval view and confirmed there, like the production
  confirmation, so it is approved together with what it applies to.
- Option B: it becomes a setting of the service group.

### RELEASES-P20: Apps come last in phase 6, once A4 and A5 are answered (awaiting the owner)

A4 (roles under deployment names, and where a task an app starts runs) and A5 (an app's address beside a portal's mount paths) are open, and A2
changes a sentence of `docs/architecture.md` that needs the owner's approval. RELEASES-40 leaves apps out, and RELEASES-42 waits for app previews.

- Option A (recommended): phase 6's other rows land first, and apps with their previews are its last part once A4 and A5 are answered;
  `bindings.yaml` stays for app previews until then. The re-keying and the deployments are not held by the app address design.
- Option B: phase 6 waits for A4 and A5.

### RELEASES-P21: `deployment/1` accepts a list of connections for a parameter in phase 6 (awaiting the owner)

The mapping `orders` fills one table from every shop's database, and today it names each shop's connection itself. Requirement B7 makes that list
a parameter the deployment fills, such as `pos: [pos_east, pos_west]`, so that two deployments of one release read different shops.

- Option A (recommended): `deployment/1` accepts a list for a parameter in phase 6, in a row after RELEASES-39.
- Option B: the list parameter waits for a later phase.
