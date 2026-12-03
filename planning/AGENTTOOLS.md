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
- **The identity home's operations** (`IdentityOperations` in `DbDataKit.Identity`, `docs/agent-tools.md`, "The identity home's tools"): `person
  list|invite|disable|enable`, `group list|create|remove|member-add|member-remove`, `role-assignment list|set|remove`, `app-client
  list|register|remove`, `group-mapping list|set|remove`, `attribute-mapping list|add|remove`, `access-token list|revoke`, `service-account
  list|create|remove|token-create`, each needing `admin`; `role-assignment set`, `group-mapping set` and their lists are marked as storing roles. The
  admin API's routes (`IdentityAdminApi`, the Identity home screen's calls) run them through the host's pipeline and check no role. `dbdatakit identity
  run` and a Gateway with `identity` on map them with `MapServerOperations` and record each change and refusal (`management-audit.log`, the Gateway's
  state audit in place of its own record of identity changes), so the console offers them as `<operation>_on_<home>`; the console's golden lists
  them after its own. `AgentAdministersIdentityHomeTests`: an agent makes a group through `/mcp`, waiting in the inbox. The `identity` verbs of
  planning/CLI.md are still commands on the home's state (CLI-5).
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
  `AgentClientClaims` in `DbDataKit.Web`) and reaches only `/mcp`, `/api/agents/whoami` and `/api/agents/outside/` (`docs/agent-tools.md`, "MCP clients").
  `AgentClientClaims.Caller` makes such a principal's operation caller an agent's call through the client, with the client's connection as
  `OperationCaller.ModelConnection`. The Agents page's outside-agent token is
  a token of the person's client of that name; its Basic sign-in (`AgentTokenCredentials`) is what a local `ui mcp --report-to` uses to record what
  it asked and ran.
- **The Gateway's operations** (`GatewayOperations` in `DbDataGateway.Server`, `docs/agent-tools.md`, "The Gateway's tools"): `semantic-model
  list|describe|query`, `view list|validate`, `dashboard draft`, `report draft`, `layout add`, `view pin`, `entity-model list|describe`, `entity-row
  list|write`, over the serving services and the group's store as the person (`GroupStoreApi`'s role-free paths; its routes keep their own role
  checks), so their home groups decide the data sources, row rules and column masks. The management API maps them with `MapServerOperations` and
  records each call in the state's audit (`ServerOperationAudit`, an agent's MCP client in the details); the Gateway's golden lists them after the commands. `AgentReadsOnGatewayTests`
  (the console's servers suite): through `/mcp` an agent reads and writes on a Gateway as the person, the write waiting in the console's inbox, and a
  rule that refuses data stops its query on the console, naming the rule.
- **The Gateway's `mcp` module** (`POST /mcp`, `docs/serving-layer.md`, "The mcp module"): as the signed-in person by an identity-home token; each
  tool runs one of the Gateway's operations under the operation's own tool name (`semantic_model_query` runs `semantic-model query`) through the Gateway's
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
| AGENTTOOLS-7 | Console operations, area by area (one task branch each; the console's own users and invitations, the identity home's administration and the console's servers with their join tokens are built: "What exists today"): connections and secrets references, delivery, releases, written as operations (`DbDataKit.Operations`); each operation names the input properties that identify what it acts on (its target, for example a note's id), and its audit entry records the first one the call gives, as the management API does; nothing else of the input is recorded; when an area calls operations, the console's audit trail stops recording its routes (`DbDataKit/README.md`, "The audit trail") | none | L | each area's controller calls its operations and its tests pass unchanged; each operation is in the console's golden of MCP tools; an audit entry of a console operation holds its target's value and no other input; in each area, a test sees a person's click on its screen recorded as one entry written by the operation and none by the trail, and a person's `reads-definitions` call not recorded while an agent's same call is; an operation that stores roles passes `OperationSurface.Audit` with the mark and is listed by `OperationSurface.RoleStoring` |
| AGENTTOOLS-8 | The rest of the Workspace's operations (the project's life from a draft to a build is built: "What exists today"): publishing a build of a project of every kind through the console's `/mcp` (the console's deploy, `POST /api/deploys`, becomes an operation of the delivery area of AGENTTOOLS-7, since the Workspace never calls a Runner or a Gateway; no Workspace action is written again as a console operation); preview (an app's built page, a Build draft's compile, lowered text, lineage and sample, a Sync draft's scripts, provisioning plan and Designer questions) and the other calls of the Workspace's screens as operations; the rest of the Workspace's screens calling the operations as they are built, with no role check of their own (the project list, a draft's changes, merge, history, move and push, builds, and the Build and Sync previews; "The first version of permissions"), the console's relay then forwarding each unchecked; the command line's `project create`, `project list` and `workspace list` calling them (planning/CLI.md: they become the operations' verbs, run on the server's directory as the machine's operator holding `admin`, so `project create <id>` becomes `project create --project <id>`, named in the release notes); the build-helper agent on a Workspace build project (`InstallBuildHelperAsync` through the Workspace's relay, its tools the Workspace's operations on one draft; the relay to the deleted Build server goes) | AGENTTOOLS-7 | L | `AgentAuthorsOnWorkspaceTests` also publishes the build of a build, a sync and a store project through `/mcp` as the person, the deploy waiting in the console's inbox; the Workspace's screens' tests pass unchanged on the operations; `WorkspaceServerTests` pass with the command line on the operations; `ConsoleAgentsTests`: the helper works on a Workspace build project and no code path names a Build server |
| AGENTTOOLS-9 | The Runner's and the Gateway's own operations (`DbDataKit.Operations`, used by their screens and command lines), offered on the console's `/mcp` by mapping them with `MapServerOperations`: packages, channels, runs; data sources, apps, semantic models. No server action is written again as a console operation; each server checks the person's roles | none | L | an MCP test through the console's `/mcp` publishes a package to `dev` and runs it, and adds a data source, each as the person, each change waiting in the console's inbox; the Runner's and the Gateway's `golden/mcp-tools.txt` list their operations |
| AGENTTOOLS-10 | The rest of the calls an end user's app makes on the Gateway, as the Gateway's operations offered as tools by its `mcp` module and the console (the module's tools are built as operations: "What exists today"): one row of an entity, its history and an as-of read, a model's drafts and change requests (the store module's routes, `GroupAppData`), and the semantic `explain` and `members` requests (`GroupAppSemantic`) | none | M | each is a line of the Gateway's `mcp-tools.txt`; `AgentReadsOnGatewayTests` reads one row and a change request through the console's `/mcp` as the person, through their row and column rules |
| AGENTTOOLS-13 | Remove `ui mcp` from every product (Build's own MCP server included) once the console's and the Gateway's MCP endpoints serve operations; with it `--ask`, `--report-to` and the console's `/api/agents/outside/` and the adapter of AGENTTOOLS-4 for the old token. `ui mcp` is simply removed: it is an unknown command, as any other, with no message naming a replacement, and its removal is noted in `docs/release-notes-pending.md` when it lands; voids `docs/agent-tools.md` ("Model Context Protocol: `ui mcp`", "Recording and asking in the console"), `DbDataBuild/docs/agents.md` (its MCP server), `McpServerTests`, `McpApprovalTests`, `McpReportTests` and Build's `McpServerTests`, each updated or deleted in the same pull request | none | M | `ui mcp` in each product is refused as an unknown command, as any other, and no test looks for a sentence naming a replacement; `docs/release-notes-pending.md` notes the removal; no code path starts a stdio MCP server; the goldens are of operations |
| AGENTTOOLS-12 | Docs: `docs/agent-tools.md` rewritten around the four cases, operations and data rules; `docs/architecture.md` says Control hosts the administrators' and authors' agent tools | AGENTTOOLS-6 | S | `check_doc_inputs.py` passes |
| AGENTTOOLS-23 | The other services' configuration files kept in git as the console's are (the console's are built: `DbDataKit/README.md`, "Configuration history"): which services' files, and on which screen their history is, are still to be planned | none | M | a test on each service changes a file through its API and sees a commit with its author; a hand edit shows as uncommitted; reverting a commit restores the file |

## Needs from other subjects

- CLI: the order of the areas of AGENTTOOLS-7 to AGENTTOOLS-9 is the last part of "The commands" in planning/CLI.md, which also names the
  operation that replaces each command.
- AGENTS-4 builds on the Gateway's operations (`GatewayOperations`) and its `mcp` module; AUTHORING's tasks for the build-helper and for agents authoring through MCP moved into AGENTTOOLS-8.

## Proposed decisions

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

### AGENTTOOLS-P56: how the console tells a server the MCP client of a relayed call (default, awaiting the owner)

**Context.** The console sends the name of an outside agent's MCP client with each call it relays to a server, and the server adds
`MCP client '<name>'` to the details of its audit entry. The server reads the name for its record only.

**Scenario.** Ana's agent, through her client `Cursor – laptop`, writes a file on the Workspace. Another day a console of an older version, or a
bug, sends a name the server cannot read: blank, or with a line break, or 300 characters long.

**Options.**

1. A header beside the console's token, `X-DbData-Mcp-Client`, with the name escaped as a URI component (built as the default). The Workspace's
   entry says `MCP client 'Cursor – laptop'`. A blank name or one with a control character is recorded as `MCP client '(unreadable)'`; a longer
   name is cut at 100 characters, the longest name a console registers. Anyone who holds the person's token for the call could send another name
   with it, and could already make any call the token allows.
2. A claim in the signed token the console issues for the call: only the console can set it, but the token's format changes and every server reads
   the new claim.

**Recommendation.** Option 1: the name only describes the call, the token already carries the trust, and the token's format stays as it is.

### AGENTTOOLS-P57: what a server records of a call the built-in agent relays (default, awaiting the owner)

**Context.** Only an outside agent's calls reach a server's operations today. When the console's built-in agent calls them (AGENTTOOLS-6), the
console sends no client's name: the call goes through a model provider, not an MCP client.

**Scenario.** Ana asks the console's chat, running on the model provider `claude-prod`, to write a file on the Workspace, and approves it.

**Options.**

1. The Workspace records Ana's own call, with nothing in its details about the agent (built as the default). The console's audit names the
   built-in agent and its model provider.
2. The console sends the model provider too, and the details say `built-in agent on 'claude-prod'`.

**Recommendation.** Option 2 when AGENTTOOLS-6 lands, so an auditor of the server sees every agent's call the same way.

### AGENTTOOLS-P59: the names of the identity home's operations and what each records as its target (default, awaiting the owner)

**Context.** The identity home's administration is a set of operations, offered on the console's `/mcp` as `<noun>_<verb>_on_<home>`. planning/CLI.md
names the commands they replace `identity user-list`, `identity assign`, `identity map-group`, `identity client-list`, `identity token-create` and so
on. An operation's noun is the thing it acts on, and its audit entry records the first input it names as its target.

**Scenario.** Ana's agent gives the group `Analysts` the role `author` on the Workspace, then adds Bo to it.

**Options.**

1. As built (the default): the nouns are the things, `person`, `group`, `role-assignment`, `app-client`, `group-mapping`, `attribute-mapping`,
   `access-token`, `service-account`; giving roles again replaces them, so the verb is `set` (`role_assignment_set_on_identity_home`,
   `group_mapping_set_on_identity_home`), and a service account's token is `service-account token-create`. The targets: the person or the group
   given roles (`role-assignment set`), the external group (`group-mapping set`), the attribute (`attribute-mapping add`), the group then the person
   (`group member-add`), a name for what is made, an id for what is removed. Ana's two calls are recorded with the targets `<Analysts' id>` and
   `<Analysts' id>`; Bo's id is not in the entry.
