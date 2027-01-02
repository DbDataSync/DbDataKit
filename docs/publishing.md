# Publishing: how a definition reaches the serving layer and the runner

What is built of plan 30 ("one way to publish"), read from the code on 2026-11-09. What is left is [planning/PUBLISHING.md](../planning/PUBLISHING.md) and [planning/CHANNELS.md](../planning/CHANNELS.md).

Back-end products (Build, the apps back end, DbDataStore, DbDataIntegration) **publish versioned definitions** to a *target group*: a serving group (the Gateway, plan 20) or a runner group (DbDataRunner, plan 28). The target runs from what was published and does not call the publisher. One mechanism, the `definitions` state module, serves both.

## The store (`DbDataKit.State`, `Definitions/`)

| Table | Holds |
| --- | --- |
| versions | every version of a definition, keyed by kind, name and number: the manifest as text, its SHA-256, the format of the manifest (`definition_version.format`, plan 24a UC01), what it depends on (`kind:name@version`), the files (path, SHA-256, size, media type, payload id), who published it, when, a note. Never changed or removed |
| channels | each channel the group has held anything under: a stable id, its lifecycle and its name |
| deployments | each deployment of the group: its name, its lifecycle and its channel's id, and whether it is a channel's own (implicit) deployment |
| serving | per **deployment**, kind and name: the active version, the one before it and a staged version |
| instance status | per instance, deployment, kind and name: the version it holds and its state (`preparing`, `ready`, `active`, `failed`), the error; an instance that left the group is marked gone and removed by retention (`InstanceStatusStore`) |
| events | append-only, with the deployment each happened in: publish, stage, activate, switch, rollback, retire, bind; followers poll it and it is the audit of what a deployment serves |

