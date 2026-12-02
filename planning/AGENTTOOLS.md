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
  Only the console's own operations are offered: the Workspace's, the Runner's and the Gateway's are each server's own operations, which the console
  learns through the relay and offers on `/mcp` (AGENTTOOLS-20, then AGENTTOOLS-8 and AGENTTOOLS-9).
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
  that reads data from `ui mcp`); the install policy's `data-rules:`, a list of rules, each a `match` (`channel`, `agent: outside|built-in`,
  `model-provider`, `model-location`) and `actions` (`reads-data: allow|ask|refuse`), enforced for operations by `AgentDataRuleStage`, every
  applying rule read and the strictest winning; the earlier mapping form and the key `mcp-client` are refused naming the file; the Agents page writes
  its cloud setting as `match: { model-location: cloud }` and tenant only as `fallback: { cloud: refuse }`. `model-provider` and `model-location`
  match the built-in agent only until outside agents come through a connection (AGENTTOOLS-19). No masking or sample data for agents. The
  console's agent and `ui mcp` call commands, which do not read the rules.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| AGENTTOOLS-6 | The console's embedded agent on operations as the person, replacing the console-authority tools (no console-authority kind is kept; existing agent definitions keep working with the person's reach); the same tools as the console's MCP endpoint | none | M | `ConsoleAgentsTests`: the chat offers the same tools as the MCP endpoint for the same person; a viewer's agent cannot change anything; the console's `golden/mcp-tools.txt` lists the writes its agent can now reach |
| AGENTTOOLS-7 | Console operations, area by area (one task branch each): the rest of users and invitations, which is the identity home's administration through the relay (people, groups, role assignments, clients, group and attribute mappings, tokens, service accounts: `IdentityAdminApi`, called by the console's `IdentityHost` and the Gateway's management; the `identity` verbs of planning/CLI.md; the console's own users and invitations are built; this slice first adds the mark of an operation that stores roles as data, which exempts it from the audit's `ServerRole` check (`Shared/src/DbDataKit.Operations/README.md`, "The audit and the golden list"), and uses it for `identity assign`, `identity map-group` and the join tokens' role ceiling; beside it, `TargetInput` becomes an ordered list of input properties whose first one present is the target, the catalog refusing a name that is not a text or number property, and `invite create` names `email` then `for_user_id` (`Shared/src/DbDataKit.Operations/README.md`, "The record of every call"); and an agent's change to people asks every time (`docs/agent-tools.md`, "The console's MCP endpoint"): `invite create` gains the trait `outward`, and `user update` declares on the operation that an agent's call of it asks every time, read by the pipeline's prompting with the traits (`Shared/src/DbDataKit.Operations/README.md`, "One path for every call"); and the users' and invitations' routes move from the console's audit trail to the operations' audit, which every later slice does for its own area: the operation records every call, a person's clicks included (refused, run or failed), the trail stops recording a route once it calls an operation, so no route is recorded twice or in two shapes, and a person's call of an operation that only reads definitions is not recorded while an agent's is (`Shared/src/DbDataKit.Operations/README.md`, "The record of every call"; `DbDataKit/README.md`, "The audit trail")), servers (with the join tokens), connections and secrets references, delivery, releases, written as operations (`DbDataKit.Operations`); each operation names the input property that identifies what it acts on (its target, for example a note's id), and its audit entry records that value, as the management API does; nothing else of the input is recorded | none | L | each area's controller calls its operations and its tests pass unchanged; each operation is in the console's golden of MCP tools; an audit entry of a console operation holds its target's value and no other input; a test calls `invite create` with `for_user_id` and sees the account's id recorded as the target, and with `email` the address; a test makes an agent's second `user update` in the same session and sees it wait again, the same for a second `invite create`, and the console's `golden/mcp-tools.txt` lists `invite_create` with `outward`; in each area, a test sees a person's click on its screen recorded as one entry written by the operation and none by the trail, and a test sees a person's `reads-definitions` call not recorded while an agent's same call is |
| AGENTTOOLS-8 | The Workspace's own operations (`DbDataKit.Operations`, used by its screens and its command line), offered through the console (AGENTTOOLS-20): create, edit, check, build, preview and publish a project of every kind; the build-helper agent on a Workspace build project (`InstallBuildHelperAsync` through the Workspace's relay; the relay to the deleted Build server goes). No Workspace action is written again as a console operation; the Workspace checks the person's roles | AGENTTOOLS-20 | L | an MCP test through the console's `/mcp` authors, builds and publishes a build, a sync and a store project as a person; each change waits for an approval in the console's inbox; a denied step changes nothing; the Workspace's `golden/mcp-tools.txt` lists its operations; `ConsoleAgentsTests`: the helper works on a Workspace build project and no code path names a Build server |
| AGENTTOOLS-9 | The Runner's and the Gateway's own operations (`DbDataKit.Operations`, used by their screens and command lines), offered through the console (AGENTTOOLS-20): packages, channels, runs; data sources, apps, semantic models. No server action is written again as a console operation; each server checks the person's roles | AGENTTOOLS-20 | L | an MCP test through the console's `/mcp` publishes a package to `dev` and runs it, and adds a data source, each as the person, each change waiting in the console's inbox; the Runner's and the Gateway's `golden/mcp-tools.txt` list their operations |
| AGENTTOOLS-10 | The Gateway's `mcp` module tools as the Gateway's own operations, with the agent data rules (the same operations the console offers on its `/mcp` through AGENTTOOLS-20, written once); the operations the end user's app calls offered as tools (front end). Once they are operations, the module's tools write their lines through `OperationSurface.Golden` into the Gateway's existing `mcp-tools.txt`, in the same form as its other lines; CLOUDDEV-5's tool list for the Gateway comes from that file | none | M | the module's tests pass unchanged; a read through a client whose rule refuses data is refused naming the rule; the person's column masks still apply |
| AGENTTOOLS-11 | Screens: the agent data rule of a channel, a model provider and an MCP client; MCP client registration and tokens over `/api/agents/clients` (`docs/ui-editors.md` rows) | none | M | Playwright: register a client, set its rule to refuse, see the refusal in its record |
| AGENTTOOLS-13 | Remove `ui mcp` from every product (Build's own MCP server included) once the console's and the Gateway's MCP endpoints serve operations; with it `--ask`, `--report-to` and the console's `/api/agents/outside/` and the adapter of AGENTTOOLS-4 for the old token. `ui mcp` is simply removed: it is an unknown command, as any other, with no message naming a replacement, and its removal is noted in `docs/release-notes-pending.md` when it lands; voids `docs/agent-tools.md` ("Model Context Protocol: `ui mcp`", "Recording and asking in the console"), `DbDataBuild/docs/agents.md` (its MCP server), `McpServerTests`, `McpApprovalTests`, `McpReportTests` and Build's `McpServerTests`, each updated or deleted in the same pull request | AGENTTOOLS-10 | M | `ui mcp` in each product is refused as an unknown command, as any other, and no test looks for a sentence naming a replacement; `docs/release-notes-pending.md` notes the removal; no code path starts a stdio MCP server; the goldens are of operations |
| AGENTTOOLS-12 | Docs: `docs/agent-tools.md` rewritten around the four cases, operations and data rules; `docs/architecture.md` says Control hosts the administrators' and authors' agent tools | AGENTTOOLS-6 | S | `check_doc_inputs.py` passes |
| AGENTTOOLS-16 | An install policy that does not read stops agents, not people (`docs/agent-tools.md`, "Agent data rules"): the console refuses to start while `agent-policy.yml` has an error, naming the file and the error; while it runs, every agent's call of an operation (through an MCP client or a model provider) is refused while the file does not read, naming the file and its first error; a person's own calls are not affected. Today a policy that does not read is read as no policy | none | S | a test starts the console with a broken file and sees it refuse, naming the file; a test breaks the file while the console runs and sees an MCP client's read and write refused while a person's call works; fixing the file restores the agent's calls |
| AGENTTOOLS-18 | An agent's call that names no model provider or MCP client is refused (`docs/agent-tools.md`, "Agent data rules"): the operation pipeline refuses every agent's call whose `OperationCaller.Via` is empty, whatever the operation and the rules, naming the fault; today such a call is held to every provider and client rule | none | S | a test builds an agent's caller with no `Via` and sees an operation that reads nothing refused with that sentence, and a person's call with no `Via` run; the tests of the earlier behaviour are changed to it |
| AGENTTOOLS-19 | MCP clients registered from an external model connection (`docs/agent-tools.md`, "MCP clients"), reworking today's clients (rows of the console's `agents` state module that any signed-in person registers by name): a `connection/2` of kind `model-provider` with `provider: external` (no endpoint and no key; its own properties such as `locality`), read with the other model-provider connections and listed on the Models tab (extend the loader of `model-provider` in `ConnectionDefinitionLoader` and `ModelProviders`, the `connection` entry of `docs/formats.json` and the Model providers row of `docs/ui-editors.md`, rather than a new format); `POST /api/agents/clients` names one of the external connections available to the person and is refused, naming the reason, when there is none (until role-based access to connections exists, every signed-in person may use every external connection); removing the connection revokes its clients and their tokens; a client's calls carry its connection, so the data rules match them by `model-provider` and `model-location`; the MCP clients row of `docs/ui-editors.md` changes with it. The owner answered that the `mcp-client` key of `match` is not needed: it is removed (a file that uses it is refused), and `agent: outside` matches every outside agent. Today `model-provider` and `model-location` match only the built-in agent (`AgentDataRuleStage.Applies` in `DbDataKit.Agents`): this task makes them match a client's calls through its connection | none | M | tests: with no external connection, a registration is refused naming the reason; with one, a person registers a client through it and its token works on `/mcp`; removing the connection ends the client's calls (its next call is refused) and its tokens; a rule `match: { model-location: cloud }`, `actions: { reads-data: refuse }` refuses a client's read through a connection whose `locality` is `cloud` |
| AGENTTOOLS-20 | A server's operations offered on the console's `/mcp`: a paired server (Workspace, Runner, Gateway) lists its operations to the console through the relay (name, summary, input and output schemas, traits, target, role); the console offers them as tools on `/mcp` beside its own, and runs an agent's call through its `OperationPipeline` (the agent data rules, the approval in the console's inbox only, the audit) and then relays it to the server as the person, where the server checks the person's roles. Overlaps: `ConsoleRelay` is extended (a route that lists a server's operations and one that calls one, as the person, the way the relay passes a person's calls today); `OperationCatalog` and `OperationSurface` are reused for the server's list (the golden's lines and the schemas a server already writes), extended with a listing a console can read; the Gateway's `mcp` module stays the Gateway's endpoint for its end users and is not what the console calls (its tools become Gateway operations in AGENTTOOLS-10, which this task then offers); the console's pipeline is reused unchanged, with an operation whose handler relays | none | M | a test with a fake paired server offers its operation on the console's `/mcp` as the person; a change waits in the console's inbox and, on approval, runs once on that server with the person's roles there; a read refused by an agent data rule never reaches the server; the console's audit has one entry for the call |
| AGENTTOOLS-21 | What an approved step gave is kept only until the agent reads it or for 24 hours (`docs/agent-tools.md`, "The console's MCP endpoint"): the console's in-memory store of an approved step's output (read by `approval_status`) removes it on the agent's first read, or 24 hours after the step ran, whichever comes first, on a clock it is given; after that, or after a restart, `approval_status` says the step ran and gives no output. Today the output stays until the console restarts | none | S | tests: a result read once is gone on the second read, which still says the step ran; a result older than 24 hours on a fake clock is gone; the agents' record never holds the output |

## Needs from other subjects

- CLI: the order of the areas of AGENTTOOLS-7 to AGENTTOOLS-9 is the last part of "The commands" in planning/CLI.md, which also names the
  operation that replaces each command.
- AGENTS-4 builds on AGENTTOOLS-10; AUTHORING's tasks for the build-helper and for agents authoring through MCP moved into AGENTTOOLS-8.


## Proposed decisions

### AGENTTOOLS-P30: where the tenant-only switch is written (default, awaiting the owner)

**Context.** A tenant-only install keeps a slot's list of models from falling through to a cloud provider when its local model fails (the
Agents page's "Tenant only" checkbox, `AgentPolicy.CloudFallback`). It was written `data-rules: cloud-providers: fallback: refuse`. The owner
decided that `cloud-providers:` is refused, so the switch needed a new place, and it is not a data rule: it decides which model is called, not
what an agent may do with data.

**Scenario.** Ana runs an install that must never send a conversation to a cloud model. She ticks "Tenant only" and saves; later her local
model is down, and the agent's slot lists a cloud model second.

**Options.**

1. A top-level key `fallback: { cloud: refuse }` (built as the default). The file reads `fallback:` / `  cloud: refuse`; the refusal of the old
   form tells her to write exactly that. The mapping leaves room for a later `local:` or per-channel setting.
2. A plain top-level key `cloud-fallback: refuse`. Shorter; one more top-level key for each later setting of the kind.
3. An action of a data rule: `- { match: { model-location: cloud }, actions: { fallback: refuse } }`. One place for everything about cloud
   providers, but an action that is not a trait of an operation, and the stage and the editor have to tell the two kinds apart.

**Recommendation.** Option 1: it says what it does, keeps data rules to the traits of operations, and is built.

### AGENTTOOLS-P31: a model provider whose locality is not known (default, awaiting the owner)

**Context.** `model-location` is matched against the locality of the call's model provider, read from the install's model-provider
connections on every call. A call can name a provider whose connection file does not read (an administrator broke it after the agent started)
or that is not in the list.

**Scenario.** The rule is `- { match: { model-location: cloud }, actions: { reads-data: refuse } }`. Ana's agent runs on `cloud-model`; an
administrator saves `connections/cloud-model.yml` with an error while the conversation goes on, and the agent then calls `note search`.

**Options.**

1. A provider whose locality is not known fits every `model-location`, so the call is refused (built as the default): the stricter answer, the
   same way a call that names no provider fits every `model-provider`.
2. It fits none: the call runs as if the provider were local.
3. The call is refused with its own message ("the locality of 'cloud-model' is not known"), whatever the rules.

**Recommendation.** Option 1 now; option 3 fits with AGENTTOOLS-16 and AGENTTOOLS-18, which refuse an agent's call when what decides it cannot
be read, and could replace it there.

### AGENTTOOLS-P32: whether model-location matches an outside agent through its connection (awaiting the owner)

**Context.** The owner's decision on the list form of the rules says `model-location: cloud` does not match MCP clients, and `docs/agent-tools.md`,
"Agent data rules", says so. The same page, "MCP clients" (the design of AGENTTOOLS-19), says a rule on `model-location: cloud` holds for every
client registered through an external connection whose `locality` is `cloud`, and the AGENTTOOLS-19 row tests exactly that. Today the code
follows the first (`model-location` and `model-provider` match only the built-in agent), and AGENTTOOLS-19 would have to change it.

**Scenario.** An administrator defines the external connection `outside-agents` with `locality: cloud`, and the rule
`- { match: { model-location: cloud }, actions: { reads-data: refuse } }`. Tess's agent in Claude Desktop, registered through `outside-agents`,
calls `note search`.

**Options.**

1. The rule holds for Tess's agent: an outside agent is matched by its connection, `locality` included (the "MCP clients" design, AGENTTOOLS-19);
   "Agent data rules" changes when AGENTTOOLS-19 lands.
2. The rule does not hold: `model-location` is about the built-in agent only, and an outside agent is reached by `model-provider:
   outside-agents` or `agent: outside`; "MCP clients" and the AGENTTOOLS-19 row change now.

**Recommendation.** Option 1: the connection's `locality` then means the same for every agent, and `match: { agent: built-in, model-location:
cloud }` still names the built-in agent alone.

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