2. The command line's words: `identity user-list`, `identity assign`, as one noun `identity` with verbs. Shorter to map from the commands; the tools
   read `identity_assign_on_identity_home`, and every operation has the same noun.
3. As option 1, with the person as the target of `group member-add` and `member-remove`, so an auditor finds Bo's entries by his id.

**Recommendation.** Option 1, or option 3 if an auditor looks for a person's entries more often than a group's.

### AGENTTOOLS-P60: how the identity home's admin API answers a failure and a field it does not take (default, awaiting the owner)

**Context.** The admin API's routes (`/api/v1/identity/...`, the Identity home screen's calls) now run the operations. The operations' own endpoint
answers a failure without a reason with 422, and refuses an input property the schema does not list. Before, the admin API answered every failure
with 400 and ignored a body's other fields.

**Scenario.** The screen sends `POST attribute-mappings` with the attribute `Not A Name` and, from an older form, a field `note`.

**Options.**

1. As built (the default): the route keeps the admin API's answers. The bad name answers 400 with the home's sentence; `note` is left out of the
   call; `POST /api/v1/operations/attribute-mapping/add` with the same body answers 400 for `note` and 422 for the name.
2. The route answers as the operations' endpoint does: 422 for the name and 400 naming `note`. The screens and their tests change to read 422.

