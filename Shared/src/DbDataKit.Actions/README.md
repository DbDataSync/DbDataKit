# DbDataKit.Actions

An action is a typed operation that an app, an agent or a person calls to do something, such as submit an expense claim or look up an order. Each
action has a name, parameters, an output, the role a caller holds to call it, and one body: code in C# or SQL, or a declarative change of one Store
row. Actions are authored in a Workspace project of kind `action`, published to a Gateway as the definition kind `action`, and each version waits for
an administrator's approval there. Calling an action through the Gateway is not built yet, and neither are elevated actions, which run with more
rights than the caller.

| Type | What it does |
| --- | --- |
| `ActionDefinitionLoader` | reads `action/1`, strictly: every finding names the file, the line and the column |
| `DeclarativeCheck` | checks a declarative action against the Store model it changes |
| `ActionCommand` | describes an action as a command: the description every service lists its operations in |
| `ActionDefinitions` | registers the published kind `action`: staged, trusted code, checked by its validator |
| `ActionProject` | the Workspace's kind of project: its template, its check, its form, its build |

## The file: `action/1`

One file per action, `actions/<name>.yaml` in an action project. The name is lower-case letters, digits and `-`, and the file has the same name.

```yaml
action: 1
name: lookup-order
title: Look up an order
description: Gives the status of one order.
parameters:
  - name: order_id
    type: number
    required: true
    description: The order's number.
output:
  - name: status
    type: text
code:
  language: sql
  effect: target-read-only
  connection: orders
```

- **`parameters`** and **`output`** list values, each with a `name` (lower-case letters, digits and `_`), a `type` (`text`, `number`, `bool`,
  `date`, `datetime` or `dropdown` with its `options`; `text` when none is given), `required` and a `description`. A caller receives the output's
  fields and nothing else.
- **`role`** is the role a caller holds to call the action. Without it, a declarative action needs `viewer`, because it writes through the Store as the
  person who calls it, so the Store's own rules decide what that person may change. A code action needs the role its effect class needs, as a command
  does: `viewer` to read, `operator` to write data, `approver` to change structure.
- **An action has one body**, `code` or `declarative`; a file with neither or both is refused.

An unknown key is refused naming it, with the nearest known key (`Unknown key 'keys' in 'declarative'. Did you mean 'key'?`), and a file of a newer
format is refused naming the file and both numbers.

### A code action

`code` gives the `language` (`csharp` or `sql`), the `effect` class (`target-read-only`, `target-data-writes`, `target-writes` and the others a
command has), the `traits` it adds (`outward` for an action that sends mail) and the `connection` slot, by name. The published kind does not
declare the slot yet, so no channel binds it, and nothing runs a body. The body is the file beside the action:
`<name>.csx` for C#, with the script's `<name>.lock` when it names packages, or `<name>.sql` for SQL. A SQL body names a parameter as `@<name>`.

A C# body names a package with `#r "nuget: Id, 1.2.3"`, an exact version. The hashes of its packages are kept in `<name>.lock` beside it. When
the draft has that file, the build refuses a package whose bytes differ from it, naming the file; without it, the build records the hashes of what
it downloaded in the published version, so the administrator's approval covers them. The build downloads packages through the Workspace's outbound
list. An action whose body names no package has no lock file.

The body will be given nothing but its parameters and the connection slot it names: no secret, no network and no file. The slot will be bound in
each channel to a connection, which the suite will open; the body will never hold an address or a login. A SQL action must name its slot. An action
will run as the person who calls it, so `elevated` is refused as a trait.

### A declarative action

The declarative form changes one row of a Store entity in the way a person may change it. Each check is one line:

```yaml
action: 1
name: submit-claim
description: Moves your own expense claim from Draft to Submitted.
parameters:
  - {name: claim_id, type: number, required: true}
declarative:
  model: expenses
  entity: claim
  where: owner = caller.id
  state: status
  from_state: Draft
  to_state: Submitted
```

- **`key`** names the attributes that find the row, each from the parameter of the same name. Without it, the entity's own key is used.
- **`where`** is a list of comparisons joined by `and`. Each compares an attribute of the row, with `=` or `!=`, to `caller.<attribute>`,
  `input.<parameter>`, `'text'` or a number.
- **`state`** names the attribute that holds the row's state. **`from_state`** is the state, or the list of states, the row must be in, and
  **`to_state`** is the state the action sets.
- **`fields`** are the attributes the action writes, each from the parameter of the same name. The state attribute is written by `to_state`, so it is
  not listed in `fields` when `to_state` is given.

A field written or a key read without a parameter of the same name is refused, and so is an action that changes nothing.

