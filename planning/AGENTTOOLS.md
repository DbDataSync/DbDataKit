# AGENTTOOLS: what an agent can do in the console and the Gateway, over MCP or embedded, as the person

## Goal

An agent can do what a person does, in the two places a person works, by either of two connections:

| | **External agent over MCP** (the model runs outside the product) | **Embedded agent** (the loop runs in the product, the model is a provider's API) |
| --- | --- | --- |
| **The console** (administrators and authors: configure the install, author, build and deploy every feature: apps, semantic and analytics models, master data models, sync definitions, and the rest) | the console's MCP endpoint | the console's chat |
| **The Gateway** (end users of an app or a data model) | the `mcp` module | front-end agents and an app's assistant panel |

In every case the agent acts **as the person** who connected it, with that person's roles on each server, through the same approvals. Each place offers
the **same operations** to its MCP clients and to its embedded agent, and each operation is **one implementation** that the web API, the command line,
MCP and the embedded agent all call. What an agent may do and see is narrowed by **agent data rules** set per channel, per model provider and per
MCP client (an MCP client is a model provider whose model runs outside the product). The first version allows or refuses the operations that read data;
masking, sample data and rules of other kinds come with the permissions model (Open designs), and the first version meets the requirements that
keep that model from being a rework (R1 to R8).

## What exists today

- **The operation** (`Shared/src/DbDataKit.Operations`, its README): `Operation<TInput, TOutput>` with a noun and a verb, a summary, schemas made
  from the types (the output closed), the effect class and traits, its needs (`Needs`: a role and, for one object, its kind and the input property
  a lambda names; `Need.On`, `Need.OnServer`), the rule kinds it accepts and the input property that names the channel. `OperationPipeline` is the
  one path: the needs (every one must hold; the caller's roles on the server plus those on the object, `OperationRoles.Held`; `admin` holds every
  role, `OperationRoles.Satisfies`; docs/agent-tools.md, "Who may run an operation"), the input, the agent data rules (`IOperationRuleStage`, an agent's call only: allow,
  refuse or ask, the strictest winning, a refusal naming the rule), an agent's approval (the prompting of a host; `OperationPrompting.From` in
  `DbDataKit.Agents` brings the install policy's minimums through `PromptingResolver`), the handler, the result stages (`IOperationResultStage`, the
  output checked against its closed schema) and the audit (`IOperationAudit`, one entry per call with the whole caller, never the input or output).
  `OperationCaller` holds the person, their roles and groups by name, their roles on objects (`Grants`, from the token's project roles), the scope (server, project or app), the channel, how they connected and the
  model provider or MCP client. Four adapters: `OperationVerbs` (command line), `OperationMcp` (MCP messages, no transport), `OperationEndpoints`
  (`DbDataKit.Web`) and `OperationTools` (`DbDataKit.Agents`). `OperationSurface.Audit` fails an operation whose handler checks a role itself; an
  operation marked as storing roles (`StoresRoles`, listed by `OperationSurface.RoleStoring`) may use the type `ServerRole`. An operation names the
  input properties that say what it acts on, in order (`TargetInput`); its audit entry records the first object the needs name as the target, the
  other objects and the first of those input properties the call gives in its details, and nothing else of the input; the pipeline reads that
  value before it decides, so a refused call's entry names its target too. An operation may declare that an agent's call of it asks every time (`AsksEveryTime`). The pipeline records every agent's call, and a
  person's call unless the operation only reads definitions. The agent data rules' stage is `AgentDataRuleStage` (`DbDataKit.Agents`, below).
- **The console's first operations**: the Users screen's `user list`, `user update`, `user credential-remove`, `invite create` and `invite list`
  (`UserOperations` in `DbDataKit.Web`, `ConsoleOperations` lists the console's). `UsersController` and `InvitesController` call them as the
  signed-in person, the console's `golden/mcp-tools.txt` lists them after the commands, and `ConsoleOperationAudit` writes every recorded call
  into the install's audit with the target's value only, a person's click included; the console's audit trail leaves those routes out. `invite
  create` carries the trait `outward` and `user update` asks every time, so an agent's change to people waits for the person each time. The console's MCP endpoint offers them to an outside agent, and the
  built-in agent calls them as its person (below).
- **The console's releases and connections** (`ReleaseOperations`, `ConnectionOperations` in `DbDataKit.Server`, `docs/agent-tools.md`, "The
  console's releases" and "The console's connections"): `release list|show|create|approve|start|resume|abandon` and `connection
  list|template|check|write|remove|test|revoke`, which `ReleasesController` and `OutsideConnectionsController` run as the signed-in person; the trail
  leaves their routes to the operations. `connection secret-set` and `connection webhook-split` run through the pipeline for the screen only and are
  not offered to an agent (`docs/agent-tools.md`, the connections' tools). A release's approval still checks `admin` on each item's target inside the release store, since no need
  names another server yet. The consent page of an authorization-code connection stays two routes of the screen.
- **The console's delivery** (`DeliveryOperations` in `DbDataKit.Server`, `docs/agent-tools.md`, "The console's delivery"): `delivery show`, `delivery-channel test`, `message list|show|requeue`, `alert list|set` and `subscription list|create|update|remove|pause|resume|run|runs`. A person's own messages and subscriptions and everyone's are separate operations: `message list-all`, `message show-any`, `subscription list-all`, `subscription create-for` and the `-any` forms of a subscription's changes need `admin`, and the others compare the subscriber or owner with the person in the handler. `DeliveryController` runs them as the signed-in person, choosing the operation by the person's console role; the trail leaves its routes to the operations. A failure may carry a short code beside its message (`OperationFailedException.Code`, below), which the page reads.
- **A failure that carries data** (`OperationFailedException` in `DbDataKit.Operations`, its README): a failure may carry a short word (`Code`), the problems found in what the input gave, each with its file and line (`Diagnostics`, `OperationDiagnostic`), and a JSON object of the operation's own shape (`Details`). Every web adapter answers them beside the sentence (`OperationError.Answer()`: `{error, code, diagnostics, details}`, 422 for diagnostics unless the reason gives another status); MCP, the built-in agent's tools, the command line and an approved step's status give the sentence, then each problem on its line, then the details as JSON (`OperationError.Text`); the console reads a server's failure back with them (`OperationFailedException.FromAnswer`). The audit records the call as `failed`. `connection write` with errors and the Gateway's `data-source write` and publishing operations fail this way.
- **Another server that did not answer** (`OperationFailures.Upstream`): a relayed operation, the console's `connection test` on a Runner and the approved DDL run fail with this reason when the server does not answer, answered 502 on the web and recorded as `failed` (`ConsoleRunnerTests`).
- **The one approval of a DDL run** (`DdlApproval` in `DbDataKit.Server`, `docs/agent-tools.md`, "The Runner's tools"): the Runner's operation `task run` takes `statements` and `version` and starts a task that declares `ddl` only with the console's signature of those statements (`RunnerOperations.ControlApproval`); the console signs when a relayed `task run` carries statements, an agent's such call asks the person every time (`DdlApproval.Stage`), and the screen's route `POST /api/runner-runs/...` runs the relayed operation as the person. The Runner's run route refuses every DDL run. `AgentOperatesRunnerAndGatewayTests`: an agent's run of a `ddl` task approved on the console runs on the Runner.
- **The console's knowledge operations** (`KnowledgeOperations`, `docs/agent-tools.md`, "The console's knowledge"): `knowledge check|orphans|context`,
  each needing `viewer`; the Knowledge page's Check tab and context preview call them, and the console's golden lists them.
- **The identity home's operations** (`IdentityOperations` in `DbDataKit.Identity`, `docs/agent-tools.md`, "The identity home's tools"): `person
  list|invite|disable|enable`, `group list|create|remove|member-add|member-remove`, `role-assignment list|set|remove`, `app-client
  list|register|remove`, `group-mapping list|set|remove`, `attribute-mapping list|add|remove`, `access-token list|revoke`, `service-account
  list|create|remove|token-create`, each needing `admin`; `role-assignment set`, `group-mapping set` and their lists are marked as storing roles. The
  admin API's routes (`IdentityAdminApi`, the Identity home screen's calls) run them through the host's pipeline and check no role. `group
  member-add|member-remove` name the person as their target and the group in the entry's details (`Operation.DetailInput`). The Gateway's
  identity home maps them with `MapServerOperations` and records each change and refusal in its state audit, so the console offers them as
  `<operation>_on_<home>`. `AgentAdministersIdentityHomeTests`: an agent makes a group through `/mcp`, waiting in the inbox. The `identity` verbs of
  planning/CLI.md are still commands on the home's state (CLI-5).
- **The command surface** (`Shared/src/DbDataKit.Cli`): a `Noun`/`Verb` per command with a spec, a JSON Schema for its output, an effect class and
  traits. An agent's tools made of commands (`CommandTools.From`, which the console's built-in agent no longer uses) are generated from it
  (`OfferedCommands`). These are command-line verbs, run in process. No code starts a stdio MCP server: `ui mcp` is an unknown command.
- **Web controllers do not use the command surface.** They call host services (`KnowledgeController` → `ConsoleKnowledge`, `BacklogController` →
  `ConsoleBacklog`), which some verbs also call; an operation's input schema, permission check and approval rule are written separately for the API and for
  the command.
- **The console's built-in agent** (`ConsoleAgents`, `AgentsController`): its tools are the operations the console's MCP endpoint offers the same
  person (the console's own, then each paired server's, relayed), called as that person through the console's pipeline, with the agent data
  rules matched on the model provider that answered the turn and the conversation's approvals in the console's inbox (`IAgentOperations`,
  `ConsoleAgentOperations`; `docs/agent-tools.md`, "Talk to an agent"). Any signed-in person talks to an agent. No tool runs with the console's
  own authority. `build-helper` (as the person, through the relay) is dead since the Build server went (AGENTTOOLS-8).
- **The console's MCP endpoint** (`POST /mcp`, `ConsoleMcp`, `docs/agent-tools.md`, "The console's MCP endpoint"): the console's operations as MCP
  tools over streamable HTTP (the transport `McpHttp` in `DbDataKit.Web`, which the Gateway's module also uses), signed in only with an MCP client's
  token, as the person through the client. The console's `OperationPipeline` is registered with `AgentDataRuleStage` and the install policy's
  prompting, read again on every call. A step that asks for the person's approval waits in their inbox (`IOperationApprovalQueue`: the call ends
  `pending` with the request's id) and runs once when they approve it there, as they are then; `approval status` tells the agent what came of it.
  The endpoint also offers the operations of every paired server (listed when the console starts and when a server is paired or joins, `ConsoleServerOperationsListing`): a server maps them with `MapServerOperations` (`DbDataKit.Web`, a listing and
  one route per operation under the management API), the console reads each server's listing through `ConsoleRelay.OperationsOfAsync` into
  `RelayedOperation`s named after the server (`package_publish_on_runner_east`, `ConsoleServerOperations`), runs an agent's call through its own
  pipeline with the person's roles on that server and its projects (the description lists the needs), and sends it with `ConsoleRelay.CallOperationAsync` as the person. The Workspace, the Runner and
  the Gateway are the servers with operations (below).
- **The Runner's operations** (`RunnerOperations` in `DbDataKit.Runner.Api`, `docs/agent-tools.md`, "The Runner's tools"): `package
  list|show|publish`, `channel list`, `task list|run|pause|resume`, `run list|show|cancel`, over the code of the routes (`RunnerPublishing`'s shared
  publish API, `RunnerControl`, the run store). The Runner maps them with `MapServerOperations` and records each call in the management audit of its state;
  its slot bindings (`binding set|remove`), its instances' labels (`label list|set`, sharing `RunnerGroupApi.SetLabels` with the route), its lineage (`lineage show`, a closed `LineageView` from `DbDataKit.Lineage`), its publishing settings (`setting show|set`: `require_signatures`, `require_trial_run`) (the Runner's posture choices and their operations are gone: each loosened default is a field of the binding or a setting of `runner.yaml`); its golden lists only them. The person reaches the publish API and the audit's actor through `RunnerOperationCallers`, delegates made from the
  call's token, because the shared publish API still decides an owner's scope with the token's roles itself; the rest of AGENTTOOLS-9 removes those checks.
- **The Gateway's data sources as operations** (`GatewayAdminOperations` in `DbDataGateway.Server.Management`, `docs/agent-tools.md`, "The Gateway's
  tools"): `data-source list|show|write|remove|test`, over `GatewayDataSources` through a delegate made from the call's token, mapped beside the Gateway's
  own operations and the identity home's, and left out of the `mcp` module. `AgentOperatesRunnerAndGatewayTests` (the console's servers suite):
  through `/mcp` an agent publishes the sample package to `dev`, runs its task and reads the run, and adds a data source, each change approved in the
  console's inbox.
- **The Gateway's publishing operations** (`GatewayPublishOperations`, `docs/agent-tools.md`, "The Gateway's tools"): `semantic-model definitions|definition|publish|rollback|remove`, `app list|show|publish|rollback|remove`, `app-instance list|save|remove`, `mask-key show|rotate`, `data-source schema|adopt` and `lineage show`, over the management API's own handlers (`GatewayManagement.HandleAsync`) through a delegate made from the call's token (`GatewayManagementRequest`), so a publish is checked and recorded as the screen's is; the handlers keep their role checks until the rest of AGENTTOOLS-9 removes them.
- **The Workspace's operations** (`WorkspaceOperations` in `DbDataKit.Authoring.Server`, `docs/agent-tools.md`, "The Workspace's tools"): `project
  list|create`, `workspace list|create|abandon|changes|commit|merge|check`, `file list|read|write|delete`, `build start|show`, over the same code as
  the management routes (a draft's events recorded by `WorkspaceManagement.Recorder` for both), every input naming its project first
  (`WorkspaceOperations.ProjectInput`). The Workspace maps them with `MapServerOperations` and records each call in the management audit of its state as the
  person's (`ServerOperationAudit` in `DbDataKit.Web`), with the MCP client of a call the console relays for an outside agent in the entry's details
  (`ServerOperations.ClientHeader`); its golden lists them after the commands. `AgentAuthorsOnWorkspaceTests` (the console's
  servers suite): through `/mcp` an agent makes a build, a sync and a store project, a draft, writes, commits, checks and builds each as the person,
  each change waiting in the console's inbox, and a denied step changes nothing. Each operation that acts in a project needs a role in it. The
  screens' calls of a project's drafts (list, make, abandon), a draft's files, its commit and its check run the operations (`WorkspaceScreenRoutes`;
  the console's relay forwards them unchecked, `ServerProducts.WorkspaceOperationRoutes`); the screens' other calls are still management routes
  with their own role checks, and the command line's `project create|list` and `workspace list` are still commands on the server's directory.
- **MCP clients.** A person registers **MCP clients** (`McpClientsController`, `/api/agents/clients`; rows of the `agents` state
  module) through an **external model connection** (a `model-provider` connection with `provider: external` and its `locality`, read by
  `ModelProviderConnection` and listed on the Models tab; `McpClientConnections` in the console: every signed-in person may use every one, and
  removing one removes its clients and their tokens) and issues each a token; the token, as a bearer token, signs in as that person through that client (`IAgentClientCredentials`,
  `AgentClientClaims` in `DbDataKit.Web`) and reaches only `/mcp` and `/api/agents/whoami` (`docs/agent-tools.md`, "MCP clients").
  `AgentClientClaims.Caller` makes such a principal's operation caller an agent's call through the client, with the client's connection as
  `OperationCaller.ModelConnection`. The tab MCP clients of the Agents page is the one screen that makes a token, and shows the endpoint and the
  `Authorization: Bearer` line under a token it has just issued. A token is made only for a registered client (`POST
  /api/agents/clients/<id>/tokens`); `DELETE /api/agents/tokens/<id>` revokes one.
- **The Gateway's operations** (`GatewayOperations` in `DbDataGateway.Server`, `docs/agent-tools.md`, "The Gateway's tools"): `semantic-model
  list|describe|query|explain|members`, `view list|validate`, `dashboard draft`, `report draft`, `layout add`, `view pin`, `entity-model
  list|describe`, `entity-row list|show|history|write`, `entity-draft list|show|discard|submit`, `change-request list|show`, over the serving services and the group's store as the person (`GroupStoreApi`'s role-free paths; its routes keep their own role
  checks), so their home groups decide the data sources, row rules and column masks. The management API maps them with `MapServerOperations` and
  records each call in the state's audit (`ServerOperationAudit`, an agent's MCP client in the details); the Gateway's golden lists them. A change request and a draft are shown through the reader's rules (Open designs, "What a reader with row and column rules sees of change requests and drafts"). `AgentReadsOnGatewayTests`
  (the console's servers suite): through `/mcp` an agent reads and writes on a Gateway as the person, the write waiting in the console's inbox, and a
  rule that refuses data stops its query on the console, naming the rule. `StoreAccessConformanceTests` reads one row and a change request through
  the module as each person of the home, through their row and column rules, on SQL Server and PostgreSQL (open design "A console account and the identity home's person").
- **The Gateway's `mcp` module** (`POST /mcp`, `docs/serving-layer.md`, "The mcp module"): as the signed-in person by an identity-home token; each
  tool runs one of the Gateway's operations under the operation's own tool name (`semantic_model_query` runs `semantic-model query`) through the Gateway's
  pipeline, as an agent's call through the module (`McpTools.Via`); changes wait in the module's own inbox (`McpApprovals`), a draft is checked
  before it is put to a person, and an approval runs the operation through the pipeline again. The module reads no agent data rules.
- **Model providers** (`DbDataKit.Agents.Providers`, connection kind `model-provider`, `models/_slots.yml`); the agent loop, approvals by traits
  (`PromptingResolver`: the strictest of three layers), limits, context.
- **Data rules for agents** (`docs/agent-tools.md`, "Agent data rules"): the trait `reads-data`; `McpOptions.RefuseData` (drops every command
  that reads data from an agent's command tools); the install policy's `data-rules:`, a list of rules, each a `match` (`channel`, `agent: outside|built-in`,
  `model-provider`, `model-location`) and `actions` (`reads-data: allow|ask|refuse`), enforced for operations by `AgentDataRuleStage`, every
  applying rule read and the strictest winning; the earlier mapping form and the key `mcp-client` are refused naming the file; the Agents page writes
  its cloud setting as `match: { model-location: cloud }` and tenant only as `fallback: { cloud: refuse }`. `model-provider` and `model-location`
  match every agent through its connection (`OperationCaller.ModelConnection`): the built-in agent's model provider, or the external connection
  of an outside agent's MCP client. The console does not start while `agent-policy.yml` has an error; while the file does not read, the stage
  refuses every agent's call naming the file and its first error, and it refuses an agent's call whose connection's location cannot be read,
  naming the connection. The pipeline refuses an agent's call that names no model provider or MCP client (`Via`), as the kind `caller`. No
  masking or sample data for agents.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| AGENTTOOLS-7 | The console's deploys as operations (the console's own users and invitations, the identity home's administration, the console's servers with their join tokens, the releases, the connections of outside systems, the Delivery page, a failure's details, the 502 of a server that did not answer and the one approval of a DDL `task run` are built: "What exists today"): the deploys (`DeploysController`, `POST /api/deploys` and its runs, binding test, activation, contract and hand-over) written as operations (`DbDataKit.Operations`) that the routes call, each naming its target input, a refusal carrying its `steps`, `adopt` and `deploy` in `OperationFailedException.Details` and each operation documenting that shape in its README section. An output that passes a target's answer on embeds the record of the target's own operation that gives that answer, typed once where the target defines it: a deploy to a Runner answers `RunnerPackagePublished` (`Shared/src/DbDataKit.Runner.Api/RunnerOperations.cs`) and a deploy's run read answers `RunnerRunShown`, so the console's operations are closed and type nothing a second time; the answers that have no closed operation of their target are AGENTTOOLS-P130 | none | L | the deploys' controller calls its operations and its tests pass unchanged; each operation is in the console's golden of MCP tools; an audit entry of a deploy operation holds its target's value and no other input; a test sees a person's deploy on the Builds tab recorded as one entry written by the operation and none by the trail, and a person's `reads-definitions` call not recorded while an agent's same call is |
| AGENTTOOLS-8 | The rest of the Workspace's operations (the project's life from a draft to a build is built: "What exists today"): publishing a build of a project of every kind through the console's `/mcp` (the console's deploy, `POST /api/deploys`, becomes an operation of the delivery area of AGENTTOOLS-7, since the Workspace never calls a Runner or a Gateway; no Workspace action is written again as a console operation); preview (an app's built page, a Build draft's compile, lowered text, lineage and sample, a Sync draft's scripts, provisioning plan and Designer questions); Build's `project model update` and `project update` as operations whose finding carries an open question (a column's type that cannot be inferred), which the Workspace's screen or the agent's person answers, and the operation runs again with the answer (today the engine stops on the question with a finding, and the caller gives an answers file or `acceptInferred: true`) and the other calls of the Workspace's screens as operations; the rest of the Workspace's screens calling the operations as they are built, with no role check of their own (the project list, a draft's changes, merge, history, move and push, builds, and the Build and Sync previews; "The first version of permissions"), the console's relay then forwarding each unchecked; the build-helper agent on a Workspace build project (`InstallBuildHelperAsync` through the Workspace's relay, its tools the Workspace's operations on one draft; the relay to the deleted Build server goes) | AGENTTOOLS-7 | L | `AgentAuthorsOnWorkspaceTests` also publishes the build of a build, a sync and a store project through `/mcp` as the person, the deploy waiting in the console's inbox; the Workspace's screens' tests pass unchanged on the operations; `ConsoleAgentsTests`: the helper works on a Workspace build project and no code path names a Build server |
| AGENTTOOLS-9 | The rest of the Runner's and the Gateway's own operations (the Runner's packages, channels, tasks, runs, slot bindings, settings, labels and lineage, and the Gateway's data sources with their test, schema and adopt, semantic models' definitions, apps and their instances, the mask key and lineage are built: "What exists today"): the Gateway's access rules and `access explain` (`GatewayAccessManagement`: a viewer is answered about themselves only, an administrator about anyone, so each is two operations) and its views' export (`GatewayExportManagement`). Then the Runner's and the Gateway's screens call the operations, with no role check of their own, and the role checks inside `RunnerPublishApi`'s shared caller, `GatewayDataSources` and the management API's handlers the Gateway's publishing operations call go, so the operations call that code directly instead of through `RunnerOperationCallers`, `GatewayDataSourceCall` and `GatewayManagementRequest`. No server action is written again as a console operation. The Runner's slot-binding operation writes the group's `bindings.yaml` in its copy of the console's configuration, with a production confirmation as a field of the binding, and the Runner enforces it from that copy | none | L | an MCP test through the console's `/mcp` publishes an app and a semantic model to a Gateway and binds a package's slot on a Runner, each as the person, each change waiting in the console's inbox; the Runner's and the Gateway's screens' tests pass unchanged on the operations; `OperationSurface.Audit` passes for operations that call the publish API, the data sources and the management handlers directly |
| AGENTTOOLS-12 | Docs: `docs/agent-tools.md` rewritten around the four cases, operations and data rules; `docs/architecture.md` says Control hosts the administrators' and authors' agent tools | none | S | `check_doc_inputs.py` passes |
| AGENTTOOLS-27 | `project list` on the Workspace lets in a person with a role on the server or in any project, and a result stage of the pipeline (R6) drops the projects the caller may not view, so the screen and an agent's `project_list_on_workspace` list the same projects. Example: Cy holds no role on the Workspace and is an author in `sales`; both list `sales` | none | M | an operation test and a console relay test: Cy's call lists `sales` only, a caller with no role anywhere is refused; in CI |
| AGENTTOOLS-33 | Remove the command tools: once AGENTTOOLS-7 to AGENTTOOLS-9 have made operations of the last commands an agent uses, the rule of which commands an agent is offered (`Shared/src/DbDataKit.Cli/OfferedCommands.cs`), `McpOptions` and what serves the rule (`CommandTools.From`, the command tools of `AgentCatalog.Of`, `CommandSurface.Golden`) go, with the command lines of the goldens of MCP tools | AGENTTOOLS-7, AGENTTOOLS-8, AGENTTOOLS-9 | S | no code path offers a command to an agent; the goldens list operations only; the agents' tests pass; in CI |
| AGENTTOOLS-34 | The state screen's move as an operation, and the saved state connections removed: `state move` moves a service to the database the host's `state:` section names (owner, 2026-12-24), so the console's saved state connections (`state-connections.json` with passwords in the console's store as `dbdatakit:server:state:<name>`, `/api/state-connections` in `StateConnectionsController`, the Connections screen's state databases, the audit rules in `ConsoleAuditTrail`, `ConsoleStateConnectionsTests`, `state-move.spec.ts`, the rows of `docs/backup-and-recovery.md`) go, with each caller listed and what happens to it; a console with no host service names its move's target in its own settings. Why not now: the owner split it out of AGENTTOOLS-7 so the other operations land first (owner, 2026-12-26) | none | M | the move's operation targets the host's `state:` database in a console test; the Playwright story of the move passes; no file or route of the saved state connections is left |

## Needs from other subjects

- CLI: the order of the areas of AGENTTOOLS-7 to AGENTTOOLS-9 is the last part of "The commands" in planning/CLI.md, which also names the
  operation that replaces each command.
- AGENTS-4 builds on the Gateway's operations (`GatewayOperations`) and its `mcp` module; AUTHORING's tasks for the build-helper and for agents authoring through MCP moved into AGENTTOOLS-8.

## Proposed decisions

### AGENTTOOLS-P130: the deploy answers that no operation of their target describes

Awaiting the owner.

**The situation.** AGENTTOOLS-7 writes the console's deploys (`DeploysController`, `POST /api/deploys` and its runs, binding test, activation,
contract and hand-over) as operations, and an operation's output schema is closed: `OperationSurface.Audit` reports every open part. Most of a
deploy's answer is what the target answered, and the target already describes that answer as the output of one of its own operations. A deploy to a
Runner publishes a package, which the Runner's `package publish` answers as `RunnerPackagePublished`; a run read is the Runner's `run show`,
`RunnerRunShown`. Both records are in `Shared/src/DbDataKit.Runner.Api`, which the console references, so the deploy operation's output embeds them
and the console types nothing a second time. Some deploys to a Gateway have no such operation:

- a Store project's entity models (`ArtifactDeploy.PublishModelsAsync`, through `GatewayDefinitionsPublish.PublishEntityModelsAsync`);
- a Build project's dashboards and reports after its semantic models (`GatewayDefinitionsPublish.PublishViewsAsync`);
- an app's check before it is published (`POST /api/v1/apps/check`) and its preview (`AppDeploy`, the instance's `preview_address`).

The Gateway's operations that do exist (`semantic-model publish`, `app publish`, `app-instance save`, `data-source write`) define their outputs in
`DbDataGateway/src/DbDataGateway.Server/Management`, a product folder the console does not reference. Example: Ana deploys the Store project
`customers` to `gateway-1`. The answer's `models` part is the Gateway's answer to the entity model publish, and no Gateway operation's output
describes it.

**Options.**

1. **Each target describes its answer once, as an operation's output, and the console embeds it.** The Gateway gets an `entity-model publish`
   and a `view publish` operation and an app check and preview in its `app publish`, as AGENTTOOLS-9 writes its other publishing as operations;
   the output records of the Gateway's operations move to a shared library the console references (`Shared/src/DbDataKit.Gateway.Api`), as the
   Runner's are in `DbDataKit.Runner.Api`. Until a Gateway part has its operation, the console's deploy of that kind stays a route that is not an
   operation. This is what the Runner's parts do already.
2. **Type the Gateway's answers closed in the console.** The console writes a closed record for each of the three answers. Each change to what the
   Gateway answers is then also a change to the console's types, and a field the console does not know is dropped before the screen sees it.
3. **An operation names the output properties that pass a target's answer on, and those stay open.** `OperationSurface.Audit` skips them, and
   `OperationSurface.PassedOn(operations)` lists every such exemption for review.

**Recommendation.** Option 1: the answer is described once, by the server that gives it, and the console and an agent read the same closed
record. The Runner's deploys and runs do not wait for it.

## The first version of permissions

Every check of who may run an operation follows this, for a person's click, a command and an agent's call alike; a question it answers is not a
proposal. What is built is described in docs/agent-tools.md ("Who may run an operation") and the Operations README ("Needs"): assignments on a
server, a project or an app; an operation's needs, each a role and an object named by a lambda over the input; every need checked by the one
decision point on the console and every server, a refusal naming each failed one; `admin` holding every role; the console reading the project from
a relayed operation's input; the audit's first object as the target. What is left:

- **Across servers.** The Workspace never calls a Runner, so an operation spanning servers runs on the console: it checks every need first, then
  makes each step as the person's own call on its server, and each server checks its step again with the same code. A need names the input
  property of its server (`server:` in `Need.On`) and the decision point reads the caller's grants on that server; the console does not yet give a
  caller its roles on other servers, since no console operation spans servers.
- **One check.** No route, screen or controller checks a role itself; each moves onto its operations when they are built (the Workspace's
  remaining screens: AGENTTOOLS-8; the console's areas: AGENTTOOLS-7; the Runner's and the Gateway's routes: AGENTTOOLS-9). Until then those
  routes check with `ManagementAuthorization`, whose roles (`ServerRoles.Close`) agree with the decision point: `admin` holds every other role.
- **Later, as additions:** a role becomes a named set of permissions on operations, the five built-in roles are predefined sets, and a role a person
  makes is another set; a new kind of object is a new scope name. The open design "A permissions model for people and agents" builds on this.

Example of an operation spanning servers:

```csharp
new RunOutputSave                // a console operation: a Runner's output into a Workspace project
{
    Needs =
    [
        Need.On("run", (RunOutputSaveInput i) => i.Run, role: "viewer", server: (RunOutputSaveInput i) => i.Runner),
        Need.On("project", (RunOutputSaveInput i) => i.Project, role: "author", server: (RunOutputSaveInput i) => i.Workspace),
    ],
};
```

## Requirements for the permissions model

The full model of roles and permissions is later (Open designs). The first version meets these, so that model is an addition, not a rework:

- **R1 One decision point.** Every adapter calls the same pipeline, and only its decision point decides whether a caller may run an operation. No
  operation, controller or adapter checks a role on its own.
- **R2 The whole caller, every time.** The decision point and the audit get the person, their roles and groups, the scope (server, project or app), the
  channel, how they connected (web, command line, MCP client, embedded agent) and the model provider or MCP client. A condition added later reads what is
  already there.
- **R3 Roles are names.** The decision point compares role names; the five server roles (Viewer, Operator, Author, Approver, Admin) are names to it, so a
  role an application or a person defines later needs no change to an operation or an adapter.
- **R4 An operation says which rules it accepts.** Its definition lists the rule kinds it takes beyond the generic ones (allow, refuse, ask); the list is
  empty in the first version. A rule of a kind the operation does not accept is refused when it is saved, naming both.
- **R5 Rules only narrow.** Sources combine with the strictest winning; an agent's rule never gives more than the person has, and the
  person's own data rules (a model's `access:` section) still apply underneath.
- **R6 A place to shape results.** The pipeline has a stage after the handler that gets the result with its closed output schema; the first version
  only lets it through, so masking and sample data are a stage's work later, not a change to every operation.
- **R7 One stored format with room for kinds.** The rules are data in one versioned format (an entry in `docs/formats.json`, open), each rule naming its
  kind, its source (channel, model provider or MCP client) and its operation or trait; a new kind is an addition to the format, not a new one.
- **R8 Every decision is explained.** A refusal names the rule, its kind and where it was set, and the audit records the same.

## Open designs

### What a reader with row and column rules sees of change requests and drafts

**What.** `change-request show` and `entity-draft show` give a request's or a draft's changes through the reader's rules: each change's values
through the column rules of its entity, and a change of an entity with row rules only when the reader can read the row it changes now; `withheld`
counts the rest (`docs/agent-tools.md`, "The Gateway's tools"). Two parts are left as they are for now and need a longer discussion:

- **Inserts.** An insert into an entity with row rules has no row yet, so it is withheld from everyone with row rules on that entity, whatever its
  values. Example: Ada reads East only; a request adds Z1 (East), and she does not see it. Bea, who reads East and West, does not see it either.
  One way: show an insert when its proposed values pass the reader's row rules (the rules evaluated on the proposed values, not on a stored row).
- **The Approvals page's route.** The store module's route for one change request (`GET /api/v1/models/{name}/requests/{id}`) and the management
  API's, which the console's Approvals page reads, give every change as proposed, with all its values. An approver may therefore see values their
  row and column rules forbid. One way: the route gives the same answer as the operation, and a person cannot approve a request with changes withheld
  from them.

**Why.** An approver should not approve values they may not read, and a reader with row rules should see the changes they could read once applied.
The session's view, a point for the discussion and not a decision: the Approvals route is a data-exposure gap today, since it shows an approver
values their rules do not let them read anywhere else.

**Open questions.**

- Are inserts shown by evaluating the row rules on the proposed values, and how does that work for a rule that reads other tables?
- Does the Approvals page move onto the operation's answer, and when (with the move of the Approvals page onto operations)?
- What may a person do with a request that has changes withheld from them: approve nothing, approve only what they see, or pass it to someone who
  sees it all?

### Deciding a change request as an operation

**What.** No operation approves or rejects a change request today; a person decides on the console's Approvals page, and the Store's own code
refuses an agent's decision. When the Approvals page moves onto operations, it gets an operation `change-request decide` (approve or reject, with a
note) that the pipeline refuses for every agent's call, so the refusal is said in one place. **Why:** the screen and the command line then call
the same operation, and the rule that an agent never decides stays in the pipeline. **Open questions:** which task moves the Approvals page onto
operations, and whether it is part of the design above.

### Large packages published by an agent

**What.** `package publish` takes at most 4 MiB of file content in one call; larger files are uploaded on the Runner's Packages screen and named
by their SHA-256. When an agent has to publish packages larger than a few MiB without a person, an operation `artifact upload` takes one file per
call, so the agent uploads a large package itself. **Open question:** when an agent needs it.

### Audit entries for calls that act on more than one object

An operation names one input as its entry's target; a second object goes into the details only where the operation lists it in `DetailInput`
(`group member-add` records the person as target and `group '<id>'` as detail). Other operations that touch more than one object record them
differently or not at all: `invite create` and the Gateway's `entity-draft` operations name more than one target input, and only the first becomes the
target. Open: one consistent, clear way for an entry to name every object a call acts on, so an auditor can find an entry from any of them, and
whether names are recorded beside ids.

### A need for the owner of a draft

A write, a commit or an abandon of someone else's draft is refused by the operation's handler with the reason `forbidden` (403, recorded as
`failed`). The owner, 2026-12-03, kept this "as built now, 'owner of the draft' need later": a need of a new kind, the owner of the draft, checked
by the decision point and recorded as `role`. Open: when, and whether it waits for roles to become sets of permissions (the open design below).

### A permissions model for people and agents, per environment and per model provider

**Later**: the owner wants the rest of the suite running first (2026-11-19); the first version meets R1 to R8 above so this needs no rework.

**What.** One model of who may do what, which both people and agents go through: **roles**, defined by the application (the five server roles today:
Viewer, Operator, Author, Approver, Admin; an app's own roles) and by the install's users (a role an administrator or an app's owner makes); **permissions**
that a role grants on operations; and **conditions** under which a permission holds or changes: the environment (the channel), and, for an agent, the
model provider or MCP client it runs through. Example: the role `support-analyst` may read `customers` in every channel; in `prod`, through a cloud
provider, its agent sees `email` masked and `notes` replaced with sample text; through the tenant's own model it sees both; a person in that role sees
both everywhere.

**Why.** Rules differ by operation: a read has column treatments (hide, null, mask, sample), a write has limits and approvals, a publish has targets
and channels, an action has its own parameters. A fixed list of rule kinds would either be too narrow for some operations or too loose for others. So
each operation declares the **kinds of rule it accepts** and their parameters (beside its schemas and traits), and the model checks a rule against the
operation it names; generic rules (allow, refuse, ask) apply to every operation.

**What it builds on and must stay consistent with.** The roles and assignments of the identity home (`Shared/src/DbDataKit.Identity`: roles on a server,
a project or an app, groups, external group mappings); the row and column rules of a model's `access:` section (`docs/serving-layer.md`, "Column rules":
hide, null, mask, by person and group); the prompting settings of `agent-policy/1` (the strictest of three layers); the first agent data rules of
`docs/agent-tools.md` ("Agent data rules", `AgentDataRuleStage`), which become one condition kind of this model; elevated actions (KNOWLEDGE's design: a permission held by the action, not the person).

**Open questions.**

- Where user-defined roles live: the identity home (one place for every server and app) or each server.
- Role-based access to a connection: which roles may use an external model connection to register MCP clients (until then every signed-in person
  may use every one; `docs/agent-tools.md`, "MCP clients").
- Whether a model's `access:` rules and these permissions are one format, or the model's rules stay and are referred to.
- Sample data as a result treatment: the data itself comes from SAMPLEDATA.
- Whether columns get a classification (personal, financial, free text) that rules can name instead of naming columns one by one.
- How a person sees what their agent will be allowed in each channel before running it (the console's "what each tool will ask" page, extended).
- Who sees which servers: whether a person invited to the console as a viewer finds the servers in the navigation and opens the screens their role
  on each server allows, or the servers stay an administrators' area and a viewer reaches what they hold only through the console's own pages
  (Views, Runs, Lineage). Today the console answers its list of servers (`GET /api/instances`) to an administrator only (a viewer gets 403), so a
  viewer's navigation lists no server; the Gateway's entries a viewer may use are shown only to a viewer who reaches its screens, which no console
  viewer does. `navigation-gateway.spec.ts` gives the viewer's page the administrator's list to prove the hiding. Which console roles see which
  servers, and whether a server's own roles for a person decide what they see there.
- What Home shows: today it lists nothing and says no server is paired even when servers are. What a person lands on (their waiting approvals,
  failed runs, recent projects), and whether there is one Home for everyone or one per role.

### A check before approval

An operation may have a check that changes nothing and runs before a person is asked to approve the call, listed with the operation (a second
handler). The console calls it on the server before it puts the request in the inbox, so nobody approves a call that could never run. Today the
Gateway's `mcp` module checks a dashboard or report draft before it asks, and the console's inbox does not: through the console, Ana approves
`dashboard_draft_on_edge_gateway` with a widget naming a field the model lacks, and only then reads why it failed.

### A console account and the identity home's person

The console relays a call as its own person, by the console's account id. A Gateway whose identity home does not know that person treats them as a
caller who reaches no data source: Ana, a console administrator who is not a person of the home, lists no semantic models and cannot save a draft
that names one. The console now signs people in through the home of the Gateway that joins it (`Shared/src/DbDataKit.Identity/README.md`, "How a console signs people in"), so the console's people are the home's people and Ana's agent reads what Ana reads on the Gateway.
The row and column rules are tested on the Gateway (`StoreAccessConformanceTests`, through its `mcp` module, as each person of the home, on SQL Server and PostgreSQL), and `AgentReadsOnGatewayTests` shows the console offers the same operations and relays them as the person. Once the link is settled, a task extends `AgentReadsOnGatewayTests` to read a row and a change request through the rules from the console's `/mcp`.

### MCP connections: how outside agents get in, and what they are offered

**What.** An administrator publishes **connections**, and each has its own address: `https://gateway/mcp/<connection>` on the Gateway and
`https://console/mcp/<connection>` on the console. A person adds the address to their agent (Claude Desktop, Cursor, Codex, an agent of their own); the
agent signs the person in through the identity home's browser sign-in (OAuth with PKCE, MCP's sign-in standard) and gets a token for that address
only. The administrator shares the addresses however they like. This replaces registering a client and pasting its token into the agent, and agents
get in the same way on the console and on the Gateway.

**A connection holds:**

- **Its model properties**, in the format of today's external model connections: the provider and whether the outside agent's model runs in the
  cloud or locally. The agent data rules match on them.
- **Who may use it**: roles (or groups mapped to roles), as "The first version of permissions" describes. The sign-in checks them, and a person who
  holds none is told so on the sign-in page, before any token exists. Removing the role, or the connection, stops the agent's next renewal.
- **How long a sign-in lasts** before the agent opens the sign-in page again (today's refresh tokens last 12 hours; a connection sets its own length,
  at most 365 days). An access token lasts 10 minutes, so access ends within 10 minutes of a removal.
- **What it offers**, one of:
  - **every operation the person may use** (the default, and what the `mcp` module offers today);
  - **a published agent's definition, run by the outside agent's own model**: the agent's tools and scopes are the only tools offered and the
    only data reached, its knowledge items are offered as resources with a search over them, its limits hold, and its instructions and skills
    are the MCP server's instructions and prompts. The definition's model slot is not used;
  - **published agents as tools** (`ask_<agent>`, below), alone or beside either of the above.

**A token names its connection.** The agent names the address it wants a token for (MCP's resource indicator), the home writes it into the token as
its audience, and the Gateway or console accepts the token only at that address: a token signed in for `/mcp/analysts-cloud` is refused at
`/mcp/analysts-local`. The agent's OAuth client id is not trusted for anything, so the home accepts any agent's sign-in (dynamic registration or a
public client); the connection is what the administrator controls.

**Example.** The administrator publishes `/mcp/order-entry`, bound to the published agent `order-entry`: it reads the `orders` and `customers` models,
writes `order` rows, and its knowledge holds the order rules. Its users are the role `order-desk`. Kim, who holds it, points Claude Desktop at the
address, signs in once, and her agent gets exactly those tools and that knowledge; asked to change a price list, it has no tool for it. Lee, who does
not hold `order-desk`, is refused at the sign-in.

**Which guardrails hold, and how firmly.** The tools offered, the data reached, the knowledge offered, the limits and the person's own roles and data
rules are enforced by the Gateway or the console. The instructions, skills and the focus they ask for are guidance the outside model follows in good
faith; agent products differ in how far they use MCP's instructions, prompts and resources, and the enforced guardrails do not depend on them. The
connection's model properties are what the person says by using that address: a person allowed a cloud and a local connection could point a cloud
agent at the local one, and an agent product cannot be proven genuine (a desktop agent's sign-in returns to the person's own machine, where any program
can send the same client id). So agent rules are guardrails for honest use; keeping data from a cloud model for certain is done with the person's
roles and data rules.

**`ask_<agent>`: a published agent as a tool.** The outside agent calls one tool with a question; our agent runs its own loop on its own model slot,
with its instructions, knowledge and tools, calling operations as the person, and returns an answer and a conversation id for follow-ups. Only the
answer reaches the outside model. The connection that offers the tool also holds the administrator's instructions for calling it:

- **before**: instructions added to the agent's own for every question through this connection (for example "answer about order status only; never
  give a customer's address");
- **after**: a review of the answer before it is returned, with its own instructions (for example "refuse an answer that contains an email address,
  a phone number or a price list"), run by the agent's model as a second step; an answer it refuses returns its sentence and nothing of the answer,
  and both are recorded.

The connection's data rules apply to the answer as well as the agent's own (the strictest wins): an agent on a local model that may read `finance`,
called through a cloud connection whose rules refuse `finance`, returns no `finance` data. In an app's assistant panel there is no connection, and only
the agent's own rules apply.

**One definition, three places.** The author writes an agent once (`agent/1`); it runs in an app's panel on our model, in a Runner task unattended,
and through a connection on the person's own model. AGENTS-4 builds the Gateway's side.

**The agent data rules on every server.** One `agent-policy.yml`, in today's format, holds the rules for the console, the Gateways and the Runners:
a rule's `match` may also name the kind of server (`server-kind: console | gateway | runner`) and a server or a server group (`server: edge-gateway`,
`server-group: edge`), so the Gateway's rules can be stricter than the console's, or the other way round, in the same file. The console sends each
managed server the policy with its connections, as it sends deploys, and each server applies the rules that match it. Settings that only make sense on
one side are added as they turn out to be needed. Example: `match: { server-kind: gateway, model-location: cloud }` with `actions: { finance: refuse }`
keeps `finance` from cloud agents on every Gateway, while the console's own agents keep their rules.

**Pasted tokens stay.** Registering an MCP client and giving its token to the agent (today's way on the console) stays beside the sign-in, as the
way an agent that cannot open a browser gets in; personal access tokens may later work the same way.

**The `ask_<agent>` review step** runs on the agent's own model slot.

**Screens.** Administrators build and publish connections on admin screens (with the Agents page's tab MCP clients and its card Agent data rules); what an end user
sees of an agent is a component an app renders (its assistant panel), not a screen of its own.

**The connection's format** is today's external model connection's (`connections/<name>.yml`, `provider: external`), extended with the keys a
connection needs (who may use it, the sign-in length, what it offers, the `ask_<agent>` instructions), or wrapping it if extending does not fit; the
same format serves the console and the Gateway. It stays one format with optional keys, not a second kind.

### Matching calls that belong to no channel

**What.** An operation that belongs to no channel (the console's users, servers, invitations) makes a call with no channel, and a rule whose
`match` names a channel does not apply to it (`docs/agent-tools.md`, "Agent data rules"). The owner wants to decide whether rules can reach such
calls in other ways too (2026-12-01: "with an open design item to decide if we should have wildcard matches, and/or other specific ways for
matching those types of server/service tool calls"). Example: an install refuses every agent's reads in `prod` with `match: { channel: prod }`;
an MCP client's `user list` still runs, and today the only rule that reaches it is one that names the kind of agent, the model provider or
`model-location`, in every channel at once.

**Open questions.**

- Whether `match` takes wildcards: `channel: "*"` for any channel, or a pattern on names.
- Whether there are keys for a server's or service's own operations: matching calls with no channel, or matching by the service (console,
  Workspace, Runner, Gateway) or by an operation's noun.
- How such keys combine with "every key of `match` must fit the call" and "the strictest rule wins".

### Batches of agent changes

**What.** An agent drafts its changes as one batch, which the person reviews and approves once. People use an agent for changes to people because
there are many of them and they do not want to make each by hand, and each such change waits for the person (`docs/agent-tools.md`, "The console's
MCP endpoint"). The owner (2026-12-01): "the real question is can the agent make these changes and associate them with a batch that can be
reviewed, modified, and approved or denied. And can the agent modify its batched changes because the first pass was "all users in group x", but
the second pass was "not bob though"".

- The agent drafts its changes as one batch: each line is one call of an operation with its input, and nothing runs while the batch is a draft.
- The agent can revise its own draft: add, remove or change lines.
- The person reviews the batch, can remove or edit lines, and approves or denies it as a whole.
- One approval covers the batch.

Examples:

- A new center of excellence is set up: Ana asks her agent to invite its forty members. The agent drafts one batch of forty `invite create` lines;
  Ana reviews it, removes a line for someone already in the console, and approves once.
- A team's responsibilities are removed for a separation of duties: Ana asks her agent to change the role of everyone in group X. The agent drafts
  one `user update` line per member ("all users in group X"); Ana says "not Bob though", and the agent revises its draft, removing Bob's line;
  Ana reviews the revised batch and approves it.

**What it builds on, to reuse or extend rather than repeat.**

- Views' staged batches (`docs/views.md`, "Batches of changes: stage, review once, submit as one"): changes are staged, reviewed once in one list
  where a line can be removed, and submitted as one transaction or one change request.
- The approval inbox and `IOperationApprovalQueue` (built; `Shared/src/DbDataKit.Operations/README.md`, "One path for every call", and the inbox on the Agents page): a step that waits for the person is put in their inbox and runs once when they
  approve it; a batch would be one entry there in place of one per call.
- The Store's change requests (`DbDataStore/README.md`, "Approval of changes"): a write that waits as a request that is approved or rejected whole,
  and that an agent never decides.

**Open questions.**

- When an approved batch runs: all or nothing (every line runs, or none does), or line by line, with each line's outcome reported.
- Whether the person can approve part of a batch (some lines approved, the rest denied), beside removing lines before approving.
- How long a draft lives, and who can see it: only the agent's person, or also other approvers.
- How a revised draft shows what changed since the person last reviewed it (lines added, removed or changed by the agent).
- Whether one batch can hold operations of several areas (users and connections) or of several servers (the console and a Runner).

### Approving several waiting requests at once

**What.** An alternative or a complement to batches, for requests that were not drafted as a batch: the person selects several waiting requests in
the inbox and approves or denies them in one action. The owner (2026-12-01): "possibly an alternative, or complimentary open design where a list of
unbatched requests can also be approved in bulk." Example: Ana's agent made twelve `user update` calls on the console's MCP endpoint, each waiting
in Ana's inbox; Ana selects the twelve and approves them with one click, or selects three of them and denies those.

**What it builds on.** The approval inbox and `IOperationApprovalQueue` (built; `Shared/src/DbDataKit.Operations/README.md`, "One path for every call", and the inbox on the Agents page), where each waiting request is approved or denied on its own
today; the same overlaps as [Batches of agent changes](#batches-of-agent-changes).

**Open questions.**

- How it relates to batches: whether it replaces them, sits beside them, or a selection of waiting requests can be turned into a batch.
- Whether some operations are excluded from approval in bulk and must still be approved one by one.
- What the audit records for each request approved this way (one entry per request, and whether it says it was approved in bulk with others).

### Sessions for outside agents

**What.** Whether MCP sessions are useful for outside agents and should be added. The console's MCP endpoint keeps no session, so a step the policy
asks about once per conversation or session asks every time over `/mcp` (`docs/agent-tools.md`, "The console's MCP endpoint"). With a session,
the endpoint would give an `Mcp-Session-Id` on `initialize` and keep it for the person and the client, and a yes to a step that asks once would
cover the same operation for the rest of that session. The owner (2026-12-01): "Yes, option 1, with an open design asking if agent sessions are
useful and should be added." Example: an outside agent edits three project settings in a row, and each waits in the person's inbox; with a session,
the person's yes to the first would cover the other two.

**Open questions.**

- Whether batches and approving several requests at once ([Batches of agent changes](#batches-of-agent-changes),
  [Approving several waiting requests at once](#approving-several-waiting-requests-at-once)) already remove the need.
- Where a session is kept: in memory, or in the console's state, so that a restart does not end it.
- How long a session lives.
- Whether the person can see and end their agents' sessions.
- What a session adds to the audit.

## Shared areas touched

`Shared/src/DbDataKit.Operations` (the operation, built), `Shared/src/DbDataKit.Agents` (data rules, MCP clients), `Shared/src/DbDataKit.Web` (the web adapter), the
console's controllers, the Gateway's `mcp` module, `docs/formats.json` (the data rules' format), `docs/ui-editors.md`, the goldens of MCP tools.
