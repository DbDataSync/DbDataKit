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
  not offered to an agent (AGENTTOOLS-P119). A release's approval still checks `admin` on each item's target inside the release store, since no need
  names another server yet. The consent page of an authorization-code connection stays two routes of the screen.
- **The console's delivery** (`DeliveryOperations` in `DbDataKit.Server`, `docs/agent-tools.md`, "The console's delivery"): `delivery show`, `delivery-channel test`, `message list|show|requeue`, `alert list|set` and `subscription list|create|update|remove|pause|resume|run|runs`. A person's own messages and subscriptions and everyone's are separate operations: `message list-all`, `message show-any`, `subscription list-all`, `subscription create-for` and the `-any` forms of a subscription's changes need `admin`, and the others compare the subscriber or owner with the person in the handler (AGENTTOOLS-P120). `DeliveryController` runs them as the signed-in person, choosing the operation by the person's console role; the trail leaves its routes to the operations. A failure may carry a short code beside its message (`OperationFailedException.Code`, answered as `{error, code}` by `OperationActions`; AGENTTOOLS-P121), which the page reads.
- **The console's knowledge operations** (`KnowledgeOperations`, `docs/agent-tools.md`, "The console's knowledge"): `knowledge check|orphans|context`,
  each needing `viewer`; the Knowledge page's Check tab and context preview call them, and the console's golden lists them.