Versions and their files belong to the group, not to a deployment: every deployment of the group can serve any stored version. The holds of
activation and of a staged version are kept per deployment too. [Deployments and the channel id](#deployments-and-the-channel-id) says how a
channel's route finds its deployment.

What each **slot** a definition declares (a connection, a secret, a data source) is bound to, per channel, kind and name, is not a table: it is
`bindings.yaml` of each server's part of the central configuration, which the server reads from its own copy (`DefinitionBindings`).

- **Publish** (`DefinitionPublisher`) validates with the kind's validator, stores the next version and points the channel at it (`serve`) or stores it as the channel's staged version (`stage`), in one transaction. The same content again changes nothing, so a retry is safe. `expected_version` is the optimistic check.
- **Activate** makes the staged version active; `ActivateIfAllReady` does it when every live instance reports `ready`. A version staged with a `hold` (the publish body's text, which says what it waits for) is never activated by `ActivateIfAllReady`; an administrator's activation ends the hold, and the next stage in the channel replaces it. A failed preparation never activates silently; an administrator may activate anyway as a recorded choice. **Switch** points a channel at any stored version (promotion), **rollback** returns to the previous one, **retire** stops serving and keeps the versions.
- **Checks on every move:** declared slots must be bound in the channel (a missing binding refuses the move and names the slot; a slot declared `access: read` passes with the binding of the first production channel its channel's `may_read` names when the channel has none ([The lifecycle](#the-lifecycle)), a write slot never does (the integration kind declares it per connection of a task in `package.yaml`, `access: read|write`, `ConnectionSlot.Access`; the agent kinds' model slots are all write): `DefinitionPublisher.ResolveSlots` says for each slot whether its binding is the channel's own or inherited); `depends_on` must be active in the target channel; a kind that is trusted code needs an approved version (`RequiresApproval`); a format that a live instance of the group cannot read is refused naming the instance (`DefinitionFormats`, `DefinitionFormat.Refusal`). `PromoteWithDependencies` moves a version with the dependencies it pins, in one transaction, and the matching rollback restores them (plan 32 DBR10).
- **Artifacts** are content-addressed payloads (`PublishArtifacts`, over `PayloadStore`): a file whose hash is stored is not written again. The runner side has the HTTP form: `HEAD` and `PUT /api/v1/artifacts/{sha256}` (refused when the hash differs), `PUT /api/v1/definitions/integration/{name}` with the manifest, the file list, `depends_on`, channel, `serve` or `stage` and `expected_version`, and `POST .../activate|switch|rollback|retire|prune`. Those routes (`DbDataKit.Runner.Api/RunnerPublishApi.cs`) hand every call to the shared library `DefinitionsApi` (`RunnerPublishing.Api`), and what is the runner's own sits in the hook of its kind (below); the runner keeps its own audit verbs (`runner.package.*`) and answer shapes (`already_stored`, `tasks`, `unbound`, a `202` while an activation waits for runs; client `DbDataKit.Runner.Client/RunnerPublishClient.cs`, which also promotes a version from one channel to the next).
- **Followers.** `DefinitionFollower` hands each subscriber (`IDefinitionSubscriber`) what its kind serves and then polls the events; a subscriber builds the new version before replacing the old one, and if it cannot, the old one keeps serving and the failure is reported. The runner's `StagingFollower` prepares a staged version (materialises files into the disk cache by hash, checks hashes) and reports to the instance status.
- **Activation and running work** (`ActivationHolds`): a run in flight finishes on the version it started with; activation of a runner kind holds the definition until its runs in flight end, then migrates the task's progress (plan 29 section 4.3).
- **Signatures.** A version is signed over its message (the manifest and the path and SHA-256 of each file, and the build record when there is one) with an Ed25519 key (`DefinitionSigning`, `ed25519:<key id>:<signature>`); [Who signs a version](#who-signs-a-version) says whose key. The shared API verifies it against the publisher keys the suite's signed policy names (`PolicyKeyVerifier` over `IPublisherKeys`; `PolicyPublisherKeys` reads them from the server's trust folder) and stores the signature and signer with the version. Signatures are required for every kind unless an administrator sets the kind optional (`PUT /api/v1/settings/signatures/{kind}`) or marks the group `test` (`PUT /api/v1/settings/group`); an invalid signature is refused wherever they are optional. The runner keeps its own switch: `require_signatures` (off by default) says whether an unsigned version is refused; a signed one is always verified. **Instances verify at preparation** (`VersionSignatureGate`): a version that carries a signature is verified again over the manifest and files as stored, against the policy's keys (a key the policy does not name, or a signature that does not hold, refuses the version; a key the signer replaced since does not unseat what it signed), and an unsigned version is refused only where the host says it needs one: the Gateway for a kind an administrator set to `required` (`SignaturePolicy.RequiredByAdministrator`, not the default for a kind nobody set, because the per-kind routes still publish unsigned versions), the runner when `require_signatures` is on. A refused version is not served; the one served before keeps serving and the host reports why (`DefinitionFollower` `gate`, `GatewayVersionGate`; `StagingOptions.Gate`, `RunnerVersionGate`: the version fails its staging on that instance). The screens: the Gateway's Publishers page (`/trust`, `TrustPage.tsx`) and the runner's Publishing card (`PublishingSettings.tsx`) draw the shared `TrustStore` (`@dbdatakit/shell`): the policy's keys with when each was made and whether the signer replaced it, the requirement per kind and the group's `test` mode. `GET /api/v1/trust` answers every kind the group takes, each as `GET /api/v1/trust/{kind}` answers it (a viewer or an administrator; a publisher is refused).

### Who signs a version

The suite's signer holds one **publisher key** (Ed25519, `dbdatakit:server:trust:publisher` in the signer's secret store) and signs a version's
message with it when the console asks (`sign-version` of `signer/1`). The signer signs only a version's message, which starts with
`dbdatakit-definition/1` or `dbdatakit-definition/2`, so the key signs nothing else. The console never holds the key: it sends the message and puts
the signature the signer returns in the publish.

The signed policy names the publisher keys (`publishers` of `published-policy/1`): each key's id, its public key, when the signer made it and, for a
key `dbdatakit signer replace-keys` replaced, when. Every Runner and Gateway group checks a signature against those keys:

- a version signed with the current key is verified;
- a new version signed with a replaced key is refused: "the key 0a4d7c2e91b8f356 was replaced by the suite's signer at 2026-12-20 09:12:00Z and
  signs no new version";
- a version already stored with a replaced key stays, and an instance that prepares it again takes it;
- a key the policy does not name is refused: "the key 9f1e... is not a publisher key the suite's policy names".

A group with no policy yet names no key, so it refuses every signed version until the console pushes one. The console's deploy signs every
version, and the group's own rule decides whether an unsigned one would do.

**Promotion between groups** (plan 30 PB06). `DefinitionPromoter` (`DbDataKit.State`) moves a version from one group to another over their shared APIs, each reached through an `IDefinitionsLink` (a request relative to `/api/v1/`): it reads `GET definitions/{kind}/{name}/versions/{n}` (the manifest, format, `depends_on`, files by hash and the signature) from the source, asks the target `HEAD artifacts/{sha}` for each file, reads only the missing ones (`GET artifacts/{sha}`) and sends them (`PUT`), then publishes the same manifest in the channel asked (`mode` the kind's default unless `serve` or `stage` is asked) with the signature, which the target verifies against its own trust store. The target's checks decide: a slot its channel does not bind and a dependency that is not active there refuse the move naming it (nothing is stored; the files stay and are not sent again). `PromoteRequest.Bindings` writes the target channel's own bindings first (slot to the name of what it is bound to there). The groups number their versions on their own; the same content again changes nothing and sends nothing. The source is read as a viewer or an administrator (a publisher may not read a runner), the target is written as a publisher or an administrator. `RunnerPublishClient.PromoteToGroupAsync` is the client for two runner groups the console manages (`PromoteAsync` moves a version between channels of one group); no command line sends a version between groups; tests: `PromotionTests` (two in-process groups) and `PublishPromotionTests` (two runner servers). **The console's action:** `POST /api/promotions` of the console (`ConsolePromotions`) runs the promoter as the signed-in person over two links: a registered runner through `ConsoleRelay.SendAsAsync` (the relay's table and roles apply, the answer stays a stream); the Packages screen of a runner shown by a console has the **Promote** action. The body's `kind` is `integration` (the default), `agent` or `skill`; an agent whose source group's latest evaluation of the version does not reach the minimum the console's agent policy sets for the target channel, or that was never evaluated, is held with a warning naming the score (409, code `evaluation`) and goes on when the body says `confirmEvaluation`, which the console keeps in its audit and in the version's note ([agent-tools.md](agent-tools.md#evaluation-on-a-runner)). A package promoted into a production channel goes through the checks of a deploy there ([Promotion into production](#promotion-into-production)). Tests: `ConsolePromotionTests`, `EmbeddedRunnerTests`. **Releases of Gateway definitions** (plan 21 CH02): a release item of product `gateway` promotes a Gateway's `semantic-model`, `data-source`, `entity-model`, `dashboard`, `report`, `report-catalog`, `app`, `app-nav` or `action` the same way, between two registered Gateways, as the person who starts the release (the approval and activation of an action run as the release's approver); the relay passes a Gateway's publish routes with the role each needs (`ServerProducts.GatewayRoutes`, the Gateway's own roles: a viewer reads, an administrator or a publisher writes) and the approval permission of the item is the administrator role on the target Gateway.

A release promotes packages between Runner groups, and between Gateway groups every definition kind the Gateway's registry accepts except `app-instance` and `app-approval`, which each group keeps as its own (`GatewayDefinitionKinds` in `DbDataKit.State`). An item of a kind of trusted code (`action`) is approved on its target by the release's approver ([below](#approving-a-version-of-trusted-code)). The console answers that list at `GET /api/releases/kinds`, and the Releases screen offers it.

**Kind hooks.** What one kind adds to the shared API is an `IDefinitionKindHook` (`DbDataKit.State.Api/DefinitionKindHook.cs`; every member has a default that adds nothing, so a kind without one is published as before): the channel a host serves (`CheckChannel`), checks before a version is stored (`BeforePublish`: names, the trigger loop) and what follows (`AfterPublish`: the task projection, extra answer fields), the life-cycle calls a host does itself (`ActAsync`: the runner's progress migration, the runs in flight, the holds of an activation, the trial run), the checks around a binding (`BeforeBind`/`AfterBind`: the posture of a binding that shares production's connection, which answers its own body; `BeforeUnbind`/`AfterUnbind`), its own list and description, whether a publisher may read, the status a refused registry rule answers and whether signatures are required (the runner's `IntegrationKindHook`). The Gateway has hooks too (`GatewayDefinitionsManagement.HooksOf`; `SemanticModelKindHook`, `DataSourceKindHook` and `EntityModelKindHook`, each a thin adapter over the checks of the per-kind route in `GatewaySemanticModels`, `GatewayDataSources` and `GatewayEntityModels`): a check that waits (`BeforePublishAsync`, the data source's test query and the table and column reads of a model), the request body (`PublishHookContext.Body`, where `adopt` is), the owner a definition names in its content when the group's settings hold none (`OwnerOf`: the stamp `managed_by` of the per-kind routes), a read refused by the owner rules (`BeforeRead`), the binding of a model's slots (`BeforeBind`), the data source's adopt call (`ActAsync`, `POST definitions/data-source/{name}/adopt`: an administrator hands a data source made by hand to a publishing client, the route's `POST /api/v1/data-sources/{name}/adopt` as it is), what the channel binds a slot to (`PublishHookContext.BoundTo`), the serving at once on the instance that took the publish and the audit entries of the per-kind route (`semantic-model publish`, `data-source write`, `data-source adopt`). The caller's `Context` is the management caller. The manifest of a publishing client carries its own stamp (it is signed, so the Gateway checks the line and does not add it); a model is published under its lower-case name; the format is read from the content when the body gives none (`DefinitionKind.FormatOf`). While the per-kind routes publish unsigned versions, these kinds ask for a signature only where an administrator set the kind to `required` (the instances' rule), not by the group's default. A hook says no by throwing `DefinitionsRefusalException`; the API audits it as a refused call. A host passes the hooks and its own audit callback to `DefinitionsApi`; the caller's `Context` carries what the host knows of it (the runner's actor).

**The client.** `DefinitionsClient` (`DbDataKit.State.Api`) is the caller's side over an `IDefinitionsLink`: `HEAD` and `PUT artifacts/{sha256}` for the files the group lacks, `PUT definitions/{kind}/{name}` (the manifest, channel, mode, `expected_version`, `depends_on`, format, extra body fields), `PUT bindings/...`, the reads (`NamesAsync`: a caller that only publishes lists the names it owns and no others, an administrator or viewer all of them), the adopt call (`AdoptAsync`), and the signature: it asks `GET trust/{kind}` and signs when the group trusts its key, goes unsigned when the group does not require signatures, and refuses before sending, naming the key and the administrator's call, when the group requires them and does not trust it. Build's `ProxyPublisher` publishes its data sources and models with it, and so does the Workspace server (`WorkspaceGatewayPublish`, `DbDataKit.Authoring.Server`, plan 33 SW01) for a Store project's entity models and a Build project's data source documents and semantic models: it names the data sources a model needs as slots when the publishing client did not make them, binds them itself where the Gateway lets a publishing client (its own data sources), and says what an administrator binds otherwise. The Workspace's app publish (and the apps API's `PUT /api/v1/apps/{name}`, which the removed `apps publish --to` called) is not on the shared route yet: an app version is one JSON text with every file in base64 until PB04 stores it as a manifest and files by hash, and moving it before then would be a partial route to migrate.

### Signatures in a Gateway's configuration

A Gateway group keeps its signature settings in the file `gateway/signatures.yaml` of its configuration folder, its local copy of its folder in the console's configuration repository. The console's repository keeps it in `servers/<instance id>/gateway/signatures.yaml`. `PUT /api/v1/settings/signatures/{kind}` and `PUT /api/v1/settings/group` write the file and record the change in the person's name, for the console to take; the Publishers page (`/trust`) makes these calls.

```yaml
schema: gateway-signatures/1
required:
  - semantic-model
optional:
  - data-source
test_group: false
```

- `required` lists the kinds whose versions must be signed, and the only kinds whose unsigned versions an instance refuses to serve.
- `optional` lists the kinds an administrator let publish unsigned versions.
- A kind on neither list is required, unless `test_group` is `true`.

A kind under both lists, an unknown key or another `schema` is refused with the file and the line. A configuration folder the console sends with such a file is refused whole; a file edited by hand that does not read stops each publish with a 409 that names the file. The Gateway does not read these settings from its state.

### Deployments and the channel id

A group keeps what it serves by deployment. A deployment belongs to one channel of one lifecycle, and the group's state names that channel by a
stable id, made the first time the group holds anything under the channel. The files people edit (`lifecycles/<name>.yaml`, a Runner group's
`runner.yaml`, `bindings.yaml`) carry the channel's name, and this module's tables carry the id.

- **A channel's own deployment.** Each channel has one implicit deployment per group, made with the channel's id the first time something is
  published, moved or held in it. The routes that name a channel (`PUT /api/v1/definitions/{kind}/{name}` with `channel`, activate, switch,
  rollback, retire, the instance status and the activation holds) read and write that deployment, so a publish to `prod` serves from `prod`'s own
  deployment and its answers name `prod` as before. A read of a channel the group never held anything under finds nothing and makes nothing.
- **Named deployments.** A deployment with a name of its own is registered in the group (`DefinitionDeployments.Register`, with its channel and
  lifecycle) before anything is published to it, and its publishes, moves and reads go through `DefinitionPublisher.Deployment(<name>)`. A name
  follows the rule for channel names. Two deployments on one group, say `sales-dw-eu` and `sales-dw-us` in `prod`, each serve their own version of
  `sales-dw`. The channel routes do not list a named deployment's definitions, holds or status, so a screen that reads a channel sees only the
  channel's own deployment. A publish to a deployment the group has not registered is refused, naming it.
- **A channel cannot be renamed.** The `definitions` module and a Runner's task records follow a channel by its id, but the knowledge and agents
  tables, a Gateway's app instances and the progress of a stand-alone run currently name a channel by its name, so a new name would leave them
  under the old one. The console refuses a save of the channels list that renames a channel ([The lifecycle](#the-lifecycle), "A channel cannot
  be renamed").
- **What a Runner keeps by deployment.** A Runner keeps a task's records under its deployment's key: the deployment's name for a named
  deployment, `channel:<channel id>` for a channel's implicit one (`TaskDeployments` in `DbDataKit.Runner.Abstractions`). That covers the task
  projection the scheduler reads, the trigger cursors, the queued runs, a schedule's position and a pause (their owner is
  `<package>/<deployment key>`), the items a run claims from its own queue, the progress (checkpoints, state values, idempotency keys, inboxes,
  dead letters, step and unit results) and the task lineage. A run record carries the deployment key and the task, and keeps the channel's name
  at the time it ran as a label, so a task's run history is read by deployment and a run list filtered by channel reads the name. The run's job
  id is `<package>/<deployment key>/<task>` (`TaskJobs.JobId`), so whatever groups runs by job (a failed-run alert, a job's health) keeps the
  two deployments apart: with `sales-eu` and `sales-us` in `prod`, a failed `refresh` in each raises two alerts, `failed:sales/sales-eu/refresh`
  and `failed:sales/sales-us/refresh`, and a good run in one recovers only its own. Where a person reads the job (an alert's message, `runs list`,
  the deployment lineage) it is `sales/prod/refresh in deployment sales-eu`, or `sales/prod/refresh` in the channel's own deployment
  (`StoredRun.Label`); the run API and `runs list --json` name a named deployment in `deployment` (null in the channel's own), and the Runner's
  Runs page shows it beside the channel. The run that
  started a run (`parent_run_id`) stays on the run record. A Runner serves, for each channel in its `runner.yaml`, the channel's implicit
  deployment and every named deployment registered in it: with `sales-eu` and `sales-us` in `prod`, the task `refresh` of one package runs in
  both, each with its own checkpoint, run history and pause. The
  routes that name a task by its channel (`/api/v1/tasks/{package}/{channel}/{task}/...`) read and write the channel's implicit deployment. A
  stand-alone run with no `definitions` module (a Sync or Build command line, the job simulator) keeps its progress under the channel's name.
- **A Runner kept by channel name.** A Runner's progress, task projection, trigger cursors and task lineage from a release that kept them by
  channel name are not converted. The modules `runner_progress` and `runner` drop those tables and start empty, and the Runner logs a warning at
  start naming each module: every task starts with no checkpoint (check its first run, or set or rewind the checkpoint on the task's page), no
  task is scheduled until its version is activated again, and each trigger starts from the runs that end after that. Runs queued, schedules'
  positions and pauses kept under the old owner `<package>/<channel>` are no longer read: pause a task again where it should stay paused. The run
  history stays; a run recorded before has no deployment and shows in the channel's run list but not in a task's history. Its job id is the old
  `<package>/<channel>/<task>`, which the Runner no longer writes, so the failed-run alerts do not read it: an alert raised for such a run is told
  as recovered once, and the task's next failed run raises it again under its deployment.
- **Storage keys.** A Gateway's app instances and an app's stored values keep their own keys (`~` and the key), and an approval of trusted code
  belongs to no deployment; those pass through as they are, with no channel id.
- **A group kept by channel name.** A group's state from a release that kept the definitions module by channel name is not converted. The
  module's new version drops what each channel served, its holds, the instance status and the events, and keeps every version and its files. The
  Runner and the Gateway log a warning when they open such a database, naming the database and the module `definitions`, and ask the
  administrator to publish each definition again, or promote it again, to every channel that served it. The Runner's and the Gateway's screens
  then show nothing served until that is done.

## Deploying a build from the control service

The control service deploys a build of a Workspace project to a Runner or a Gateway as the person who asks. The Workspace service builds the project
and serves what the build holds; it never calls the Runner or the Gateway.

The Workspace server does not hold a publisher key. The calls it had for sending a build, running its tasks and reading a Gateway's catalog answer
`410 Gone` with the sentence that names the console's call to use instead:

| Workspace server call | What to use |
| --- | --- |
| `POST .../builds/{b}/publish` | **Publish** on the Builds tab, or `POST /api/deploys` |
| `POST .../builds/{b}/preview-data` | **Preview with data** on the Builds tab, or `POST /api/deploys` with `previews` |
| `POST .../builds/{b}/run`, `GET .../builds/{b}/runs/{run}` | `POST /api/deploys/{id}/runs`, `GET /api/deploys/{id}/runs/{run}` |
| `POST .../builds/{b}/binding-test` | `POST /api/deploys/{id}/binding-test` |
| `POST .../builds/{b}/contract` | `POST /api/deploys/{id}/contract` |
| `POST .../catalog/refresh` | **Refresh** from a Gateway on the Catalog tab, or `POST /api/workspace-catalog/{server}/{workspace}/{project}/gateway-read` |
| `GET /api/v1/publish-targets` | `GET /api/instances`: the Runners and Gateways the console manages |
| `GET`, `PUT`, `DELETE /api/v1/publisher-keys/{name}`, `POST .../pair` | none: the suite's signer signs each version the console deploys ([Who signs a version](#who-signs-a-version)) |

The Workspace server's former command `publisher` (its verbs `pair` and `list`) answers the same way and exits with code 2.

Example: a script sends `POST /api/v1/workspaces/orders/drafts/ana-draft/projects/orders/builds/4f1c.../publish` to the Workspace server. It answers 410 with
"The Workspace server never calls a Runner or a Gateway and does not hold a publisher key; the console does this, as the signed-in person: deploy
the build from the Builds tab, or with the console's POST /api/deploys." The console's relay does not pass these calls.

1. The person asks the console: `POST /api/deploys` with the Workspace server, the `workspace`, the `project` (its name in the workspace), the
   `draft` the build was made in, the `build` and the `target`, and what the
   kind's deploy takes (for a Runner the `channel`, `serve`, `expectedVersion`, `bind`; for a Gateway the `channel`, `dataSource` and `adopt`; the `model` of a
   Store build; for an app sent as a preview, the instance it `previews` and optionally the preview's `previewName` and `channel`; a `note`).
   A deploy to a Gateway publishes, reads and binds in the `channel` it names, and in `prod` when it names none; a channel that is not on the
   install's channels list is refused before anything is read. An app that is not a preview goes through the Gateway's route for that channel
   (`PUT /api/v1/apps/{app}/channels/{channel}`), or `PUT /api/v1/apps/{app}` for `prod`. The Gateway serves models, data sources, dashboards and
   reports from `prod` only, so a version deployed to another channel waits there until a release promotes it to `prod`.
2. The console asks the Workspace server for the project as the person (`GET /api/v1/workspaces/{workspace}/projects/{project}`). The Workspace server answers a person who
   may read the project: one with the viewer role, or a role above it, on the project or on the whole server. Otherwise the deploy is refused in the
   Workspace server's words: "Workspace does not let you read the project 'orders': This needs the viewer role." The console also checks that the
   target is a registered Runner or Gateway. The console asks for no other role. The target decides what the person may do there (step 6).
3. The console reads `GET /api/v1/workspaces/{workspace}/drafts/{draft}/projects/{project}/builds/{build}/contents` from the Workspace server, as the person. The
   answer has the build record and the items the build holds to send. A build that did not succeed is refused: "This build is failed, so there is
   nothing to publish. Only a build that succeeded is published."
4. The console picks the item that the kind's route to the target's product takes (`GET /api/v1/project-kinds`). A kind that does not go to that
   product is refused with the kind, the target and the products the kind goes to.
5. The console reads each file of the item by its SHA-256 (`GET .../builds/{build}/files/{sha256}`), lays the files out under their paths, and refuses a
   file whose bytes do not have the hash or the size the build listed. For a Runner package it reads `package.yaml` first, then asks the Runner for
   each other file by its hash (`HEAD /api/v1/artifacts/{sha256}`) and reads from the Workspace server only the files the Runner does not hold. The
   deploy's answer says how many files it read (`fetched`) and how many it sent (`uploaded`). Example: version 2 of a package that changed one script
   and still carries the 65 MB `bin/libduckdb.so` of version 1 reads `package.yaml` and the script, and sends the script.
6. The console sends the item to the target over the target's publish API, through the relay as the person. The target decides what the person may
   do there: a Runner or a Gateway takes a version from a person who holds its publisher or administrator role, and records them as the publisher.
   Each version is signed by the suite's signer with the publisher key over its manifest, its files and the build record
   ([Who signs a version](#who-signs-a-version)). A target whose policy does not name the key refuses the version, and the deploy keeps its words.
7. The console keeps the deploy (the `deploys` state module) and audits it as `build.deploy`. `GET /api/deploys?workspace_server=&workspace=&project=&draft=&build=`
   lists the deploys of a Workspace server's builds, newest first; each part named narrows the list, so `workspace` and `draft` alone list the
   deploys of every project of that draft. A refused deploy is kept too, with the target's words. Anyone signed in to the
   console can read this list, for every project: each deploy shows its workspace, project and draft, and its build record (the commit, what the validators found), the
   Runner, the channel and the version. The calls on one deploy are checked against the project ([Runs of a deployed build](#runs-of-a-deployed-build)).

A deploy to a Runner and the calls on it are operations of the console, which an agent calls as the person through `/mcp`
([agent-tools.md](agent-tools.md#the-consoles-deploys)). A deploy to a Gateway and a preview with data are not tools yet: the Builds tab sends them to `POST /api/deploys`.

What a build holds to send, by the routes of its kind:

| Item | Product | Files in the build's folder |
| --- | --- | --- |
| `package` | Runner | `artifact/package.yaml` and `artifact/files/` (a Sync set, a Build project's refresh plans, an integration) |
| `semantic-model` | Gateway | `artifact/gateway/` (a Build project's semantic models and views) |
| `model` | Gateway | `artifact/models/` (a Store project's models) |
| `model-package/<model>` | Runner | `artifact/runner/<model>/` (one deploy package per Store model; the person names the model when the build has several) |
| `app` | Gateway | `app/` (a built app) |

Each item lists its files with their SHA-256 and size, and `manifest_sha256`: the SHA-256 of the item's list of files (each path under the item's
folder, a tab, the file's SHA-256 and a line feed, in path order). Two builds of the same content have the same `manifest_sha256`.

Example: Ana stages build `4f1c...` of the Sync project `orders` on the Runner `jobs` in `dev`, with the slot `source` bound to `erp`:

```
POST /api/deploys
{"workspaceServer": "Workspace", "workspace": "orders", "project": "orders", "draft": "draft-1", "build": "4f1c...", "target": "jobs",
 "channel": "dev", "bind": {"source": "erp"}}
```

The answer has the steps, what the Runner answered (`package`, `channel`, `mode` `stage`, `version`, `signature` `verified`) and the deploy record.
An app is sent over the Gateway's app calls, which do not take a signature or a build record yet; the build record is kept by the console only.

An app build can also go to a Gateway as a preview of one of its instances. The body names that instance as `previews`; `previewName` names the
preview instance (by default `<app>-<draft>`, lowercased, with any other character a `-`), and `channel` the channel it runs in (by default
`dev`). The console publishes the build to that channel (`PUT /api/v1/apps/{app}/channels/{channel}`) and saves the preview instance pinned to the
version it made (`PUT /api/v1/app-instances/{previewName}` with `previews`), both as the person. A preview in production is refused before anything
is sent: "A preview goes to a channel that is not production; live-eu is a production channel...". The Gateway refuses a preview of an instance it does not have: "There is no
instance 'ghost' to preview...". A build of any other kind is refused: "Only an app has a preview with data." The deploy record keeps the preview with
its channel, the mode `preview` and `preview` (the preview instance, the instance it previews, and the preview's address and path on the Gateway's
apps host).

Example: Ana sends build `7d20...` of the app `sales` as a preview of the instance `sales` on the Gateway `edge`:

```
POST /api/deploys
{"workspaceServer": "Workspace", "workspace": "sales", "project": "sales", "draft": "draft-3", "build": "7d20...", "target": "edge", "previews": "sales"}
```

The answer's `deployed` has `channel` `dev`, the app's `version`, `instance` `sales-draft-3`, `previews` `sales` and `preview_address`,
`https://apps.example.com/-/apps/sales-draft-3/`.
People who may open the instance `sales` open its preview there, signed in as themselves ([apps.md](apps.md#building-previewing-and-publishing-in-the-workspace-server)).

Example: Ben may read the project `orders` on the Workspace server and nothing else there. On the Runner `jobs` he holds the publisher and operator
roles. He serves a build of `orders` in `dev`, and the Runner records him as the publisher. On the Runs tab he runs the task `load` of the version
`dev` serves. **Test** of a connection's login is refused, in the Runner's words, because it needs the administrator role on `jobs`.

### Taking over what a Workspace key published

A Workspace server of an earlier version published to a Gateway with a publisher key of its own, and what it published is owned by an id that starts with
`workspace-`. The Gateway lets only the owner of a data source, a model or a view change it, so the console's deploys cannot publish over what that
key published. An administrator of the Gateway hands it to the console once per Gateway:

```
POST /api/deploys/handover
{"gateway": "edge"}
```

1. The console asks the Gateway, as the person, for the owners of its definitions (`GET /api/v1/settings/handovers`, `owners`) and keeps those whose
   id starts with `workspace-`. A body with `"clients": ["workspace-0a1b2c"]` names them instead.
2. For each client, the console asks `PUT /api/v1/settings/handovers/{client}` with `{"to": "<the console's id>"}`. The Gateway takes this call from a
   person with its administrator role. Anyone else is refused in the Gateway's words.
3. The Gateway keeps the hand-over in its group's settings and records it in its audit: one `definition.handover` entry for the client, and one
   `definition.owner` entry for each definition whose owner changes (`data-source/erp`, "handed from workspace-0a1b2c to console-5d6e7f"). The answer
   lists those definitions.
4. The console audits the step as `gateway.handover`.

From then on, the Gateway counts everything the client handed over as the console's: what it published before and what it publishes later. The
console's deploys publish over those data sources, models and views as the person with no adoption asked, and each version records that person as
its publisher. The client handed over can no longer read or change them. Nothing the client published is rewritten: a signed version keeps the
`managedBy` it was signed with.

`GET /api/v1/settings/handovers` on the Gateway lists the hand-overs (who, to whom, by whom, when). An administrator ends one with
`DELETE /api/v1/settings/handovers/{client}`; what carries the client's id is then its own again.

When a Workspace server of this version starts, it deletes the publisher keys an earlier version kept in its secret store
(`dbdatakit:workspace:publisher-key:<name>`) and its list of targets, `publish-targets.json`, and says so in its log. What the key published on a Gateway keeps its
owner `workspace-<id>` until it is handed over: hand it to the console (`POST /api/deploys/handover`), which finds those owners in the Gateway's
`owners` list.

### Preflight before activation

A package can declare a read-only manual task named `preflight`. It reads the databases the package's slots bind and records what would stand in the way
of the version, as findings. Each finding has a severity (`error`, `warning` or `info`), words, and what it is about (a connection, a schema). Each part
of the task records the step `preflight-findings` with its findings.

What each kind's preflight reads:

| Package | What `preflight` does | An error |
| --- | --- | --- |
| A Build project's refresh package | `connection status` of each connection the plans use (the input `connections` lists them by default); for models that read a replication mapping's table, the bindings of both packages' slots and whether the Runner would run each mapping in the channel | An object of the project is not on the connection, the deployed structure is behind the project, a deploy step is blocked, or the status could not be read. An object changed outside dbdatabuild is a warning, and so is a mapping the Runner would not run (the Sync package is not served in the channel, say). |
| A Store model's package | The `deploy` task's dry run, then the `contract` task's plan | The deploy needs a change it does not make (a column removed or retyped). What the contract would drop is information, and a blocked contract a warning, because the contract is approved on its own. |
| A Sync set | Each mapping of each enabled replication, read with the run login of its slots: the source and target tables and columns, the filter (a read that returns no row), the logins' privileges, the change capture the reader needs, types, keys and the state table on the target ([A sync project](authoring-metadata.md#a-sync-project)) | A table or column the mapping names is missing, the filter does not compile, a login may not read the source or make a change on the target that the mapping's writers make, the reader's change capture is off, or a reader or writer is not one the driver has. A type that may not fit and a key that does not agree are warnings. |

When the control service deploys a Runner package to a production channel ([the lifecycle](#the-lifecycle)) with `serve`, and the package declares `preflight`:

1. The console stages the version with a hold. The Runner prepares it as any staged version, and does not activate it by itself.
2. The console runs `preflight` on the staged version as the person, and waits for it (two minutes at most).
3. What the preflight found decides what happens next:
   - No error: the console activates the version. The Runner records the activation with the person and the preflight run.
   - An error, or a run that did not succeed: the version stays staged and held. The answer is 409, with the findings and the run's address.
   - The run has not ended: the answer is 202. The person activates the version once the run has ended.
4. The person activates the version with `POST /api/deploys/{id}/activate`. When the preflight found an error, the call needs `"confirm": true`.
   The Runner keeps the person's name and the errors they confirmed in its record of the activation, and the console audits the confirmation as
   `build.preflight.confirm`.

An activation is the Runner's administrator call. A person without the administrator role on the Runner is refused in the Runner's words, and the
version stays staged until an administrator activates it.

A package that declares no `preflight` is served at once, as before. The answer's steps say that nothing was checked. A deploy to any other channel,
or one that stages, runs no preflight.

A deploy that stages a Runner package in a production channel without `serve` (the Designer's **Build and stage for prod**) is staged with a hold too. The Runner
activates a staged version by itself once every instance has prepared it, so without the hold the version would be served in `prod` a moment later,
with no preflight. Held, it stays staged: the set's own tasks run in it, and an administrator activates it on the Runner, or a deploy with `serve`
runs its preflight. In any other channel a staged version is activated by the Runner once it is ready, as any staged version is. Example: Ana builds
and stages `plant-sync` in `prod` to read a connection there; the Runner's package lists `prod` as `held` with "an administrator: Ana staged it in
prod through the console without serving it", and `prod` serves the version it served before.

Example: Ana serves build `9c2e...` of the Build project `sales` on the Runner `jobs` in `prod`. The preflight finds that `marts.dim_region` is missing
on the connection `warehouse`:

```
POST /api/deploys
{"workspaceServer": "Workspace", "workspace": "sales", "project": "sales", "draft": "draft-2", "build": "9c2e...", "target": "jobs", "channel": "prod", "serve": true}

409 {"error": "The preflight of version 4 found 1 error, so it was not activated in prod: warehouse: marts.dim_region is not on the connection ...",
     "deployed": {"mode": "stage", "version": 4, "preflight": {"run": "0193...", "link": "/servers/jobs/runs?run=0193...", "errors": 1, "warnings": 0,
                  "findings": [...], "activation": "refused"}},
     "deploy": {"id": "01a9...", ...}}
```

Ana reads the run, deploys the structure, and runs **Re-check**. Or she decides the error does not matter for this version and confirms it:

```
POST /api/deploys/01a9.../activate
{"confirm": true}
```

On the Builds tab the publish panel shows the preflight: the findings (errors first), the run's link, and **Activate** (once the run has ended) or
**Activate anyway** (after an error). On the Runs tab, **Re-check** runs `preflight` of the version the channel serves, through
`POST /api/deploys/{id}/runs`, and shows the findings.

A version staged with a hold says so on the Runner. The package's `channels` list shows `held` with the reason and who asked. An administrator can
activate it on the Runner too, and the activation ends the hold. A later stage of the package in that channel replaces the hold.

### Promotion into production

A promotion of a Runner package into a production channel goes through the same checks as a deploy there. This holds for the **Promote** action
(`POST /api/promotions`), for a release's item and for a version moved off a channel that left the list
([What is left under a channel off the list](#what-is-left-under-a-channel-off-the-list)). The console (`ConsoleServedPromotions`):

1. publishes the version staged with a hold in the target channel, so the Runner does not activate it by itself;
2. runs the package's `preflight` on the staged version as the person, when the package declares one ([Preflight before activation](#preflight-before-activation));
3. activates the version through the Runner's administrator call. The Runner makes its own checks of an activation there: a version that has had no
   trial run, where the group requires one (`require_trial_run`), is refused in the Runner's words, as a `switch` into production is.

Anything refused leaves the version staged and held in the target channel, and the channel serves what it served before. A preflight that found errors
answers 409 with the code `preflight`; the same promotion with `confirmPreflight: true` activates the version, and the Runner keeps the confirmation
in its record of the activation. The Promote dialog shows **Activate anyway** for it. A promotion that stages without serving (`mode: stage`) is
staged with a hold, as **Build and stage for prod** is. A promotion into any other channel, and a promotion of another kind, is published as asked.

A release's item is done only once its version serves in the item's channel. An item into a channel that is not production is published served.
An item into production goes through the steps above; an item the Runner refuses, or whose preflight finds errors, stops the release at that item.
A release does not confirm a preflight's errors: an administrator activates the held version on the Runner, where the activation is recorded, and
then resumes the release, which finds the version served and goes on.

Example: the Runner group `jobs-prod` requires a trial run. Ana promotes version 4 of `orders` from `jobs-test`, channel `test`, to `jobs-prod`,
channel `prod`. `jobs-prod` stores it as its version 2, staged and held, and refuses the activation: "Version 2 of 'orders' has had no trial run, and
this runner requires one before a version reaches production ... Version 2 stays staged in prod." `prod` on `jobs-prod` still serves version 1.

### Publishing from the Builds tab

On the console's screens of a Workspace server, the Builds tab of a draft makes this deploy. Ana opens build `4f1c...` of `orders`, and the publish
panel lists the Runners and Gateways the console manages:

- The project's kind goes to the server's product: the server is offered. A Sync project goes to a Runner, so `jobs` is offered and a Gateway is not.
- The server does not answer the console: it is offered with "not answering", and **Publish** stays off until it answers.
- The console manages no server the kind goes to: the panel says so, and an administrator adds one under **Servers**.

For a Runner, Ana names the channel (`dev`), the slots to bind (`source=erp`) and whether the version is served at once; for a Gateway of models,
the data source. **Publish** sends `POST /api/deploys` as Ana. The panel shows the version the target answered and lists the console's records of
the build's deploys (`GET /api/deploys`), taken or refused.

### A Build project's operations package

A build of a Build project holds two packages for a Runner. The refresh package (`artifact/`) has one task per committed plan. The operations package
(`artifact/operations/`, named after the refresh package with `-ops`) has what a person starts as manual tasks: `deploy_plan`, which reads only
([A Build project's deploy plan](#a-build-projects-deploy-plan)), and the writes `apply_plan`, `ack`, `sample_data`, `seeds`, `init`, `publish` and
`key_map_repair`, each with the connections its models build on as slots. The Workspace server makes
both with Build's engine in its own process, the operations package as `project publish --to runner --operations` makes it, and a build whose
operations package Build refuses fails with Build's words.

A deploy of the build to a Runner sends both to the same channel. The operations package is a deploy of its own (item and route
`operations-package`, its own record in `GET /api/deploys`), and the slots the request binds that it declares are bound for it too. It is staged or
served as the refresh package is, held in `prod` the same way, and needs no preflight. If the Runner refuses it, the refresh package stays deployed:
the answer's `deployed.operations` has the `error`, and the refused deploy is recorded.

For example, Ana publishes build `4f1c...` of `shop` to `plant`'s channel `dev` with `sqlserver=dw-dev`. The answer has `deployed.package` `shop`
and `deployed.operations.package` `shop-ops`, both version 1, and both bind `sqlserver` to `dw-dev`. The Runs tab then offers `seeds` of `shop-ops`.

A build's panel has its own address: `/servers/<Workspace server>/<project>/<workspace>/files?tab=builds&build=<build>` opens the Builds tab with
that build and its publish panel.

A Sync project's Designer links here: **Build and publish…** in the rail of a replication's page opens the Builds tab of the same draft, and the browser's
Back returns to the replication (`DbDataWorkspace/README.md`, "A project's two areas").

### A kind's Gateway definitions

A kind of project whose published thing is a definition of the Gateway's registry (an agent, an action, a knowledge project) publishes it with the
route `definition`, which names the definition's kind (`ProjectPublishRoute.GatewayDefinition` in `DbDataKit.Authoring`). The kind's build writes one
folder per definition under `artifact/definitions/` (`ProjectDefinitionFolder`): `<name>/manifest` is the manifest's text, as the definition's kind
reads it, and `<name>/files/` holds the version's files. The build's contents list them as one item, `definition`.

A deploy to a Gateway publishes each definition of the build as a new version, in the order of their names: its files go up by SHA-256 (the ones the
Gateway holds already are not sent again), and the version is signed by the suite's signer over the build record, like a Store model. The version
expected is the newest the Gateway holds, so two people deploying at once do not overwrite each other without a refusal. The Gateway checks each
version with the validator its registry has for the kind, and a refusal stops the deploy in the Gateway's words; the definitions sent before it stay
published. The console needs no code for a new kind of definition: it reads the route from `GET /api/v1/project-kinds`.

For example, a checklist project `opening` declares the route `definition` with the kind `checklist`. Its build holds
`artifact/definitions/opening/manifest` and `artifact/definitions/opening/files/steps/lights.yaml`. Ana deploys the build to `edge`: the console
uploads `steps/lights.yaml`, publishes `checklist/opening` version 1 with the manifest's text, and the answer's `deployed.definitions` lists it with
its version and the Gateway's word on its signature. A Gateway whose registry has no kind `checklist` refuses the version, and the deploy says so.

### A Build project's deploy plan

The **Models and plan** tab of a `build` draft makes a deploy plan: what has to change in the target for it to match the models. **Make a plan**
runs the task `deploy_plan` of the newest operations package on the Runner, so the target is what the deploy's channel binds to the connection's
slot, and the login is the read login the channel binds to that slot. The task writes nothing to the target and nothing to the tracking tables. It plans the models of
the deployed build, so a change to a model is in the plan after a new build is published. The build carries the compiled files under `rendered/`, and
a plan is refused when they differ from what the models compile to (DDB-424): write them on the **Compile** tab and commit them before the build.

A plan can ask questions, such as whether a column that disappeared was renamed. The tab shows each question with its options, what each does and
the option Build proposes, with the evidence. No option is chosen until the person clicks one, and **Choose that** is a click on the proposal.
**Save the answers and plan again** writes the answers to `answers/<connection>.yml` in the draft, in Build's answers file format, and runs the
task again with that text. The file is a file of the draft, which the person commits with it. The next plan of the same change reads it and asks
nothing. **Delete the kept answers** removes it. When no question is open the tab shows the plan's id, its steps and its text; `apply_plan` on the Runs tab applies it.

For example, Ana renames the column `amount` of `marts.fct_orders` to `total`, publishes the build to `plant`'s channel `dev` and makes a plan for
`wh`. The model is loaded in full (`kind: full`), so the plan asks what the change is: `Q-rename-marts.fct_orders.amount`, with the proposal
`rename_to = total`, and what to do about the rows already loaded in `total`. She answers both, and the plan made again has no question. An
incremental model whose query changed is blocked instead (DDB-431) until the task `ack` acknowledges the change.

The answers file is Build's format `build-answers` (`docs/formats.json`; the schema is `DbDataBuild/schemas/answers.schema.json`). Where a project
keeps it is `answers-file.json` of `DbDataKit.Build.Models`, which the tab reads to find the file; Build's library offers the same place as `AnswerFileLoader.PathOf`. Build's loader
reads the file the tab writes: a fixture written by the tab's writer is loaded by Build's unit tests. Build's terminal interface and its web page write the same format
through `AnswerSerializer` (`DbDataKit.Schema`), into `.dbdatabuild/tui-answers.yml` and `.dbdatabuild/web-answers.yml`; both go when the `dbdatabuild`
program is removed (`docs/architecture.md`, "Planned architecture changes").

The whole result, the questions or the plan's text, is the run's answer
([Rows and trials are answered, never kept](authoring-metadata.md#rows-and-trials-are-answered-never-kept)). The run records the plan's id, the ids
of the open questions, what was blocked or skipped and the codes of the findings.

### Runs of a deployed build

A version the console deployed to a Runner is run through the console too. The console's deploy record names the Runner, the package, the channel
and the version, so the Workspace server is never asked where a build went and never calls the Runner. These tabs of a draft run it:

- The **Provisioning** tab of a Sync project, and the Provisioning tab of a replication in the Sync Designer: **Apply on the Runner** runs a dry run of
  the set's task `provision` of the deployed version, shows the statements it reports, and runs them once the person ticks that they read and approve them.
- The **Models and plan** tab of a Build project: **Make a plan** runs `deploy_plan` of the newest operations package ([A Build project's deploy plan](#a-build-projects-deploy-plan)).
- The **Runs** tab of a Sync or Build project: **Run now** runs a task of the version the channel serves, and **Test** tries the login bound to a
  connection's slot. For a Build project it also offers `apply_plan`, `ack`, `sample_data` and `seeds` of the newest operations package
  ([A Build project's operations package](#a-build-projects-operations-package)), each with its inputs, **Dry run** and **Apply** (**Run** for
  `ack`). `apply_plan` takes the plan's text, which is its statements: **Apply** waits for a dry run of the plan and stays off until the person ticks
  that they read and approve them ([A Build plan that drops a column a Gateway serves](#a-build-plan-that-drops-a-column-a-gateway-serves)).
- The Sync Designer: **Preview rows** of a mapping and **Try** of a segmenting strategy run the set's tasks `preview` and `try-strategy` and show
  their answer.
- The **Deploy** tab of a Store project: **Dry run** builds the draft, has the console stage the model's package (`POST /api/deploys` with the
  `model` and the slot `storage` bound), then runs a dry run of its task `deploy`; **Deploy** and the contract step run on that same deploy.

On the Runs tab, a Build operation and its dry run run the version the newest deploy of the operations package put on the Runner, also while the channel serves another one.
The person approves the statements of a dry run, and the run that follows is of the same version, the one **Make a plan** planned. Example: `prod`
serves version 2 of `shop-ops`, and Ana stages version 3, whose seed table `ref.country` has a wider `code`. **Dry run** of `seeds` reports
version 3's `CREATE TABLE`, and **Apply** runs version 3 with it. **Run now** of the refresh package's tasks runs what `prod` serves.

A refresh task of a Build package runs, before its loads, the mappings of periodic replications its models read, each as a run of the Sync package's replication task in the same channel, and the loads that read a mapping's table start once that run has ended. Its run history shows the started run with **Started by run** naming the refresh. A failed mapping run skips the models that read its table, naming the mapping. A mapping of a continuous replication is not run ([DbDataBuild/DESIGN.md, 10.7](../DbDataBuild/DESIGN.md#107-mapping-runs-in-a-refresh)). Example: `sales-dw`'s plan `hourly` loads `marts.totals`, which reads `erp-sync/erp/orders`; **Run now** of `hourly` in `prod` starts `erp-sync/prod/erp` with `mappings: ["orders"]`, waits for it, then loads `marts.totals`.

Each tab takes the newest deploy of a build of the draft that the Runner took (`GET /api/deploys?workspace_server=&workspace=&project=&draft=`). A refused
deploy and a deploy to a Gateway are skipped. When no deploy put a version on a Runner, the tab says to publish the build first.

The calls name the deploy by its id. For each call the console first asks the Workspace server for the deploy's project as the person, as a deploy
does (step 2): a person who may not read the project is refused in the Workspace server's words. The console then calls the Runner as the signed-in
person, and the Runner checks that person's roles there:

| Call | Role on the Workspace server | Role on the Runner | What it does |
| --- | --- | --- | --- |
| `POST /api/deploys/{id}/runs` | viewer of the project | operator | Starts `task` with `inputs` (names and text values). Without `served`, it runs the version the deploy put on the Runner, and only a task with no schedule and no trigger other than `manual: true` runs that way. With `"served": true`, it runs the version the channel serves now. With `"answer": true`, it waits up to 10 seconds for the run's answer and passes it on ([Rows and trials are answered, never kept](authoring-metadata.md#rows-and-trials-are-answered-never-kept)). With `"dryRun": true`, it runs a dry run of the deployed version, for a task that declares one. With `"statements"`, the exact statements the person read and approved, it starts a task that creates, alters or drops tables (below); for Build's `apply_plan` it also names `"checkedRun"`, the dry run of the same plan, and is refused before it is queued when a consumer on a linked Gateway reads a column the plan takes away. |
| `GET /api/deploys/{id}/production-read-warning?task=<name>&served=<true or false>` | viewer of the project | viewer | The Runner's warning that a run of `task` reads production's data through a read slot the deploy's channel leaves unbound, or null. Without `served`, it is of the version the deploy put on the Runner; with `served=true`, of the version the channel serves, as `POST .../runs` chooses it ([Channel bindings](channel-bindings.md#a-read-slot-reads-production-when-its-channel-leaves-it-unbound)). The answer of `POST /api/deploys/{id}/runs` carries the warning of the run it queued as `warning` (in `run`, or beside the answer with `"answer": true`). |
| `GET /api/deploys/{id}/runs/{run}/answer` | viewer of the project | operator | Takes the answer of a run the person started, once: `done` with the answer, `running`, `failed` with the reason, or `gone`. The console keeps nothing of it. |
| `GET /api/deploys/{id}/runs/{run}?step=<name>` | viewer of the project | viewer | Reads the run, with the results of the steps named `step` it recorded. The answer is 404 while the run is queued and not started yet; the tabs read it again until it starts. |
| `GET /api/deploys/{id}/runs?task=<name>&step=<name>` | viewer of the project | viewer | Reads the newest run of `task` in the deploy's channel, of whatever version ran it, with the results of the steps named `step` it recorded; `run` is null when the task never ran there. The Runs tab's newest-check card reads the newest `preflight` this way ([Every kind uses the same pieces](authoring-metadata.md#every-kind-uses-the-same-pieces)). |
| `POST /api/deploys/{id}/binding-test` | viewer of the project | admin | The Runner tries the login bound to `slot` in the deploy's channel, with `role` `default`, `read` or `write`. The answer says how far the login got. It never holds a value. |
| `POST /api/deploys/{id}/contract` | viewer of the project | operator | Runs a Store model's approved contract plan (below). |
| `POST /api/deploys/{id}/activate` | viewer of the project | admin | Activates the version the deploy staged in `prod` for its preflight, once the run has ended; `"confirm": true` when the preflight found an error ([Preflight before activation](#preflight-before-activation)). |

A task that creates, alters or drops tables declares the capability `ddl`: Build's `apply_plan`, `init`, `sample_data` and `seeds`, a Store
model's `deploy` and `contract`, and a Sync set's `provision`. The
Runner starts such a task only through its operation `task run` with the console's signature of the statements a person approved
([The Runner's tools](agent-tools.md#the-runners-tools)). A tab reads the statements from the task's dry run first and shows them; when the person
approves them, it sends them as `statements`, and the console runs `task run` as the person with them. The Runner gives the task the statements'
SHA-256, and the task compares it with the statements it is about to run before it changes anything: if the tables changed since the dry run, the
statements differ, the run fails and nothing changes. A run of such a task without `statements` is refused by the Runner, and its dry run needs none.

Example: Ana's **Dry run** of the model `sales` reports `CREATE TABLE sales.territory (...)` as its `statementText`. **Deploy** sends
`{"task": "deploy", "inputs": {}, "statements": "CREATE TABLE sales.territory (...)"}`. If someone created `sales.territory` in between, the deploy
would expand instead, its statements would differ from the ones Ana approved, and the run fails without changing anything.

The statements of Build's `apply_plan` are the plan's text, which the run carries as `plan_text`. Those of `init` and `sample_data` are the
script their command lists without applying, which connects to nothing; the run lists it again and compares it before it applies. Those of
`seeds` are the `CREATE` statements of the seed tables the connection lacks, which the dry run reads from the database; when every seed table
exists there are none, and the person approves an empty list. On the Runs tab, **Apply** of `sample_data` and `seeds` waits for a dry run of the
same deploy with the same inputs, shows its statements and starts the run with them once the person ticks that they read them.

The statements of a Sync set's `provision` are those of one mapping's side (`mapping` and `action`), or of the plan's steps the run names (`steps`).
Its dry run plans them on the Runner with the read login the channel binds, changes nothing, and records them as the step `provision-statements`
(`statementText`, one statement per line). The approved run plans again with the write login and runs only when the plan's statements are the ones
approved: a table created by someone in between gives other statements (or none), and the run fails before it changes anything.

A Store model's contract step removes what the model no longer has. It runs in two steps:

1. **Plan the contract** runs a dry run of the task `contract`. The run records the plan, its hash, its statements (`statementText`) and the
   columns it drops (the step `contract-report`).
2. **Contract** sends `{"planRun": "<that run>", "approve": "<its hash>", "statements": "<its statementText>", "allowConsumer": [...]}`. The console
   checks that the run read a plan with that hash and those statements. It then asks the compatibility check
   ([lineage.md](lineage.md#the-compatibility-check)) with the nodes the Runner's group serves in every channel and those of every Gateway it
   manages, read as the person. A node that reads a dropped column, or reads the model's attribute, holds the step with a warning naming it (409,
   code `compatibility`), until it is published without the column or the person confirms it in `allowConsumer` (its node id, `<name>@<channel>`
   or its name). A server that does not answer and is a Gateway, or whose product the console does not know yet, is a line of the warning,
   confirmed as `server:<name>`. Then the console runs `contract` with the hash and the statements through `task run`, and the Runner runs exactly
   that plan or nothing.

Example: Ana deployed build `4f1c...` of the Sync project `orders` to `jobs` in `dev` (deploy `01a2...`). On the Provisioning tab she applies the
setup of the mapping `orders`. **Apply on the Runner** first starts the dry run:

```
POST /api/deploys/01a2.../runs
{"task": "provision", "dryRun": true, "inputs": {"replication": "orders", "mapping": "orders", "action": "createTargetTable"}}
```

The tab reads `GET /api/deploys/01a2.../runs/<run>?step=provision-statements` until the run ends and shows its `statementText`,
`CREATE TABLE "dbo"."orders" (...)`. Ana ticks that she read it and clicks **Apply**, which sends the same inputs with
`"statements": "CREATE TABLE \"dbo\".\"orders\" (...)"`. The tab then reads `...?step=provision-applied` until the run ends, and shows each
statement the run reports. A run of `provision` without `statements` is refused by the Runner.

### A move that breaks a reader

A publish, activation, switch or rollback of a Runner package that removes or retypes a column another definition reads is held with a warning naming each reader (409, code `compatibility`, with `findings`) until it is sent again with `confirm_compatibility: true` (`confirmCompatibility` in the console's promotion and deploy calls); a publish to stage is stored with a hold naming the readers in place of being refused.

Every activation runs the check again, including a staged version that activates by itself once every runner has prepared it. For example, `erp-copy` version 2, which stops copying `amount`, is staged while nothing reads `amount`, so it is stored with no hold. While the runners prepare it, `sales-dw` is served with `fct_orders` reading `amount`. When the last runner reports version 2 ready, the activation finds `fct_orders`, leaves version 2 staged behind a hold naming it (the hold is in the channel's `staging` and in the package's events), and `prod` keeps serving version 1 until an administrator activates version 2 with `confirm_compatibility: true`. A staged version with no finding at that moment activates by itself as before. The Runner checks the readers of its own group; the console adds the readers of the Gateway groups linked with it before it relays the move. Both keep the confirmation in their audit and in the note of the move. How the check works and an example: [lineage.md](lineage.md#the-compatibility-check).

A change to a semantic model or an entity model a Gateway serves is held the same way when it drops or retypes a member that a published definition or a saved dashboard, report or query uses: [lineage.md](lineage.md#models-a-gateway-serves).

### A Build plan that drops a column a Gateway serves

Before Build's `apply_plan` is queued, the console asks the compatibility check which nodes read the columns the plan takes away: the nodes the
Runner's group serves in every channel, and those of each Gateway group linked with it. A drop, a rename away or a retype of a column another node
reads holds the apply with a warning naming each reader, its project, its channel and the server that serves it, until the reader is published without
the column or the person confirms it. Nothing that can work is refused: a confirmed apply goes ahead.

1. **Dry run** of `apply_plan` reads the plan as the run would apply it. Its result (`operation-result`) holds `contract`: whether it was a dry run, the
   plan's SHA-256 (`planDigest`, the digest of the statements a person approves) and `dropped`, each column the plan takes away named as the lineage
   graph names it (`change` is `retyped` for a retype). Only the Runner can name them: the name holds the address of the connection the channel binds.
2. **Apply** sends the plan's text as `statements` and the dry run as `checkedRun`. The console reads that run and refuses the apply (409) when it is
   not a dry run of `apply_plan` of the deploy's package that read the same plan. When the plan takes a column away, the console reads the nodes the
   Runner serves (`GET /api/v1/lineage`, `definitions`) and those of each Gateway group linked with the Runner's group
   ([A Runner group and a Gateway group](suite-trust.md#a-runner-group-and-a-gateway-group)), as the person, and asks the compatibility check
   ([lineage.md](lineage.md#the-compatibility-check)). The nodes of the package being applied, in the deploy's channel, are left out: the apply replaces
   them. The task input `allow_consumers` holds the confirmations, comma separated: a reader's node id, `<name>@<channel>`, its name for every channel,
   or `server:<name>` for a server that did not answer.
3. A held apply answers 409 with code `compatibility`, the warning as `error`, `findings` (as a held move's), `not_checked`, `confirm` (the
   confirmation each reader or server needs) and `consumers`, one entry for each: `allow`, `change`, `gateways` (the servers that serve it), and the
   reader's `name`, `kind`, `channel` and `project`. Nothing is queued. The Runs tab shows each with **Confirm**, which adds it to `allow_consumers`;
   confirming needs no new dry run. A confirmation that let an apply go on is audited as `build.contract.allow_consumer`.

A Runner whose group is linked with no Gateway group still asks its own nodes. The Gateways the console manages but does not link with the Runner
are not asked, as a Runner reaches only its linked Gateways.

Example: Ana's plan for `wh` drops the column `region` of `sales.orders`. The Runner `jobs` serves the Sync package `erp-copy`, whose mapping
`erp/orders` reads `region`, and its group is linked with the Gateway group `edge`, whose semantic model `sales` in `test` reads it too, with the page
`overview` over the model. **Dry run** records the column; **Apply** is held before it is queued with "Taking away the column of the step (drop the
column 'region' of 'sales.orders' (step 1, connection wh)) would break what other definitions read: the sync-mapping 'erp/orders' of 'erp-copy' (...)
reads 'region' of 'dwh.sales.orders', which the change removes; ...; the page 'overview' of 'sales-dw' (...) reads the semantic-model 'sales', which
reads 'region' of 'dwh.sales.orders', ...", and the Runs tab offers **Confirm** for each of the three. Ana confirms them and **Apply** again: the
console audits each confirmation and starts the run.

The console audits each call under the person, with the deploy and the Runner: `build.run`, `build.binding_test`, `build.contract` and
`build.contract.allow_consumer`, refused calls included. An activation after a preflight is `build.activate`, and a confirmation of its errors
`build.preflight.confirm`.

## The build record

A version deployed from a build carries the record of that build (`build-record/1`), as one line of JSON:

```json
{"schema":"build-record/1","server":"<Workspace server id>","project":"orders","kind":"sync","workspace":"draft-1","build":"4f1c...",
 "commit":"9a2e...","uncommitted_changes":false,"item":"package","manifest_sha256":"c0ff...",
 "checks":{"passed":true,"findings":[{"severity":"warning","code":"...","message":"...","file":"config/task.yaml","line":4}]}}
```

- `checks` is what the kind's validators found when the build ran; `passed` is true only for a build that succeeded.
- The signature covers the record. A signed version with a record is signed over the message `dbdatakit-definition/2`: the kind, the name, the
  manifest's SHA-256, the line `build`, a tab and the record's SHA-256, then each file's path and SHA-256. A version without a record is signed over
  `dbdatakit-definition/1`, as before.
- The Runner or Gateway keeps the record's text with the version, as it was sent (`definition_version.build_record`). `GET definitions/{kind}/{name}`
  lists it with each version, and `GET definitions/{kind}/{name}/versions/{n}` returns it. An instance verifies the signature again over the stored
  record when it prepares the version, and a promotion to another group carries the record with the signature.

## The registry of kinds

`DefinitionKinds.Register(new DefinitionKind(name, targetTypes, defaultMode, requiresApproval) { Formats, FormatOf, slots, validator })`. A publisher built for a target type refuses a kind that does not list it. Registered today:

| Kind | Target | Default mode | Where |
| --- | --- | --- | --- |
| `integration` (runner package, `package/1`) | runner | `stage`, activated when every runner is ready | `DbDataKit.Runner/Hosting/RunnerPackages.cs` |
| `dashboard`, `report` | serving | `serve` | `DbDataKit.Views/Publishing/ViewDefinitions.cs` |
| `semantic-model`, `data-source`, `entity-model` | serving | `serve` | `DbDataGateway.Server/Serving/ServingKinds.cs` |
| `app`, `app-instance`, `app-nav`, `app-approval` | serving | `serve` | `DbDataKit.Apps.Instances/AppDefinitions.cs` |
| `action` (`action/1`, trusted code: a version is approved before it can be active) | serving | `stage` | `DbDataKit.Actions/ActionDefinitions.cs` |
| `knowledge-project` | serving | `stage`, activated when every instance of the `knowledge` module has its index ready | `DbDataKit.Knowledge.Cli/KnowledgeDefinitions.cs` |
| `embedding-model` (the files of a built-in model; its slot `embeddings` under the name `knowledge` chooses a channel's model, [knowledge.md](knowledge.md#the-gateways-knowledge-module)) | serving, runner | `serve` | `DbDataKit.Knowledge.Onnx/ModelFiles.cs` |

The Gateway's stores (`PublishedSemanticModels`, `PublishedDataSources`, `PublishedEntityModels`, `AppInstanceStore`) publish through `DefinitionStore.WithRegistry(ServingKinds.All, "serving")`: the kind's validator, its format and the dependencies being active in the channel are checked on every publish. A model names the data sources it needs as slots in its manifest (`slots`, a list of the data sources the version reads: `semantic-model` slots are read slots, `entity-model` slots are write slots; `ServingKinds.SlotsOfModel`), and a version that names one is refused, naming the slot, until the channel binds it (`PUT /api/v1/bindings/{channel}/{kind}/{name}`). **The binding replaces the per-publish `adopt`** (plan 33 SW01): it is the group's recorded consent that this definition uses that data source, a row of the bindings (who bound it and when are kept, and the shared API audits it as `definition.bind`; a publish that goes over a bound slot is in the audit as `data-source use` and in the data source's `adoptions` as kind `... (slot)`). The rules (`ServingSlots`, the hooks' `BeforeBind`): a slot is bound to the data source of the same name (the model serves the data source its source names, so another name would bind to something the model does not read); the data source is one of this Gateway's; a publishing client binds only a data source it made (so its own data sources need its own binding before the first publish, which also makes it the owner of the name); a data source made by hand or by an administrator is bound by an administrator; one another client made is bound by nobody (an administrator hands it over first, `POST definitions/data-source/{name}/adopt`). A slot must be a data source the version uses. A version that names no slot is published as before (an own data source, or `adopt` for one made by hand), so the per-kind routes and Build's publisher are unchanged. The shared HTTP API (`DefinitionsApi`, `DbDataKit.State.Api`) is mounted on the Gateway's management listener for these kinds and for dashboards and reports: artifacts by hash, publish, approve, activate, switch, rollback, retire, prune, bindings and reads under `/api/v1/artifacts`, `/api/v1/definitions/{kind}/{name}` and `/api/v1/bindings`. The per-kind endpoints are still there and write the same rows (they go when Sync is operational on the runner, plan 30 PB02).

### Approving a version of trusted code

A kind of trusted code (`requiresApproval`; today the actions, `Shared/src/DbDataKit.Actions/README.md`) is published staged, and a publish that
asks to serve at once is refused. An administrator then approves one exact version with `POST /api/v1/definitions/{kind}/{name}/approve`
`{"version": n}` on the group's shared publish API. The approval is kept on the version with who approved it, written to the group's events and
audited (`definition.approve`). It is the group's, for every channel: activating the version in a channel is the next call, and it is refused
until the version is approved. A new version needs an approval of its own. `GET /api/v1/definitions/{kind}/{name}` says for each version of such a
kind whether it is `approved`. The console relays the call for an administrator of the Gateway (`ServerProducts.GatewayRoutes`). A kind that is
not trusted code has nothing to approve, and the call is refused with 409.

For example, Ana deploys the action project `expenses-actions` to the Gateway `edge`: the deploy says "Staged the action submit-claim on the
Gateway as version 3." Activating version 3 in `prod` is refused with "has not been approved by an administrator". Bo, an administrator of `edge`,
reads the version's file and approves version 3; activating it in `prod` then works.

**A release moves trusted code as it moves every other definition, and its approval is the approval of the version.** The release's approver holds the
administrator role on every item's target server, so when the release runs, the console publishes an item of trusted code staged on the target,
approves that version there as the release's approver (the target records the approver's name) and activates it in the item's channel. Approving a
release therefore needs its versions of trusted code to exist on their source; a version never changes, so the approval covers exactly what was
there. Bo makes a release of `submit-claim` version 3 from `edge-test` to `edge-prod` and approves it; Ana starts it, and `edge-prod` serves the
action with Bo as its approver.

## Rules that hold for every kind

- **A channel points at a version; it is not part of the version's key.** A version is kept by kind, name and number, and each channel (preview, test, prod) serves one of them, with one before it and one staged. Promotion within a group points the next channel at the same stored version (`switch`); a promotion to another group publishes the same manifest and files there, where the group numbers the version on its own. Bindings, not the definition, differ between channels.
- **The publisher holds the Publisher role** with an owner scope (plan 13 W12): it sees and changes only what it published.
- **Versions are kept** until an administrator prunes them, through an API and a screen that show the active, staged and previous versions, each instance's status and what pruning would remove; an artifact goes when no kept version names it. `DefinitionPublisher.Prune` removes the versions an administrator names (or all but the newest N), never one a channel has active, staged or as its previous, nor one another version pins in `depends_on`; a file goes when no kept version names it. It is `POST /api/v1/definitions/integration/{name}/prune` on the runner and `POST /api/v1/definitions/{kind}/{name}/prune` on the Gateway's management listener (administrator; body `keep` or `versions`, and `dry_run`, which is true unless the call says false). The runner's `PackagesPage.tsx` and the Gateway's models screen show the dry run before the button that removes works. The console's versions panel of dashboards and reports (UE04) uses it too; plan 14a SL07 does not yet.
- **Clean break, not silent:** a version in a format the program does not read is refused naming the kind, the name and both numbers.

## How publishing is meant to work everywhere

The parts above are built; these rules also bind what is still open ([planning/PUBLISHING.md](../planning/PUBLISHING.md)).

- **One publish API for every kind and target.** The per-kind routes (`PUT /api/v1/data-sources/{name}`, `/api/v1/semantic-models/{name}`, the apps
  command's own publishing) are removed once every caller is on the shared API, and answer with a sentence naming the shared route. One route means one
  set of checks, signatures and audit.
- **Data-source secrets are slots, bound per channel.** Every secret reference a data source names is a slot; each channel binds it to a secret the
  Gateway holds, and a data source with an unbound slot is blocked in that channel until it is bound. Example: `sales` names `warehouse-read`; in `prod`
  it is bound to the Gateway's secret `warehouse-read`, in `test` to `warehouse-read-test`; until `test` binds it, `sales` does not serve in `test`.
- **Promotion between groups is a deploy of the same version** to the other group: artifacts are sent by hash, bindings are that group's own. There is no
  activation at a set time.
- **Code is published compiled, with its source.** The compiled code runs; recompiling on the instance is an option, off by default. The publisher signs
  the manifest (Ed25519), each group keeps a trust store of publishers per kind and every instance verifies at preparation. **Approvals of trusted code are
  signed too**, with the approver's key from the identity home. Signatures are required by default; an administrator may allow unsigned versions for a
  kind as a recorded choice. Packages are published as the whole `.nupkg` closure by hash, so a runner needs no feed.
- **Apps are published file by file** (a manifest with a list of files; only files the target lacks are sent) and served from a local disk cache filled
  when the instance prepares the version (hash and signature checked), with an in-memory index, compressed text and the hash as `ETag`; serving a file
  never reads the state database.

## Channels

### The lifecycle

The install's channels are listed in its lifecycle, `lifecycles/default.yaml` (format `lifecycle/1`) in the console's configuration repository. Each
channel has a kind and may name the channels whose data it may read:

```yaml
schema: lifecycle/1
name: default
channels:
  live-eu: {kind: production}
  live-us: {kind: production}
  test-eu: {kind: test, may_read: [live-eu]}
  test-us: {kind: test, may_read: [live-us]}
  dev: {kind: development, may_read: [live-eu]}
```

- **One lifecycle, named `default`.** An install has one lifecycle today, and no screen or command asks for it. The file keeps its name so that a
  later release can add more lifecycles, each a file `lifecycles/<name>.yaml`; until then another file under `lifecycles/` is refused, naming it.
- **`kind` says what sort of stage a channel is:** `development`, `test` or `production`. Every rule that treats production differently asks whether
  the channel's kind is `production`, never its name: the preflight and trial run before a version is served, the confirmation before another channel
  uses a production connection (on a Runner, in the console's bindings and its delivery channels), the console's hold of a version staged without
  serving it, the warning on a recording, the warning and default of the catalog read, the `production` flag of the development-login, binding-test
  and deploy-run answers, the Gateway's app rules (a preview never runs in a production channel; only an instance in a production channel may hold a
  host name) and the Runner command line's refusal. `development` and `test` behave alike today. More than one channel may be of kind production; a
  connection counts as production's when any production channel uses it. At least one channel is.
- **`may_read`** names channels of the same lifecycle whose data a deployment in this channel may read. It only allows a read: it never refuses one.
  Left out, it is empty. Until deployments arrive, it also decides one fallback: a read slot a channel that is not production leaves unbound uses the
  binding of the first production channel its `may_read` names, with that slot's read login only, when a version is published or moved into the
  channel and again when a run starts there. So a version that publishes in the channel also runs there. Example: `prod` binds the read slot
  `source` of `crm-sync` to `erp`, `test` binds nothing and may read `prod`; the version publishes to `test`, its run in `test` reads `erp` with
  `erp`'s read login, and the task's panel and the Workspace's screens warn before a run that it reads production, and the answer of `task run`
  carries the same warning ([docs/channel-bindings.md](channel-bindings.md#a-read-slot-reads-production-when-its-channel-leaves-it-unbound)). A
  channel whose `may_read` names no production channel has no fallback. A write slot unbound in the channel refuses the publish, and the run, naming
  the slot. The fallback goes when deployments fill every connection slot themselves.
- **What stays tied to `prod` and `dev`.** A new install's lifecycle is `prod` (kind production), `test` (kind test) and `dev` (kind development),
  both of which may read `prod`. The console writes it into its configuration repository when it starts and finds no lifecycle, and a server with no
  copy uses it. A publish, a read or a delivery message that names no channel goes to `prod`. A preview that names no channel runs in `dev`, and so
  do a package the Runner command line installs or binds without `--channel` and a task the Workspace runs on a draft not yet deployed. In an install
  whose lifecycle has no `prod`, a call that names no channel fails naming the channels of the list; in one with no `dev`, a preview that names no
  channel fails the same way. Either way the person names the channel.
- **Where it is read.** The console copies the file into `servers/<instance id>/lifecycles/default.yaml` of every Gateway and Runner, so each server
  receives it with the rest of its configuration folder and decides the same way; a server that joined later gets its copy at the next pass of the
  distribution. The console's own rules read the repository's file. The screens of the console, the Workspace, the Runner and the Gateway read it from
  the console (`GET /api/channels`); until it arrives a screen answers as a new install's lifecycle, and the servers check every rule again.
- **While the lifecycle does not read.** The console refuses each action that needs the channels, naming the file and the line, and sends no copy.
  Each Gateway and Runner keeps the copy it last received. Only the Channels page shows a new install's channels, under the problem, so an
  administrator can save channels that read.
- **The channels list of an earlier release.** A `channels.yaml` (format `channels/1`, with `production: true` and `reads_from`) is not read and
  not converted. While the console's repository holds one, the console refuses each action that needs the channels, naming `channels.yaml` and
  `lifecycles/default.yaml`, and the Channels page shows the same problem. Saving the channels on that page writes `lifecycles/default.yaml`, deletes
  `channels.yaml`, and takes the copies of it out of the servers' folders. A Gateway or Runner that finds `channels.yaml` in its own folder refuses it
  the same way until the console sends its folder again.
- **Instance definitions.** A Gateway keeps its app instances apart from the channels, under a storage key that no channel name can be; each instance names
  the channel it runs as a field. Reordering the channels or changing the kind of a production channel does not move them.
- **Leaving a channel out.** Nothing stored under a channel's name is renamed or moved when the channel leaves the list. On a Runner, the package versions published to it and their connection bindings stay under the old name, and their tasks no longer run. On a
  Gateway, the versions published to it stay; an app instance that runs it keeps serving the version it serves, and the task actions of its views are
  refused, naming the channel, until the instance is saved on a channel of the list (no production channel can be chosen for a channel off the list). In
  the console's `bindings.yml`, the delivery and model bindings under it stay. `channels set` warns: it answers code `confirm` with a message naming each
  channel left out and these kinds of things (the warning does not ask the servers what they hold, so it names no item), and saves nothing until it is
  called again with `confirm_leaving: true`. The Channels page shows the message with **Save the list anyway**. A save that leaves out a channel a Runner
  group's `runner.yaml` names is refused before the warning (below). Once the list is saved, the Channels page lists each item left behind and moves or
  removes it ([What is left under a channel off the list](#what-is-left-under-a-channel-off-the-list)). Example: the administrator has added
  `staging` and now leaves out `test`; the page warns, and after the confirmation the page lists each package version, binding and app instance
  still under `test`, and the administrator moves each to `staging`.
- **A channel cannot be renamed.** A save that leaves out a channel of the list and adds a channel the list does not hold is refused (code
  `rename`), whatever it changes besides. To put a new channel in the place of an old one, the administrator makes three changes: saves the list
  with the new channel added, saves it again without the old one (and confirms), then moves each item left under the old channel to the new one
  ([What is left under a channel off the list](#what-is-left-under-a-channel-off-the-list)). A save that only adds channels, or only leaves channels
  out, goes on as described above. On the Channels page the name of a saved channel cannot be edited, and a list that removes one channel and adds
  another shows why the list cannot be saved, with the same steps. Example: the administrator removes the row `test`, adds `qa` and presses Save;
  the console answers "The list leaves out 'test' and adds 'qa' in one save. A channel can't be renamed. To put 'qa' in place of 'test': save the
  list with 'qa' added; save it again without 'test'; then move each item left under 'test' to 'qa' (Move under "Left under channels off the list"
  on this page, or channel-orphan move)." While `lifecycles/default.yaml` does not read, nothing is refused this way: the page shows a new
  install's list and the save replaces the file.
- **The Runner groups' channels.** Each Runner group still chooses the channels it serves in `runner.yaml` (`channels`), from the list; a name not on the
  list is refused naming the channel when the console's folder arrives. A Runner that finds one in its copy when it starts (written by hand, or the list
  changed while it was down) serves the channels that are on the list, leaves that one out, logs it and lists it with the problems of its status, so it
  stays up and accepts the corrected copy; the channels it serves, and the problem in its status, change at its next start. A group with no `channels` serves every channel of the list,
  whatever the list holds. Saving a list that leaves out a channel a group's `runner.yaml` names is refused, naming the group, so no group stops at its
  next copy.
- **The editor.** An administrator edits the channels on the console's **Settings, Channels** page (each channel's name, kind and `may_read`), or
  with the operations `channels show` and `channels set`; a save is committed to the configuration repository in the person's name. The name of
  a channel the console holds is fixed; a new row's name is typed until the list is saved, and the other channels' `may_read` follow it. Removing a
  channel takes it out of every `may_read`.

Example: an install serves Europe and the United States from separate databases. The administrator gives `live-eu` and `live-us` the kind
production, and `test-us` the kind test with `may_read: [live-us]`. A package with the read slot `erp` may be staged in `test-us` before `test-us` binds `erp`, because `live-us` binds it;
it runs there on the connection `live-us` binds until `test-us` binds `erp` itself; binding `erp` in
`test-us` to the connection `live-eu` uses is refused until an administrator confirms it; a version served in `live-eu` runs its preflight first.

### What is left under a channel off the list

Taking a channel off the list leaves what is stored under its name where it is. The console lists it: the operation `channel-orphan list`
(the console's `GET /api/channels/orphans`, an administrator's) asks each Gateway and Runner what it holds under each channel (`GET /api/v1/definitions`,
for a viewer of the server) and keeps what is under a channel the list does not hold. It lists:

- **version**: a version a Runner or a Gateway serves or has staged in that channel (a package, an app, a model), with the version;
- **binding**: a slot of a definition bound in that channel on a Runner or a Gateway, with the connection it is bound to;
- **app-instance**: an app instance on a Gateway that names that channel;
- **runner-channel**: a channel a Runner group's `runner.yaml` names (read from the console's copy of the group's configuration);
- **console-binding**: a delivery or model binding under that channel in the console's `bindings.yml`.

Each item names its server, and its channel by the lifecycle and the name (`lifecycle`, `channel`; the page shows `default / test`). A server that does not answer, or answers with an error, is named with the reason, and what it holds is not
listed, so an empty list with no server named means nothing is left. The Channels page shows the list under the channels.

Each item moves to a channel of the list (`channel-orphan move`, with `to`) or is removed (`channel-orphan remove`), as the signed-in administrator,
through the calls each server already takes, so each server checks its own rules again:

- a **binding** is bound in the new channel to the same connection, then taken out of the old one. A slot that a version in the old channel declares
  stays bound there (the Runner refuses to empty it): the answer says so, and the binding goes once that version has moved;
- a **version** is promoted within its server (the active version served, a staged one staged), then retired in the old channel. The promotion carries
  the version's signature and build record as a release promotes, so a signed package, model or app arrives signed and the server checks the signature
  again; a version the server refuses (an unsigned one where the kind requires signatures, a slot the new channel does not bind) is reported in the
  server's words and nothing is retired. An app deployed through the Gateway's app call has no signature, so a Gateway that requires signed apps refuses
  its move: the answer says to deploy the app to the new channel from its Workspace project and then remove the item. Its bindings are not moved with
  it: move them first, so the version finds its slots bound;
- an **app instance** is saved again with only its channel changed; removing it deletes it;
- a **runner-channel** is replaced by the new channel in the group's `channels` through the Runner's settings (a remove takes it out). The Runner keeps
  serving its other channels while its `runner.yaml` names one off the list, and the changed `channels` take effect at its next start; the item stays
  listed from the console's copy until the change is saved;
- a **console-binding** is set under the new channel with the same connection (a different connection already bound there is refused), then cleared under
  the old one.

**A move into a production channel** warns before the person presses Move and in its answer, naming the channel, the server and the item: it is the
person's call, so the move goes ahead. A Runner package goes into production as a deploy into production goes
([Preflight before activation](#preflight-before-activation)): when it declares the preflight task it is staged held, the preflight runs on the staged
version as the person, and it is activated when the preflight finds no error; errors refuse the activation until the person confirms them (`Activate
anyway` on the page, `confirm_preflight` in the call), and the Runner keeps the confirmation in its record of the activation. A package that declares no
preflight is staged held and activated through the Runner's checks of an activation ([Promotion into production](#promotion-into-production)), and the
answer says no preflight ran. A preflight that has not ended within the wait leaves the version staged and held in the new channel, the old channel
unchanged and the move refused; move it again once the run has ended. A staged version of a Runner package moved into production is staged held. Until the version is active
in the new channel, nothing is taken out of the old one.

`channel-orphan move` and `channel-orphan remove` change what the servers serve and run, so they carry `writes-data`, as `task run` and
`task pause` do, and `reads-definitions` and `writes-definitions`; `remove` also carries `deletes`.

Example: the administrator adds `qa` to the list, then saves it without `test`. The Channels page lists, on the Runner Plant, the binding of `source` of `sample` to `erp` and
version 1 of `sample`, and on the Gateway Edge, version 1 of the app `notes` and the instance `notes-test`. The administrator moves the binding, then
the version, then the binding again (its old copy goes now that version 1 has left `test`), then the app and the instance, each to `qa`; the list is
then empty.

### How channels are used

- **Channels live in one install**, not an install per environment. Promotion publishes the same version to the next channel; what changes is what it is
  bound to.
- **Promotion is per product, with dependency checks and releases.** A promotion is refused when something it depends on is not active in the target
  channel at the exact version it names (`kind:name@3`); a dependency that names no version (`kind:name`) needs only some version active there. A release is a named, ordered list of promotions: it runs in order, stops at the first failure, says where and can be resumed; it is
  a sequence, not a transaction. One approval covers a release, by an approver who may approve every item in it.
- **Reads are inherited; writes are not, except a Store model's data.** A channel uses the binding of a read slot in the first production channel its `may_read` names
  unless it overrides it; a write slot of a Runner package in a non-production channel is an explicit override that points elsewhere, and without one the
  channel cannot write to that connection. The Gateway serves each entity model from production only, so an app instance in any channel reads and writes
  its data; the save warns where a production instance uses the same copy, and a preview binding keeps the writes in the instance's own draft
  ([apps.md](apps.md#what-an-instance-writes)). Lineage will show a dataset reached
  through an override as its own node, marked with the channel; today it shows the dataset of the binding.
- **Expand, then contract.** Channels share databases, so a change to a shared structure goes in three steps: add, move the consumers, remove later. Where
  the suite sees the readers it holds the contract step with a warning, naming each reader and its channel (a Build plan that drops a column a node in
  any channel still reads), until a person confirms it.
- **A preview's Store writes go to its own draft layer**, and only while its setting `preview.writes` is on (off by default); the draft is seen by that
  preview only, and its reads show the draft on top of the data it reads ([apps.md](apps.md), "Previews"). Drafts are never promoted: "submit as
  change requests" turns draft rows into ordinary change requests in production. A preview lives with its workspace and expires after 30 idle days (configurable) with a notice first. An app instance that is no preview can keep its writes in a draft too, one binding at a time
  ([apps.md](apps.md#what-an-instance-writes)).
- **A preview ends with its draft.** When the console relays a draft's merge or abandon and the Workspace server takes it, the console retires each preview
  its deploy records name for that draft, as the person who merged or abandoned it: the preview instance on its Gateway, then, when that Gateway serves the
  Store, the preview's draft layer in each of its models. The draft's deploys then say who retired it and which models held its draft rows. When the Gateway refuses (the person may not remove
  instances there, or the Gateway does not answer), the preview stays, its deploy says why in the Gateway's words, and an administrator of that Gateway removes
  it. For example, Ana merges the draft `fix-totals` of the project `sales`: the preview `sales-fix-totals` and its draft rows in `territories` are gone from
  the Gateway `edge`, and the draft's deploy reads "Ana retired it when the draft ended, with its draft rows in territories." The merge stays made either way.
- **Build's test target is made on purpose, never automatically**: a Runner task makes `dw_test` after a person approves its statements, and the
  override is recorded as a binding of the write slot. That task is not built yet, and a test refresh does not yet read the models it does not build from production.
- **A replication is drained in production; a test channel gets a trial run, never a continuous replication.** An additive change goes to production by promotion; a risky one gets a trial run: the set's task `trial`, a one-off,
  row-limited run into the connections a test channel binds, never a continuous replication per channel
  ([A Sync trial run](../DbDataRunner/README.md#a-sync-trial-run)).
