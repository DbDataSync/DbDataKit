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
| Role | `author` | the decision point, which refuses a caller without it |
| Rule kinds | none | which rules other than allow, refuse and ask can be set on it |

Both schemas are made from the types: property names in snake_case, every object closed (a property the type does not have is refused), and
a property whose constructor parameter has no default is required. A `[property: Description("...")]` on a parameter becomes the property's
`description`. An output whose type cannot state its shape (a `JsonObject`) gives its schema with `DataSchema`, written with `DataSchemas` as a
command's is.

The effect class sets the traits and the role unless the operation names its own: reading is `viewer`, changing a project's files is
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

## One path for every call

`OperationPipeline.InvokeAsync` is the only way an adapter runs an operation. It checks a call in this order and stops at the first refusal:

1. The role: the role the operation names has to be one of the caller's role names. Only this step compares roles. A role is a name, so
   a role `support-analyst` works the same way as `viewer`.
2. The input: it has to fit the input schema and the input type.
3. The approval: when an agent makes the call, the person is asked as the operation's traits say. Reading never asks. Writing definitions
   asks once per conversation or MCP session. Writing data, changing structure, deleting, sending something outside the suite and elevated
   steps ask every time. A person's own call is not asked about.
4. The handler.

The caller (`OperationCaller`) is made by the adapter: the person's account name, the person's role names with what each role implies (an
`admin` is also `operator` and `viewer`), how the call came (web, command line, MCP client, embedded agent) and, for an agent, the model provider
or MCP client it runs through. An agent always acts as the person who connected it.

Every adapter gives the same sentence for a refusal. Example, a person who holds only `viewer` asks an agent to add a note:

```
'note add' needs the role 'author', and ana holds viewer here. Nothing ran.
```

The sentence names the role the operation needs and the roles the caller holds on this server, so the person knows which role to ask
an administrator for. It shows only the caller's own roles, which they can already see in their account.

The person is shown one line before an agent's step runs, the same in every adapter:

```
note add {"title":"Q3 plan","priority":2}  [reads-definitions, writes-definitions]
```

## The four adapters

| Adapter | Where | How a call answers |
| --- | --- | --- |
| Command-line verb | `OperationVerbs.Verb` or `OperationVerbs.Noun`, added to a product's router | the output's text (or the output as JSON), exit 0; a refusal on standard error, exit 2 for the input, 1 otherwise; `--format json` puts the output in `data` |
| Web endpoint | `MapOperations(prefix, ...)` or `MapOperation(pattern, ...)` in `DbDataKit.Web` | 200 and the output; `{ error, kind }` with 400 for the input, 403 for the role or the approval, 422 when the handler failed, 401 with no caller |
| MCP tool | `OperationMcp.HandleAsync`, whatever carries the JSON-RPC messages | `structuredContent` and the output as text; a refusal as a text with `isError` |
| Agent tool | `OperationTools.From` in `DbDataKit.Agents` | the output as JSON text; a refusal as an error the model reads |

The command line reads the input from options named after the input's properties: `--title "Q3 plan" --priority 2 --tags finance --tags draft
--pinned`. A boolean is a flag, a list repeats its option, a number is checked, and an object is given as JSON text.

A run of the built-in agent that uses operation tools has no `AgentRunOptions.Gate` for them, because `OperationPipeline` already asks the person.

## The audit and the golden list

`OperationSurface.Audit(product, operations)` lists what is wrong, one sentence each naming the product and the operation. A product's test keeps the
list empty. It reports:

- what `OperationCatalog` refuses: a name that is not a lower-case noun and verb, a missing summary or role, a dropped trait, a generic rule kind
  listed as the operation's own, two operations with one name;
- an output schema with an open part (`/properties/extra/additionalProperties`);
- a handler that checks a role itself. The audit reads the code of the handler and of the methods of its assembly that it calls, and reports a read
  of `OperationCaller.Roles`, a call to `ServerRoles`, `ManagementAuthorization` or `IsInRole`, and any use of `ServerRole`.

`OperationSurface.Golden(operations)` writes one line per tool, `note_add  reads-definitions,writes-definitions`, the same lines
`CommandSurface.Golden` writes for commands, so a product's golden file of tools keeps its form when a command becomes an operation.

`OperationRules.Check(operation, kind)` gives the sentence that refuses a rule of a kind the operation does not accept: `A rule of the kind
'mask' cannot be set on the operation 'note list': it accepts allow, refuse, ask.`

Tests: `Shared/tests/DbDataKit.Operations.Tests` (`FourAdaptersTests` calls one operation through all four adapters).