- **The identity home's operations** (`IdentityOperations` in `DbDataKit.Identity`, `docs/agent-tools.md`, "The identity home's tools"): `person
  list|invite|disable|enable`, `group list|create|remove|member-add|member-remove`, `role-assignment list|set|remove`, `app-client
  list|register|remove`, `group-mapping list|set|remove`, `attribute-mapping list|add|remove`, `access-token list|revoke`, `service-account
  list|create|remove|token-create`, each needing `admin`; `role-assignment set`, `group-mapping set` and their lists are marked as storing roles. The
  admin API's routes (`IdentityAdminApi`, the Identity home screen's calls) run them through the host's pipeline and check no role. `group
  member-add|member-remove` name the person as their target and the group in the entry's details (`Operation.DetailInput`). `dbdatakit identity
  run` and a Gateway with `identity` on map them with `MapServerOperations` and record each change and refusal (`management-audit.log`, the Gateway's
  state audit in place of its own record of identity changes), so the console offers them as `<operation>_on_<home>`; the console's golden lists
  them after its own. `AgentAdministersIdentityHomeTests`: an agent makes a group through `/mcp`, waiting in the inbox. The `identity` verbs of
  planning/CLI.md are still commands on the home's state (CLI-5).
- **The command surface** (`Shared/src/DbDataKit.Cli`): a `Noun`/`Verb` per command with a spec, a JSON Schema for its output, an effect class and
  traits. An agent's tools made of commands (`CommandTools.From`, which the console's built-in agent no longer uses) are generated from it
  (`OfferedCommands`). These are command-line verbs, run in process. No program has `ui mcp`: it is an unknown command, and no code starts a
  stdio MCP server.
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
  publish API, `RunnerControl`, the run store). The Runner maps them with `MapServerOperations` and records each call in `management-audit.log`;
  its slot bindings (`binding set|remove`), its instances' labels (`label list|set`, sharing `RunnerGroupApi.SetLabels` with the route), its lineage (`lineage show`, a closed `LineageView` from `DbDataKit.Lineage`), its publishing settings (`setting show|set`: `require_signatures`, `require_trial_run`) and its posture choices (`posture list|choose|revoke`, sharing `RunnerPublishApi.ChoosePosture` with the route); its golden lists only them. The person reaches the publish API and the audit's actor through `RunnerOperationCallers`, delegates made from the
  call's token, because the shared publish API still decides an owner's scope with the token's roles itself; the rest of AGENTTOOLS-9 removes those checks.
- **The Gateway's data sources as operations** (`GatewayAdminOperations` in `DbDataGateway.Server.Management`, `docs/agent-tools.md`, "The Gateway's
  tools"): `data-source list|show|write|remove|test`, over `GatewayDataSources` through a delegate made from the call's token, mapped beside the Gateway's
  own operations and the identity home's, and left out of the `mcp` module. `AgentOperatesRunnerAndGatewayTests` (the console's servers suite):
  through `/mcp` an agent publishes the sample package to `dev`, runs its task and reads the run, and adds a data source, each change approved in the
  console's inbox.
- **The Gateway's publishing operations** (`GatewayPublishOperations`, `docs/agent-tools.md`, "The Gateway's tools"): `semantic-model definitions|definition|publish|rollback|remove`, `app list|show|publish|rollback|remove`, `app-instance list|save|remove`, `mask-key show|rotate`, `data-source schema|adopt` and `lineage show`, over the management API's own handlers (`GatewayManagement.HandleAsync`) through a delegate made from the call's token (`GatewayManagementRequest`), so a publish is checked and recorded as the screen's is; the handlers keep their role checks until the rest of AGENTTOOLS-9 removes them (AGENTTOOLS-P123).
- **The Workspace's operations** (`WorkspaceOperations` in `DbDataKit.Authoring.Server`, `docs/agent-tools.md`, "The Workspace's tools"): `project
  list|create`, `workspace list|create|abandon|changes|commit|merge|check`, `file list|read|write|delete`, `build start|show`, over the same code as
  the management routes (a draft's events recorded by `WorkspaceManagement.Recorder` for both), every input naming its project first
  (`WorkspaceOperations.ProjectInput`). The Workspace maps them with `MapServerOperations` and records each call in `management-audit.log` as the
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
  the module as each person of the home, through their row and column rules, on SQL Server and PostgreSQL (AGENTTOOLS-P95).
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
| AGENTTOOLS-7 | The rest of the console's operations (the console's own users and invitations, the identity home's administration, the console's servers with their join tokens, the releases, the connections of outside systems and the Delivery page are built: "What exists today"): the deploys (`DeploysController`, `POST /api/deploys`), the copy of a connection between servers (`POST /api/connections/copy`) and the state connections (`StateConnectionsController`, the state wizard), written as operations (`DbDataKit.Operations`) that the routes call, each naming its target input; and the console's approval of an agent's `task run` of a task that declares `ddl`, which shows the task's statements and signs them, as the Workspace's Runs tab does, so the Runner then starts the task (today the Runner refuses it: `docs/agent-tools.md`, "The Runner's tools"). The deploys and the copy answer a refusal with data the screens read (a deploy's `steps`, `adopt` and `deploy`; a copy's diagnostics, notes and `current_version`), so they wait for a failure that carries data (AGENTTOOLS-P118, option 2); saving a state connection takes a password, so it waits for secret inputs (AGENTTOOLS-P119, option 2); the copy also calls a second server as the person, which a call run later from the inbox must do too | none | L | each area's controller calls its operations and its tests pass unchanged; each operation is in the console's golden of MCP tools; an audit entry of a console operation holds its target's value and no other input; in each area, a test sees a person's click on its screen recorded as one entry written by the operation and none by the trail, and a person's `reads-definitions` call not recorded while an agent's same call is; an agent's `task run` of a `ddl` task approved on the console runs on the Runner in `AgentOperatesRunnerAndGatewayTests` |
| AGENTTOOLS-8 | The rest of the Workspace's operations (the project's life from a draft to a build is built: "What exists today"): publishing a build of a project of every kind through the console's `/mcp` (the console's deploy, `POST /api/deploys`, becomes an operation of the delivery area of AGENTTOOLS-7, since the Workspace never calls a Runner or a Gateway; no Workspace action is written again as a console operation); preview (an app's built page, a Build draft's compile, lowered text, lineage and sample, a Sync draft's scripts, provisioning plan and Designer questions); Build's `project model update` and `project update` as operations whose finding carries an open question (a column's type that cannot be inferred), which the Workspace's screen or the agent's person answers, and the operation runs again with the answer (today the engine stops on the question with a finding, and the caller gives an answers file or `acceptInferred: true`) and the other calls of the Workspace's screens as operations; the rest of the Workspace's screens calling the operations as they are built, with no role check of their own (the project list, a draft's changes, merge, history, move and push, builds, and the Build and Sync previews; "The first version of permissions"), the console's relay then forwarding each unchecked; the command line's `project create`, `project list` and `workspace list` calling them (planning/CLI.md: they become the operations' verbs, run on the server's directory as the machine's operator holding `admin`, so `project create <id>` becomes `project create --project <id>`, named in the release notes); the build-helper agent on a Workspace build project (`InstallBuildHelperAsync` through the Workspace's relay, its tools the Workspace's operations on one draft; the relay to the deleted Build server goes) | AGENTTOOLS-7 | L | `AgentAuthorsOnWorkspaceTests` also publishes the build of a build, a sync and a store project through `/mcp` as the person, the deploy waiting in the console's inbox; the Workspace's screens' tests pass unchanged on the operations; `WorkspaceServerTests` pass with the command line on the operations; `ConsoleAgentsTests`: the helper works on a Workspace build project and no code path names a Build server |
| AGENTTOOLS-9 | The rest of the Runner's and the Gateway's own operations (the Runner's packages, channels, tasks, runs, slot bindings, settings, posture choices, labels and lineage, and the Gateway's data sources with their test, schema and adopt, semantic models' definitions, apps and their instances, the mask key and lineage are built: "What exists today"): the Gateway's access rules and `access explain` (`GatewayAccessManagement`: a viewer is answered about themselves only, an administrator about anyone, so each is two operations) and its views' export (`GatewayExportManagement`). Then the Runner's and the Gateway's screens and command lines call the operations, with no role check of their own, and the role checks inside `RunnerPublishApi`'s shared caller, `GatewayDataSources` and the management API's handlers the Gateway's publishing operations call go, so the operations call that code directly instead of through `RunnerOperationCallers`, `GatewayDataSourceCall` and `GatewayManagementRequest`. No server action is written again as a console operation | none | L | an MCP test through the console's `/mcp` publishes an app and a semantic model to a Gateway and binds a package's slot on a Runner, each as the person, each change waiting in the console's inbox; the Runner's and the Gateway's screens' tests pass unchanged on the operations; `OperationSurface.Audit` passes for operations that call the publish API, the data sources and the management handlers directly |
| AGENTTOOLS-12 | Docs: `docs/agent-tools.md` rewritten around the four cases, operations and data rules; `docs/architecture.md` says Control hosts the administrators' and authors' agent tools | none | S | `check_doc_inputs.py` passes |
| AGENTTOOLS-23 | The other services' configuration files kept in git as the console's are (the console's are built: `DbDataKit/README.md`, "Configuration history"): which services' files, and on which screen their history is, are still to be planned | none | M | a test on each service changes a file through its API and sees a commit with its author; a hand edit shows as uncommitted; reverting a commit restores the file |
| AGENTTOOLS-26 | A failure reason for "another server failed": `OperationFailures.Upstream`, answered 502 on the web and recorded as `failed`, used by every operation that calls another server (`server link`, `server join` and the others). Example: Ana links `runner-1` with `gateway-1` while `gateway-1` is stopped, and the console answers 502 with "runner-1 could not pair with gateway-1: no answer" | none | S | a web endpoint test answers 502 for `Upstream`; the console's tests of `server link` and `server join` with a server that does not answer get 502 and a `failed` entry; in CI |
| AGENTTOOLS-27 | `project list` on the Workspace lets in a person with a role on the server or in any project, and a result stage of the pipeline (R6) drops the projects the caller may not view, so the screen and an agent's `project_list_on_workspace` list the same projects. Example: Cy holds no role on the Workspace and is an author in `sales`; both list `sales` | none | M | an operation test and a console relay test: Cy's call lists `sales` only, a caller with no role anywhere is refused; in CI |
| AGENTTOOLS-33 | Remove the command tools: once AGENTTOOLS-7 to AGENTTOOLS-9 have made operations of the last commands an agent uses, the rule of which commands an agent is offered (`Shared/src/DbDataKit.Cli/OfferedCommands.cs`), `McpOptions` and what serves the rule (`CommandTools.From`, the command tools of `AgentCatalog.Of`, `CommandSurface.Golden`) go, with the command lines of the goldens of MCP tools | AGENTTOOLS-7, AGENTTOOLS-8, AGENTTOOLS-9 | S | no code path offers a command to an agent; the goldens list operations only; the agents' tests pass; in CI |

## Needs from other subjects

- CLI: the order of the areas of AGENTTOOLS-7 to AGENTTOOLS-9 is the last part of "The commands" in planning/CLI.md, which also names the
  operation that replaces each command.
- AGENTS-4 builds on the Gateway's operations (`GatewayOperations`) and its `mcp` module; AUTHORING's tasks for the build-helper and for agents authoring through MCP moved into AGENTTOOLS-8.

## Proposed decisions

### AGENTTOOLS-P88: what the console's command line counts in an agent's budget (default, awaiting the owner)

**Context.** `dbdatakit knowledge check` reports each agent's fixed part (instructions, skills and the description of its tools) against its
budget. The command line runs without the console's services, so it knows no operation and counts no operation tool.

**Scenario.** The agent `people` names `user update` and `invite create`. The running console counts their descriptions in the agent's fixed part;
`dbdatakit knowledge check` on the same directory reports a smaller fixed part and passes a budget the console would warn about.

**Options.**

1. As built (the default): the command line counts no operation tools.
2. The command line counts the console's own operations (they need no running service to be described) and says that a server's are left out.

**Recommendation.** Option 2: the console's own operations are known without a running console.

### AGENTTOOLS-P90: `change-request list` does not say whether the caller may decide (default, awaiting the owner)

**Context.** The store module's route answers `can_decide` beside each list of change requests. The operation leaves it out: working it out
is a role check in the handler, which the audit of operations refuses. It gives `decision_needs` instead ("an administrator", "an author or an
administrator").

**Scenario.** Bo, an author, lists the change requests of `territories` through his agent. The answer says `decision_needs: an administrator`,
and nothing says that Bo himself may not decide.

**Options.**

1. As built (the default): `decision_needs` only.
2. A result stage that adds `can_decide` from the caller's roles, outside the handler.
3. Wait for roles to become permissions, and add a need of the kind "may decide".

**Recommendation.** Option 2: the screens need the answer, and a result stage keeps the handler free of role checks.

### AGENTTOOLS-P95: testing the row and column rules through the console's `/mcp` (awaiting the owner)

**Context.** The task that brought the Gateway's rows and change requests to agents asked for `AgentReadsOnGatewayTests` to read a row and a change request through the console's `/mcp`
as the person, through their row and column rules. The console relays a call by its own account id. A Gateway refuses master data to anyone who
is not a person of its identity home ("Master data is for the people and service accounts of the identity home."), and nothing links a console
account to a home person yet (Open designs, "A console account and the identity home's person").

**Scenario.** Ana, a console administrator, reads `territories` row E1 through her agent. The console relays the call; the Gateway does not know
Ana as a home person and gives her no rows, whatever the rules say.

**Options.**

1. Accept the test as split: the Gateway's `StoreAccessConformanceTests` reads one row and a change request through the `mcp` module as each
   person of the home, on SQL Server and PostgreSQL, through their row and column rules; `AgentReadsOnGatewayTests` shows the console offers the
   same operations and relays them as the person.
2. A new task links a console account to the home's person by the account's verified address, as the open design says, and then extends
   `AgentReadsOnGatewayTests` through the rules.

**Recommendation.** Option 2 as its own task, after the owner settles the open design; option 1 meanwhile.

### AGENTTOOLS-P113: how long the console keeps asking a server that does not list its operations (default, awaiting the owner)

**Context.** The console lists every paired server's operations when it starts, and a server's again when it is paired or joins, so `agent check`
knows them before any call. A server that does not answer is asked again after 2, 5, 15, 60 and 300 seconds, and then not again until an agent's
call needs the list or the console restarts. A server paired with `dbdatakit server pair` on the console's machine while the console runs is
written to `instances.yaml` by another process, so the running console lists it only at that next call or restart.

**Scenario.** Ana restarts the console while the Workspace is down for an upgrade that takes ten minutes. The five tries fail. Until someone talks
to an agent or calls `/mcp`, the definition that names `file write on workspace` fails `agent check` with "not a tool".

**Options.**

1. As built (the default): five tries, then the list waits for a call or a restart.
2. Keep trying every five minutes for as long as a server has never answered since the start.
3. Also watch `instances.yaml`, so a pairing by another process is listed at once.

**Recommendation.** Option 2: a check that passes or fails by when a server came back is confusing, and a try every five minutes costs nothing.

### AGENTTOOLS-P114: `knowledge orphans` with no catalog of what exists (default, awaiting the owner)

**Context.** `knowledge orphans` says which knowledge items have lost all their subjects. That needs the catalog of what exists
(`knowledge-subjects.json`, made by the Knowledge page's subjects tab). The operation fails without it, as `dbdatakit knowledge orphans` does.

**Scenario.** A new install has knowledge items and no catalog yet. Vic's agent calls `knowledge_orphans` and gets the error "This console has no
catalog of what exists ... so no subject can be said to be gone."

**Options.**

1. As built (the default): an error that says how to make the catalog.
2. An empty list with `catalog: false`, so an agent reads "nothing is orphaned, and nothing could be checked" without an error.

**Recommendation.** Option 1: an empty list reads as "nothing is wrong", which is not known.

### AGENTTOOLS-P115: an evaluation case's `fixtures` replace the texts that went with the task (default, awaiting the owner)

**Context.** In `evaluation/1`, `fixtures` were named texts added to the task the agent is given. `evaluation/2` uses `fixtures` for what each
tool returns, by the tool's name, and refuses a format-1 case naming its file and saying to move the texts into `task`.

**Scenario.** Ana's case `revenue.yml` has `fixtures: { note: Use the Sales model. }`. After the upgrade, the Agents page shows the case as not
read, with the message to move `note` into `task`; she does, adds `semantic_model_query_on_edge_gateway:` with the rows it should return, and
writes `evaluation: 2`.

**Options.**

1. As built (the default): `fixtures` are the tools' answers; the texts go into `task`.
2. Keep `fixtures` for the texts and add a key `tools:` for the answers; a format-1 case still reads.

**Recommendation.** Option 1: one key for what goes with the case, and the texts were only ever words of the task.

### AGENTTOOLS-P116: a fixture answers every call of its tool, whatever the arguments (default, awaiting the owner)

**Context.** A case gives one fixture per tool. The console returns it for every call of that tool, and does not compare the arguments the agent
passed.

**Scenario.** A case of `people-helper` gives `user_list` the people Ana and Bo. The agent calls `user_list` twice, once with a filter it
invented; both calls get Ana and Bo, and nothing in the case checks the filter.

**Options.**

1. As built (the default): one answer per tool.
2. A fixture may be a list of `{ when: <arguments>, returns: <answer> }`, the first whose `when` the arguments contain answering; a call no
   entry matches fails the case like a tool with no fixture.

**Recommendation.** Option 1 now, option 2 when a case needs it: most cases check which tools are called and what the answer says.

### AGENTTOOLS-P117: an agent's memories during an evaluation (default, awaiting the owner)

**Context.** During an evaluation the agent's operations are answered from the case's fixtures. Its other tools are the console's own and still
run: its skills, the check of a view in its answer, its subagents (whose operations are answered too) and, when its definition turns memories on,
the memory tools, which write and read memories as the person `evaluation`.

**Scenario.** `people-helper` keeps memories. A case's run remembers "Bo prefers short answers" as the person `evaluation`; the next run of the
set reads it back, so the second run's result depends on the first.

**Options.**

1. As built (the default): memory tools run, as the person `evaluation`.
2. An evaluation gives the agent no memory tools and no memories.
3. Each run starts with no memories and forgets what it wrote when it ends.

**Recommendation.** Option 3: a case can still test that the agent remembers within a run, and runs stay independent.

### AGENTTOOLS-P118: a connection file with errors is a call that succeeded (default, awaiting the owner)

**Context.** `connection write` saves a file that reads. When the file has errors it saves nothing and answers `saved: false` with the problems and
their lines, so the Connections screen shows each on its line (422, as before). The pipeline counts that as a call that went through.

**Scenario.** Ana saves `crm.yml` with a key typed into the file. The screen shows the error on line 7; the install's audit holds
`connection.write crm ok`.

**Options.**

1. As built (the default): `saved: false` and the diagnostics in the output; the entry says `ok`.
2. A failure that carries the diagnostics (a field of `OperationFailedException` that the web adapter answers with and MCP returns), so the entry
   says `failed`. It changes the Operations library and its adapters, which this task does not change, so it would be a task of its own.

**Recommendation.** Option 2, as its own task: the audit then says what happened, and the Gateway's `data-source write` can use it too.

### AGENTTOOLS-P119: an agent is not offered the console's steps that take a secret (default, awaiting the owner)

**Context.** Typing a secret into the secret store (`connection secret-set`) and pasting a webhook address to split (`connection webhook-split`) are
operations the Connections screen runs as the person. An agent's call that waits for its person keeps its input in the inbox
(`IOperationApprovalQueue`), and the inbox shows it, so a secret given to an agent would be kept and shown there.

**Scenario.** Bo tells his agent the new key of `crm`. The console offers the agent no tool for it, and the agent tells Bo to type it on the
Connections screen.

**Options.**

1. As built (the default): the two operations are left out of the console's tools; the screen runs them through the pipeline.
2. An operation marks the input properties that are secrets; the inbox keeps and shows them masked and the approved call takes the value from the
   pending request, never from a log; the two operations are then offered, asking every time. It changes the Operations library and the approval
   queue, which this task does not change, so it would be a task of its own.

**Recommendation.** Option 2, as its own task, so an agent can rotate a key its person gives it.

### AGENTTOOLS-P120: a person's own messages and subscriptions and everyone's are separate operations (default, awaiting the owner)

**Context.** The Delivery page shows an administrator everyone's messages and subscriptions and anyone else their own. As operations, a need names a
role and never "the role, or the owner": a check of the role inside the handler would fail `OperationSurface.Audit`.

**Scenario.** Bo, a viewer, asks his agent to pause his weekly sales report: the agent calls `subscription_pause` and the console pauses it, since Bo
is its subscriber. He asks it to pause Ana's: `subscription_pause` answers that it is not his, and `subscription_pause_any` is refused, since it needs
`admin`. Ana's agent lists everyone's with `subscription_list_all`.

**Options.**

1. As built (the default): two operations each, a person's own (`subscription list`, `message show`, `subscription pause`, ...) needing `viewer`
   with the subscriber or owner compared with the person in the handler, and everyone's (`-all`, `-any`, `create-for`) needing `admin`; the page's
   routes pick the operation by the person's console role.
2. One operation each with a need on the subscription as an object (an owner's role on it), so the pipeline decides. It needs subscriptions to be
   objects that hold roles, a change to the delivery store, so it would be a task of its own.

**Recommendation.** Option 1: an agent's tool list says plainly what it may do on others' subscriptions, and the store does not change.

### AGENTTOOLS-P121: a failure carries a short code beside its message (default, awaiting the owner)

**Context.** The Delivery page reads a code in an error answer (`not_bound`, `stale`, `not_parked`, ...) to show the right hint. A refusal of an
operation had only a reason (not found, conflict, forbidden) and a message.

**Scenario.** Ana requeues a message that was already sent again. The page gets `409 {error: "...", code: "not_parked"}` as before, and an agent's
`message_requeue` gets the same message; the code is in the HTTP answer only.

**Options.**

1. As built (the default): `OperationFailedException.Code`, carried by the pipeline's error and answered by `OperationActions` as `{error, code}`; MCP
   answers the message only.
2. No code: the controller maps each message back to a code. It keeps the Operations library as it was, but ties the page to the wording.

**Recommendation.** Option 1. It is a part of AGENTTOOLS-P118's option 2 (a failure that carries data): when that is built, the code moves into it.

### AGENTTOOLS-P122: `subscription create` names the subscription beside the request (default, awaiting the owner)

**Context.** An operation that changes something names the input that says what it acts on, and its audit entry records that value. A new
subscription has no id until it is made; the request it subscribes to is a JSON object, which the entry never records.

**Scenario.** Bo's agent subscribes him to the sales dashboard with `name: "Weekly sales"`. The audit holds `subscription.create Weekly sales` with
Bo as the actor.

**Options.**

1. As built (the default): an optional `name` beside the request, the target input; the page sends the name it shows.
2. The entry records the dashboard or report the request names. It needs a target taken from inside the request, which `TargetInput` does not do.

**Recommendation.** Option 1: the name is what the person sees on the page and in the audit.

### AGENTTOOLS-P123: the Gateway's publishing operations run the management API's handlers (default, awaiting the owner)

**Context.** Publishing a semantic model or an app, the mask key, a data source's schema and adopt and lineage are management routes whose handlers
check the caller's role and write the audit's details themselves. Written again as operations, a publish could be checked and recorded differently
from the screen's.

**Scenario.** Ana's agent publishes the app `notes`: `app_publish_on_edge_gateway` waits in her inbox; approved, the Gateway runs the same handler as
the Apps screen, as her, and its answer becomes the operation's typed output.

**Options.**

1. As built (the default): the operations call `GatewayManagement.HandleAsync` through a delegate made from the call's token
   (`GatewayManagementRequest`) and read its JSON answer into closed types; the handlers keep their role checks until the screens call the operations
   and the checks go (the rest of AGENTTOOLS-9), as the data sources did.
2. Move each handler's code into a service the route and the operation share first. It is the same end state, reached area by area, with more
   change in this task.

**Recommendation.** Option 1, adapter first: the screens' tests stay unchanged, and the delegate goes when the checks do.

### AGENTTOOLS-P124: `label list` and `label set` act on the Runner that answers when no instance is named (default, awaiting the owner)

**Context.** A Runner's group shares one state; each instance has its labels, and the route names the instance in its path.

**Scenario.** Ana's agent calls `label_set_on_plant` with `labels: ["gpu"]` and no instance: the Runner the console reaches as `plant` gets the
label. With `instance: "plant-2"` the other instance does, and an unknown instance answers not found.

**Options.**

1. As built (the default): `instance` is optional and defaults to the instance that answers the call.
2. `instance` is required, so an agent always says which.

**Recommendation.** Option 1: a Runner alone, the usual case, needs no instance id.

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

### Old tokens with no MCP client

**What.** A token made before MCP clients existed has no client and signs in nowhere; the release note says to make a new one. If the old rows are
found to confuse the MCP clients tab, the console deletes such tokens at its start and records that it did. **Open question:** whether anyone
finds them confusing.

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

### The address a configuration commit names its author by

A commit of the console's configuration names its author by the display name and `<person id>@dbdatakit.console` (`DbDataKit/README.md`,
"Configuration history"). The owner, 2026-12-03, kept this as built "with an open follow up for p78 to discuss using UPN/email as an option".
Open: whether a person's UPN or email address can be used instead, when they have one, and what that means for a repository copied elsewhere.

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

### Which command-line verbs an agent is offered

Each service's MCP tools today include every verb of its command line, because the first MCP servers offered the command router verb by verb. The
console's list starts with `bundle_show`, `knowledge_check`, `service_status`, `service_check` and `service_unit`: install and maintenance commands
for whoever runs the console's machine, some of which mean little to an agent (`service_unit` prints a service definition file). Operations written
with `DbDataKit.Operations` (`user_update`, `invite_create`) are written for people and agents alike. Tool names stay the operation's noun and verb,
so a rule, an approval and an audit entry name the same thing a person sees on the command line.

Open questions:

- Which verbs of each service's command line an agent is offered, and which stay on the command line only (the console's install and maintenance
  commands are the first candidates).
- Whether a verb an agent needs later becomes an operation, or the command router keeps offering verbs as tools.
- Whether the tool goldens keep listing every verb, or only what an agent is offered.

### A check before approval

An operation may have a check that changes nothing and runs before a person is asked to approve the call, listed with the operation (a second
handler). The console calls it on the server before it puts the request in the inbox, so nobody approves a call that could never run. Today the
Gateway's `mcp` module checks a dashboard or report draft before it asks, and the console's inbox does not: through the console, Ana approves
`dashboard_draft_on_edge_gateway` with a widget naming a field the model lacks, and only then reads why it failed.

### A console account and the identity home's person

The console relays a call as its own person, by the console's account id. A Gateway whose identity home does not know that person treats them as a
caller who reaches no data source: Ana, a console administrator who is not a person of the home, lists no semantic models and cannot save a draft
that names one. Once a console and a Gateway share people, the console's account and the home's person are linked (the home's person found by the
console account's verified address), and Ana's agent reads what Ana reads on the Gateway.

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
