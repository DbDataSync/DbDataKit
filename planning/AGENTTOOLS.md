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
  from the types (the output closed), the effect class and traits, the role by name, the rule kinds it accepts and the input property that names the
  channel. `OperationPipeline` is the one path: the role by name, the input, the agent data rules (`IOperationRuleStage`, an agent's call only: allow,
  refuse or ask, the strictest winning, a refusal naming the rule), an agent's approval (the prompting of a host; `OperationPrompting.From` in
  `DbDataKit.Agents` brings the install policy's minimums through `PromptingResolver`), the handler, the result stages (`IOperationResultStage`, the
  output checked against its closed schema) and the audit (`IOperationAudit`, one entry per call with the whole caller, never the input or output).
  `OperationCaller` holds the person, their roles and groups by name, the scope (server, project or app), the channel, how they connected and the
  model provider or MCP client. Four adapters: `OperationVerbs` (command line), `OperationMcp` (MCP messages, no transport), `OperationEndpoints`
  (`DbDataKit.Web`) and `OperationTools` (`DbDataKit.Agents`). `OperationSurface.Audit` fails an operation whose handler checks a role itself. An
  operation names the input property that says what it acts on (`TargetInput`), and its audit entry records that value and nothing else of the
  input. The agent data rules' stage is `AgentDataRuleStage` (`DbDataKit.Agents`, below).
- **The console's first operations**: the Users screen's `user list`, `user update`, `user credential-remove`, `invite create` and `invite list`
  (`UserOperations` in `DbDataKit.Web`, `ConsoleOperations` lists the console's). `UsersController` and `InvitesController` call them as the
  signed-in person, the console's `golden/mcp-tools.txt` lists them after the commands, and `ConsoleOperationAudit` writes an agent's or a
  command's call into the install's audit with the target's value only. The console's MCP endpoint offers them to an outside agent (below); the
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
  Only the console's own operations are offered: the Workspace's, the Runner's and the Gateway's come as console operations that call the relay as
  the person (AGENTTOOLS-8, AGENTTOOLS-9).
- **MCP clients.** A person registers **MCP clients** (`McpClientsController`, `/api/agents/clients`; rows of the `agents` state
  module) and issues each a token; the token, as a bearer token, signs in as that person through that client (`IAgentClientCredentials`,
  `AgentClientClaims` in `DbDataKit.Web`) and reaches only `/mcp`, `/api/agents/whoami` and `/api/agents/outside/` (`docs/agent-tools.md`, "MCP clients").
  `AgentClientClaims.Caller` makes such a principal's operation caller an agent's call through the client. The Agents page's outside-agent token is
  a token of the person's client of that name; its Basic sign-in (`AgentTokenCredentials`) is what a local `ui mcp --report-to` uses to record what
  it asked and ran.
- **The Gateway's `mcp` module** (`POST /mcp`, `docs/serving-layer.md`, "The mcp module"): as the signed-in person by an identity-home token; tools call the
  serving services the other modules use (`IServingServices`, `GroupStoreApi`), so per-person access rules and column masks apply; changes wait for a
  person's approval.
- **Model providers** (`DbDataKit.Agents.Providers`, connection kind `model-provider`, `models/_slots.yml`); the agent loop, approvals by traits
  (`PromptingResolver`: the strictest of three layers), limits, context.
- **Data rules for agents** (`docs/agent-tools.md`, "Agent data rules"): the trait `reads-data`; `McpOptions.RefuseData` (drops every command
  that reads data from `ui mcp`); the install policy's `data-rules:` on channels, model providers and MCP clients (`reads-data: allow|refuse`, per
  channel for a provider or a client), enforced for operations by `AgentDataRuleStage`, the strictest winning; the earlier `cloud-providers` rule
  read as a rule of each cloud model provider (the adapter AGENTTOOLS-15 removes). No masking or sample data for agents. The console's agent and
  `ui mcp` call commands, which do not read the rules.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| AGENTTOOLS-6 | The console's embedded agent on operations as the person, replacing the console-authority tools (no console-authority kind is kept; existing agent definitions keep working with the person's reach); the same tools as the console's MCP endpoint | none | M | `ConsoleAgentsTests`: the chat offers the same tools as the MCP endpoint for the same person; a viewer's agent cannot change anything; the console's `golden/mcp-tools.txt` lists the writes its agent can now reach |
