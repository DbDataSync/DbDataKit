# DbDataKit.Operations

An operation is one thing a person or an agent can do in a service, such as adding a note or listing the servers. It is written once. The service
then offers it as a web endpoint, an MCP tool, a tool of the built-in agent and a command-line verb, and every one of them runs the same code.

## What an operation declares

| Part | Example | What uses it |
| --- | --- | --- |
| Noun and verb | `note add` | the command (`<program> note add`), the tool name (`note_add`), the web route (`/note/add` under the service's prefix) |
| Summary | `Adds a note` | the help line and the tool's description |
| Input type | `record NoteAddInput(string Title, int? Priority = null)` | its JSON Schema, the command's options, the check of every call |
| Output type | `record Note(string Id, string Title, ...)` | its closed JSON Schema, the `data` of `--format json`, the MCP tool's `outputSchema` |
| Effect class and traits | `RepoFilesOnly`: reads definitions, writes definitions | the help, the golden list of tools, when an agent's step waits for the person |
| Needs | `[Need.On("project", (FileWriteInput i) => i.Project, role: "author")]` | the decision point, which refuses a caller who does not hold each one ([Needs](#needs)) |
| Rule kinds | none | which rules other than allow, refuse and ask can be set on it |
| Target | `TargetInput = ["id"]` on `note remove` | the audit entry, which records the objects the needs name and the value of the first of those input properties that the call gives, and nothing else of the input |

Both schemas are made from the types: property names in snake_case, every object closed (a property the type does not have is refused), and
a property whose constructor parameter has no default is required. A `[property: Description("...")]` on a parameter becomes the property's
`description`. An output whose type cannot state its shape (a `JsonObject`) gives its schema with `DataSchema`, written with `DataSchemas` as a
command's is.

The effect class sets the traits and a need on the server unless the operation names its own needs: reading needs `viewer`, changing a project's files is
`author`, refreshing data is `operator`, changing the tracking tables is `admin`, and changing a target's structure is `approver`. An
operation may add traits, such as `Deletes`. It may not drop a changing trait its effect class implies, and `OperationCatalog` refuses it.

```csharp
var add = new Operation<NoteAddInput, Note>("note", "add", "Adds a note", EffectClass.RepoFilesOnly, (caller, input, cancellation) =>
    notes.AddAsync(input.Title, input.Priority ?? 0, caller.Person, cancellation))
{
    Text = note => $"Added {note.Id}: {note.Title}",
};
```

A handler that ran and has to say no throws `OperationFailedException` with the sentence the caller reads (`There is no note 'n9'.`).
It may give a reason: `Reason = OperationFailures.NotFound` when what the input names is not there, `OperationFailures.Conflict` when it clashes
with what is there (an address another account holds), `OperationFailures.Forbidden` when the thing belongs to someone else (another person's
draft), `OperationFailures.TooLarge` when what the input carries is larger than the operation takes (a file over a draft's limit),
`OperationFailures.BadRequest` when the input fits the schema but asks for what the operation never does (a Runner's run input named as the
Runner's own), `OperationFailures.Upstream` when another server the operation passes the call to did not answer (a Runner that is stopped). A web
endpoint answers those with 404, 409, 403, 413, 400 and 502; the other adapters answer every failure the same way. Example: Ana asks for `run
list` on `runner-1` while `runner-1` is stopped; the console answers 502 with `runner-1 did not answer.`, and the audit records the call as `failed`.
A failure may carry data beside its sentence, and every adapter passes it on:

- `Code = "stale"`: a short word that a screen or a test tells failures apart by.
- `Diagnostics`: the problems found in what the input gave, each an `OperationDiagnostic` with its message, code, severity, file, line, column
  and fix. A screen shows each problem on its line, and an agent reads where to fix the file.
- `Details`: a JSON object of the operation's own shape that a screen reads beside the sentence, such as the steps a deploy made before it was
  refused. Each operation that gives it says its shape in the section that describes the operation. A web answer has it as `details`, and a reader
  of text gets it as JSON on the line after the sentence and the diagnostics.

```csharp
throw new OperationFailedException("connections/crm.yml has errors, so it was not saved.")
{
    Diagnostics = [new OperationDiagnostic("`sign_in.key_secret` is not a secret reference.", "DBD-CONN-006", "error", "connections/crm.yml", 8, 3, "Use secret:, env:, file:, keyring: or dpapi:.")],
};
```

A web endpoint, and a controller that runs the operation (`OperationActions` in `DbDataKit.Web`), answer that failure 422 with this body, unless its
reason gives another status. `OperationError.Answer()` makes the body, and
`OperationFailedException.FromAnswer` reads it back, as the console does with another server's answer:

```json
{"error": "connections/crm.yml has errors, so it was not saved.", "kind": "failed",
 "diagnostics": [{"code": "DBD-CONN-006", "severity": "error", "file": "connections/crm.yml", "line": 8, "column": 3,
                  "message": "`sign_in.key_secret` is not a secret reference.", "fix": "Use secret:, env:, file:, keyring: or dpapi:."}]}
```

The command line, the MCP tool and the built-in agent's tool give the sentence, then each problem on a line of its own
(`OperationError.Text`):

```
connections/crm.yml has errors, so it was not saved.
connections/crm.yml:8:3: error DBD-CONN-006: `sign_in.key_secret` is not a secret reference. Use secret:, env:, file:, keyring: or dpapi:.
```

The audit records the call as `failed` with its sentence and never the diagnostics or the details, because both may quote the input.

## One path for every call

`OperationPipeline.InvokeAsync` is the only way an adapter runs an operation. It checks a call in this order and stops at the first refusal:

1. The agent's caller, when an agent makes the call: it has to name the model provider or MCP client the agent runs through (`Via`), since
   the rules are decided by it. A caller without it is a fault of the code that made it, and the call is refused whatever the operation and
   the rules, as `caller`: `'note list' is refused: this agent's call does not name its model provider or MCP client. Nothing ran.` A person's
   own call names none and is not affected.
2. The needs: every need the operation lists has to hold for the caller ([Needs](#needs)). Only this step compares roles. A role is a name, so
   a role `support-analyst` works the same way as `viewer`.
3. The input: it has to fit the input schema and the input type. When the operation names the input property that holds the channel
   (`ChannelInput = "channel"`), the caller's channel becomes the one the input names.
4. The agent data rules, when an agent makes the call: each rule stage answers allow, refuse or ask, and the strictest answer wins. A refusal
   names the rule and where it was set. A stage that cannot read what decides the call refuses it with the reason in place of a rule
   (`OperationRuleDecision.Stop`): `'user list' is refused for ana's agent: the location of model provider 'cloud-model' can't be read. Nothing
   ran.` A person's own call never reaches this step.
5. The approval, when an agent makes the call: the person is asked as the operation's traits, the host's prompting and the rules say. Reading
   never asks. Writing definitions asks once per conversation or MCP session. Writing data, changing structure, deleting, sending something
   outside the suite and elevated steps ask every time. An operation may also declare that an agent's call of it asks every time, for a change
   no trait describes (the console's `user update`, which changes a person's role or disables an account), with `AsksEveryTime = true`. A rule that answers ask makes the step ask every time. An approver that cannot wait for
   the answer (`IOperationApprovalQueue`, such as an inbox) puts the step where the person answers it later: the call ends as `pending` with the
   request's id, and nothing runs. When the person approves, the host calls the operation again with an approver that gives their yes, so the
   step runs once, with the role, the input and the rules checked again.
6. The handler.
7. The result stages, in order, for every caller. Each gets the output as JSON and returns the output to give. The output still has to fit the
   operation's closed output schema; a stage that adds a property is a fault.
8. The record: one audit entry per call, refused, run or failed, whether a person, an agent or a command made it; a person's own call of an
   operation that only reads definitions is not recorded ([The record of every call](#the-record-of-every-call)).

The caller (`OperationCaller`) is made by the adapter. It holds the person's account name, their role names with what each role implies (an
`admin` is also `operator`, `author`, `approver` and `viewer`), the roles they hold on single objects (`Grants`: `author` in project `sales`), their group names, the scope (the server, or a project or an app on it), the channel, how the call came
(web, command line, MCP client, embedded agent) and, for an agent, the model provider or MCP client it runs through. An agent always acts as the
person who connected it. `Describe()` gives the caller in one line:

```
ana (roles author, viewer; groups finance) on project 'sales' in prod, through the MCP client 'claude-desktop'
```

A host gives the pipeline what it needs with `OperationPipelineOptions`:

```csharp
var pipeline = new OperationPipeline(new OperationPipelineOptions
{
    Prompting = OperationPrompting.From(policy.Prompting),   // DbDataKit.Agents: the install policy's minimums, as for the agent's other tools
    Rules = [agentDataRules],                                // IOperationRuleStage
    Results = [],                                            // IOperationResultStage
    Audit = audit,                                           // IOperationAudit
});
```

`OperationPrompting.From` (in `DbDataKit.Agents`) works out the setting with `PromptingResolver`, the same three layers as the agent's other
tools: the operation's traits, the install policy's minimum per trait and its setting for the tool by name, and the agent definition's setting for the
tool. The agent definition's setting is read for the built-in agent's calls only; an MCP client has no agent definition.

Every adapter gives the same sentence for a refusal. Example, a person who holds only `viewer` asks an agent to add a note:

```
'note add' needs the role 'author', and ana holds viewer here. Nothing ran.
```

The sentence names the role the operation needs and the roles the caller holds on this server, so the person knows which role to ask
an administrator for. It shows only the caller's own roles, which they can already see in their account.

### Needs

An operation lists what a caller must hold to run it (`Needs`). Each need is a role and, when it is about one object, the object's kind and the
input property that names the object. A call runs only when every need holds. The caller's roles for a need are their roles on the server plus
their roles on that object (`OperationRoles.Held`), and nothing else adds roles. A caller who holds `admin` there holds every role, `author`
included (`OperationRoles.Satisfies`). An operation with no object has one need on the server.

```csharp
new Operation<FileWriteInput, FileDone>("file", "write", "Writes a file of a project", EffectClass.RepoFilesOnly, handler)
{
    Needs = [Need.On("project", (FileWriteInput i) => i.Project, role: "author")],
};

new Operation<FileCopyInput, FileDone>("file", "copy", "Copies a file from one project into another", EffectClass.RepoFilesOnly, handler)
{
    Needs =
    [
        Need.On("project", (FileCopyInput i) => i.FromProject, role: "viewer"),
        Need.On("project", (FileCopyInput i) => i.ToProject, role: "author"),
    ],
};

new Operation<ProjectListInput, ProjectList>("project", "list", "Lists the projects", EffectClass.OfflineOnly, handler)
{
    Needs = [Need.OnServer("viewer")],
};
```

The lambda names a property of the input type. The need keeps the name the input's JSON schema gives that property (`to_project` for
`ToProject`), so renaming the property renames the need with it. A lambda that does more than read one property of the input (`i =>
i.Project.ToUpperInvariant()`) throws. `OperationCatalog` refuses an operation whose need names a property the input does not have as text or a
number, a need written over another input type, a need with a kind and no property (or the reverse), the same need twice and an empty list:

```
The operation 'file touch' has the need 'author' on the project named by 'workspace', and its input has no text or number property 'workspace'.
```

The caller's roles on objects come from the adapter. On a server, the console's token carries the person's roles on each project the identity home
assigns them (`RoleAssignment` of scope project or app), limited by what the server lets the console grant, and `ServerOperations.CallerOf`
turns them into `Grants`. Example: Bo is a viewer on the Workspace and an author in the project `sales`. His `file write` in `sales` runs. In
`orders` it is refused:

```
'file write' needs 'author' on project 'orders', and bo holds viewer there. Nothing ran.
```

When several needs fail, the sentence names each one, joined by `; and`. A need of an operation of the console that spans servers also names
the input property that says which server the object is on (`server:` in `Need.On`), and the roles for it are the grants on that server.

The person is shown one line before an agent's step runs, the same in every adapter:

```
note add {"title":"Q3 plan","priority":2}  [reads-definitions, writes-definitions]
```

The prompt (`OperationApprovalPrompt`) also carries the channel the step acts in and, when a rule is why the person is asked, the rule in words.

An agent data rule's refusal reads the same way. Example, Ana's agent on the model provider `cloud-model` searches the notes of `prod`, and the
install policy refuses reads through `cloud-model` in `prod` (`AgentDataRuleStage` in `DbDataKit.Agents`):

```
'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the model provider 'cloud-model' for the channel 'prod', set in agent-policy.yml. Nothing ran.
```

The rule stage writes the words after "by". A stage that refuses or asks without them is a fault, so a refusal always says which rule made it,
or, for a refusal no rule made, why the stage could not decide.

### The record of every call

Which calls are recorded: every call of an agent, reads included; every call of a person that changes something or reads data (the trait
`reads-data`), on a screen as well as on the command line. A person's call of an operation whose only trait is `reads-definitions` is not
recorded, so a person browsing a server's own records leaves no entries, while their agent's same call does. Example: Ana opens the Users screen
(`user list`): no entry; her agent calls `user list`: one entry. A host that records a person's web requests itself leaves out the routes that call
an operation, so a call is never recorded twice or in two shapes.

The pipeline gives the host's audit (`IOperationAudit`) one `OperationAuditEntry` per recorded call: the time, the operation, the whole caller, how the call ended
(`ran`, `fault`, or the kind of refusal: `caller`, `role`, `input`, `rule`, `not-approved`, `no-approver`, `pending`, `failed`), the sentence the caller read, the agent
data rule that refused or asked, whether the person approved (`approved`, `denied`, `approved-earlier`, or `asked` for a step put in an inbox), the objects
the needs name (`Objects`), the target and the details. The target is the first object's name. The details are the other objects and the value of the
input property the operation names in `TargetInput`. An operation that names no object has the value of that input property as its target and no
details. Examples: `note remove` with `{"id":"n7"}` is recorded with the target `n7`. `file write` with `{"project":"sales","path":"models/orders.sql",...}`
is recorded with the target `sales` and the detail `path 'models/orders.sql'`. A copy from `orders` into `sales` has the target `orders` and the detail
`project 'sales'`. An operation may also name input properties in `DetailInput`: their values go into the details after the rest. `group
member-add` with `{"group":"g1","user":"bo"}` names `user` as its target and `group` in `DetailInput`, so it is recorded with the target `bo` and
the detail `group 'g1'`, and an auditor finds Bo's entries by Bo's id.

`TargetInput` is an ordered list of input properties, for an operation that is called with one of several ways to name what it acts on: the
first property the call gives is the target. `invite create` names `email`, then `for_user_id`, so an invitation of a new person is recorded with
its address and an invitation of an existing account with the account's id. The catalog refuses an operation whose `TargetInput` names a property
the input does not have, or one that is not text or a number, and the same for `DetailInput`, which names no property twice and none that
`TargetInput` names. The entry holds nothing
else of the input and never the output, so a secret or a row of data is never written to the audit. An operation that acts on no one thing (a list)
names no target, and its entries have none. The pipeline reads the target's value and the values of its `DetailInput` before it decides
anything, so an entry names its target and those values whether the call ran, failed or was refused, for a role, its input, a rule or the
person's answer. Example: Vic, a viewer, presses Forget on `runner-1`; the entry `server.forget`, refused, names `runner-1`. A host writes the
entries to its own audit store;
`OperationAuditLog` keeps them in memory.

When the handler or a result stage throws anything other than `OperationFailedException`, the call is recorded as a `fault` with the exception's
type, and the exception goes on to the adapter's host unchanged. The record leaves out the exception's message, because it may hold a value.

## The four adapters

| Adapter | Where | How a call answers |
| --- | --- | --- |
| Command-line verb | `OperationVerbs.Verb` or `OperationVerbs.Noun`, added to a product's router | the output's text (or the output as JSON), exit 0; a refusal on standard error, exit 2 for the input, 1 otherwise; `--format json` puts the output in `data` |
| Web endpoint | `MapOperations(prefix, ...)` or `MapOperation(pattern, ...)` in `DbDataKit.Web` | 200 and the output; `{ error, kind }`, with a failure's `code` and `diagnostics` when it has them, and 400 for the input, 403 for a need, a rule, the approval or an agent's caller that names no model provider or MCP client, 404, 409, 403, 413 or 400 for a failure with that reason (`NotFound`, `Conflict`, `Forbidden`, `TooLarge`, `BadRequest`), 422 for any other failure, 401 with no caller |
| MCP tool | `OperationMcp.HandleAsync`, whatever carries the JSON-RPC messages | `structuredContent` and the output as text; a refusal as a text with `isError`, a failure's diagnostics on lines after its sentence. An error has no `structuredContent`, because an MCP client checks `structuredContent` against the tool's output schema |
| Agent tool | `OperationTools.From` in `DbDataKit.Agents` | the output as JSON text; a refusal as an error the model reads |

The command line reads the input from options named after the input's properties: `--title "Q3 plan" --priority 2 --tags finance --tags draft
--pinned`. A boolean is a flag, a list repeats its option, a number is checked, and an object is given as JSON text.

A run of the built-in agent that uses operation tools has no `AgentRunOptions.Gate` for them, because `OperationPipeline` already asks the person.

## Another server's operations

A server lists its operations to the console that manages it, and the console offers them to agents on its MCP endpoint
([docs/agent-tools.md](../../../docs/agent-tools.md#the-consoles-mcp-endpoint)).

- **On the server**: `app.MapServerOperations(catalog, pipeline)` (`ServerOperations` in `DbDataKit.Web`) serves `GET /api/v1/operations` and
  `POST /api/v1/operations/<noun>/<verb>` under the management API. The list is `OperationDescriptions.Listing(operations)`: one object per
  operation with its noun, verb, summary, effect class (`repo-files-only`), traits, needs (`[{"role":"author","kind":"project","input":"project"}]`), rule kinds, channel input, target inputs (a list, in
  order), detail inputs (`detail_input`, a list), whether an agent's call asks every time (`asks_every_time`) and both schemas.
  A call runs through the server's own pipeline as the person the console's token names, with the role names of what the token gives them there
  and their roles on its projects, as that person's own call (`OperationConnection.Web`), so the server checks the needs and does not ask for an
  approval again.
  `ServerOperationAudit` (`DbDataKit.Web`) writes the calls the server's pipeline records into its management audit, in the shape of the management
  API's other entries: the person and the console the token names, the operation as `file.write`, its target, its details, and `ok` or the refusal. When the
  console relays an outside agent's call, it sends the MCP client's name in the header `X-DbData-Mcp-Client` (`ServerOperations.ClientHeader`),
  and the entry's details name it last (`path 'models/orders.sql'; MCP client 'claude-desktop'`); the pipeline still decides the call as the person's own.
  The name is escaped as a URI component and read for the record only: a blank name or one with a control character is recorded as
  `MCP client '(unreadable)'`, and a longer name is cut at 100 characters, the longest a console registers. Two
  servers list operations: the Workspace (`WorkspaceOperations` in `DbDataKit.Authoring.Server`) and the Gateway (`GatewayOperations` in
  `DbDataGateway.Server`). The Gateway's `mcp` module offers the same operations to its own end users' agents, each under the operation's own tool name
  (`semantic_model_query` runs `semantic-model query`), through the Gateway's pipeline with its own approval inbox.
- **On the console**: `RelayedOperation.From(description, server, send)` reads one line of the list into an operation whose `Server` is the
  server's name in lower-case words (`RelayedOperation.ServerName("Runner East")` is `runner-east`). Its name and tool name end with that server
  (`package publish on runner-east`, `package_publish_on_runner_east`), so the person's approval, a refusal and the audit say where it runs. Its
  schemas are the listed ones, and its handler sends the call. A failure the server answers comes back as a failure with the server's name before
  its sentence, and with its code and diagnostics. A description with an effect class or a trait this version does not know, or one
  `OperationCatalog` refuses, gives the sentence that says why and no operation. An output that does not fit the listed schema is a failure.
- `OperationMcp.CallerFor` gives the caller of each operation. The console uses it to give the person's roles on the operation's server and on that
  server's projects, so its own check of the needs reads the project from the input as the server does and agrees with the server's. A relayed
  operation carries the property name of each need as text, as the description lists it.

The list is part of the management API, whose version both sides check on every call (`ManagementApi`). A reader ignores a property of a
description it does not know.

## The audit and the golden list

`OperationSurface.Audit(product, operations)` lists what is wrong, one sentence each naming the product and the operation. A product's test keeps the
list empty. It reports:

- what `OperationCatalog` refuses: a name that is not a lower-case noun and verb, a missing summary, a need it refuses ([Needs](#needs)), a dropped trait, a generic rule kind
  listed as the operation's own, a channel input the input does not have, two operations with one name;
- an output schema with an open part (`/properties/extra/additionalProperties`);
- a handler that checks a role itself. The audit reads the code of the handler and of the methods of its assembly that it calls, and reports a read
  of `OperationCaller.Roles`, a call to `ServerRoles`, `ManagementAuthorization` or `IsInRole`, and any use of `ServerRole`. An operation that
  stores roles as data and checks none (the roles an identity home assigns to a person or maps to a group, the role ceiling of a join token) is
  marked as storing roles where it is defined (`StoresRoles = true`). For that operation alone the audit skips the type `ServerRole` and the calls
  that turn roles into names and back (`ServerRoles.Names`, `ServerRoles.TryParse`), and it still reports every other role check. `OperationSurface.RoleStoring(operations)` lists the marked operations, so each exemption can be found and reviewed.

`OperationSurface.Golden(operations)` writes one line per tool, `note_add  reads-definitions,writes-definitions`, the same lines
`CommandSurface.Golden` writes for commands, so a product's golden file of tools keeps its form when a command becomes an operation.

`OperationRules.Check(operation, kind)` gives the sentence that refuses a rule of a kind the operation does not accept: `A rule of the kind
'mask' cannot be set on the operation 'note list': it accepts allow, refuse, ask.`

Tests: `Shared/tests/DbDataKit.Operations.Tests` (`FourAdaptersTests` calls one operation through all four adapters).