**Recommendation.** Option 1 while the screens read 400; option 2 when the screens call the operations' endpoint directly.

### AGENTTOOLS-P61: which of an agent's changes to the identity home ask every time (default, awaiting the owner)

**Context.** An agent's change to people asks the person every time (`user update` on the console). For the identity home, the operations that ask
every time had to be chosen; the others ask as their traits say, which on `/mcp` is also every time, since the endpoint keeps no session, but once
per conversation for the built-in agent (AGENTTOOLS-6).

**Scenario.** In one conversation with the built-in agent, Ana asks for three groups to be made, then for Bo to be added to each.

**Options.**

1. As built (the default): asking every time are `person disable` and `enable`, `group member-add` and `member-remove`, `role-assignment set`,
   `group-mapping set`, `attribute-mapping add` and `service-account create`; the removals ask every time through `deletes`, and `person invite`,
   `app-client register` and `service-account token-create` through `outward`. `group create` asks once: Ana approves the first group and the other
   two are made; she approves each of the three additions of Bo.
2. Every change of the identity home asks every time, `group create` included: Ana approves six steps.

**Recommendation.** Option 1: making an empty group gives nobody anything; putting a person in it does.

### AGENTTOOLS-P62: an operation that stores roles may turn them into names and back (default, awaiting the owner)