| AGENTTOOLS-7 | Console operations, area by area (one task branch each): the rest of users and invitations, which is the identity home's administration through the relay (people, groups, role assignments, clients, group and attribute mappings, tokens, service accounts: `IdentityAdminApi`, called by the console's `IdentityHost` and the Gateway's management; the `identity` verbs of planning/CLI.md; the console's own users and invitations are built), servers (with the join tokens), connections and secrets references, delivery, releases, written as operations (`DbDataKit.Operations`); each operation names the input property that identifies what it acts on (its target, for example a note's id), and its audit entry records that value, as the management API does; nothing else of the input is recorded | none | L | each area's controller calls its operations and its tests pass unchanged; each operation is in the console's golden of MCP tools; an audit entry of a console operation holds its target's value and no other input |
| AGENTTOOLS-8 | Workspace operations through the console: create, edit, check, build, preview and publish a project of every kind; the build-helper agent on a Workspace build project (`InstallBuildHelperAsync` through the Workspace's relay; the relay to the deleted Build server goes) | none | L | an MCP test authors, builds and publishes a build, a sync and a store project as a person; each change waits for an approval; a denied step changes nothing; `ConsoleAgentsTests`: the helper works on a Workspace build project and no code path names a Build server |
| AGENTTOOLS-9 | Runner and Gateway configuration through the console: packages, channels, runs; data sources, apps, semantic models | none | L | an MCP test publishes a package to `dev` and runs it; adds a data source; each as the person |
| AGENTTOOLS-10 | The Gateway's `mcp` module tools as operations, with the agent data rules; the operations the end user's app calls offered as tools (front end). Once they are operations, the module's tools write their lines through `OperationSurface.Golden` into the Gateway's existing `mcp-tools.txt`, in the same form as its other lines; CLOUDDEV-5's tool list for the Gateway comes from that file | none | M | the module's tests pass unchanged; a read through a client whose rule refuses data is refused naming the rule; the person's column masks still apply |
| AGENTTOOLS-11 | Screens: the agent data rule of a channel, a model provider and an MCP client; MCP client registration and tokens over `/api/agents/clients` (`docs/ui-editors.md` rows) | none | M | Playwright: register a client, set its rule to refuse, see the refusal in its record |
| AGENTTOOLS-13 | Remove `ui mcp` from every product (Build's own MCP server included) once the console's and the Gateway's MCP endpoints serve operations; with it `--ask`, `--report-to` and the console's `/api/agents/outside/` and the adapter of AGENTTOOLS-4 for the old token. The commands answer with the sentence naming the console's and the Gateway's MCP; voids `docs/agent-tools.md` ("Model Context Protocol: `ui mcp`", "Recording and asking in the console"), `DbDataBuild/docs/agents.md` (its MCP server), `McpServerTests`, `McpApprovalTests`, `McpReportTests` and Build's `McpServerTests`, each updated or deleted in the same pull request | AGENTTOOLS-10 | M | `RemovedCommands` tests: `ui mcp` in each product answers naming the replacement; no code path starts a stdio MCP server; the goldens are of operations |
| AGENTTOOLS-12 | Docs: `docs/agent-tools.md` rewritten around the four cases, operations and data rules; `docs/architecture.md` says Control hosts the administrators' and authors' agent tools | AGENTTOOLS-6 | S | `check_doc_inputs.py` passes |
| AGENTTOOLS-15 | Remove the adapter of AGENTTOOLS-3 that reads the old `data-rules: cloud-providers` form; a file in the old form is refused with a message naming the file and the new setting. | none | S | the data rules tests pass with the adapter gone, and a test reads an old-form file and sees the message, in CI |

## Needs from other subjects

- CLI: the order of the areas of AGENTTOOLS-7 to AGENTTOOLS-9 is the last part of "The commands" in planning/CLI.md, which also names the
  operation that replaces each command.
- AGENTS-4 builds on AGENTTOOLS-10; AUTHORING's tasks for the build-helper and for agents authoring through MCP moved into AGENTTOOLS-8.


## Proposed decisions

### AGENTTOOLS-P12: where the agent data rules are written

Default, awaiting the owner. The rules of a channel, a model provider and an MCP client are all in the install policy, `agent-policy.yml`, under
`data-rules:` (`channels:`, `model-providers:`, `mcp-clients:`), one format (`agent-policy/1`, open) with each rule naming its source, its trait and
its kind (R7). Example: an administrator writes `model-providers: { cloud-model: { reads-data: { prod: refuse } } }`; the console's policy save lists
the removal of that `refuse` later as a loosening and asks for a confirmation, as for the other policy settings. A channel has no file of its own,
and an MCP client's registration is a row of the console's state, which holds no rules.

- Option 1 (built): every rule in the install policy, one file, one reader, the loosening confirmation the policy already has.
- Option 2: each rule on what it is set on: a `data-rules:` section in the model provider's connection file and in the MCP client's registration,
  and the channels' rules in the policy. Three places to read "what may this agent see", and a provider's file is changed by whoever edits connections.

Recommendation: option 1; AGENTTOOLS-11 then writes a client's rule into the same section, and the permissions model replaces the
section, not three of them.

### AGENTTOOLS-P13: an agent's call that names no model provider or MCP client

Default, awaiting the owner. `OperationCaller.Via` is null when the adapter that made an agent's caller did not name what the agent runs through.
Example: a host forgets to pass the model provider to `OperationTools.From`; Ana's built-in agent searches the notes of `prod`; the policy has
`model-providers: { cloud-model: { reads-data: refuse } }`.

- Option 1 (built): such a call is held to every rule set on a model provider (an embedded agent) or an MCP client (an outside agent), so it is
  refused; the refusal says `of a model provider, which holds for an agent that does not name its model provider` and does not name `cloud-model`.
- Option 2: only the channels' rules apply to it, so the read runs.
- Option 3: the pipeline refuses every agent's call without a `Via`, as a fault of the host.

Recommendation: option 1. It fails closed without a new refusal, and a host that names the provider is never affected.

### AGENTTOOLS-P14: a call with no channel

Default, awaiting the owner. An operation that has no channel (the console's users, its servers) gives a caller with no channel. Example: an
operation `user list` that declared `reads-data` is called by an MCP client in an install whose policy says `channels: { prod: { reads-data: refuse } }`
and `mcp-clients: { claude-desktop: { reads-data: { prod: refuse } } }`.

- Option 1 (built): neither rule applies, because neither names a channel the call is in; a rule of `claude-desktop` in every channel would.
- Option 2: a call with no channel is treated as `prod`, as a binding treats a caller with no release channel (`docs/channel-bindings.md`).

Recommendation: option 1. A rule on `prod` is about the data of `prod`; an operation with no channel reads the server's own records.

### AGENTTOOLS-P15: the earlier `cloud-providers` rule: MCP clients, and `ask`

Default, awaiting the owner. `data-rules: cloud-providers: { reads-data: refuse }` is read as a rule of each model provider whose connection is a
cloud one, for the built-in agent on it. Example: the policy has that rule; Ana's agent in Claude Desktop (an MCP client) reads the notes and is
allowed, while her built-in agent on `cloud-model` is refused. The earlier form also takes `ask`, which makes such a read wait for the person every
time; the new settings take `allow` and `refuse` only, so AGENTTOOLS-15, which refuses the earlier form, leaves an install that used `ask` no
setting that keeps it.

- Option 1 (built): the earlier rule covers cloud model providers only, as it said; its `ask` is read as ask; the new settings take `allow` and
  `refuse`.
- Option 2: the earlier rule also covers every MCP client (its model runs outside the product, so it may be a cloud one).
- Option 3: the new settings take `ask` too (a generic kind every operation accepts), so AGENTTOOLS-15 can name `reads-data: ask` as the new place.

Recommendation: option 1 with option 3: the earlier rule keeps what it said, and `ask` stays available when the earlier form goes.

### AGENTTOOLS-P16: what an MCP client is, and where it is kept

Default, awaiting the owner. The row asked for MCP clients as "model provider definitions of an external kind". Built: a client is a row of the
console's `agents` state module (`mcp_client`: name, owner, description), registered by any signed-in person through `POST /api/agents/clients`; it is
not a connection file and is not listed on the Models tab. Example: Tess, a viewer, registers `claude-desktop` and issues it a token; no
administrator is involved, and `connections/` is unchanged.

- Option 1 (built): a row of the console's state that any person registers; "external kind" is how the docs describe it (a model provider with a
  name and an owner, no address or key).
- Option 2: a connection file `connections/<name>.yml` of kind `model-provider` with `provider: external`, listed on the Models tab; only an
  administrator edits connections, so a person could not register their own client, and the tokens would still be rows of the state.

Recommendation: option 1. A client belongs to a person, as their tokens do, and a person needs no administrator to connect their own agent.

### AGENTTOOLS-P17: one client name per person, and rules on a name for everyone's client of that name

Default, awaiting the owner. A client is named by its owner; a person has one client of a name (compared without regard to case), and two people may
each register `claude-desktop`. The stage matches a rule by the client's name, so `mcp-clients: { claude-desktop: { reads-data: refuse } }` holds
for Tess's and Bob's `claude-desktop` alike. Example: an administrator refuses data to `claude-desktop`; Bob registers his Claude Desktop as
`my-desktop` and the rule does not hold for it. The name is the person's choice, so a rule on a name narrows only the people who use that name.

- Option 1 (built): names unique per person; a rule on a name holds for every person's client of that name.
- Option 2: names unique in the install, the first person to register a name owns it; a rule is about exactly one client, and the second person
  must pick another name (which the rule then does not cover either).
- Option 3: a rule names the owner and the client (`mcp-clients: { tess/claude-desktop: ... }`), or a channel's rule is the only one that cannot be
  avoided by a name.

Recommendation: option 1, with the docs saying that a rule on a client's name holds only for clients of that name; a rule that must hold for
every outside agent is a rule of the channel, or waits for the permissions model's conditions.

### AGENTTOOLS-P18: the data rules a client carries, and who sets them

Default, awaiting the owner. The row says a client is registered with "the data rules it carries". Built: the rules a client carries are the
install policy's rules on its name (AGENTTOOLS-P12), listed with the client by `GET /api/agents/clients`; registering a client sets none, and only an
administrator changes the policy. Example: Tess registers `claude-desktop` with the description "on my laptop"; the answer lists `reads-data: refuse`
for `prod` because the policy already had it; Tess cannot add a rule of her own.

- Option 1 (built): rules only in the policy, set by an administrator (in the file today, on AGENTTOOLS-11's screen later).
- Option 2: the owner may add a `refuse` for their client when registering it (a narrowing, so no confirmation), written into the policy's
  `mcp-clients` section. Under AGENTTOOLS-P17 option 1 it also narrows every other person's client of that name.

Recommendation: option 1 now; AGENTTOOLS-11's screen shows the client's rules beside the client and lets an administrator set them.

### AGENTTOOLS-P19: what a client's token reaches

Default, awaiting the owner. A client's token, as a bearer token, reaches the console's MCP endpoint `/mcp`, `GET /api/agents/whoami` and
`/api/agents/outside/`, and gets 403 anywhere else. Example: an agent with Tess's client token calls `GET /api/agents/definitions` and gets "A token made for an outside agent reaches only what an
outside agent needs"; the same call in Tess's browser works. "Anything a person can do, an agent can do for them" holds through the operations
`/mcp` offers, as each area becomes operations (`AgentTokenCredentials.Allows`).

- Option 1 (built): only what goes through operations (and the outside endpoints while `ui mcp` exists), so every agent's call meets the agent data
  rules and an agent's approvals.
- Option 2: the whole web API as the person. Most controllers are not operations yet, so such calls would skip the data rules and approvals and be
  recorded as the person's own.

Recommendation: option 1.

### AGENTTOOLS-P20: removing a client, and tokens made before clients

Default, awaiting the owner. Removing a client deletes its row and revokes its tokens; the record keeps `mcp-client-registered` and
`mcp-client-removed`. A person removes their own; an administrator removes anyone's and lists everyone's (`?all=true`); an administrator cannot issue a
token for another person's client. A token made on the Agents page before this change belongs to no client: it keeps its Basic sign-in to
`/api/agents/outside/` and is refused as a bearer token. Example: Bob's token from last week still lets his `ui mcp --report-to` post to the inbox,
but `GET /api/agents/whoami` with it as a bearer token is 401; Bob makes a new token on the Agents page and it works both ways.

- Option 1 (built): as above; no migration of old tokens (the suite is not released).
- Option 2: the migration registers a client for each old token's name, so old tokens work as bearer tokens too.

Recommendation: option 1.

### AGENTTOOLS-P21: what an invitation's audit entry names as its target

Default, awaiting the owner. `invite create` names `email` as its target input, so an agent's invitation of a new person is recorded with the
address it was made for. Example: Ana's agent invites `bo@example.com` as a viewer; the install's audit has `invite.create` by Ana through
`claude-desktop`, target `bo@example.com`. An invitation for an existing account (`for_user_id`, no address) is recorded with no target.

- Option 1 (built): the address is the target; it is the account's key and the Users screen already shows it to administrators.
- Option 2: `for_user_id` is the target, so an entry never holds an address and a new person's invitation has none.
- Option 3: the operation takes the target from whichever of the two is given (a target made of two inputs, which `TargetInput` does not have).

Recommendation: option 1. The address is what an administrator looks for in the audit, and the entry of the redemption names the account made.

### AGENTTOOLS-P22: how often an agent's change to people waits for the person

Default, awaiting the owner. The operations of users and invitations take their traits from their effect class: `user update` and `invite
create` write definitions, so an agent's call waits for the person once per conversation or MCP session; `user credential-remove` also deletes,
so it waits every time. Example: Ana's agent makes an invitation for Bo as an administrator and Ana approves; later in the same session the agent
makes a second administrator's invitation for Cy, and Ana is not asked again.

- Option 1 (built): the traits of the effect class, `deletes` added to the removal of a credential.
- Option 2: `invite create` also has `outward` (the link is a way in that leaves the suite through the agent's answer), so every invitation waits
  for the person.
- Option 3: option 2, and `user update` also asks every time (a role change or a disabled account).

Recommendation: option 2. An invitation link is a credential handed to the agent; a person should see each one.

### AGENTTOOLS-P23: an operation that stores roles as data, and the audit of role checks

Awaiting the owner. `OperationSurface.Audit` reports any use of the type `ServerRole` in a handler as a role check. Some operations store roles
as data and check nothing: the identity home's `assign` and `map-group` (the roles a person or group gets) and the join tokens' role ceiling
(`JoinTokensController`). Example: `identity assign` with `{"user": "u7", "server": "runner-1", "roles": ["operator"]}` parses `operator` into
a `ServerRole` to store it, and the audit refuses the operation, so these areas cannot be built as they are.

- Option 1: the audit reports only what decides access: a read of `OperationCaller.Roles`, `IsInRole`, `ManagementAuthorization`, and the
  members of `ServerRoles` that compare roles (`Allows`), never the type `ServerRole` used to store or print roles.
- Option 2: those operations take and give role names as text, and the stores parse them in a library the audit does not read.
- Option 3: an operation can be marked as storing roles, and the audit skips the type for it.

Recommendation: option 1. It keeps the rule (only the decision point decides) and lets an operation administer roles.

### AGENTTOOLS-P24: which record an operation's call is in, when a person calls it on a screen

Default, awaiting the owner. The console's audit trail records a person's writes on the console's API from the request (`user.update` with the
account in the route), and the console's operations record the calls of agents and commands. Example: Ana changes Bo's role on the Users screen: one
entry, written by the trail, `user.update` target Bo's id. Her agent does the same through MCP: one entry, written by the operation, with the
target, `mcp_client` and the client's name.

- Option 1 (built): the trail keeps the web calls, the operations record the rest, so a click is one entry.
- Option 2: the operations record every call, web included, and the trail leaves out the routes that call an operation, so every entry of an
  operation has the same shape (and reads, refusals and failures of a person's click are recorded too).

Recommendation: option 2 once the console's areas are operations; until then option 1 keeps one shape per route.

### AGENTTOOLS-P25: how an agent's change on the console's MCP endpoint waits for the person

Default, awaiting the owner. Built: the call answers at once that the step waits (a tool error naming the request's id), the step is a row in the
person's inbox on the Agents page, and the console runs it, once, in the request that approves it; the agent asks `approval_status` for the outcome.
Example: Ana's agent in Claude Code calls `user_update` to make Bo an administrator; the agent reads "'user update' waits for <Ana's id>'s
approval (request 0b7c...)"; Ana opens the Agents page an hour later and approves; Bo is an administrator; the agent's next `approval_status`
says approved, ran, with Bo's record. The run uses Ana's role and the agent data rules as they are when she approves, as the Gateway's module does.

- Option 1 (built): answer at once, run on the person's yes, the outcome by `approval_status`. Works with any client and any proxy; the agent
  must ask again for the result.
- Option 2: hold the POST open until the person answers (or a timeout), then run and answer with the output. The agent gets the result in one
  call, but most MCP clients give up on a tool call after a minute or so, and a proxy may cut a request held for long.
- Option 3: ask through the client (MCP elicitation), which needs the server to open a stream (server-sent events) and keep a session.

Recommendation: option 1 now; option 3 when the endpoint gets streams, with the inbox kept for clients that cannot ask.

### AGENTTOOLS-P26: steps asked about once per session, with no MCP session

Default, awaiting the owner. The console's endpoint keeps no MCP session (as the Gateway's), so a step the policy asks about once per
conversation or session (writes of definitions) asks every time over `/mcp`. Example: Ana's agent makes three invitations in a row; each one waits
in her inbox, where the built-in agent would ask once.

- Option 1 (built): every such step asks every time over `/mcp`.
- Option 2: the endpoint gives an `Mcp-Session-Id` on `initialize`, keeps the session in memory for the person and client, and a yes to a step that
  asks once covers the same operation for the rest of that session (lost when the console restarts, so it then asks again).

Recommendation: option 2 if the repeated asks bother people in practice; option 1 until then, since asking more often is the safe side.

### AGENTTOOLS-P27: the Workspace's, the Runner's and the Gateway's tools on the console's endpoint

Default, awaiting the owner. The row asked for the console's operations "through the relay to the Workspace, Runner and Gateway with the person's
roles there". None of those servers has operations yet, so `/mcp` offers only the console's own. Built for them: nothing. Example: Ana's agent
wants to publish a Runner package; `tools/list` has no such tool until AGENTTOOLS-9 adds a console operation `package publish` whose handler calls
the Runner through the console's relay (`ConsoleRelay`) with a console token naming Ana and her roles on that Runner.

- Option 1 (planned): each server's work is a console operation that calls the relay as the person (AGENTTOOLS-8 for the Workspace,
  AGENTTOOLS-9 for the Runner and the Gateway). One endpoint, one pipeline and one approval inbox for everything; the person's roles on that
  server decide there as for their own relayed calls.
- Option 2: the console forwards an agent's MCP call to each server's own MCP endpoint (the Gateway's `mcp` module), adding that server's tools
  under a prefix. Two approval paths (the console's inbox and the Gateway's approvers), and the Workspace and the Runner would each need an
  endpoint of their own.

Recommendation: option 1.

### AGENTTOOLS-P28: what an approved step gave, kept for the agent

Default, awaiting the owner. The output of a step that ran after the person's yes is kept in the console's memory, for `approval_status`, until the
console restarts; the agents' record keeps only whether it ran or why not. Example: Ana approves her agent's `invite_create` for Bo; the agent's
`approval_status` gives the invitation link; after a restart of the console it says the step ran and gives no output.

- Option 1 (built): in memory only, so an invitation link or a list of people is never written to the agents' record.
- Option 2: written with the record's outcome (as the Gateway's module does), so it survives a restart; the record then holds credentials and
  personal data.

Recommendation: option 1.

### AGENTTOOLS-P29: an install policy that does not read

Awaiting the owner. The console reads `agent-policy.yml` on every agent's call; when the file has an error, the console reads it as no policy, so
no agent data rule holds and the traits' defaults decide the asking (as for the built-in agent today). Example: an administrator edits the file by
hand and leaves a tab in it; until it is fixed, a `reads-data: refuse` on `prod` in that file no longer refuses an outside agent's read.

- Option 1 (built): a policy that does not read is no policy; the Agents page shows its errors.
- Option 2: while the file does not read, every agent's call of an operation that reads data is refused, naming the file and its first error.

Recommendation: option 2. A broken file should not loosen what the file says; the save on the Agents page already refuses a file with errors.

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

## Shared areas touched

`Shared/src/DbDataKit.Operations` (the operation, built), `Shared/src/DbDataKit.Agents` (data rules, MCP clients), `Shared/src/DbDataKit.Web` (the web adapter), the
console's controllers, the Gateway's `mcp` module, `docs/formats.json` (the data rules' format), `docs/ui-editors.md`, the goldens of MCP tools.
