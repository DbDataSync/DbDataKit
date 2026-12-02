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
  other objects and the first of those input properties the call gives in its details, and nothing else of the input. An operation may declare that an agent's call of it asks every time (`AsksEveryTime`). The pipeline records every agent's call, and a
  person's call unless the operation only reads definitions. The agent data rules' stage is `AgentDataRuleStage` (`DbDataKit.Agents`, below).
- **The console's first operations**: the Users screen's `user list`, `user update`, `user credential-remove`, `invite create` and `invite list`
  (`UserOperations` in `DbDataKit.Web`, `ConsoleOperations` lists the console's). `UsersController` and `InvitesController` call them as the
  signed-in person, the console's `golden/mcp-tools.txt` lists them after the commands, and `ConsoleOperationAudit` writes every recorded call
  into the install's audit with the target's value only, a person's click included; the console's audit trail leaves those routes out. `invite
  create` carries the trait `outward` and `user update` asks every time, so an agent's change to people waits for the person each time. The console's MCP endpoint offers them to an outside agent (below); the
  embedded agent does not call them yet (AGENTTOOLS-6).
- **The command surface** (`Shared/src/DbDataKit.Cli`): a `Noun`/`Verb` per command with a spec, a JSON Schema for its output, an effect class and
  traits. `ui mcp` (stdio) and the embedded agent's tools (`CommandTools.From`) are generated from it. These are command-line verbs, run in process.
- **Web controllers do not use the command surface.** They call host services (`KnowledgeController` → `ConsoleKnowledge`, `BacklogController` →
  `ConsoleBacklog`), which some verbs also call; an operation's input schema, permission check and approval rule are written separately for the API and for
  the command.
- **The console's embedded agent** (`ConsoleAgents`, `AgentsController`): tools are the console's own offline verbs that only read (7, in
  `DbDataKit/tests/DbDataKit.Server.Tests/golden/mcp-tools.txt`), run with **the console's authority, not the person's**; writes, `user`, `instance`,
  `server`, `runner`, `secret` are left out. `build-helper` (as the person, through the relay) is dead since the Build server went (AGENTTOOLS-8).
- **The console's MCP endpoint** (`POST /mcp`, `ConsoleMcp`, `docs/agent-tools.md`, "The console's MCP endpoint"): the console's operations as MCP
  tools over streamable HTTP (the transport `McpHttp` in `DbDataKit.Web`, which the Gateway's module also uses), signed in only with an MCP client's
  token, as the person through the client. The console's `OperationPipeline` is registered with `AgentDataRuleStage` and the install policy's
  prompting, read again on every call. A step that asks for the person's approval waits in their inbox (`IOperationApprovalQueue`: the call ends
  `pending` with the request's id) and runs once when they approve it there, as they are then; `approval status` tells the agent what came of it.
  The endpoint also offers the operations of every paired server: a server maps them with `MapServerOperations` (`DbDataKit.Web`, a listing and
  one route per operation under the management API), the console reads each server's listing through `ConsoleRelay.OperationsOfAsync` into
  `RelayedOperation`s named after the server (`package_publish_on_runner_east`, `ConsoleServerOperations`), runs an agent's call through its own
  pipeline with the person's roles on that server and its projects (the description lists the needs), and sends it with `ConsoleRelay.CallOperationAsync` as the person. The Workspace and the Gateway
  are the servers with operations (below); the Runner has none yet (AGENTTOOLS-9).
- **The Workspace's operations** (`WorkspaceOperations` in `DbDataKit.Authoring.Server`, `docs/agent-tools.md`, "The Workspace's tools"): `project
  list|create`, `workspace list|create|abandon|changes|commit|merge|check`, `file list|read|write|delete`, `build start|show`, over the same code as
  the management routes (a draft's events recorded by `WorkspaceManagement.Recorder` for both), every input naming its project first
  (`WorkspaceOperations.ProjectInput`). The Workspace maps them with `MapServerOperations` and records each call in `management-audit.log` as the
  person's (`ServerOperationAudit` in `DbDataKit.Web`); its golden lists them after the commands. `AgentAuthorsOnWorkspaceTests` (the console's
  servers suite): through `/mcp` an agent makes a build, a sync and a store project, a draft, writes, commits, checks and builds each as the person,
  each change waiting in the console's inbox, and a denied step changes nothing. Each operation that acts in a project needs a role in it. The
  screens' calls of a project's drafts (list, make, abandon), a draft's files, its commit and its check run the operations (`WorkspaceScreenRoutes`;
  the console's relay forwards them unchecked, `ServerProducts.WorkspaceOperationRoutes`); the screens' other calls are still management routes
  with their own role checks, and the command line's `project create|list` and `workspace list` are still commands on the server's directory.
- **MCP clients.** A person registers **MCP clients** (`McpClientsController`, `/api/agents/clients`; rows of the `agents` state
  module) through an **external model connection** (a `model-provider` connection with `provider: external` and its `locality`, read by
  `ModelProviderConnection` and listed on the Models tab; `McpClientConnections` in the console: every signed-in person may use every one, and
  removing one removes its clients and their tokens) and issues each a token; the token, as a bearer token, signs in as that person through that client (`IAgentClientCredentials`,
  `AgentClientClaims` in `DbDataKit.Web`) and reaches only `/mcp`, `/api/agents/whoami` and `/api/agents/outside/` (`docs/agent-tools.md`, "MCP clients").
  `AgentClientClaims.Caller` makes such a principal's operation caller an agent's call through the client, with the client's connection as
  `OperationCaller.ModelConnection`. The Agents page's outside-agent token is
  a token of the person's client of that name; its Basic sign-in (`AgentTokenCredentials`) is what a local `ui mcp --report-to` uses to record what
  it asked and ran.
- **The Gateway's operations** (`GatewayOperations` in `DbDataGateway.Server`, `docs/agent-tools.md`, "The Gateway's tools"): `semantic-model
  list|describe|query`, `view list|validate`, `dashboard draft`, `report draft`, `layout add`, `view pin`, `entity-model list|describe`, `entity-row
  list|write`, over the serving services and the group's store as the person (`GroupStoreApi`'s role-free paths; its routes keep their own role
  checks), so their home groups decide the data sources, row rules and column masks. The management API maps them with `MapServerOperations` and
  records each call in the state's audit (`ServerOperationAudit`); the Gateway's golden lists them after the commands. `AgentReadsOnGatewayTests`
  (the console's servers suite): through `/mcp` an agent reads and writes on a Gateway as the person, the write waiting in the console's inbox, and a
  rule that refuses data stops its query on the console, naming the rule.
- **The Gateway's `mcp` module** (`POST /mcp`, `docs/serving-layer.md`, "The mcp module"): as the signed-in person by an identity-home token; each
  tool runs one of the Gateway's operations under the module's own name (`query_semantic` runs `semantic-model query`) through the Gateway's
  pipeline, as an agent's call through the module (`McpTools.Via`); changes wait in the module's own inbox (`McpApprovals`), a draft is checked
  before it is put to a person, and an approval runs the operation through the pipeline again. The module reads no agent data rules.
- **Model providers** (`DbDataKit.Agents.Providers`, connection kind `model-provider`, `models/_slots.yml`); the agent loop, approvals by traits
  (`PromptingResolver`: the strictest of three layers), limits, context.
- **Data rules for agents** (`docs/agent-tools.md`, "Agent data rules"): the trait `reads-data`; `McpOptions.RefuseData` (drops every command
  that reads data from `ui mcp`); the install policy's `data-rules:`, a list of rules, each a `match` (`channel`, `agent: outside|built-in`,
  `model-provider`, `model-location`) and `actions` (`reads-data: allow|ask|refuse`), enforced for operations by `AgentDataRuleStage`, every
  applying rule read and the strictest winning; the earlier mapping form and the key `mcp-client` are refused naming the file; the Agents page writes
  its cloud setting as `match: { model-location: cloud }` and tenant only as `fallback: { cloud: refuse }`. `model-provider` and `model-location`
  match every agent through its connection (`OperationCaller.ModelConnection`): the built-in agent's model provider, or the external connection
  of an outside agent's MCP client. The console does not start while `agent-policy.yml` has an error; while the file does not read, the stage
  refuses every agent's call naming the file and its first error, and it refuses an agent's call whose connection's location cannot be read,
  naming the connection. The pipeline refuses an agent's call that names no model provider or MCP client (`Via`), as the kind `caller`. No
  masking or sample data for agents. The
  console's agent and `ui mcp` call commands, which do not read the rules.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| AGENTTOOLS-6 | The console's embedded agent on operations as the person, replacing the console-authority tools (no console-authority kind is kept; existing agent definitions keep working with the person's reach); the same tools as the console's MCP endpoint | none | M | `ConsoleAgentsTests`: the chat offers the same tools as the MCP endpoint for the same person; a viewer's agent cannot change anything; the console's `golden/mcp-tools.txt` lists the writes its agent can now reach |
| AGENTTOOLS-7 | Console operations, area by area (one task branch each; the console's own users and invitations are built, with the mark of an operation that stores roles, ordered target inputs, an agent's change to people asking every time, and their routes recorded by the operations instead of the console's audit trail): the identity home's administration through the relay (people, groups, role assignments, clients, group and attribute mappings, tokens, service accounts: `IdentityAdminApi`, called by the console's `IdentityHost` and the Gateway's management; the `identity` verbs of planning/CLI.md; `identity assign`, `identity map-group` marked as storing roles), servers (with the join tokens, whose role ceiling is stored with the same mark), connections and secrets references, delivery, releases, written as operations (`DbDataKit.Operations`); each operation names the input properties that identify what it acts on (its target, for example a note's id), and its audit entry records the first one the call gives, as the management API does; nothing else of the input is recorded; when an area calls operations, the console's audit trail stops recording its routes (`DbDataKit/README.md`, "The audit trail") | none | L | each area's controller calls its operations and its tests pass unchanged; each operation is in the console's golden of MCP tools; an audit entry of a console operation holds its target's value and no other input; in each area, a test sees a person's click on its screen recorded as one entry written by the operation and none by the trail, and a person's `reads-definitions` call not recorded while an agent's same call is; an operation that stores roles passes `OperationSurface.Audit` with the mark and is listed by `OperationSurface.RoleStoring` |
| AGENTTOOLS-8 | The rest of the Workspace's operations (the project's life from a draft to a build is built: "What exists today"): publishing a build of a project of every kind through the console's `/mcp` (the console's deploy, `POST /api/deploys`, becomes an operation of the delivery area of AGENTTOOLS-7, since the Workspace never calls a Runner or a Gateway; no Workspace action is written again as a console operation); preview (an app's built page, a Build draft's compile, lowered text, lineage and sample, a Sync draft's scripts, provisioning plan and Designer questions) and the other calls of the Workspace's screens as operations; the rest of the Workspace's screens calling the operations as they are built, with no role check of their own (the project list, a draft's changes, merge, history, move and push, builds, and the Build and Sync previews; "The first version of permissions"), the console's relay then forwarding each unchecked; the command line's `project create`, `project list` and `workspace list` calling them (planning/CLI.md: they become the operations' verbs, run on the server's directory as the machine's operator holding `admin`, so `project create <id>` becomes `project create --project <id>`, named in the release notes); the build-helper agent on a Workspace build project (`InstallBuildHelperAsync` through the Workspace's relay, its tools the Workspace's operations on one draft; the relay to the deleted Build server goes) | AGENTTOOLS-7 | L | `AgentAuthorsOnWorkspaceTests` also publishes the build of a build, a sync and a store project through `/mcp` as the person, the deploy waiting in the console's inbox; the Workspace's screens' tests pass unchanged on the operations; `WorkspaceServerTests` pass with the command line on the operations; `ConsoleAgentsTests`: the helper works on a Workspace build project and no code path names a Build server |
| AGENTTOOLS-9 | The Runner's and the Gateway's own operations (`DbDataKit.Operations`, used by their screens and command lines), offered on the console's `/mcp` by mapping them with `MapServerOperations`: packages, channels, runs; data sources, apps, semantic models. No server action is written again as a console operation; each server checks the person's roles | none | L | an MCP test through the console's `/mcp` publishes a package to `dev` and runs it, and adds a data source, each as the person, each change waiting in the console's inbox; the Runner's and the Gateway's `golden/mcp-tools.txt` list their operations |
| AGENTTOOLS-10 | The rest of the calls an end user's app makes on the Gateway, as the Gateway's operations offered as tools by its `mcp` module and the console (the module's tools are built as operations: "What exists today"): one row of an entity, its history and an as-of read, a model's drafts and change requests (the store module's routes, `GroupAppData`), and the semantic `explain` and `members` requests (`GroupAppSemantic`) | none | M | each is a line of the Gateway's `mcp-tools.txt`; `AgentReadsOnGatewayTests` reads one row and a change request through the console's `/mcp` as the person, through their row and column rules |
| AGENTTOOLS-11 | Screens: the agent data rule of a channel, a model provider and an MCP client; MCP client registration and tokens over `/api/agents/clients` (`docs/ui-editors.md` rows) | none | M | Playwright: register a client, set its rule to refuse, see the refusal in its record |
| AGENTTOOLS-13 | Remove `ui mcp` from every product (Build's own MCP server included) once the console's and the Gateway's MCP endpoints serve operations; with it `--ask`, `--report-to` and the console's `/api/agents/outside/` and the adapter of AGENTTOOLS-4 for the old token. `ui mcp` is simply removed: it is an unknown command, as any other, with no message naming a replacement, and its removal is noted in `docs/release-notes-pending.md` when it lands; voids `docs/agent-tools.md` ("Model Context Protocol: `ui mcp`", "Recording and asking in the console"), `DbDataBuild/docs/agents.md` (its MCP server), `McpServerTests`, `McpApprovalTests`, `McpReportTests` and Build's `McpServerTests`, each updated or deleted in the same pull request | none | M | `ui mcp` in each product is refused as an unknown command, as any other, and no test looks for a sentence naming a replacement; `docs/release-notes-pending.md` notes the removal; no code path starts a stdio MCP server; the goldens are of operations |
| AGENTTOOLS-12 | Docs: `docs/agent-tools.md` rewritten around the four cases, operations and data rules; `docs/architecture.md` says Control hosts the administrators' and authors' agent tools | AGENTTOOLS-6 | S | `check_doc_inputs.py` passes |
| AGENTTOOLS-18 | Remove the adapter of AGENTTOOLS-17: `Operation.Role` (the first need's role, kept so `OperationTests` reads it unchanged) and the routes of `WorkspaceApi` (`DbDataKit.Authoring`) that the Workspace answers with its operations, kept behind `WorkspaceApiOptions.HostRunsOperations` for `WorkspaceApiTests`; those tests read `Needs` and run on `WorkspaceScreenRoutes` | none | S | no code reads `Operation.Role` or names `HostRunsOperations`; `OperationTests` and `WorkspaceApiTests` pass on the needs and the operations |

## Needs from other subjects

- CLI: the order of the areas of AGENTTOOLS-7 to AGENTTOOLS-9 is the last part of "The commands" in planning/CLI.md, which also names the
  operation that replaces each command.
- AGENTS-4 builds on the Gateway's operations (`GatewayOperations`) and its `mcp` module; AUTHORING's tasks for the build-helper and for agents authoring through MCP moved into AGENTTOOLS-8.

## Proposed decisions

### AGENTTOOLS-P33: how a server's operation is named on the console's `/mcp` (default, awaiting the owner)

**Context.** The console offers every paired server's operations on its MCP endpoint beside its own (`docs/agent-tools.md`, "The console's MCP
endpoint"). Two servers can offer an operation of the same name (two Runners each have `package publish`), and the name is what the agent calls,
what the person reads in the inbox, what a refusal and the audit name, and what a prompting setting of `agent-policy.yml` names by tool.

**Scenario.** Ana's install has two Runners, `Runner East` and `Runner West`. She asks her agent to publish a package to `dev` on Runner East.

**Options.**

1. One tool per server and operation, the operation's tool name followed by `_on_` and the server's name in lower-case words (built as the
   default): the agent calls `package_publish_on_runner_east`; Ana's inbox shows `package publish on runner-east {...}`; the audit's verb is
   `package.publish.on.runner_east`. A prompting setting by tool name applies to one server. The list grows with each server, and renaming a
   server renames its tools.
2. One tool per operation with a required input `server` naming one of the paired servers that offer it: the agent calls `package_publish` with
   `{"server": "runner-east", ...}`. The list stays short and the tool name matches the server's own command, but two servers of different
   versions can list different schemas for the same name, and the server has to be read from the input for the inbox and the audit.
3. The server's name first: `runner_east__package_publish`. The same as option 1, grouped by server in a client's list.

**Recommendation.** Option 1: it is built, every place that shows the call says where it runs, and each tool has one schema.

### AGENTTOOLS-P34: what a server records of a call the console relays for an agent (default, awaiting the owner)

**Context.** The console applies the agent data rules, the person's approval and its audit, then sends the call to the server with the token a
relayed call of the person carries. The server runs it through its own pipeline as the person's own call: it checks the role and does not apply
the agent rules or ask again. When the servers record their operations' calls, as the console records its own, the server's
record shows the person, and only the console's audit shows that an agent made the call and through which MCP client. A refusal by the server (a
role the person does not hold there) is recorded on the console as `failed` with the server's sentence.

**Scenario.** Ana's agent, through the MCP client `claude-desktop`, publishes a package on Runner East; Ana approves it in the console's inbox. An
auditor later reads Runner East's record of that publish.

**Options.**

1. The server records Ana's own call (built as the default). The console's audit is the one record of the agent and its client.
2. The console's token says that an agent made the call and through which client, and the server records it as an agent's call made through the
   console. The server's pipeline then needs a new case: an agent's call whose rules and approval the console already applied.
3. As option 1, and the console sends the client's name with the call, which the server adds to its record's details only; its pipeline still
   treats the call as the person's.

**Recommendation.** Option 1 now, and option 3 when the servers record their operations' calls (AGENTTOOLS-8, AGENTTOOLS-9): the auditor sees the
agent on the server too, and the server still has one way to decide a call.

**As built on the Workspace.** The Workspace records an operation's call the way its pipeline records a person's own: changes, refusals and failures,
not a read of definitions. A call the console relays for an agent arrives as the person's, so the agent's reads leave no entry on the Workspace.
Example: Ana's agent reads `models/regions.yaml` and then writes it through `/mcp`; the console's audit has both calls through her client, and the
Workspace's `management-audit.log` has only `file.write` by Ana, with the path as its target. Option 3 would add the client's name to that line.

**As built on the Gateway.** The Gateway records the same way, in the audit of its state: Ana's agent's `entity_row_write_on_edge_gateway` is
an entry `entity-row.write` by Ana with the model as its target, and its `semantic_model_query_on_edge_gateway` leaves an entry too, since the
query reads data, without the client's name.

### AGENTTOOLS-P36: how fresh the console's list of a server's operations is (default, awaiting the owner)

**Context.** The console asks each paired server for its operations as itself and keeps each server's list for five minutes. A server that does
not answer keeps the tools it listed last; one that never answered has none. An operation the console cannot read is left out and logged.

**Scenario.** Runner East is upgraded and gains an operation `run cancel`. Ana's agent lists the tools a minute later. Later Runner East is down
for maintenance while the agent lists the tools again.

**Options.**

1. A five-minute list (built as the default): `run_cancel_on_runner_east` appears within five minutes of the upgrade; while the Runner is down
   its tools stay listed and a call fails with "Runner East did not answer."
2. Ask every server on every `tools/list`: always current, but one slow or down server delays every agent's list by up to the relay's two-minute
   wait.
3. As option 1, and the list is asked again at once when the console sees the server report another version or generation (it reads both when a
   server reports its status or joins again).

**Recommendation.** Option 1 now; option 3 if agents need a new operation as soon as a server is upgraded.

### AGENTTOOLS-P38: what happens to the MCP clients registered before clients had a connection (default, awaiting the owner)

**Context.** An MCP client is now registered through an external model connection, and the agent data rules match its calls through that
connection. The clients registered before this version name no connection. The suite is before its first release, so the upgrade keeps no
compatibility code (`docs/release-notes-pending.md` says what changed).

**Scenario.** Bob registered `cursor` last week and gave its token to Cursor. The console is upgraded, and the administrator adds the external
connection `outside-agents` afterwards.

**Options.**

1. The upgrade of the console's state removes every client registered before, with its tokens (built as the default). Cursor's next call gets
   401; Bob's client list is empty; he registers `cursor` again through `outside-agents` and gives Cursor the new token. A token made before
   clients existed, which belongs to no client, is kept as it was.
2. The clients are kept with no connection. Their tokens are refused with a message that names the client and says to register it again, and the
   client stays listed as "registered before connections" until its owner removes it. More code, kept only for an upgrade before the first
   release.
3. The clients are kept and moved to an external connection when there is exactly one; refused otherwise. Bob's Cursor keeps working when the
   administrator has added one connection, but the rules that hold for it change without Bob choosing the connection.

**Recommendation.** Option 1: nothing is released yet, the release notes say what to do, and no client ends up with rules its owner did not pick.

### AGENTTOOLS-P39: whether an external model connection must say its locality (default, awaiting the owner)

**Context.** The agent data rules match an outside agent on `model-location` through the `locality` of its client's connection. A provider
whose file leaves `locality` out is read as cloud, except `ollama`, which is local; `openai-compatible` must say it.

**Scenario.** An administrator saves `connections/outside-agents.yml` with `model_provider: { provider: external }` and no `locality`.

**Options.**

1. `locality` is required (built as the default): the save is refused with "`locality` is missing: say whether the model of the outside agents
   that connect through this connection runs in the cloud (`cloud`) or on your own machines (`local`)", naming the line.
2. It is read as `cloud` when left out, the stricter reading, as for most providers: the file saves, and a rule on `model-location: cloud`
   holds for its clients.

**Recommendation.** Option 1: the console cannot know where an outside agent's model runs, so the administrator says it once.

### AGENTTOOLS-P40: which external connection a client is registered through when the person names none (default, awaiting the owner)

**Context.** `POST /api/agents/clients` takes `connection`. The Agents page's "Connect an outside agent" makes a token for a client named as
the token, and registers that client when the person has none, and the page does not ask for a connection yet (the screens of clients are
AGENTTOOLS-11).

**Scenario.** Tess names her token `ui mcp` on the Agents page. The install has the external connections `outside-agents` and
`outside-agents-no-data`; another install has only `outside-agents`.

**Options.**

1. With one external connection, a request that names none uses it; with several, it is refused naming them (built as the default): with one
   connection Tess's client is registered through `outside-agents`; with two she reads "Name the external model connection the client 'ui mcp'
   connects through: you may use 'outside-agents', 'outside-agents-no-data'." The API takes `connection` in both cases.
2. A connection must always be named, by the API and by the page: the page gets a choice of connection now, before AGENTTOOLS-11.
3. With several, the first by name is used. Tess may get the rules of a connection she did not choose.

**Recommendation.** Option 1 until AGENTTOOLS-11 gives the page a choice of connection; then the page always sends one.

### AGENTTOOLS-P41: an external connection whose file stops reading, or is deleted by hand (default, awaiting the owner)

**Context.** Removing an external connection removes the clients registered through it and revokes their tokens. An administrator can also
delete the file in the console's folder by hand, or save it with an error, or change it to another provider.

**Scenario.** Tess's agent is connected through `outside-agents`. An administrator saves `connections/outside-agents.yml` with an error and
fixes it ten minutes later. On another day the administrator deletes the file by hand while the console runs.

**Options.**

1. Built as the default: while the file does not read, or is no longer an external connection, the clients' calls are refused (401) and the
   clients are kept; once it reads again their tokens work again. A file deleted by hand removes its clients and their tokens at the first call
   of one of them, with the same entry in the record as a removal on the screen; a connection of the same name added later does not bring them
   back.
2. Any time the console sees that a connection is not a usable external connection (deleted, broken or changed), it removes its clients. A typo
   saved by hand removes every client, and people register them again.
3. Only a removal through the console removes clients; a file deleted by hand only refuses their calls, and they come back if a file of that
   name returns.

**Recommendation.** Option 1: a mistake in the file is mended without people registering their clients again, and a deleted connection ends its
clients as a removal on the screen does.

### AGENTTOOLS-P42: the built-in agent's conversations while `agent-policy.yml` does not read (default, awaiting the owner)

**Context.** While the console runs, a policy file that does not read now stops every agent's call of an operation (`docs/agent-tools.md`,
"Agent data rules"). The built-in agent's conversations do not call operations yet (AGENTTOOLS-6): they call the console's commands, and they
read the same file for three things, each of which still reads a file with an error as no policy: the prompting minimums and the settings by
tool (`ConsoleAgents`), the limits per conversation, person and install, and `fallback: { cloud: refuse }` (`ConsoleModels`, which picks the
model a slot is bound to).

**Scenario.** Ana's install is tenant-only: `agent-policy.yml` has `fallback: { cloud: refuse }` and `limits: { person: { tokens: 200000 } }`.
An administrator saves the file by hand with a tab in it. Ana opens a chat with the built-in agent; its local model fails on the first turn.

**Options.**

1. Leave it as it is (built as the default): the chat runs as if there were no policy. The slot's list may fall through to a cloud provider,
   so the conversation is sent to it, and Ana's limit no longer holds. The Agents page shows the file's errors. AGENTTOOLS-6 later moves the
   chat's tools onto operations, which then stop, but the cloud fall-through and the limits stay as they are.
2. The built-in agent stops too: while the file does not read, a new chat and the next turn of a chat in progress are refused with the same
   sentence as an operation's (`agent-policy.yml does not read, and no agent's call runs until it is fixed: ...`), and no model is called.
   People's own work in the console is not affected.
3. As option 1, and only `ConsoleModels` reads such a file as tenant-only (no fall-through to a cloud provider): the stricter answer for the one
   setting that sends data out, the rest unchanged.

**Recommendation.** Option 2: it is the same answer as for an agent's operations, and a file that does not read never sends a conversation to a
cloud model. A small task in this subject, before or with AGENTTOOLS-6.

### AGENTTOOLS-P43: where and how the pipeline refuses an agent's call that names no model provider or MCP client (default, awaiting the owner)

**Context.** The pipeline refuses an agent's call whose `OperationCaller.Via` is empty (`docs/agent-tools.md`, "Agent data rules"). Such a
call comes only from code of ours that made the caller wrong, never from a person or an agent. Two things had to be chosen to build it: where in
the order of checks it comes, and how the refusal is reported.

**Scenario.** A host is changed and forgets to pass the MCP client's name; Tess, a viewer, has her agent call `user list` (which needs `admin`)
through it.

**Options.**

1. First, before the role, with a kind of its own, `caller` (built as the default): Tess's agent reads `'user list' is refused: this agent's
   call does not name its model provider or MCP client. Nothing ran.`; the web answers 403 with `{ "kind": "caller" }`, the command line exits
   with 1, and the audit records the call as refused with the outcome `caller`. The fault is named whatever else is wrong with the call.
2. After the role and the input, as a refusal of the kind `rule`: Tess's agent reads the role's sentence first (`'user list' needs the role
   'admin' ...`), and the missing client shows only on a call the role allows. No new kind for adapters and audit readers.
3. A fault: the pipeline throws, the web answers 500, and the audit records `fault` with the exception's type. The fault is loud in the logs,
   and the agent reads no sentence of ours.

**Recommendation.** Option 1: the fault is in our code, so it is named first and in its own kind, and the agent and the audit still read why.

### AGENTTOOLS-P46: the tool names of the Gateway's `mcp` module (default, awaiting the owner)

**Context.** The module's tools are the Gateway's operations, whose names put the noun first (`semantic-model query`, tool `semantic_model_query`).
The module offered its tools under other names before they were operations (`query_semantic`, `list_semantic_models`, `read_entity_rows`,
`write_entity_changes`; the dashboard tools already matched). The console offers the operations as `semantic_model_query_on_edge_gateway`.

**Scenario.** Lee's agent is set up against the Gateway's module in Claude Desktop and calls `query_semantic`. Ana's agent on the console calls
`semantic_model_query_on_edge_gateway` for the same query.

**Options.**

1. The module keeps its earlier tool names, each mapped to its operation (built as the default). Lee's agent works unchanged; the same operation
   has two tool names, one on the module and one on the console.
2. The module offers the operations' own tool names (`semantic_model_query`). One name for one operation everywhere; Lee's agent is told
   `There is no tool 'query_semantic'.` until its setup is changed, and the release notes say so.
3. Both names on the module for one release, then option 2.

**Recommendation.** Option 2 before the first stable release, since breaking changes are expected now and one name is easier to document; option 1
until the owner says so.

### AGENTTOOLS-P47: agent data rules on the Gateway's `mcp` module (default, awaiting the owner)

**Context.** The agent data rules are the console's `agent-policy.yml`, matched by channel, kind of agent and the model connection an MCP client is
registered through. The module's agents sign in with tokens of the Gateway's identity home, which name no MCP client and no connection, and the
Gateway has no policy file.

**Scenario.** An administrator wants no agent of the Gateway's end users to read rows of the `finance` data, while the people themselves keep
reading them on Flight SQL.

**Options.**

1. The module reads no agent data rules (built as the default): every operation runs for the agent as for the person, with the person's own access
   rules and column masks. An agent through the console is ruled by `agent-policy.yml`.
2. The Gateway reads a `data-rules:` list of the same form from its own configuration, matched by the service account or the home group of the
   token; the module's pipeline gets `AgentDataRuleStage` over it.
3. The console sends its `agent-policy.yml` to the Gateways it manages, as it sends deploys, and the module applies the rules that name no MCP
   client or connection (a channel, `agent: outside`).

**Recommendation.** Option 3: one policy file for the install, and the rules an administrator already wrote hold for the end users' agents too.

### AGENTTOOLS-P50: a draft that would be refused, through the console (default, awaiting the owner)

**Context.** The module checks a dashboard or report draft as it would be saved before it puts the request to a person, so nobody is asked to
approve a draft that could never be saved. The console's inbox does not know the Gateway's check: through the console the draft is checked when it
runs, after the person approved it.

**Scenario.** Ana's agent calls `dashboard_draft_on_edge_gateway` with a widget that names a field the model lacks.

**Options.**

1. As built: the request waits in Ana's inbox; when she approves it, the Gateway refuses the draft and `approval_status` says why.
2. An operation may have a check that runs before the approval (a second handler that changes nothing), listed with the operation, and the
   console calls it on the server before it queues the request.
3. The agent is told to call `view_validate_on_edge_gateway` first, and the console asks nothing more.

**Recommendation.** Option 2, so the console and the module put only drafts that could run to a person.

### AGENTTOOLS-P51: who a console person is on a Gateway whose identity home does not know them (default, awaiting the owner)

**Context.** The console relays a call as its own person, by the console's account id. The Gateway's semantic reads and documents need a person of
its identity home; the views screens already treat a console person the home does not know as a caller who reaches no data source.

**Scenario.** Ana is an administrator of the console and not a person of the Gateway's identity home. Her agent calls
`semantic_model_list_on_edge_gateway` and then `dashboard_draft_on_edge_gateway`.

**Options.**

1. As the views screens do (built as the default): the list is empty, and a draft is saved as a document of Ana's console name, which reaches no
   model, so a draft that names a model is refused.
2. The Gateway refuses every semantic read and document of a person its home does not know, with "Data is for the people and service accounts of
   the identity home.", as the module does.
3. The console's account and the home's person are linked (the home's person is found by the console account's verified address).

**Recommendation.** Option 3 once a console and a Gateway share people; option 1 until then.

### AGENTTOOLS-P52: who may call `project list` on the Workspace (default, awaiting the owner)

**Context.** The operation `project list` needs `viewer` on the whole Workspace. The Workspace's screen lists projects with its own route
(`GET /api/v1/projects`), which also lets in a person who holds a role in some projects only and lists those. That route is not on the operation yet
(AGENTTOOLS-8), because the two answer differently.

**Scenario.** Cy holds no role on the Workspace and is an author in the project `sales`. Cy opens the Workspace's projects screen, then asks an
agent for the projects with `project_list_on_workspace`.

**Options.**

1. As built (the default): the screen lists `sales`; the agent's call is refused, "'project list' needs the role 'viewer', and cy holds no role
   here. Nothing ran."
2. `project list` lets in any person with a role on the server or in a project, and lists only the projects they may view, as the screen does. The
   operation then decides in its handler which projects to show, which is a role check outside the decision point; it would need a new kind of
   need ("a role on the server or in any object of a kind").
3. As option 2, with the filter written as a result stage of the pipeline (the place R6 keeps for shaping results), so the handler lists every
   project and the stage drops those the caller may not view.

**Recommendation.** Option 3: Cy sees the same list on the screen and through the agent, and the decision stays in the pipeline.

### AGENTTOOLS-P53: what the audit records beside an operation's first object (default, awaiting the owner)

**Context.** The audit records the first object the needs name as the call's target and the other objects in its details. An operation also names
the input that says what it acts on (`TargetInput`, a file's path), which was the target before.

**Scenario.** Bo writes `models/orders.sql` in a draft of `sales`. An auditor reads `management-audit.log`.

**Options.**

1. As built (the default): the target is `sales`, and the details hold `path 'models/orders.sql'`, then any other objects. An operation with no
   object keeps the `TargetInput` value as its target.
2. The target is `sales`, and the path is not recorded: only objects are.
3. The target stays the path, and the project goes in the details.

**Recommendation.** Option 1: the auditor finds every call in a project by its target and still sees which file changed.

### AGENTTOOLS-P54: whether `admin` holds every role on the routes not on operations yet (default, awaiting the owner)

**Context.** The decision point lets `admin` satisfy every need. The routes that still check a role themselves use `ManagementAuthorization`, where
`admin` implies `operator` and `viewer` only (`ServerRoles.Close`), and the console's relay uses the same rule for them.

**Scenario.** Ada is an administrator of the Workspace with no other role. She merges a draft with `workspace_merge_on_workspace` through her agent,
then clicks Merge on the Workspace's screen.

**Options.**

1. As built (the default): the agent's merge runs; the screen's merge is refused until that route moves onto the operation (AGENTTOOLS-8).
2. `ServerRoles.Close` gives `admin` every role now, so every route agrees at once. Every server's role checks change with it, among them the role
   ceiling a console is joined with: a console allowed `admin` could then act as author and approver on that server.

**Recommendation.** Option 1, since the routes move onto operations in AGENTTOOLS-7 to AGENTTOOLS-9 and a ceiling of `admin` keeps its present
meaning until then.

### AGENTTOOLS-P55: how a refusal for another person's draft answers (default, awaiting the owner)

**Context.** A draft is its owner's: a write, a commit or an abandon of someone else's draft is refused by the operation's handler with "A
workspace is its owner's." It is not a role, so the decision point does not make it. A failure has a reason that sets the web answer.

**Scenario.** Bo, an author in `sales`, calls `file_write_on_workspace` on Ana's draft of `sales`.

**Options.**

1. As built (the default): the failure carries the reason `forbidden` (`OperationFailures.Forbidden`), and the web answer is 403, the same as the
   screen's route answered before; the audit records it as `failed`.
2. A need of a new kind, "the owner of the draft", checked by the decision point and recorded as `role`.
3. As before on the operations' endpoint: 422 for every failure without the reasons not found and conflict.

**Recommendation.** Option 1 now, and option 2 when roles become sets of permissions (the open design "A permissions model for people and agents").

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
  routes check with `ManagementAuthorization`, where `admin` holds `operator` and `viewer` only (AGENTTOOLS-P54).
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
