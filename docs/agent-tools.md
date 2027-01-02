# Agents and the suite: what exists today

An AI agent connects to the suite over MCP, as the person who registered its [MCP client](#mcp-clients), with a token the identity home issued to that client:

- An agent of an administrator or an author connects to the console's endpoint, `https://<console>/mcp` ([The console's MCP endpoint](#the-consoles-mcp-endpoint)). The console offers its own operations and those of the Workspace, the Runner and the Gateway it manages.
- An agent of an end user of an app or a data model connects to the Gateway's `mcp` module, `https://<gateway>/-/mcp` ([serving-layer.md](serving-layer.md#the-mcp-module)).

No command line serves MCP: an agent is configured with one of the two endpoints above and its client's token, as `Authorization: Bearer <token>`. The console also runs agents of its own (below). The design of the agents is in [agents/](agents/); the work left is [planning/KNOWLEDGE.md](../planning/KNOWLEDGE.md).

## The commands are the tools

Every product with a command line (`DbDataKit.Cli`: nouns and verbs) gives each verb three things: a **spec** (name, summary, usage), an **effect class** and a **JSON Schema** for the `data` of its document. A router refuses to be built when a verb has no schema (`Noun.cs`), so a command an agent can run is a command with a declared shape. `--format json` prints exactly one document per command; the same document is what an agent receives.

The effect class is the line between "reads" and "changes" (`CommandSpec.cs`): offline only, repository files only, target read-only, target writes, target data writes, tracking tables only. It is printed in `--help` and in the header of each run.

**Traits** (`Traits.cs`, plan 27a AG02) say more: reads definitions, reads data, writes definitions, writes data, changes structure, deletes, outward, elevated. Each effect class maps to traits by a fixed table (`TraitTable.For`); a verb may add traits (a verb that sends mail is `outward`) and may not drop one its effect class implies, or the router refuses it when it is made. Which commands are offered to an agent as tools is decided from traits, not from the effect class (`OfferedCommands.Offered` in `DbDataKit.Cli`): a verb with any changing trait is offered only when writes are allowed, a policy that keeps data from a model can leave out every verb that `reads data` (`McpOptions.RefuseData`), and each tool's `annotations.traits` lists them.

## What each service offers to an agent

**Each service's list of tools is a file in its tests.** The console, the Gateway, the Runner and the Workspace each have a test that checks every verb
of their command line (a summary, a usage line, a schema and a trait) and compares what the verbs offer to an agent with a file, one line per tool and
its traits. A change that offers a new command to an agent, or changes what one may touch, therefore changes that file, and the reviewer sees the line.
The file lists every tool an agent can reach, writes included: an agent may do whatever the person may, and approval and the agent data rules work
from each tool's traits, so a write is listed rather than left out. The Gateway's, the Runner's and the Workspace's files list their operations,
which the console's MCP endpoint offers. The Gateway's `mcp` module offers the Gateway's operations for its end users, and leaves out the ones for
its administrators. The console's file lists the console's operations, writes included, which an agent calls as its person, in a conversation with the console's
built-in agent and on the console's [MCP endpoint](#the-consoles-mcp-endpoint) alike. The operations of the Users screen are there today: `user list`,
`user update`, `user credential-remove`, `invite create` and `invite list`, and `approval status`, which tells an agent where a step that waits for
its person stands. The console's other screens follow.

| Service | Test | File |
| --- | --- | --- |
| console | `ConsoleCommandSurfaceTests` | `DbDataKit/tests/DbDataKit.Server.Tests/golden/mcp-tools.txt` |
| Gateway | `GatewayCommandSurfaceTests` | `DbDataGateway/tests/DbDataGateway.Tests/Hosting/Golden/mcp-tools.txt` |
| Runner | `RunnerCommandSurfaceTests` | `DbDataRunner/tests/DbDataRunner.Tests/golden/mcp-tools.txt` |
| Workspace | `WorkspaceCommandSurfaceTests` | `DbDataWorkspace/tests/DbDataWorkspace.Tests/golden/mcp-tools.txt` |

Example: the operation `run list` only reads, so the Runner's file has the line `run_list  reads-definitions`. When someone adds an
operation, or an operation starts to write, the Runner's test fails until the file has the new or changed line. To write the file again, run the test with `DBDATAKIT_UPDATE_GOLDEN=true`
(`tests/DbDataRunner.Tests/bin/Debug/net10.0/DbDataRunner.Tests -class DbDataRunner.Tests.RunnerCommandSurfaceTests`), then read the diff before
committing it. An operation's line has the same form (`OperationSurface.Golden` in `DbDataKit.Operations`).

**Why traits beside effect classes.** The six effect classes stay the names a person sees and map to traits by a fixed table, so no command changed
meaning when traits came. The agent work is four libraries beside `DbDataKit.Scripting` and
`DbDataKit.Runner*`: `DbDataKit.Agents`, `DbDataKit.Knowledge`, `DbDataKit.Actions` and `DbDataKit.Backlog`, hosted by the console (the back-end agent),
the Gateway's modules (`mcp`, `knowledge`, `backlog`, the action calls), the Runner (integrations) and the Workspace. Retrieval is tested with a fake
embedding generator (deterministic vectors from a hash of the words, a few dimensions), so ranking, access filtering and refresh are tested with no model
and on every engine; the real embedding kinds have tests of their own that need their model or server.

## Telling an agent how to work: Build's agent kit

`dbdatabuild project agent-kit --write` installs a skill (`.claude/skills/dbdatabuild/SKILL.md`, a name and a description in its header, then the rules) and the JSON Schemas beside it; `--check` fails in CI when an installed copy is stale. The text is embedded in the executable, so it always matches the version, and tests keep every command, option, diagnostic code and schema it names real. It is the first **skill** of the design in plan 27 section 3.13: plan 27a keeps it as it is and adds the loader that offers a skill's name and description to an embedded agent.

Two guardrails already hold **outside the model**, as the design wants: a Build plan file carries its own hash and an edited plan is refused, and the write login is a separate variable an agent's shell does not hold.

## `DbDataKit.Agents`: the runtime as a library (plan 27a)

`Shared/src/DbDataKit.Agents` is the agent loop on `Microsoft.Extensions.AI` with no provider, host or screen (its README describes each piece). Built: the loop and the tools bound to command specs (AG03), prompting per action (AG07), limits and cost (AG08), the `agent/1` and `agent-policy/1` readers and `agent check` (AG09), context assembly, bound knowledge, the model's space, skills and model fallback (see the rows of plan 27a). Tested with a scripted fake model; nothing here calls a provider. The console runs it for back-end agents (below).

**Dashboards and reports** (plan 32 DBR20): `ViewDraftTools` offers `views_validate`, `dashboard_draft`, `report_draft`, `layout_add` and `view_pin` over `DbDataKit.Views`' strict loaders and catalog check; a draft is saved only as the person's own user document and only after the person approves (each time, after a check that spares them a draft that would be refused). The same five are tools of the Gateway's `mcp` module ([serving-layer.md](serving-layer.md)), where the check is named `view_validate` after its operation, and the drafts wait for a person there. No console agent offers them yet: the console holds no user-document store (it lives in a serving group), so a host adapter through the relay is what is missing.

## The console hosts back-end agents (plan 27a AG14 to AG17, AG29 to AG32)

The console runs `DbDataKit.Agents` for back-end agents (`ConsoleAgents`, `AgentsController`, the page `Agents` of the console). What a person can do there today:

- **Define an agent** as files in the console's directory: `agents/<name>/agent.yml` (read strictly, with `agent check` as you type) and the instruction files beside it, `skills/<name>/SKILL.md` for skills, `agent-policy.yml` for the install policy. The agent's page says what each tool will ask and from which layer (the strictest of the tool's own default, the install policy and the agent), the model's space (what is always given against its budget, the largest part named when it is over) and each skill (description, body size against the room left, an export as `.claude/skills/<name>/SKILL.md`).
- **Edit the install policy** with a form: minimums per trait, limits per scope, the data rule for cloud providers (it writes the rule `match: { model-location: cloud }`, "Agent data rules"). A change that makes the install less strict is listed with its effect in a sentence and is saved only after a confirmation; every change is in the record, naming who made it. **Tenant only** keeps a slot from falling through to a cloud provider: when the slot's local model fails, the conversation ends with a message instead of moving to a cloud model further down the slot's list. The form writes it at the top of `agent-policy.yml`, apart from the data rules, because it decides which model is called, not what an agent may do with data:

  ```yaml
  fallback:
    cloud: refuse
  ```

  Example: Ana's install must never send a conversation to a cloud model. She ticks Tenant only and saves; when her local model is down, an agent whose slot lists a cloud model second ends the conversation with a message, and the cloud model is not called.
- **Talk to an agent** (any signed-in person): the conversation, the step that waits for you with the operation's preview and traits, what each turn was given and what it used. The tools are the operations the [console's MCP endpoint](#the-consoles-mcp-endpoint) offers: the console's own and those of the servers it manages. The agent calls them **as you**, with your roles on the console and on each server, so it reaches what you may and nothing more. An agent definition names the ones it is given, as `command: user update` in its `tools:`. Each call meets the agent data rules of the model provider that answered the turn that asked for it, asks you as the install policy and the definition say, and is recorded in the install's audit as the built-in agent's. A step is answered only by the person it is for, and an approved step runs with the roles you hold when you answer: a role taken from you while it waited refuses it. Example: Vic, a viewer, asks an agent that names `user update` to make Olga a viewer. The agent's call is refused with `'user update' needs the role 'admin', and <account id> holds viewer here. Nothing ran.`, Vic is not asked anything, and Olga stays an administrator.
- **Work on a Workspace project** with the operations of a Workspace server the console manages: an agent that names them reads and changes a project's files in a draft as you. The console ships no agent made for Build projects (`build-helper`, AG14).
- **See the record**: per session who (the person), which agent and version, and each step asked, approved, denied, refused or run; usage per person, agent and install. The words of a conversation are kept 30 days; the audit rows stay (the `agents` state module).

### Evaluation sets

An agent's evaluation set is the files `agents/<name>/tests/evaluation/*.yml` beside its definition, in the format `evaluation/2`. An
administrator starts a run on the agent's page. Each case is put to the agent as a conversation of its own, with the model its slot is bound to.

The case's `fixtures` say what each tool returns when the agent calls it, by the tool's name. The tools run nothing during an evaluation: the
console answers each call from the fixture, so a run changes nothing on the console or its servers, and the result does not depend on who started
it. A fixture is a text, or a mapping or a list that the tool gives back as JSON. A tool returns its one fixture whatever the agent passes it.

```yaml
evaluation: 2
task: Who can sign in?
fixtures:
  user_list:
    users:
      - { id: u1, name: Ana, role: admin, enabled: true, credentials: 1 }
      - { id: u2, name: Bo, role: viewer, enabled: true, credentials: 1 }
expect:
  - tools-called: user_list
  - answer-contains: Ana and Bo
```

The agent calls `user_list`, reads the two people, and the case passes, whether Ana started the run or an automatic run did.

When the agent calls a tool the case gives no fixture for, the model reads an error, and the case fails with the reason:

```
The agent called user_update, and the case gives no fixture for it: add each under `fixtures` with what it returns.
```

An agent that keeps memories (`memory:` in its `agent.yml`) remembers and forgets during an evaluation as the person `evaluation`. Each run of a
case starts with no memories, and the console forgets what the run wrote when the run ends, so a case's result never depends on another case or
an earlier run. The memories never reach the console's own memory store. During an evaluation the memory tools run without asking, whatever the install's policy or the agent says:
nobody is there to answer, and what they write lives only as long as the run. Example:
`people-helper` keeps memories about people, and its case `short.yml` asks it to remember that Bo prefers short answers. The agent calls
`memory_remember`, and its next step in that run is given the memory. The next case of the set, and the same case in the next run, start without
it. A case can check the call with `tools-called: memory_remember`; it needs no fixture for the memory tools.

A case in the earlier format, `evaluation: 1`, is refused with its file named. Its `fixtures` were texts given with the task; move them into
`task`.

### Agent projects

A Workspace project of kind `agent` holds agents as files, edited in the Workspace's screens like any other project:

```
agents/support/agent.yml                       the definition (agent/1)
agents/support/instructions.md                 the instruction files the definition names
agents/support/knowledge/refunds.md            knowledge this agent alone reads
agents/support/tests/conversations/refund.yml  scripted test conversations
agents/support/tests/evaluation/refund.yml     cases of the evaluation set
skills/lookup-order/SKILL.md                   skills the project's agents name
knowledge/naming.md                            knowledge every agent of the project reads
```

The folder names are the console's own (`agents/`, `skills/`). The draft's check reads every file with the runtime's readers and names what is missing:
an instruction file, a skill or a subagent the definition names, or a folder whose name differs from the definition's `name`. It does not check the
names of the agent's tools: the Workspace has no list of the operations the console and the Gateway offer.

Under a knowledge file, the editor says which agents of the project the text reaches, as typed and before it is saved:

- **Given from the start**: an instruction or a guardrail whose `about` subject the agent works on (its definition's `scopes`), or that has no `about`.
- **Given once it is in play**: an instruction or a guardrail about a subject that only reaches the agent when a tool call or the conversation brings it in.
- **Found by search**: a reference item.
- **Does not reach**: `for` names another agent or audience, or the item is about a subject outside what the agent's scopes allow.

An agent of another project is not listed. A project of this kind publishes nothing yet. An agent reaches a Runner through the Runner's API ([Unattended agents on a Runner](#unattended-agents-on-a-runner)).

### Scripted test conversations

A scripted conversation is a file with what a person says, the replies the model gives, what each tool returns and what must hold after each turn.
The Workspace's **Conversations** tab runs every file of the saved draft (the operation `conversation run`), and no model is called, so a
run needs no model connection or key, costs nothing and gives the same result every time. It tests the definition around the model: which tools the
agent has, which knowledge and instructions each turn is given, how a skill loads, and whether the definition's limits stop the conversation. To
score what a real model answers, run the agent's evaluation set.

```yaml
conversation: 1
title: A refund is looked up before it is answered
in-play: [semantic-model:Sales]          # what the person is looking at when the conversation starts
fixtures:
  order_show: {id: 7, total: 40}         # what each tool returns, by the tool's name
turns:
  - user: Can order 7 be refunded?
    model:                               # the model's replies, in order
      - call: order_show
        with: {id: 7}
      - say: Yes, up to 40.
    expect:
      - tools-called: order_show
      - given: knowledge/refunds.md      # an instruction file or a knowledge item the model was given
```

The checks are `tools-called`, `tools-not-called`, `tools-failed`, `given` and `not-given`. There is no check of the answer's text, since the file
writes the answer. A turn also fails when a tool is called that has no fixture, when the agent asks the model again after the last reply, or when a
reply is left unused. Approvals are not asked for: a tool whose call a person would approve answers from its fixture.

## MCP clients

An MCP client is the program an outside agent connects through, such as Claude Desktop, Claude Code or Cursor. Its model runs outside the
product, so the console knows it through an **external model connection**: a connection file of kind `model-provider` with `provider: external`,
which an administrator defines like any other model provider, with no address or key and with the properties the administrator gives it, such as
its `locality`:

```yaml
# connections/outside-agents.yml
schema: connection/2
kind: model-provider
name: outside-agents
model_provider:
  provider: external
  locality: cloud        # where the outside agents' model runs: cloud or local
```

It is listed with the other model providers on the Models tab of the Agents page, where an administrator adds one with the kind `external`.
A slot is never bound to it and Test does not apply to it, because its model runs in the outside agent and the console never calls it.

A person registers a client by picking one of the external connections available to them, and owns the client. Until access to connections by
role exists, every signed-in person may use every external connection, so the administrator decides whether outside agents can connect at all by
whether such a connection exists. With none, a person cannot register a client:

```
The client was not registered: there is no external model connection for an outside agent to connect through. Ask an administrator to add one.
```

A client's tokens are access tokens of the identity home (`ddk_...`), the same kind a person makes at the home. When a person asks for a token,
the console asks the home to make one for the client's owner and keeps only the token's id, with the client it was made for. Each token signs
in as that person, through that client:

```
POST /api/agents/clients               {"name": "claude-desktop", "connection": "outside-agents", "description": "Claude Desktop on my laptop"}
POST /api/agents/clients/<id>/tokens   {"days": 30}
  -> {"token": "ddk_3f9c...", "user": "<the person's id at the home>", "client": "claude-desktop", "record": {...}}
```

The token is shown once. The agent sends it as `Authorization: Bearer ddk_...` and acts as the person who registered the client, with the roles
the identity home gives that person. The same token signs the person in at the Gateway that holds the home, for example at its `mcp` module.
`GET /api/agents/whoami` answers who a token signs in as:

```json
{"person": "<the person's id at the home>", "personName": "Tess", "role": "viewer", "connection": "mcp-client", "client": "claude-desktop", "clientId": "<id>", "modelConnection": "outside-agents"}
```

- A client's name is unique per person, compared without regard to case, and only tells that person's clients apart. Two people may each
  register `claude-desktop`, and Tess's `Claude-Desktop` is the same name as her `claude-desktop`.
- The rules reach a client through its connection, not its name. A client's calls are matched by the agent data rules through its connection: a rule on `model-provider: outside-agents`, or on
  `model-location: cloud` when the connection's `locality` is `cloud`, holds for every client registered through it. A rule with
  `match: { agent: outside }` holds for every outside agent, through every connection, including one added later. A rule cannot name a client:
  its name is only its owner's label. `GET /api/agents/clients` lists your clients, each with its connection, the rules that hold for it and its
  tokens; the secret of a token is never listed again. `GET /api/agents/clients/connections` lists the external connections you may register a
  client through, each with its locality.
- A client carries the rules of the connection it was registered through, which an administrator sets in the install policy. Registering a
  client sets no rule, and a person cannot add one to their client. An administrator who wants people to choose defines two external
  connections, such as `outside-agents` and `outside-agents-no-data`, with the rule `match: { model-provider: outside-agents-no-data }`,
  `actions: { reads-data: refuse }` on the second; a person picks one of them when registering a client, and the client's agent may read data
  through the first and not through the second.
- A token lasts 90 days unless `days` says otherwise, and at most 365 days or the lower maximum the home is set to.
- At each call the console asks the home who the token signs in as, and keeps the answer for one minute. A token revoked at the home, or a person
  disabled there, is therefore refused at the console within a minute. While the home does not answer, a token the console has no answer for is
  refused, and no token can be issued: the request answers 502 with the reason.
- The console asks the home for a client's token as itself, with `admin` on the Gateway that holds the home, and only for the signed-in
  person's own client or for a service account an administrator named. A person cannot make a token through a console as herself: the home has
  no such call, so the console records which client a token is for before the token exists.
- The same token signs its person in at the modules of the Gateway group whose home made it, which check it against the home's store. The Runner and the Workspace accept only
  the console's own tokens: an agent reaches them through the console's `/mcp`, which calls them as the person with the rules and approvals of the
  client. One place decides an agent's data rules, and no server other than the Gateway calls the home. Example: Tess's `claude-desktop` token
  reads a model at the Gateway's `mcp` module directly, and runs a Runner task through `task_run_on_<runner>` at the console, where her client's
  rules and the approval inbox apply. Tess connects Claude Code to the Gateway with the same token:

  ```
  claude mcp add --transport http gateway https://gateway.example.com/-/mcp --header "Authorization: Bearer ddk_3f9c..."
  ```
- The home makes tokens only for its own people and service accounts. One of the console's own administrators is not one of them, and is told so
  when asking for a token: "No token was made: the tokens of an MCP client are tokens of the identity home, and the home does not know the client's
  owner. ..." Such an administrator signs in through the home to use an MCP client.
- A token the home made for anything else, such as a personal access token a person made at the home for Excel, does not sign in at `/mcp`: it is
  not a token of a client, so the console cannot tell which connection's rules hold for it. The answer is 401, saying which token is needed.
- Revoking a token (`DELETE /api/agents/tokens/<id>`) refuses its next call at the console at once, and revokes it at the home. Removing the client
  (`DELETE /api/agents/clients/<id>`) revokes every token issued for it, at the console and at the home. When the home cannot be reached, the
  console still refuses the token and answers 502, saying that an administrator of the home can revoke it there. Removing an external connection removes every client registered through it in the same way, and their tokens: Tess's
  agent, connected through `outside-agents`, is refused its next call once an administrator removes `outside-agents`, and her client is no longer
  listed. A step the client asked for that waits in the inbox does not run once its client or connection is gone. The record keeps an entry when a
  client is registered (`mcp-client-registered`) and when it is removed (`mcp-client-removed`), saying when the removal came with its connection.
- You see and remove your own clients. An administrator lists everyone's with `GET /api/agents/clients?all=true`, can remove any of them and
  revoke any of their tokens, but cannot issue a token for another person's client, because it would sign in as that person.
- An administrator may register a client for a service account of the home, by its name: `POST /api/agents/clients` with
  `{"name": "nightly", "connection": "outside-agents", "serviceAccount": "nightly-reports"}`. The service account owns the client, the
  administrator issues its tokens, and they sign in as the account, with the roles the home gives it. The account needs a role in the console's
  app at the home to sign in. Example: a scheduled job on a build machine uses the client `nightly` of the account `nightly-reports`, whose
  roles the home sets, and keeps working when the administrator who set it up leaves.
- A client registered before clients had an external model connection names no connection. It stays listed, with no connection, and every call
  with one of its tokens is refused as an unknown token's is: the same 401 with the same message, at `/mcp` and `/api/agents/whoami`. Nothing removes such a client; its owner removes it and registers it again through a
  connection. Example: Bob registered `cursor` before connections existed; Cursor's calls get 401, `cursor` is still in Bob's list with no
  connection, and Bob removes it, registers `cursor` through `outside-agents` and gives Cursor the new token.
- A request signed in with a client's token reaches the console's MCP endpoint (`/mcp`) and `/api/agents/whoami`, and gets
  403 anywhere else. An agent therefore cannot register a client or issue itself a token; the person does that with their own sign-in.
  An agent reaches an area of the console once that area's calls are operations, through `/mcp`, so every call an agent makes meets the agent
  data rules, the approvals and the audit. Example: an agent with Tess's client token calls `GET /api/agents/definitions` and gets 403 ("A token
  made for an outside agent reaches only what an outside agent needs"); the same call in Tess's browser works.

The tab **MCP clients** of the Agents page is where you connect an outside agent. It lists your clients with their connection, the rules that hold
for them and their tokens, with when each token last signed in to the console. You register a client there by picking its connection, issue it
a token, revoke a token and remove the client. An administrator can fill in a service account there to register the client for that account. An
administrator also sets there the rule for every outside agent through the client's connection (`match: { agent: outside, model-provider:
<connection> }`). A change that makes the install less strict is saved only after a confirmation, as on the policy tab.

The tab shows the two lines to put in the agent's MCP configuration: the console's endpoint and the token as a bearer header. Example, for a
token Tess has just issued for her client `claude-desktop` on `https://console.example.com`:

```
https://console.example.com/mcp
Authorization: Bearer ddk_3f9c...
```

Before a token is issued, the second line shows a placeholder. The token appears in the lines only right after it is issued; after the page is
reloaded, the placeholder is back, and the console cannot show that token again.

A registration always names its connection, even when only one exists. One that names none is refused, naming the field and the connections you
may use:

```
The client was not registered: 'connection' is required, the external model connection it connects through ('outside-agents').
```

## The console's MCP endpoint

The console answers MCP at `https://<console>/mcp`, over streamable HTTP: each JSON-RPC message is a `POST`, and each answer is one JSON
document. The console opens no stream and keeps no session. An agent connects with a token of one of your [MCP clients](#mcp-clients) as a bearer
token. Example, for Claude Code:

```
claude mcp add --transport http dbdatakit https://console.example.com/mcp --header "Authorization: Bearer ddk_3f9c..."
```

The tools are the console's operations: the same lines as the second part of the console's file of tools (`golden/mcp-tools.txt`, below), today
`user_list`, `user_update`, `user_credential_remove`, `invite_create`, `invite_list`, the servers' tools ([The console's servers](#the-consoles-servers)),
the knowledge tools ([The console's knowledge](#the-consoles-knowledge)), the deploys of builds ([The console's deploys](#the-consoles-deploys)) and `approval_status`. Every tool runs as you, with your role
in the console. An agent of a viewer that calls `user_list` reads:

```
'user list' needs the role 'admin', and <account id> holds viewer here. Nothing ran.
```

The endpoint also offers the operations of the servers the console manages: the Workspace, the Runner, the Gateway and the identity home. Each
server writes its operations once, with `DbDataKit.Operations`, and its own screens and command line use them. The console offers them beside its
own, so there is one endpoint, one inbox and one audit, and no server's action is written a second time as a console operation. The Workspace,
the Runner, the Gateway and the identity home offer their operations today ([The Workspace's tools](#the-workspaces-tools), [The Runner's
tools](#the-runners-tools), [The Gateway's tools](#the-gateways-tools), [The identity home's tools](#the-identity-homes-tools)).

- **The tool's name** is the operation's, then `_on_` and the server's name in lower-case words. Example: the operation `package publish` of the
  Runner named `Runner East` is the tool `package_publish_on_runner_east`, and its description ends with "on the server runner-east". Its input and
  output schemas and its traits are the ones the server lists. Two servers whose names give the same words are told apart by their ids.
- **Where the list comes from**: the console asks each server that joined it for its operations through its relay, as itself. It asks every server when
  the console starts, and a server again as soon as it joins. A server that does not answer then is asked again a few times, after 2
  seconds, then 5, 15, 60 and 300. After those tries, a server that has not answered once since the console started is asked every five minutes
  until it answers or is forgotten. Example: Ana restarts the console while the Workspace is down for a ten-minute upgrade; the Workspace's tools
  are listed at the first try after it is back, and nobody has to talk to an agent first. A server that answered before keeps its list after those
  tries. The console keeps each server's list for five minutes, and an agent's call asks again for a list that is
  older. A server that does not answer keeps the tools it listed last. A server that has never answered is not listed. `agent check` and the
  Agents page check a definition against the lists the console holds, so a definition that names `file write on workspace` passes right after
  the console starts, before anyone has talked to an agent. An operation the console cannot
  read (an effect class or a trait it does not know) is left out, and the console's log names it and the reason.
- **What happens to a call**: the console checks the operation's needs ([Who may run an operation](#who-may-run-an-operation)) against the roles
  you hold on that server and on the project the input names, the same roles the relay gives you there: the roles the identity home gives you on
  that server and on its projects, or your role in the console, each limited by what the server lets the console grant. Then the agent data rules apply, and a change waits in your inbox on the console, as for the console's own tools. When the call may run, the console sends it to the server as you, and the server
  checks the needs again with its own copy of the operation. A refusal or failure from the server is the tool's error, starting with the server's
  name. When the server's failure lists problems, each with its line (a file that does not read), the agent reads each one on a line after the sentence. The install's audit has one entry for the call, with the server in the operation's name (`package.publish.on.runner_east`).
- **What the server records**: the server records the call as yours, as it records a call you make on its screens. The console sends the name of
  the MCP client the agent called through with the call, and the server adds it to the details of its entry (`MCP client 'claude-desktop'`). The name travels in the header `X-DbData-Mcp-Client`. The
  server reads the client's name for its record only: it decides the call as yours. A call the console's built-in agent makes names the model
  provider that answered the turn that asked for it instead, in the header `X-DbData-Model-Provider`, and the server's entry says
  `built-in agent on 'claude-prod'`. A call you make yourself, through the console's screens, names neither.
- **On the server**, `MapServerOperations` (`DbDataKit.Web`) serves the list at `GET /api/v1/operations` and runs one operation at
  `POST /api/v1/operations/<noun>/<verb>`, behind the management API's token check. A call there runs as the person the token names. The console's
  own token, which names no person, can read the list and cannot run an operation.

Example: Ana's agent calls `package_publish_on_runner_east` to publish a package to `dev`. The call waits in Ana's inbox on the console. When Ana
approves it, the console sends it to the Runner as Ana, and the Runner publishes the package if Ana holds the role the operation needs there.

Example: Ana's agent, connected through her MCP client `claude-desktop`, writes `models/regions.yaml` with `file_write_on_workspace`, and Ana
approves it. The Workspace's management audit then has an entry `file.write` by Ana, with `MCP client 'claude-desktop'` in its details.
When Ana asks the console's chat, answered by the model provider `claude-prod`, to write the same file and approves it, the entry has
`built-in agent on 'claude-prod'` in its details. When Ana saves the file on the Workspace's Files screen, its entry names neither.

### The console's servers

The servers the console manages and the join tokens they join with are operations of the console. The Servers screens call them as the signed-in
person, and an agent calls the same tools through `/mcp`. Every one but `server_link_list` needs `admin` on the console, because each one decides
which machines the suite trusts or what they may do.

| Tool | What it does |
| --- | --- |
| `server_list` | the servers the console manages, with how each is |
| `server_link` | link a Runner group with a Gateway group: each group's settings get the other's address, and the trust policy gets a rule for each direction; a Gateway group linked with another Runner group is moved |
| `server_unlink` | remove the link of a Runner group with a Gateway group: both groups' entries and the policy's rules for the pair go |
| `server_link_list` | the links of Runner groups with Gateway groups, with what is wrong with each, and the groups with no partner; a viewer may read it |
| `server_join` | hand an instance the key of its Runner group |
| `group_key_take` | replace the console's copy of a Runner or Gateway group's key with the key an instance of the group holds |
| `server_forget` | forget a server: its screens and its calls through the console end |
| `server_forget_instance` | forget one instance of a server's group at an address it no longer runs at; the group and its other instances stay |
| `join_token_list`, `join_token_create`, `join_token_cancel` | the join tokens that wait, make one with the command that spends it, cancel one |

An agent's `server_join`, `group_key_take`, `server_forget`, `server_forget_instance` and `join_token_create` ask you every time. `server_forget`, `server_forget_instance`, `server_unlink` and `join_token_cancel` count as deletes (the trait `deletes`), and `server_link` asks as the policy says for a change. `join_token_create` keeps a
role ceiling, the most the console may do on the server that joins, so it is marked as storing roles. The install's audit has one entry for each
call, written by the operation, with the server's id or the token's product as its target.

`join_token_create` with the product `host`, the `machine` it joins (such as `runner-1.example.com`) and `services` (such as `["runner:eu",
"gateway"]`) makes a machine's token: the answer holds the `dbdatakit join` command with the token and the machine in it, and the token in `token`.
The host's certificate names that machine, spelled as the token spells it; a host that joins under another name is refused ([suite-trust.md](suite-trust.md#a-machines-name), [host-service.md](host-service.md#joining-a-console-on-another-machine)).

### The console's zones

`zone_list` lists the zones of the trust policy: each zone's groups, the secrets it holds, the zones it may copy them to, where it keeps them
(`openbao`, `hashicorp-vault` or `azure-key-vault`) and the machines of its OpenBao nodes, with whether each machine has joined the console
([vaults.md](vaults.md#a-zones-vault)). It needs `viewer`, as reading the policy does, and only reads. The Trust policy screen's Zones section calls
the same operation.

### The console's releases

The releases of the Releases screen are operations of the console. The screen calls them as the signed-in person, and an agent calls the same tools
through `/mcp`. Reading needs `viewer` on the console; every change needs `admin`.

| Tool | What it does |
| --- | --- |
| `release_list`, `release_show` | the releases with their items and each item's state |
| `release_create` | a draft: packages on Runners and definitions on Gateways, each moved from one channel to the next, in order |
| `release_approve` | the one approval of a draft; the approver needs `admin` on every item's target server, and a refusal names each item that lacks it. It also approves each action version in the release ([publishing.md](publishing.md#approving-a-version-of-trusted-code)) |
| `release_start`, `release_resume` | promote the items in order as the person, stopping at the first that fails; resume starts again at that item |
| `release_abandon` | stop a release that has not finished; the items that ran stay promoted |

An agent's `release_approve`, `release_start` and `release_resume` ask you every time. Example: Ana asks her agent to ship `november`; the agent
makes the draft, and its approval waits in her inbox until she answers. The install's audit has one entry for each change, written by the
operation, with the release's id (the name for `release_create`) as its target.

### The console's deploys

A build of a Workspace project goes to a Runner through the console, and its runs there are read through the console
([publishing.md](publishing.md#deploying-a-build-from-the-control-service), [Runs of a deployed build](publishing.md#runs-of-a-deployed-build)).
These calls are operations of the console. The Builds, Runs, Deploy and Provisioning tabs of a Workspace project call them as the signed-in person,
and an agent calls the same tools through `/mcp`. Each tool needs only `viewer` on the console. The console asks the Workspace server whether you may
read the project the build comes from, and the Runner, or for `deploy_handover` the Gateway, decides what you may do there: publish a version, run a task, test a login or activate a
version. A refusal of either is the tool's error, in that server's words. A build is named by its Workspace server (`workspace_server`), its
`workspace`, its `project` (the project's name in the workspace), the `draft` it was made in and its `build`; `deploy_list` takes the same names
to narrow its list, and each deploy it lists names them too.

| Tool | What it does |
| --- | --- |
| `deploy_list` | the deploys of a Workspace server's builds, newest first: what went where, by whom, its build record, and what the target answered or why it refused |
| `deploy_create` | deploy a build to a Runner's channel, staged or served; in a production channel, a package that declares a preflight is staged, checked by its preflight, then served; `confirm_preflight` activates although the preflight found errors |
| `deploy_handover` | make the console the owner, on a Gateway, of what the Workspace servers' publisher keys published there |
| `deploy_binding_test` | try the login a deploy's channel binds to a slot, on the Runner; no value comes back |
| `deploy_activate` | activate the version a deploy staged in production for its preflight, once the run has ended; `confirm` when the preflight found errors |
| `deploy_contract` | run a Store model's contract plan that you read and approved, once the Gateways say that no published consumer reads what it drops |
| `deploy_run_start` | start a task of what a deploy put on a Runner; with `answer`, wait up to 10 seconds for its answer |
| `deploy_run_show`, `deploy_run_newest` | a run with its log and the steps of the name asked for, and the newest run of a task in the deploy's channel |
| `deploy_run_answer` | the answer of a run started with `answer` (the rows of a preview), as JSON text; it is passed on and kept nowhere |
| `deploy_run_warning` | what a run would warn of because a read slot the channel leaves unbound reads production's connection |

The answers carry the Runner's own records: a deploy answers the Runner's answer to `package publish` (`published`), a run started answers its
answer to `task run`, and a run read answers its answer to `run show`. A deploy to a Gateway and a preview of an app are not tools yet: the Builds
tab sends them to `POST /api/deploys` as before. `deploy_create` refuses a Gateway as the target, naming the Builds tab.

A refusal carries what came before it in its details:

| Key | When | What it holds |
| --- | --- | --- |
| `steps` | `deploy_create`, `deploy_handover`, `deploy_run_start`, `deploy_contract` | the steps made before the refusal, in words |
| `deploy` | `deploy_create` | the record the console kept of the refused deploy, as `deploy_list` gives it |
| `deployed` | `deploy_create` | what the Runner answered when the version was staged but not activated (a preflight that found errors, or one that could not start) |
| `adopt` | `deploy_create` | the data source a target asks to adopt |
| `activation`, `message`, `active`, `preflight`, `deploy` | `deploy_activate` | what became of the activation, the preflight it was checked against, and the deploy |
| `code`, `findings`, `not_checked`, `confirm`, `consumers`, `hash` | `deploy_contract` | the compatibility check's hold: the nodes that read what the plan drops, the servers not asked, the confirmation each needs (in `allowConsumer`), and the plan's hash |

Example: Ana's agent calls `deploy_create` to serve `orders` in `prod`. The call waits in Ana's inbox. When she approves it, the console stages the
version, runs its preflight, and the preflight finds an error. The agent reads "The preflight of version 4 found 1 error, so it was not activated in
prod: ...", then the details with the steps, the preflight's findings and the deploy's id. With Ana's word it calls `deploy_activate` with
`confirm`, which waits in her inbox again.

An agent's `deploy_run_start`, `deploy_contract`, `deploy_activate` and `deploy_handover` ask you every time, and `deploy_create` asks as the
policy says for a write of definitions (the trait `writes definitions`). A run that carries the statements of a task that creates, alters or drops tables shows those statements in
your inbox, and the console signs them once you approve ([The Runner's tools](#the-runners-tools)). The install's audit has one entry for each call,
written by the operation, with what the call acts on as its target: the deploy's id, the Runner for `deploy_create`, the Gateway for
`deploy_handover`. The deploy's own
entries (`build.deploy`, `build.run`, `build.activate` and the others) say what the deploy did, as before.

### The console's connections

The connections of outside systems that the Connections screen keeps (the files in `connections/`) are operations of the console. The screen calls
them as the signed-in person, and an agent calls the same tools through `/mcp`. Listing needs `viewer` on the console and never shows a secret;
every other tool needs `admin`.

| Tool | What it does |
| --- | --- |
| `connection_list` | the connections with their kind, endpoint and sign-in, each secret's reference and whether it can be read, and the file's problems |
| `connection_template` | a starting file for a kind (`http`, `model-provider`, `smtp`, `sftp`, `s3`, `database` with the engine as `flavor`, and the others), its secrets written as references |
| `connection_check` | what is wrong with a file, each problem with its line; it saves nothing |
| `connection_write` | save a file that reads; a file with errors is not saved, and the call fails with its problems, each on its line |
| `connection_remove` | remove a connection; an external model connection takes its MCP clients and their tokens with it |
| `connection_test` | sign in as the file says and call the system once: whether it was reached and accepted the sign-in. A database connection is tested on a Runner named in `server`: the console sends the connection there, the Runner opens it with the login it holds, and for SQL Server the answer lists the databases the login can open |
| `connection_revoke` | ask the provider to revoke an authorization-code connection's refresh token, and forget it here |

An agent's `connection_remove` asks you every time. Two steps of the screen are not offered to an agent, because their input is a secret: typing a
secret into the secret store, and pasting a webhook address to split into its template and its secret parts. A secret told to an agent has already passed through its model provider and the conversation, so the agent tells its person to type it on the Connections screen instead. The consent page of an
authorization-code connection is a step in the browser, so the screen's Authorize button stays the only way to give consent. The install's audit
has one entry for each change, written by the operation, with the connection's name as its target and never a secret.

Example: Ana saves `crm.yml` with a key typed into the file, on the Connections screen or through her agent's `connection_write`. The file is not
saved. The screen shows the error on line 8. Her agent reads:

```
connections/crm.yml has errors, so it was not saved.
connections/crm.yml:8:3: error DBD-CONN-006: `sign_in.key_secret` is not a secret reference: Unknown secret reference scheme; expected secret:, env:, file:, dpapi: or vault:. Use secret:, env:, file:, keyring: or dpapi: (a key is never written in the file).
```

The install's audit has the entry `connection.write` for `crm` with the outcome `failed`.

### The console's delivery

The Delivery page's channels, outbox, alert rules and subscriptions are operations of the console. The page calls them as the signed-in person, and
an agent calls the same tools through `/mcp`. A person's own messages and subscriptions and everyone's are separate tools, so the role decides who
may call each.

| Tool | What it does | Role on the console |
| --- | --- | --- |
| `delivery_show` | each channel with the connection each release channel binds and whether it can be used, the outbox's counts and the retry policy | viewer |
| `delivery_channel_test` | sends a marked test message through a channel's connection in a release channel (`prod` when none is given) and gives what the far side answered | admin |
| `message_list`, `message_show` | your messages in the outbox, without their words, and one with each try | viewer |
| `message_list_all`, `message_show_any` | everyone's messages, and anyone's one | admin |
| `message_requeue` | sends a parked message again | admin |
| `alert_list`, `alert_set` | the alert rules with what is failing now, and one rule changed | admin |
| `subscription_list`, `subscription_create` | your subscriptions to dashboards, reports and pages, and a new one for you | viewer |
| `subscription_update`, `subscription_remove`, `subscription_pause`, `subscription_resume`, `subscription_run`, `subscription_runs` | changes, removes, pauses, resumes or sends now a subscription that is for you or that you made, or lists its runs | viewer |
| `subscription_list_all`, `subscription_create_for` | everyone's subscriptions, and a new one for another person | admin |
| the same tools ending in `_any` | the same steps on anyone's subscription | admin |

The Delivery page of an administrator calls the tools for everyone's; a viewer's page calls the tools for their own. A subscription or a message
that is someone else's is not found for a viewer. A refusal carries the word the page tells refusals apart by, such as `stale` for a subscription
changed since it was read or `not_bound` for a release channel the channel has no connection in. Example: Bo's agent calls `subscription_pause`
with the id of Ana's subscription and is told there is no such subscription.

`delivery_channel_test`, `message_requeue` and `subscription_run` send a message (the trait `outward`). The install's audit has one entry for each
change, written by the operation, with the channel, message or subscription as its target (the subscription's name for `subscription_create`).

### The console's knowledge

The checks of the Knowledge page are operations of the console. The page calls them as the signed-in person, and an agent calls the same tools
through `/mcp` or in the console's chat. Each reads definitions and needs `viewer` on the console.

| Tool | What it does |
| --- | --- |
| `knowledge_check` | checks the install's and the project's knowledge as a publish would: each problem with its file and line, every subject against what exists, and what each item adds to the agents it reaches against their budgets |
| `knowledge_orphans` | lists the items whose subjects are all gone, so they reach no agent |
| `knowledge_context` | says what an agent would be given, in order, with each part's tokens against its budget, for the subjects in play |

An agent definition names them as commands. Example: an agent whose `tools:` has `- command: knowledge check` passes `agent check`, and in a
conversation with Vic it checks the knowledge as Vic. `knowledge_orphans` needs the catalog of what exists, which the Knowledge page's subjects
tab makes. Without it the tool fails with an error that says how to make the catalog, rather than answering an empty list, because an empty list would read as "nothing is orphaned" when nothing could be checked.

`dbdatakit-console knowledge check` and `dbdatakit-console knowledge context` on the command line count an agent's tools as the running console counts the
console's own operations. The command line runs without the console, so it does not know the operations of the servers the console manages: it leaves
them out of an agent's fixed part and prints a line that says so. Example: for an agent whose `tools:` names `user update` and `file write on
workspace`, the command line counts the description of `user update` only; the Knowledge page's Check tab counts both.

The console's other command-line verbs, such as `bundle show` and the `service` verbs, describe the console's machine, not the work, and an agent
is not offered them.

### The Workspace's tools

An agent authors on the Workspace with these tools. The tool names below are for a Workspace listed under the name `Workspace`; each name ends
with the name the console lists the Workspace under.

| Tool | What it does | Role it needs |
| --- | --- | --- |
| `project_list_on_workspace` | lists the projects, with their kinds and how many drafts each has | viewer on the Workspace |
| `project_create_on_workspace` | makes a project of a kind (`app`, `build`, `store`, `sync`, `integration`) from the kind's starter | admin on the Workspace |
| `draft_list_on_workspace` | lists a workspace's drafts, with their owners | viewer in the workspace |
| `draft_create_on_workspace` | makes a draft of a workspace: your own branch, started from the workspace's current commit | author in the workspace |
| `draft_abandon_on_workspace` | abandons your own draft, with what was not merged | author in the workspace |
| `draft_changes_on_workspace` | lists the files a draft changed, and whether some are not committed yet | viewer in the workspace |
| `draft_commit_on_workspace` | commits your own draft's changes, in your name | author in the workspace |
| `draft_merge_on_workspace` | merges a draft into its workspace, in your name; a conflict changes nothing | approver in the workspace |
| `draft_check_on_workspace` | checks one project of a draft with its kind's validators, each finding with its file and line | viewer in the workspace |
| `matrix_show_on_workspace` | shows how each engine of a build draft's connections supports each construct of DuckDB's SQL | viewer in the project |
| `model_columns_on_workspace` | turns the columns a query on a build project's connection returns into the types a model declares | viewer in the project |
| `conversation_run_on_workspace` | runs an agent project's scripted test conversations, with no model called, and answers each turn's calls, answer, what was given and which checks held | viewer in the project |
| `knowledge_preview_on_workspace` | says what a knowledge file of an agent project is about and which agents of the project it reaches | viewer in the project |
| `test_run_on_workspace` | runs a draft's tests, each test's outcome and how the tests ran: an integration's in the Workspace's sandbox, a build project's metadata and model tests on a DuckDB with no database, a failing one with its violating rows | author in the project |
| `script_test_on_workspace` | compiles a Sync draft's script and runs it against generated input in the Workspace's sandbox, with no connection: each case, the lines it logged and how it ran | author in the project |
| `file_list_on_workspace`, `file_read_on_workspace` | list a draft's files and read one | viewer in the project |
| `file_write_on_workspace`, `file_delete_on_workspace` | write or delete a file of your own draft | author in the project |
| `recording_add_on_workspace` | add a Runner's recording of a run (an `http-recording/1` file) to the tests of your own draft, uncommitted; it asks you every time, and the approval shows each request and answer of the file | author in the project |
| `build_start_on_workspace` | starts a build of a draft: the kind's check, then what the project publishes | author in the project |
| `build_show_on_workspace` | shows a build's status and, once it ended, its findings | viewer in the project |

Every tool that acts in a draft takes the workspace as `workspace`, the draft's id as `draft`, and a project's name in the workspace as
`project`. A draft is its owner's: a write, a
commit or an abandon of someone else's draft is refused with "A workspace is its owner's." A change waits in your inbox like any other agent's
change, and the Workspace runs it as you once you approve it. The Workspace records each change it runs in its management audit as yours, with the agent's MCP client in the entry's details.

A role in the project is a role you hold on the whole Workspace or in that project. Example: Bo is a viewer on the Workspace and an author in
the project `sales`. Bo's agent may call `file_write_on_workspace` in `sales` and is refused it in `orders`, as Bo is on the Files screen
([Who may run an operation](#who-may-run-an-operation)).

Example: Ana asks her agent to add a model to the Store project `territories`. The agent calls `draft_create_on_workspace`,
`file_write_on_workspace` and `draft_commit_on_workspace`, and each call waits in Ana's inbox until she approves it. The agent then calls
`draft_check_on_workspace` and `build_start_on_workspace`, and reads the build's findings with `build_show_on_workspace`. Publishing the
build is done on the console's Builds tab: an agent cannot publish a build yet. An agent cannot preview a build or ask for a Build draft's
compile or sample yet either.

### The Runner's tools

An agent publishes packages to a Runner, starts and stops its tasks and reads its runs with these tools. The tool names below are for a Runner
listed under the name `Plant`.

| Tool | What it does | Role on the Runner |
| --- | --- | --- |
| `package_list_on_plant`, `package_show_on_plant` | lists the packages with the version each channel serves, or shows one package's versions, channels and slot bindings | viewer |
| `package_publish_on_plant` | publishes a version of a package to a channel, served at once (`mode: serve`) or staged until every runner of the group is ready (`mode: stage`) | admin |
| `channel_list_on_plant` | lists the channels with the packages and versions each serves | viewer |
| `task_list_on_plant` | lists the scheduled tasks, when each runs next, its last run and whether it is paused | viewer |
| `task_run_on_plant` | starts a run of a task now, apart from its schedule | operator |
| `task_pause_on_plant`, `task_resume_on_plant` | stops a task's schedule, or starts it again | operator |
| `run_list_on_plant`, `run_show_on_plant` | lists the runs, newest first, or shows one run with up to 200 lines of its log | viewer |
| `run_recordings_on_plant` | lists what a recorded run kept of each HTTP slot: requests, size, why recording stopped early (a viewer sees the list; the file is an operator's) | viewer |
| `run_recording_on_plant` | reads one slot's recording (an `http-recording/1` file, with the run's `channel`), to pass to `recording_add_on_workspace`; it holds what the API answered | operator |
| `run_cancel_on_plant` | cancels a run that has not started, or asks a running one to stop | operator |
| `binding_set_on_plant`, `binding_remove_on_plant` | binds a package's slots to connections in a channel, or unbinds one slot | admin |
| `setting_show_on_plant` | shows whether versions must be signed (`require_signatures`), whether production needs a trial run (`require_trial_run`), the largest file, and the tasks' `limits` | viewer |
| `setting_set_on_plant` | turns `require_signatures` or `require_trial_run` on or off (`value`), or replaces the tasks' `limits` (`default`, `ceiling`, and a list of `packages`, each with `timeout`, `memory_mb` and `cpu`) | admin |
| `label_list_on_plant` | lists an instance's labels, each with who set it: `admin` for a person, `reported` for what the instance says about itself | viewer |
| `label_set_on_plant` | sets the labels an administrator gives the machine of a running instance, as a whole list, such as `["gpu", "site:oslo"]`, in the group's `runner.yaml` | admin |
| `connection_test_on_plant` | opens a connection the Runner holds with the login it resolves there, and says how far it got (`connection`, `login`, `connect`); for SQL Server it lists the databases the login can open | admin |
| `lineage_show_on_plant` | shows the Runner's lineage: its packages' deployments, the outside systems their tasks read and write, the tables their designs name, and the newest run along each edge | viewer |

`package_publish` takes the package's manifest (`package.yaml` as text) and its files. A file is given in one of two ways:

- With its content, in base64 (`content_base64`). The Runner stores the file first. The files given this way may add up to 4 MiB in one call.
- By its SHA-256 and size (`sha256`, `size`), for a file the Runner holds already. A larger package is sent the way the Runner's Packages screen
  sends it: each file is uploaded with `PUT /api/v1/artifacts/<sha256>`, and the publish names it.

Example input:

```
{"package": "hello", "channel": "dev", "mode": "serve",
 "manifest": "schema: package/1\nname: hello\n...",
 "files": [{"path": "README.txt", "content_base64": "U2F5cyBoZWxsby4="},
           {"path": "Hello.dll", "sha256": "3f9c...", "size": 48640}]}
```

Publishing the same version again changes nothing, and the answer says `changed: false`. A version of a package that runs its own code starts
only after an administrator allows it to run outside the sandbox, on the Runner's Packages screen.

None of the Runner's tools reads data, so an agent data rule on `reads-data` never refuses them. `task_run`, `task_pause`, `task_resume` and
`run_cancel` change what runs (the trait `writes-data`) and give the agent none of the task's rows, and each waits for your approval. Example:
with the rule `match: { model-provider: outside-agents }`, `actions: { reads-data: refuse }`, Ana's agent through a client registered on
`outside-agents` may still call `task_run_on_plant`, and the call waits in her inbox.

`binding_set` takes the slots and the connections they are bound to, such as `{"package": "hello", "channel": "prod", "slots": {"warehouse":
"sales-db"}}`. A bind that shares a production connection with another channel is refused, and the error names the scopes to confirm; the agent
calls again with them in `confirm` and a `note`. An agent's `setting_set` asks you every time, since turning a requirement off lets more run than
before.

`label_set` and `label_list` act on the instance the Runner itself is when the input names none (`instance`). The list replaces the labels an
administrator gave the instance's machine before, so a label left out is removed; the list is kept in the `labels` section of the group's
`runner.yaml`, so every runner on that machine has it. A label of a kind the instance reports about itself is refused. Example: `{"labels": ["gpu"]}`
removes `site:oslo` from the machine whose runners had `gpu` and `site:oslo`. The Runner's audit records each label added or removed as yours, as it does
for the Runner's screen.

A task that creates, alters or drops tables (a task whose manifest declares the capability `ddl`) starts only through `task_run` on the console,
with the exact statements in `statements`. The call then waits in your inbox every time, whatever the install's prompting says of `task_run`, and the
request shows the statements. When you approve it, the console signs the statements with the run (the task, the version and every input) and sends
the call to the Runner. The Runner starts the run only with that signature, checks that the statements it was sent are the ones signed, and records
who approved and the SHA-256 of the statements. It gives the task that SHA-256 (the reserved input `dbdatakit.approved_statements`), and the task
compares it with the statements it is about to run before it changes anything, so a run whose tables changed since the person read the statements
fails and changes nothing (`RunnerJob.RequireApprovedStatements`). Build's `apply_plan`, `init`, `sample_data` and `seeds` and a Store model's
`deploy` and `contract` are such tasks: the statements of `apply_plan` are the plan's text (`plan_text`), and those of the others are the
`statementText` their dry run reports. A call with no statements, a call made on the Runner itself and a call from any other server are
refused, and the error says that the task starts only from the console after a person approves its statements. The console's screen starts the
same run with the same operation: when a person approves the statements there, the screen calls `POST /api/runner-runs/<server>/<package>/<channel>/<task>`,
which runs `task run on <server>` as that person.

Example: Ana's agent calls `task_run_on_plant` with `{"package": "orders-ops", "channel": "prod", "task": "apply_plan", "inputs": {"connection":
"dw", "plan": "2026-11-12-0a1b2c3d", "plan_text": "ALTER TABLE sales.orders ADD region varchar(20);"}, "statements": "ALTER TABLE sales.orders ADD
region varchar(20);"}`. The request waits in Ana's inbox with the
statement. She approves it, and the Runner queues the run as hers; its audit entry names her and the statements' SHA-256.

`channel_list` gives each channel's active versions; `package_show` gives the staged ones too. `run_show` gives up to 200 lines of the run's log,
starting after the line its `after` input names. Example: an agent reads a run of 1,000 log lines with five calls of `run_show_on_plant`, each with
`after` set to the id of the last line it read.

The Runner records each call in its management audit, in its state database, as yours, with the agent's MCP client in the entry's details. A run
started with `task_run` is also in the Runner's own audit of runs, as any run started by a person is.

Example: Ana asks her agent to publish `hello` to `dev` and run its task `greet`. The agent calls `package_publish_on_plant`, which waits in Ana's
inbox until she approves it. It then calls `task_run_on_plant`, which waits for her too. Once the run is started, the agent reads how it ended and
its log with `run_list_on_plant` and `run_show_on_plant`, which run at once.

### The Gateway's tools

An agent reads a Gateway's data and drafts dashboards and reports with these tools. They are the operations the Gateway's `mcp` module offers to
the agents of its end users ([serving-layer.md](serving-layer.md#the-mcp-module)). The module names each tool after its operation
(`semantic_model_query`), and the console adds `_on_` and the Gateway's name. The names below are for a Gateway listed under the name `Edge gateway`.

| Tool | What it does | Role on the Gateway |
| --- | --- | --- |
| `semantic_model_list_on_edge_gateway` | lists the semantic models whose data sources your home groups reach | viewer |
| `semantic_model_describe_on_edge_gateway` | gives the measures and attributes of a model, as you may see them | viewer |
| `semantic_model_query_on_edge_gateway` | runs a semantic request with your own access rules; it reads data | viewer |
| `semantic_model_explain_on_edge_gateway` | plans a query without running it, with your own access rules | viewer |
| `semantic_model_members_on_edge_gateway` | lists the values of an attribute you may see; it reads data | viewer |
| `view_list_on_edge_gateway` | lists the dashboards and reports published to the Gateway | viewer |
| `view_validate_on_edge_gateway` | checks a dashboard or report document without saving it | viewer |
| `dashboard_draft_on_edge_gateway`, `report_draft_on_edge_gateway` | saves a document as a draft of your own | viewer |
| `layout_add_on_edge_gateway`, `view_pin_on_edge_gateway` | adds a layout to, or pins a widget on, a document of yours | viewer |
| `entity_model_list_on_edge_gateway` | lists the master data models published to the Gateway | viewer |
| `entity_model_describe_on_edge_gateway` | gives a model's entities, as your column rules leave them | viewer |
| `entity_row_list_on_edge_gateway` | reads a page of rows through your row and column rules; it reads data | viewer |
| `entity_row_show_on_edge_gateway`, `entity_row_history_on_edge_gateway` | reads one row by its key, now or at a time, or every version of it, through your row and column rules; it reads data | viewer |
| `entity_draft_list_on_edge_gateway`, `entity_draft_show_on_edge_gateway` | lists a model's drafts, or shows one with its writes | viewer |
| `entity_draft_discard_on_edge_gateway`, `entity_draft_submit_on_edge_gateway` | removes a draft, or submits it as a change request | author |
| `change_request_list_on_edge_gateway`, `change_request_show_on_edge_gateway` | lists a model's change requests, or shows one with its changes | viewer |
| `entity_row_write_on_edge_gateway` | writes a batch of changes to a master data model; the model's own approval still applies | author |

The Gateway reads its data as you. Your semantic reads see the data sources, rows and columns your groups in the Gateway's identity home give you,
as on Flight SQL. When your console account is not a person of that identity home, no semantic model is yours there, and
`semantic_model_list_on_edge_gateway` answers an empty list. Your master data reads and writes use the roles you hold on the Gateway. Writing
rows needs `author`, which an administrator of the Gateway holds too.

The agent data rules apply to the tools that read data: `semantic_model_query`, `semantic_model_members`, `entity_row_list`, `entity_row_show`,
`entity_row_history`, `entity_row_write`, `entity_draft_show`, `entity_draft_discard`, `entity_draft_submit` and `change_request_show`. Example: with the rule
`match: { model-provider: outside-agents }`, `actions: { reads-data: refuse }`, Ana's agent through a client registered on `outside-agents` is
refused `semantic_model_query_on_edge_gateway` on the console, and the Gateway never sees the call. The same agent still lists the dashboards with
`view_list_on_edge_gateway`. `semantic_model_explain` reads definitions only: it plans a query and never runs it, and its plan shows the tables and
columns your rules filter on, never their rows. `entity_draft_list` and `change_request_list` read definitions only too.

`semantic_model_members` lists the first 100 values when the call gives no `limit`, and up to 10,000 with one, so an agent asks for more only when
it needs them. `entity_draft_discard` removes a draft's writes for good, so it counts as a delete (the trait `deletes`) and asks you every time,
also after you approved another discard in the same conversation.

`change_request_show` and `entity_draft_show` give each change through your rules. A change's values pass through the column rules of its entity.
A change of an entity with row rules is given only when you can read the row it changes now. An insert into such an entity has no row yet, so it is
left out for everyone with row rules on that entity. `withheld` says how many changes were left out. Example: Ada reads East only, and her region
column is masked. A request changes E1 (East) and W1 (West) and adds Z1 (East). Ada sees the change of E1 with its region as `********` and
`withheld: 2`. Bea, who reads both regions and has no column rule, sees both changes and `withheld: 1`. The console's Approvals page reads a
request through the Store's own route, which gives every change with all its values, whatever the approver's rules.

An agent reads change requests and never decides one: no tool approves or rejects a change request, and the Store refuses an agent's decision. A
person decides on the console's Approvals page. Example: Ana asks her agent to approve the pending change request of `territories`; the agent lists
it with `change_request_list_on_edge_gateway` and tells Ana to open Approvals.

The Gateway records the calls of these tools in the audit of its state, as yours, with the agent's MCP client in the entry's details.

A change waits in your inbox on the console, as any other agent's change. The Gateway's `mcp` module has an inbox of its own for its end users'
agents, and a change made through the console never waits there.

An administrator's agent also manages the Gateway's data sources with these tools. The console offers them; the Gateway's `mcp` module does not.

| Tool | What it does | Role on the Gateway |
| --- | --- | --- |
| `data_source_list_on_edge_gateway` | lists the data sources, with the engine each reaches, whether its file loads, and its version | admin |
| `data_source_show_on_edge_gateway` | shows a data source's connection file, its version and the secrets it names; its grants and serving policy are part of the file's text | admin |
| `data_source_write_on_edge_gateway` | adds or changes a data source from its whole connection file | admin |
| `data_source_remove_on_edge_gateway` | removes a data source | admin |
| `data_source_test_on_edge_gateway` | connects to the data source's database once and says whether it was reached and accepted the sign-in; it reads no row | admin |

These tools run the same code as the Data sources screen. The Gateway checks a file before writing it. A file that would make the
configuration invalid is not written: the call fails with the validator's reasons, each with its line, and the Gateway's audit has the entry
`data-source.write` with the outcome `failed`. The file is committed in your name. A change or a removal names the version that
`data_source_show` gave (`expected_version`), so a change someone made since is refused instead of overwritten. A secret is named by reference in
the file (`password_secret: 'env:SALES_READER_PASSWORD'`), never written in it.

Example input of `data_source_write_on_edge_gateway`:

```
{"name": "sales", "text": "schema: connection/1\nname: sales\nengine: postgres\nconnection_string: 'Host=db;Database=sales'\nauth: { mode: sql, user: reader, password_secret: 'env:SALES_READER_PASSWORD' }\n"}
```

An agent also publishes semantic models and apps to the Gateway, and reads what the Gateway knows about them, with these tools. The console offers
them; the Gateway's `mcp` module does not.

| Tool | What it does | Role on the Gateway |
| --- | --- | --- |
| `semantic_model_definitions_on_edge_gateway`, `semantic_model_definition_on_edge_gateway` | lists the published semantic models, or shows one's catalog, the data source each source reads and its versions | admin |
| `semantic_model_publish_on_edge_gateway` | publishes a model's catalog with the data source each source reads; the Gateway checks it first | admin |
| `semantic_model_rollback_on_edge_gateway`, `semantic_model_remove_on_edge_gateway` | serves an earlier version again, or stops serving the model | admin |
| `app_list_on_edge_gateway`, `app_show_on_edge_gateway` | lists the published apps, or shows one app's versions and the approval standing for each | viewer |
| `app_publish_on_edge_gateway` | publishes a version of an app from its manifest and its files in base64 | admin |
| `app_rollback_on_edge_gateway`, `app_remove_on_edge_gateway` | serves an earlier version of an app again, or stops serving it | admin |
| `app_instance_list_on_edge_gateway` | lists the instances of apps, with the version each runs and its address | viewer |
| `app_instance_save_on_edge_gateway`, `app_instance_remove_on_edge_gateway` | makes or changes an instance, or stops serving it | admin |
| `mask_key_show_on_edge_gateway`, `mask_key_rotate_on_edge_gateway` | says whether the group has its key for hash masks, or replaces it | admin |
| `data_source_schema_on_edge_gateway` | gives a data source's tables and views with their columns, read with the Gateway's login; it reads no row | admin |
| `data_source_adopt_on_edge_gateway` | hands a data source made by hand over to another client the console's tokens name | admin |
| `lineage_show_on_edge_gateway` | shows the Gateway's lineage: its data sources, what is served from them and who reads it | viewer |

An agent also asks about the Gateway's access rules and its PDF export component:

| Tool | What it does | Role on the Gateway |
| --- | --- | --- |
| `access_rules_on_edge_gateway` | lists the semantic and entity models that have access rules, by name and kind | viewer |
| `access_explain_on_edge_gateway` | says why you can or cannot read a model's rows and columns; it reads data | viewer |
| `access_rules_all_on_edge_gateway` | shows the row and column rules of each model, the state of each rules table, the warnings and whether the key for hash masks exists | admin |
| `access_explain_any_on_edge_gateway` | says the same about any person or group; it reads data | admin |
| `access_coverage_on_edge_gateway` | lists the values of the filtered tables that no rule row covers; it reads data | admin |
| `views_export_show_on_edge_gateway` | says whether PDF export is installed, which release it is and how the last install went | admin |
| `views_export_install_on_edge_gateway` | installs PDF export from the Gateway's release address in the background | admin |

A question about your own access and a question about someone else's are two tools. `access_explain` answers about you only: given another
person's name, or a group, it is refused. Example: Ann, a viewer, asks her agent why she sees no West sales. The agent calls
`access_explain_on_edge_gateway` with `{"model": "orders_model", "dataset": "dim_customer", "row": ["region=West"]}` and reads that no row of the
rules table names her group `east` for West. Asked about Bob, the call is refused with `Only an administrator can explain the access of someone
else; ask about yourself.` `views_export_install` asks you every time, since it puts a browser on the Gateway's machine; its answer says the
install is running, and `views_export_show` says how it ended. The Access rules screen and the export card of the server settings run these
operations.

An agent is given what its person has on the Access rules screen, so that it can help with the questions the screen answers. Example: Dana, an
administrator, asks her agent why Bob sees no West sales, and the agent calls `access_explain_any_on_edge_gateway` and reads the rows of the
rules tables that name Bob and his groups. An administrator's agent can also ask about every person, one by one. `access_explain`,
`access_explain_any` and `access_coverage` read data, so an agent data rule can refuse them. `access_coverage` shows the values of the columns the
rules filter on, including values that no rule lets anyone query, the administrator included. An administrator who does not want those values sent
to a model provider adds a rule under `data-rules:` in `agent-policy.yml` with `actions: { reads-data: refuse }`
([Agent data rules](#agent-data-rules)).

These tools run the same code as the Gateway's screens, so a publish is checked and recorded as the screen's is. A trusted app is served only once
an approver approves its exact files on the Gateway's Apps screen. `mask_key_rotate` asks you every time, since every value masked before stops
matching the same value masked after. Example: Ana's agent publishes `sales_catalog` with `{"name": "sales_catalog", "catalog": "<catalog.yaml>",
"sources": {"sqlserver_sales": "sales-ro"}}`; the call waits in her inbox, and once she approves it the Gateway serves version 1.

### The identity home's tools

An agent administers the identity home with these tools: the people who sign in through it, their groups and roles, the apps that sign in
through it, and access tokens. The home is the identity module of a Gateway, and the console offers the tools of each Gateway it joined that
serves one. Each name ends with the name the Gateway was joined under. The tool names below are for a Gateway named `Edge gateway`.

| Tool | What it does |
| --- | --- |
| `person_list_on_edge_gateway` | lists the people, with their addresses, groups and the ways each signs in |
| `person_invite_on_edge_gateway` | makes an invitation link for a new person; the link is in the answer once |
| `person_disable_on_edge_gateway`, `person_enable_on_edge_gateway` | stops a person signing in, ending their sessions and tokens, or lets them in again |
| `group_list_on_edge_gateway`, `group_create_on_edge_gateway`, `group_remove_on_edge_gateway` | lists, makes or removes groups |
| `group_member_add_on_edge_gateway`, `group_member_remove_on_edge_gateway` | puts a person in a group or takes them out |
| `role_assignment_list_on_edge_gateway`, `role_assignment_set_on_edge_gateway`, `role_assignment_remove_on_edge_gateway` | lists, gives or removes roles of a person or a group on a server, a project or an app |
| `app_client_list_on_edge_gateway`, `app_client_register_on_edge_gateway`, `app_client_redirect_add_on_edge_gateway`, `app_client_remove_on_edge_gateway` | lists, registers or removes the apps that sign in through the home, or adds sign-in return addresses to one; a new client's secret is in the answer once |
| `group_mapping_list_on_edge_gateway`, `group_mapping_set_on_edge_gateway`, `group_mapping_remove_on_edge_gateway` | lists, sets or removes the roles an Entra or Windows group gives its members |
| `attribute_mapping_list_on_edge_gateway`, `attribute_mapping_add_on_edge_gateway`, `attribute_mapping_remove_on_edge_gateway` | lists, adds or removes the attribute values an Entra or Windows group gives its members |
| `access_token_list_on_edge_gateway`, `access_token_revoke_on_edge_gateway` | lists anyone's access tokens, never a secret, or revokes one |
| `access_token_create_on_edge_gateway` | makes an access token of a person or a service account, by its id; the token is in the answer once |
| `service_account_list_on_edge_gateway`, `service_account_create_on_edge_gateway`, `service_account_remove_on_edge_gateway` | lists, makes or removes service accounts |
| `service_account_token_create_on_edge_gateway` | makes a token of a service account; the token is in the answer once |

Every tool needs `admin` on the server that hosts the home. The Identity home screen calls the same operations, so a click there and an agent's
call are refused with the same sentence:

```
'role-assignment set' needs the role 'admin', and <account id> holds viewer here. Nothing ran.
```

An agent's change to who may sign in and what they may do waits for you every time, as `user_update` does on the console: inviting, disabling or
enabling a person, a group's members, a role assignment, a group mapping, an attribute mapping and a service account each ask on their own. A
removal asks every time through its trait `deletes`. Making a group (`group_create_on_edge_gateway`) asks as the policy says for a change, which on
`/mcp` is every time and in a conversation with the built-in agent once: an empty group gives nobody anything, putting a person in it does. An invitation, a client's secret and a service account's token leave in the agent's answer,
so they carry the trait `outward` and ask every time too. Example: Ana asks her agent to give the group `Analysts` the role `author` on the
Workspace. The agent calls `group_list_on_edge_gateway` to find the group's id, which runs at once, then `role_assignment_set_on_edge_gateway`,
which waits in Ana's inbox until she approves it.

The Gateway records each change to its home and each refusal as yours, in the audit of its state. The entry names the operation (`role-assignment.set`) and what it acted on as its target (the person or group, a group's
name, an attribute, an id), with the agent's MCP client in its details, and nothing else of the input. Adding a person to a group or taking
them out names the person as its target and the group in its details, so an auditor finds every entry about Bo by Bo's id: adding Bo to
`Analysts` is `group.member-add` with Bo's id as its target and the group in its details. A read on the screen is not recorded
there. The console records every call of an agent, reads included, in the install's audit.

What happens to a call:

- A tool that only reads runs at once. The agent data rules of the client and of the call's channel apply to it ([Agent data rules](#agent-data-rules)).
- A tool that changes something does not run at once. It waits in your inbox on the Agents page (Approvals), shown as an outside agent's step
  through the client, and the agent is told the request's id:

  ```
  'user update' waits for <account id>'s approval (request 0b7c...). It runs once when they approve it. Nothing ran yet.
  ```

- You approve it in the inbox: the console runs it then, once, as you are at that moment (your role, your account enabled, the rules as they are
  then). The answer to your approval says whether it ran.
- You deny it, or nobody answers it within a day: it never runs.
- The agent asks `approval_status` with the request's id. The answer is `pending`, `approved` (with `ran` and what the step gave), `denied` or
  `expired`. What an approved step gave (an invitation link, a list of people) is kept only in the console's memory and never written to the
  agents' record. It is removed as soon as the agent has read it with `approval_status`, or 24 hours after the step ran, whichever comes first;
  after that, or after the console restarts, `approval_status` says the step ran and gives no output. Example: Ana approves her agent's
  `invite_create` for Bo; the agent's first `approval_status` gives the invitation link, and a second one says only that the step ran.

Approvals are given only in the console. The endpoint never takes an approval from the agent's client: no answer that comes back through the
client, such as an MCP elicitation, counts as your yes, because the client, and the agent that drives it, could give that answer itself. The
inbox is a page you sign in to yourself, which the agent cannot reach. Example: Ana's agent in Claude Code calls `user_update` to make Bo an
administrator and reads that the step waits (request 0b7c...); Claude Code shows no question to approve; Ana opens the Agents page, approves, and
the agent's next `approval_status` answers approved, ran, with Bo's record. A client that the console can reach over a stream may later be told
that a request waits, with a link to the inbox, and nothing more.

The install's audit has one entry for each step that ran, naming you, the client and the step's target. The target is the first of the inputs
the operation names for it that the call gives: `invite create` names `email`, then `for_user_id`, so Ana's agent's invitation of `bo@example.com`
is recorded with that address, and an invitation of an existing account with the account's id. Nothing else of the input is recorded. A
person's own click on a screen calls the same operation and is recorded the same way, refused, run or failed, as one entry. Every call of an agent is
recorded, reads included; a person's read is recorded only when the operation reads data, so Ana browsing the Users screen leaves no entry, while
her agent's `user list` does. The Agents page's Record has the request, your
answer and whether the step ran. A step that the install policy asks about once per conversation or session asks every time here, because the endpoint
keeps no session: no `Mcp-Session-Id` is given, and each call stands alone. Example: an agent that invites three people in a row through `/mcp`
puts three requests in your inbox, where the built-in agent in one conversation would ask about a step that asks once only the first time.

An agent's change to people waits for the person every time, in a conversation with the built-in agent as well as here: each invitation, each
role changed and each account disabled or enabled is shown to the person on its own. `invite create` carries the trait `outward`, because the
invitation's link is a way into the console that leaves the suite in the agent's answer. `user update` declares on the operation that an agent's
call of it asks every time, since no trait describes a change of who may do what. `user credential-remove` asks every time through its trait
`deletes`. Example: Ana's agent invites Bo as an administrator and Ana approves; when the agent then invites Cy in the same conversation, Ana is
asked again, and when it changes Dee's role and then Eli's, Ana is asked about each.

A request to `/mcp` signed in any other way is refused: with no sign-in it gets 401 and a bearer challenge, and with your own browser session it
gets 403.

## Who may run an operation

One check decides who may run an operation, for a click on a server's screen, a command and an agent's call alike. The pipeline of each server
and of the console makes it (`DbDataKit.Operations`), and no route or screen checks a role of its own for a call that has an operation.

- **Roles are assigned on a scope.** An administrator gives a user or a group roles on a whole server, or on one project or app on it. The identity
  home stores these assignments, and the token a server receives carries them.
- **An operation lists its needs.** A need is a role and, when it is about one object, the object's kind and the input that names it.
  `file_write_on_workspace` needs `author` on the project its `project` input names. `project_list_on_workspace` needs `viewer` on the Workspace.
- **Every need must hold.** Your roles for a need are your roles on the server plus your roles on the object. Nothing else adds roles.
- **`admin` holds every other role where it is assigned.** An administrator of the Workspace may write files in every project. An administrator
  of the project `sales` may write files in `sales` only. An operation that needs `publisher`, the role of a server that publishes into this one,
  runs for an administrator too. An administrator is not limited to the objects one client created, as a publisher is.
- **A call without the role reaches the operation.** The operation refuses it with a sentence that names each need you do not hold and the roles
  you hold there, and the server's audit records the refusal.
- **The audit names the object.** The first object a call names is its target. The other objects, and the input that says what the call acts
  on (a file's path), are in the entry's details. An operation that names no object has that input as its target.
- **The console checks first.** For an agent's call of a server's operation, the console reads the project from the input as the server does and
  refuses the call before sending it. The server checks the needs again when the call arrives.

Example: Bo is a viewer on the Workspace and an author in the project `sales`. He saves `models/orders.sql` in a draft of `sales` on the
Workspace's Files screen, and his agent writes the same file with `file_write_on_workspace`: both run. In a draft of `orders`, the Files screen
answers 403 with:

```
'file write' needs 'author' on project 'orders', and bo holds viewer there. Nothing ran.
```

His agent's call is refused on the console with the same sentence, the operation named `'file write on workspace'`. The Workspace's audit records
each call with the project as its target and the file's path in its details (`path 'models/orders.sql'`).

The Workspace's screens run these calls through the operations: a project's drafts (list, make, abandon), a draft's files (list, read, write,
delete), its commit and its check. The other calls of its screens (the project list, a draft's changes, merge and history, builds) check the
same roles in the Workspace's own routes, the roles in a project included, and `admin` holds every role there too.

## Agent data rules

An agent data rule says whether an agent may run the operations that read data (the trait `reads-data`). The rules are in the install policy,
`agent-policy.yml`, under `data-rules:`, as a list. Each rule has a `match`, which says which agents' calls it is about, and `actions`, which says
what happens to them:

```yaml
agent-policy: 1
data-rules:
  - match: { channel: prod }                             # every agent, in prod
    actions: { reads-data: refuse }
  - match: { model-provider: cloud-model, channel: prod } # every agent through cloud-model, in prod only
    actions: { reads-data: refuse }
  - match: { model-provider: local-model }               # every agent through local-model, in every channel
    actions: { reads-data: allow }
  - match: { agent: outside, channel: prod }             # every outside agent, through any MCP client, in prod only
    actions: { reads-data: refuse }
  - match: { model-location: cloud }                     # every agent through a cloud connection, in every channel
    actions: { reads-data: ask }
```

- The keys of `match` are `channel`, `agent` (`outside` for an agent that connects through an MCP client, `built-in` for the console's own
  agent on a model provider), `model-provider` (for an agent through that connection) and `model-location` (for an agent through any
  connection whose `locality` is that one); each value names one. An agent's connection is the model provider the built-in agent runs on, or
  the external connection an outside agent's MCP client is registered through. A rule applies to a call when every key of its `match` fits the call:
  `{ agent: outside, channel: prod }` holds for an outside agent in `prod`, and not in `dev`, and not for the built-in agent in `prod`. A
  `match` that sets no key, `match: {}`, holds for every agent's call.
- `actions` maps a trait to `allow`, `ask` or `refuse`. `reads-data` is the one trait a rule acts on today; `ask` makes the call wait for the
  person every time.
- The order of the list does not matter: every rule that applies is read, and the strictest wins.
- An operation that belongs to no channel (the console's users, servers and invitations) makes a call with no channel. A rule whose `match`
  names a channel does not apply to it; a rule that names only the kind of agent, a model provider or `model-location` does. Example: with the rule
  `match: { channel: prod }`, `actions: { reads-data: refuse }`, an outside agent's `user list` through `claude-desktop` runs, because it reads the
  console's own records and is in no channel; the rule `match: { agent: outside }` with the same action would refuse it.
- `match: { model-location: cloud }` holds for every agent whose connection is a cloud one: the built-in agent on a cloud model provider,
  including a provider added after the rule was written, and an outside agent whose MCP client is registered through an external connection with
  `locality: cloud`. `match: { agent: built-in, model-location: cloud }` names the built-in agent alone. The policy form of the Agents page writes
  `match: { model-location: cloud }` for its cloud setting. Example: Ana adds the cloud provider `cloud-model-2` a month after the rule
  `match: { model-location: cloud }`, `actions: { reads-data: refuse }` was set; her agent on `cloud-model-2` is refused the read like the agents
  on the earlier cloud providers. Tess's agent in Claude Desktop, registered through the external connection `outside-agents` with
  `locality: cloud`, is refused its `note search` by the same rule.

How a call is decided:

- A person's own call, on the web or the command line: the rules are not read. The person's roles and the model's `access:` rules decide.
- An agent's call of an operation that does not read data: the rules are not read.
- An agent's call of an operation that reads data: every rule that applies to the call is read, and the strictest wins. One `refuse` refuses the
  call, whatever the other rules allow.
- An agent's call that does not name its model provider or MCP client is refused, whatever the operation and the rules, because the code that
  started the agent or signed in the client left it out: `'note search' is refused: this agent's call does not name its model provider or MCP
  client. Nothing ran.` A person's own call never names one and is not affected.

A rule can refuse a call that the person's roles allow, and never allows a call they refuse. The agent's call still goes through the person's roles,
the model's `access:` rules and the person's approval.

The rules hold for operations (`Shared/src/DbDataKit.Operations`), through `AgentDataRuleStage` in `DbDataKit.Agents`, so they hold on the
console's MCP endpoint. The console reads `agent-policy.yml` again on every call. The console's built-in agent calls operations too, so the rules hold for it, matched through the
model provider that answered the turn. Before any turn of a conversation has answered, the call is matched through the first provider its model slot
lists. Example: the slot `default` lists `local`, then `cloud`. `local` fails, and `cloud` answers the turn in which the model asks for
`semantic_model_query_on_edge_gateway`. The call is matched as `cloud`, so the rule `match: { model-location: cloud }`,
`actions: { reads-data: refuse }` refuses it: the data would go to the provider that answered.

When `agent-policy.yml` has an error, the console does not start: it names the file and the error, and starts once the file is fixed. When the file
stops reading while the console runs, every agent's call of an operation is refused, through an MCP client or a model provider, whether it reads
data or not, naming the file and its first error; nothing runs. A person's own calls are not affected. Once the file reads again, agents' calls
are decided by it as before. Example: an administrator saves the file by hand with a tab in it. Ana's agent's `user_list` through `claude-desktop`
is refused with this sentence, while Ana lists the people on the Users screen as usual:

```
'user list' is refused for ana's agent: agent-policy.yml does not read, and no agent's call runs until it is fixed: agent-policy.yml:1:1: error DBD-101: While scanning a mapping, found invalid tab as indentation. (Correct the syntax at the reported position.). Nothing ran.
```

The console's built-in agent stops too while the file does not read. A new chat and the next message of a chat in progress are refused with the
same words, `agent-policy.yml does not read, and no agent's call runs until it is fixed:` and the first error, and no model is called, so a chat is
never sent to a model under limits or a fall-back to a cloud provider that the file no longer says. A turn that was already running when the file
changed finishes. An evaluation run started meanwhile calls no model either: each of its cases is recorded as not run, with those words. Example: Ana's chat with the built-in agent is open
when the administrator saves the file with the tab; her next message is refused with the sentence, and once the file reads again she sends it
and the chat goes on.

If the console is started while the file has that tab, it stops at start with the file's full path in the console's folder, followed by
`does not read, and the console does not start until it is fixed:` and the same error.

When the location of an agent's connection cannot be read (the model provider the built-in agent runs on, or the external connection an outside
agent's MCP client is registered through: its connection file does not read, or the install has no model provider of that name), the agent's call
of an operation is refused, whatever the rules, naming the connection; nothing runs. A person's own calls are not affected.
Example: the rule is `match: { model-location: cloud }`, `actions: { reads-data: refuse }`, and Ana's agent runs on `cloud-model`. An
administrator saves `connections/cloud-model.yml` with an error while the conversation goes on. The agent's next call, `note search`, is refused
with `'note search' is refused for ana's agent: the location of model provider 'cloud-model' can't be read. Nothing ran.` It runs again once the
file reads.

Names are compared without regard to case: a rule on `prod` holds for a call in `PROD`. `prod` is a channel like any other: it has no rule
unless the policy sets one.

A refused call names the rule and where it was set, and nothing runs:

```
'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the model provider 'cloud-model' for the channel 'prod', set in agent-policy.yml. Nothing ran.
```

The same words are in the call's audit entry.

A `data-rules:` that is not a list (the earlier form, with `channels:`, `model-providers:`, `mcp-clients:` or `cloud-providers:` under it)
is refused, naming `agent-policy.yml`; write each rule as an item of the list. For `cloud-providers:` the message says to write the rule
`match: { model-location: cloud }`. For `mcp-clients:`, and for the key `mcp-client` in a `match`, the message says that an outside agent is
matched by the connection it comes through (`model-provider`), or every outside agent by `agent: outside`.

Changing a rule is a change of the install policy: removing a `refuse` or changing it to `allow` is listed as making the install less strict, and is
saved only after a confirmation. The card **Agent data rules** on the policy tab of the Agents page shows each rule as a row: a field for each key
of its `match` (left empty, it matches every value) and what a call that reads data gets. An administrator adds, changes and removes rules there,
then reviews and saves the policy as any other change of it.

## Unattended agents on a Runner

A package's task can run an agent with no person in the conversation: a nightly integration that sorts support tickets asks the `triage` agent
about each one. The agent runtime (`DbDataKit.Agents.Runner`) is a library in the task's own process. The agent's definition and its model
connection stay on the Runner, and the Runner opens the model for the task.

**The agent is a dependency of the package.** An agent version is published to the Runner as a definition of kind `agent`, and each skill it names
as a definition of kind `skill`, through the same publish API as a package (`PUT /api/v1/definitions/agent/triage`). The Runner's
`require_signatures` covers them as it covers packages: with it on, an unsigned agent or skill is refused. An agent version holds its
`agent.yml` as the manifest and the files of its folder (`instructions.md`, `knowledge/...`, `tests/evaluation/...`) as its files. Knowledge the
whole project shares goes under `project/` (`project/knowledge/naming.md`).

An agent that names a skill or a subagent is published with each of them in the `depends_on` of the publish request's body, and a publish without
one is refused, naming it. A subagent is an agent: it is published and its model slot is bound the same way.

```
"depends_on": ["skill:lookup-order", "agent:refunds"]
```

The package that runs the agent lists it in the `depends_on` of its own publish request:

```
"depends_on": ["agent:triage"]
```

**The model is a slot of the agent, bound per channel on the Runner.** The agent's `model: {slot: default}` is the slot `model:default` of the
agent. A channel binds it to a model-provider connection the Runner holds, with a model, and to a fallback list of up to 8:

```
PUT /api/v1/bindings/prod/agent/triage
{"slots": {"model:default": "claude/claude-sonnet, local-llm/qwen"}}
```

The connection's key is a secret reference (`vault:...`) that the Runner reads when it opens the model. The task never sees the key, the address or
the connection's definition. Each call goes from the task to the Runner, the Runner checks the provider's address against its outbound list and
calls the provider, and the answer goes back to the task. A provider that fails over to the next entry in the list does so on the Runner.

**When a run starts**, the scheduler gives it the version of each agent and skill the package depends on that is active in the run's channel, with
the skills and subagents each agent names, and the binding of each agent's model slot. A run whose channel lacks one fails before it starts, and its
record says what is missing:

```
The run needs the agent 'triage', which is not active in channel 'prod'. Publish it to this runner and activate it in 'prod'.
The agent 'triage' needs its slot 'model:default' bound to a model in channel 'prod': bind it to a model-provider connection and a model (connection/model).
```

A task reads only the definitions its run was given. Asking for another one is refused, naming it.

**In the task**, the job loads the agent and puts a task to it with the tools the job gives:

```csharp
[RunnerTask("sort-tickets")]
public sealed class SortTickets : RunnerJob<SortInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var agent = await RunnerAgent.LoadAsync(Agents, "triage", ct);
        var answer = await agent.RunAsync("Ticket 4711: the parcel arrived broken.", [ticketShow], ct);
        Console.WriteLine(answer.Text);
    }
}
```

The agent is offered the tools its definition names (`tools:` in `agent.yml`) from those the job gives, by name. A tool the definition names that the
job does not give answers the model that the task has no tool of that name. Nothing asks a person for an approval, and nothing is remembered between
runs. The answer says how the conversation stopped (`Completed`, or the limit it reached), the tokens and cost it used, each tool call and the model
that answered last.

**Each model call is recorded on the Runner** as a turn of a conversation in the group's `agents` module, with the origin `runner`, the agent and
its version, the channel, the model that answered, the tokens, the cost at the connection's price, and what the turn was given (the instruction and
knowledge files). The person of the conversation is the task (`task:<package>/<task>`).

**Where the agent code runs.** The agent runtime runs inside the task's process, as the job's own code does. A task that runs in the sandbox has no
network and holds no key, and its model calls go through the Runner. A task that runs outside the sandbox also reaches its model only through the
Runner.

### Evaluation on a Runner

An agent's evaluation set (`tests/evaluation/*.yml` in its folder, in the format `evaluation/2`, as in [Evaluation sets](#evaluation-sets)) runs on a
Runner, on the model the agent's slot is bound to in a channel. The Runner's built-in package `dbdatakit-agents` does it with its task `evaluate`.
The Runner ships the package beside its program and installs it in a channel the first time an evaluation is asked there. The name
`dbdatakit-agents` is the Runner's own, as `dbdatakit-metadata` is: a publish of any package under either name is refused (403), so no publisher
can stand in for the built-in package.

An operator starts a run:

```
POST /api/v1/agents/triage/evaluate
{"channel": "test", "on_behalf_of": "Ana"}
→ 202 {"run_id": "6f1c0f1e-...", "task": "dbdatakit-agents/test/evaluate", "agent": "triage", "channel": "test"}
```

The run is given the version of the agent active in `test` and its model binding there; with either missing it is refused at once (409) with the
same words a run's record would have. Each case is one conversation: the agent's tool calls are answered from the case's fixtures, so a run changes
nothing. A Runner decides none of the checks `rubric` (no judge model is bound there), `check` and `rows-match-verified-query`: each is left out of
the case's score, and a case with no other check scores 0 and fails. The Runner keeps the result under the run's id: the
agent version, the channel, the model, the score per case and the cost. Only a run of the built-in package, in a version the Runner installed
itself, keeps an evaluation: a promotion trusts the score, so it comes only from the Runner's own code.

**A group that requires signatures runs no evaluation.** The Runner installs the built-in package through its usual publish, and a group with
`require_signatures` on refuses that publish because the package carries no signature. An evaluation there answers 409 with the signature's
refusal, as a catalog read through `dbdatakit-metadata` does, so the group keeps no score, and a promotion of an agent from that group with a
minimum set for the target channel always warns "never evaluated". The person confirms the warning to promote it, or evaluates the version on a
group that does not require signatures.

The scores are read with `GET /api/v1/agents/triage/evaluations?channel=test&version=3` (newest first; `?run=<id>` gives one run with its cases).

**A promotion reads the score and warns.** The console's agent policy sets a minimum score per agent and channel (`evaluation.minimums` in
`agent-policy.yml`). The console's evaluation panel sets it only for the channel `main` and the console's own agents; a Runner channel's minimum is
written in `agent-policy.yml` (`PUT /api/agents/policy`). When the console promotes an agent from one Runner group to another, it reads the source group's latest evaluation of the
version it promotes, in the channel it reads it from. When there is none, or its score is below the minimum set for the target channel, the
promotion stops before any file is sent and answers 409 with the code `evaluation` and a warning that names the score:

```
triage version 3 of test on runner-test scored 0.50 in its last evaluation (1 of 2 cases passed), below the minimum of 0.80 set for prod.
To promote it anyway, send the promotion again confirming the evaluation; the console keeps your confirmation in its audit and in the version's note.
```

A version never evaluated there is warned of as `triage version 3 of test on runner-test has never been evaluated, and a minimum evaluation score
of 0.80 is set for prod.` The person reads the warning and sends the promotion again with `"confirmEvaluation": true` in the body of
`POST /api/promotions` (`confirm_evaluation` on `channel-orphan move`, which moves an agent between channels the same way). The promotion goes
on; the console records `evaluation.confirm` in its audit with the person, both groups and channels, both versions, the minimum
and the warning, and the version the target publishes carries `evaluation warning confirmed by Ana: <the warning>` in its note. The answer gives
the confirmed warning as `evaluationWarning`. The score warns and never refuses, because a group may be unable to evaluate at all (one that
requires signatures, above), and a promotion is the person's choice once they have read what the score says.

With no minimum set for the target channel, nothing is read and the promotion goes on with no warning. The console's own back-end agents get the
same warning on their evaluation panel ([Evaluation sets](#evaluation-sets)): it shows what a promotion of the agent's version would warn of.

## Where agents run

- **Back-end agents** run in the console, acting for the signed-in person on the Workspace's projects.
- **Front-end agents** run in the Gateway's `mcp` module, acting as the signed-in person, so they reach only what that person may read.
- **Unattended agents** run inside a Runner task: the agent runtime is a library in the task's own process, the agent definition is a dependency of
  the package, and the Runner opens the model its channel binds to the agent's model slot ([Unattended agents on a Runner](#unattended-agents-on-a-runner)).
  Evaluation sets run the same way, as a task of the Runner's built-in package.

## What is not built

| Designed in plan 27 | State today |
| --- | --- |
| Model providers as connections, bound per channel; the provider adapters and recordings (AG04, AG05, AG18) | AG04 and AG05 built for the console install: `DbDataKit.Agents.Providers` (Anthropic and OpenAI-compatible adapters, recorded fixtures), a provider is a connection of kind `model-provider` (IX01: `connections/<name>.yml`) and the slots are `models/_slots.yml`, the Models tab with a typed key kept in the secret store and Test. Not built: per-channel slots of groups, usage per slot (AG18) |
| A workspace of the Workspace server for the back-end agent, and the `build-helper` agent that works in it (AG14) | not started |
| The agent project editor in a workspace, the form view of `agent.yml`, scripted conversations (AG16) | not started; the definition is edited as text in the console's folder |
| Traits printed in `--help`, the run header and the JSON document | not started (traits exist on every verb and in the MCP tool list) |
| Front-end agents in a serving-layer `mcp` module; an app's assistant panel | the `mcp` module is built ([serving-layer.md](serving-layer.md#the-mcp-module)); an app's assistant panel is not started |
| Actions (scripts as tools) and elevated actions | not started |
| Front-end agents reached from Teams, Slack or email, through an integration that passes the person's messages to a published agent and its answers back; every surface signs the person in through the identity home, so what they may touch and what they are asked are the same everywhere | not started |

The pages [agents/context.md](agents/context.md) and [agents/context-window.md](agents/context-window.md) explain the design of an agent's context and say so at the top; they become the agents' help when agents exist.