**Context.** The audit of operations reports a handler that calls `ServerRoles` as checking a role itself. An operation marked as storing roles
keeps them as names (`"operator,author"`) and reads them back: `role-assignment set` parses the roles it is given, and `role-assignment list` shows
them as names, through `ServerRoles.TryParse` and `ServerRoles.Names`.

**Scenario.** A later change makes `role-assignment set` refuse to give `admin` unless the caller holds it, with `ServerRoles.Allows`.

**Options.**

1. As built (the default): for a marked operation alone the audit allows `ServerRoles.Names` and `ServerRoles.TryParse`, and still reports every
   other call of `ServerRoles` (`Allows`, `Close`, `Lower`), `ManagementAuthorization`, `IsInRole` and a read of `OperationCaller.Roles`. The later
   change fails the audit: `its handler checks a role itself (calls ServerRoles.Allows)`.
2. The conversions move out of `ServerRoles` into a type of their own that the audit does not read; the mark then only allows the type `ServerRole`.

**Recommendation.** Option 1: the audit names the two calls it allows, and the type keeps one place for roles.

### AGENTTOOLS-P63: where the identity home's operations are listed in a golden file (default, awaiting the owner)

**Context.** Each program's golden file lists the tools it offers to agents. The identity home's operations live in `DbDataKit.Identity` and run on
`dbdatakit identity run` and on a Gateway with `identity` on.

**Scenario.** A change adds `group rename` to the home's operations.

**Options.**

1. As built (the default): the console's golden (`DbDataKit/tests/DbDataKit.Server.Tests/golden/mcp-tools.txt`, the `dbdatakit` program's)
   lists them after the console's own, and the review of `group rename` shows it there. The Gateway's golden lists the Gateway's own operations only,
   though a Gateway with `identity` on also offers the home's.