`DeclarativeCheck` checks the action against the model: the entity exists, every attribute it names is one of the entity's, and every state is
a value the state attribute's `allowed` list holds. Each finding names the attribute or the state, the file and the line. For example, with
`to_state: Sent` in the file above, the check says that `Sent` is not a state of `claim`, because `status` allows Draft, Submitted, Approved and
Rejected. The Workspace's check reads only the action project, so it checks the form of the file. The model is checked by the Gateway when the action is published.

An approver who may set the status and a comment on claims of their own team, and nothing else:

```yaml
declarative:
  model: expenses
  entity: claim
  key: [claim_id]
  where: team = caller.team
  fields: [status, comment]
```

## What actions share with Sync scripts

An action and a Sync script (`config/scripts/<name>.yaml`) have a manifest each, because a Sync script runs inside a replication on the rows it is
given and has no caller, no output and no role, while an action is called by someone. What the two have in common is defined once, so they cannot
drift apart:

- the languages (`csharp`, `sql`), the files a body is kept in (`.csx`, `.sql`, `.lock`) and the parameter types, in
  [`DbDataKit.Scripting.Abstractions`](../DbDataKit.Scripting.Abstractions). An action takes the types a caller can give a value of; a Sync script
  also has the ones an operator fills in, such as a column or a secret;
- how a `.csx` script's packages are pinned: `ScriptDirectives` and `PinnedPackages` of
  [`DbDataKit.Scripting`](../DbDataKit.Scripting/README.md). An action's body will be compiled with its `CsxCompiler`.

## An action is a command

`ActionCommand.Describe` gives an action's description as an operation, the form a service lists its operations in. No service lists actions yet,
so no action is an MCP tool, an agent's tool or an endpoint. In the description, the noun is `action` and the verb the action's
name, so `submit-claim` is the command `action submit-claim` and the tool `action_submit_claim`. The summary is the first line of the description. The
effect class and the traits are the action's: a declarative action writes data (`reads-data`, `writes-data`), and a code action has its effect
class's traits and the ones it adds. The input schema is closed, with a property per parameter and the required ones listed, so a call with a value
outside a dropdown or a parameter the action does not take is refused before it runs. The output schema is closed too: the fields of `output`, and
for a declarative action without an `output` its parameters and the state it set. `RelayedOperation.From` reads the description back into an
operation, which the decision point checks like any other.

## Published as the kind `action`

The Workspace's kind `action` keeps one file per action in `actions/`. Its template is the action `lookup-order` above with its SQL body. The Files
area shows each action as a form drawn from `schemas/action.schema.json`, with the kind's check beside it. The check reads each file with the reader
the Gateway uses, and names a body that is missing or empty, a file named other than its action, and a body no action names. The build writes each
action as a Gateway definition: its file is the manifest, and its body, with the lock file of a script that names packages, are the version's files.

The kind `action` is trusted code. A deploy stages each action as a new version ("Staged the action submit-claim on the Gateway as version 3."), and
a publish that asks to serve at once is refused. An administrator approves that exact version on the Gateway
([docs/publishing.md](../../../docs/publishing.md#approving-a-version-of-trusted-code)), and only then can the version be made active in a channel.
A new version needs a new approval. The Gateway's validator reads the file, checks that its name is the one published, that a code action's body is
among the version's files and that a declarative action has no files. It checks a declarative action against the newest version of the Store model
the Gateway holds, in any channel, and refuses an action whose model the Gateway does not hold.

A release moves actions between Gateway groups like every other Gateway definition. The release's approver holds the administrator role on every
item's target server, so approving the release approves the action versions in it: when the release runs, each is published staged on the target,
approved there in the approver's name and made active in the item's channel. A release is approved only once the versions of its actions exist on the
server they are read from. A release that moves an action whose Store model the target does not hold lists the model's item before the action's.

## What is not built

- Compiling a C# body before it runs: the Workspace's check and build read the file, the package directives and the lock, and no more. The body is
  compiled with `DbDataKit.Scripting`, as a Sync script is, by what runs it.
- Binding the connection slot in a channel: `ActionDefinitions.Register` declares no slot for an action.
- Listing actions as tools and endpoints: nothing but tests calls `ActionCommand`.
- Calling an action: a declarative action answered by the Gateway, and a code action run on a Runner with its result or its run's id. A code
  action is author code, so it is to run as a sandboxed task with the capability `hosted-connections`, its slot opened by the Runner's connector
  runtime ([docs/integrations.md](../../../docs/integrations.md), "How a package runs").
- Elevated actions: an action principal per channel, grants to it, run grants to people, and their audit.
- The action editor's run with a sample input, and the console's screens for approvals and grants.