2. The Gateway's golden lists them too, after its own, so its file says everything a Gateway may offer.

**Recommendation.** Option 1: one implementation has one line in one file.

### AGENTTOOLS-P71: what the rule set on an MCP client's card applies to (default, awaiting the owner)

**Context.** The agent data rules match a call by its model provider (the external model connection an outside agent comes through), by `agent:
outside` and by channel; no rule names a client. The tab MCP clients of the Agents page lets an administrator set, on a client's card, what a call
that reads data gets. The card writes the rule `match: { agent: outside, model-provider: <the client's connection> }` in `agent-policy.yml`.

**Scenario.** Ana registers `claude-desktop` and Bo registers `cursor`, both through the connection `outside-agents`. An administrator opens
Ana's card and sets its rule to refuse.

**Options.**

1. As built (the default): the rule is the connection's, so Bo's `cursor` is refused data too; the card says "Every outside agent through
   `outside-agents`", and only administrators see the control, since the policy is theirs to save.
2. A rule names a client (a new `match` key, `mcp-client: <id>`), so only `claude-desktop` is refused. The policy then holds per-person rows, and
   a removed client leaves a rule behind.
3. No rule on the card: the card only lists the rules that hold, and the rule is set on the policy tab.

**Recommendation.** Option 1: a connection is what an administrator publishes for a group of agents, and a rule per client would undo the
change that made rules match the connection.

### AGENTTOOLS-P72: where the MCP clients screen is (default, awaiting the owner)

**Context.** A person registers clients, issues and revokes their tokens and removes them on a screen of the console.

**Scenario.** Ana wants to connect Claude Desktop to the console. She opens the Agents page.

**Options.**

1. As built (the default): a tab **MCP clients** of the Agents page, beside Approvals, Record and Models; the token form "Connect an outside
   agent" on the Approvals tab stays and also asks for the connection.
2. A page of its own under the person's account menu, since a client and its tokens are the person's, like their passkeys.
3. The tab, and the token form on the Approvals tab removed, so there is one place to make a token.

**Recommendation.** Option 3: one place to register a client and make its token, on the page where the outside agents' approvals and record
already are.

### AGENTTOOLS-P73: what the servers' operations record as their target (default, awaiting the owner)

**Context.** An operation's audit entry records the value of the first input that names its target, and nothing else of the input. Two
operations of the servers area are given no id: `server pair` gets an address and a pairing code, and `join-token create` gets a product, a
role ceiling and a group. The id (the server's, the token's) exists only once the call has run.

**Scenario.** Ana pairs `https://runner.example:7840` on the Servers screen; the Runner's id is `runner-1`. She then makes a join token for a
Gateway on the Add a server screen; its id is `jt-0f3a9c...`.

**Options.**

1. As built (the default): the target is the input. The audit holds `server.pair` with `https://runner.example:7840` and `join_token.create`
   with `gateway`. A report that follows one server reads its pairing by address and its later entries by id.
2. The target is taken from the result when the call ran: `runner-1` and `jt-0f3a9c...`; a call that failed or was refused keeps the input's
   value. The pipeline then reads the output for the audit, which it does for no other operation.

**Recommendation.** Option 2 for these two: the id is what every later entry about the same server or token names.

### AGENTTOOLS-P74: whether a refused call's audit entry names its target (default, awaiting the owner)

**Context.** The decision point refuses a call that lacks a role before the input is read. The users' operations record such a refusal with
no target, and the servers' do the same.

**Scenario.** Vic, a viewer, presses Forget on the server `runner-1`. The audit holds `server.forget`, refused, by Vic.

**Options.**

1. As built (the default): the entry has no target. The auditor sees that Vic tried to forget a server, not which one.
2. The pipeline reads the target input for the record before it decides, and the entry names `runner-1`. A refused call's input is then read
   by code that runs before the decision, and only the one value named as the target is kept.

**Recommendation.** Option 2: an auditor asks which server Vic tried to forget, and the value is the one the entry would record anyway.

### AGENTTOOLS-P75: how a server's failure is answered when the console relays `server link` or `server join` (default, awaiting the owner)

**Context.** Linking a Runner with a Gateway and joining an instance to a group are calls the console makes to the servers. Before they were
operations, a server's refusal or a server that did not answer was answered 502. An operation's failure has a reason (not found, conflict,
forbidden) and no status of its own, so it is answered 400.

**Scenario.** Ana links `runner-1` with `gateway-1` while `gateway-1` is stopped. The screen shows "runner-1 could not pair with gateway-1:
no answer".

**Options.**

1. As built (the default): 400 with that sentence, as any other failure of an operation.
2. A failure reason for "another server failed" (`OperationFailures.Upstream`), answered 502 on the web and recorded as `failed`, for every
   operation that calls another server.

**Recommendation.** Option 2: a script that retries on 502 keeps working, and an agent reads the same sentence either way.

### AGENTTOOLS-P76: which of an agent's server operations ask every time, and which count as deletes (default, awaiting the owner)

**Context.** An agent's change asks its person according to the operation's traits and the policy's minimums; an operation can also ask every
time whatever the policy says. Pairing hands the console's signing key to another machine.

**Scenario.** Ana's agent, through her client, calls `server_forget` on `runner-1`, then `join_token_create` for a Runner.

**Options.**

1. As built (the default): `server confirm`, `server pair`, `server join`, `server forget` and `join-token create` ask every time, whatever
   the policy; `server forget` and `server reject` count as deletes (the trait `deletes`), and `join-token cancel` as a delete too; `server
   link` asks as the policy says for a change.
2. As option 1, with `server forget` asking as the policy says for a delete instead of every time.

**Recommendation.** Option 1: forgetting a server ends its screens and calls through the console for everyone, which is the kind of change a
person should see each time.

### AGENTTOOLS-P77: what the console commits when it acts on a connection file deleted by hand (default, awaiting the owner)

**Context.** An MCP client is a row of the console's state, not a file. When a connection's file is deleted on the machine, the console removes
the clients registered through it at the next call of one of them. The file's deletion is a change made by hand, which waits as uncommitted.

**Scenario.** An operator deletes `connections/outside-agents.yml` on the machine. The next call of Ana's client `claude-desktop`, which was
registered through it, is refused, and the client is removed.

**Options.**

1. As built (the default): the console commits the deletion in its own name, "Remove the connection 'outside-agents': its file was deleted on
   the machine, and its MCP clients with it", so the history shows when and why the clients went.
2. The console commits nothing; the deletion stays uncommitted until an administrator commits it, and the history does not say when the
   clients were removed (the agents' record does).

**Recommendation.** Option 1: the task asks that a change the console makes on its own be a commit, and the removal follows from the deletion.

### AGENTTOOLS-P78: the address a configuration commit names its author by (default, awaiting the owner)

**Context.** A git commit has an author's name and address. The console's people have an id and a display name; some have no email address.

**Scenario.** Two people named Ana Silva change connections. A git client shows the console's history.

**Options.**

1. As built (the default): the name is the display name and the address `<person id>@dbdatakit.console`, so two people of one name are told
   apart and the history screen shows the name; the console's own commits are `the console <console@dbdatakit.console>`.
2. The person's email address when they have one, the id form otherwise.

**Recommendation.** Option 1: the id never changes, and an email address in the repository would be copied wherever the repository goes.

### AGENTTOOLS-P79: which files of the console's directory are kept in git (default, awaiting the owner)

**Context.** The console's directory holds its configuration files, its state, its certificate, its secret store and the knowledge projects
(`knowledge/`, `install-knowledge/`), which may be git repositories of their own.

**Scenario.** An administrator looks for a change to the install's knowledge in the configuration history.

**Options.**

1. As built (the default): the repository keeps `connections/`, `agents/`, `skills/`, `agent-policy.yml` and `bindings.yml`; the console's
   `.gitignore` leaves everything else out, the knowledge projects included. Their history is their own.
2. The knowledge projects are kept too, as files of this repository; one that is a repository of its own would then have to stop being one.

**Recommendation.** Option 1.

### AGENTTOOLS-P80: undoing a commit while files changed on the machine wait (default, awaiting the owner)

**Context.** Undoing a commit makes a new commit that reverts it and writes the files back. Files changed by hand are not yet in any commit.

**Scenario.** Ana edited `bindings.yml` on the machine. On the History screen, Bo asks to undo yesterday's change to `connections/crm.yml`.

**Options.**

1. As built (the default): the undo is refused, "Commit or undo the changes made on the machine first", and the button is greyed with that
   reason, until someone commits or reverts the hand edit.
2. The undo goes ahead when the hand edits touch other files than the commit, and is refused only when they touch the same files.

**Recommendation.** Option 2: Bo's undo has nothing to do with Ana's file, and the refusal stays for the case where both touch one file.

### AGENTTOOLS-P81: where the configuration history screen is (default, awaiting the owner)

**Context.** The history lists the commits of the console's configuration, opens one, undoes one and commits the files changed by hand.

**Scenario.** Ana wants to see who changed the connection `crm` last week.

**Options.**

1. As built (the default): a page **History** under Settings, beside Audit (`/config-history`), for administrators; a path narrows it to one
   file.
2. As option 1, and each editor (Connections, Bindings, the agent policy) also shows its file's own history with a link to the page.

**Recommendation.** Option 2, the per-file history added when each editor is next changed.

### AGENTTOOLS-P82: how the console's repository treats line endings (default, awaiting the owner)

**Context.** Git on Windows is usually set to `core.autocrlf=true`: it stores files with `\n` and writes them out with `\r\n`. The console's
configuration files are written by the console with `\n`, and an administrator may edit one by hand with either.

**Scenario.** Ana changes the connection `crm` on a console running on Windows, then undoes the change on the History screen. The console writes
`connections/crm.yml` back from the repository.

**Options.**

1. As built (the default): the console writes a `.gitattributes` with `* -text` beside its `.gitignore`, so git keeps every file byte for byte and
   ignores the machine's line-ending settings. The undone file has `\n` again, exactly as it was committed, and a file edited by hand with `\r\n`
   keeps those.
2. The repository follows the machine's git settings, and whatever reads the files (the console, its tests) treats `\r\n` and `\n` alike. The undone
   file comes back with `\r\n` on Windows; the history's before and after views would show line-ending changes as changes unless they are hidden.

**Recommendation.** Option 1: the files are the configuration, and an undo that changes bytes nobody changed would show up as a change of its own.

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

### AGENTTOOLS-P70: a console whose state already ran the migration that removed the old clients (default, awaiting the owner)

**Context.** The `agents` module's sixth migration (it adds `connection_name` to `mcp_client`) was changed in place so that it no longer deletes
the clients registered before and their tokens. The state framework keeps a checksum of the migrations a database applied and refuses to start
when they differ: "The first 6 migrations of the module 'agents' are not the ones the state database ... applied: a migration that shipped was
edited." The earlier text of the migration is on `main` and `next`, in no release. A release's database (agents at version 5 or lower) upgrades
with the new text and is not affected.

**Scenario.** Bob runs a console built from `main` last week; its state has `agents` at version 6. He installs a build with this change. The
console stops at start with the message above, and the Agents page never opens.

**Options.**

1. As built (the default): nothing more. Only a database made by a build from `main` or `next` since the sixth migration landed is refused; its
   owner makes a new state database, or deletes the `agents` tables and the module's row in the state registry, and the console makes them again.
   The release notes say nothing, since no release had the earlier text.
2. Keep the sixth migration as it was shipped and append a seventh that does nothing for clients; the deletes stay in the sixth, so a
   database from a release still loses its old clients on upgrade. This goes against the owner's answer to P38.
3. A way in the state framework to accept a changed migration before the first release (a registry entry rewritten by a command, such as
   `state accept-checksum agents`), usable for every module. More code, for development databases only.

**Recommendation.** Option 1: the refusal names the module and the cause, no release is affected, and the owner's answer to P38 holds for every
release's database.

