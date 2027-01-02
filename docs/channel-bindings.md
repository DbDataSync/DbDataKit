# Channel bindings

One concept for every place the suite binds a **name** to a **connection** per **release channel**. Delivery channels, a Runner's slots and model slots all use it, with one design, one format, one screen and one piece of code.

## The concept

A **binding** is: a **slot** of a **kind**, and for each release channel a **connection** (for a model, which of its models), or for a model slot an **ordered list** of them (the first is used, the others take over when it is down).

| Kind | The slot is | A release channel takes | Kept in |
| --- | --- | --- | --- |
| `model-chat` | the name an agent asks for (`default`, `review`) | a list of `{connection, model}` of a connection of kind `model-provider`, purpose `chat` | `bindings.yml`, section `models:` |
| `model-embeddings` | the name `embeddings` (a channel's knowledge index) | exactly one `{connection, model}` of a provider with purpose `embeddings` (an index has one model) | `bindings.yml`, section `models:` |
| `delivery` | a delivery channel's name (`alerts`, `mail`) | exactly one connection that can send: `kind: smtp`, or `kind: http` with a `webhook:` section | `bindings.yml`, section `delivery:` |
| `runner` | a connection slot of a runner package (`package/1`), named `package/slot` | one connection (a name or a secret reference) | the Runner's `bindings.yaml` in its configuration folder ([below](#the-file-bindingsyaml-of-a-servers-configuration-folder)); **changed here** (the console hands the runner the connection first) and read back in the same shape |

A Gateway chooses the embedding model of each channel's knowledge index the same way, in the slot `embeddings` of its own bindings file, `gateway/bindings.yaml` ([below](#the-file-bindingsyaml-of-a-servers-configuration-folder)). There the value is `connection/model`, and the one connection is `builtin`, the models the Gateway runs in its own process ([knowledge.md](knowledge.md#the-gateways-knowledge-module)).

The connection is always a `connection/2` file of the console (`connections/<name>.yml`); a binding names it, never repeats it. Secrets stay references (`secret:dbdatakit:<service>:<kind>:<name>[:<part>]`) in the connection file and are never in a binding.

## The one rule

For a slot and a release channel, **Resolve** gives:

1. the release channel's **own entry**;
2. else the **`*` entry**, if the file has one: written on purpose, it means "every release channel without an entry of its own";
3. else **unbound**, with words that name the slot, the release channel and where the slot *is* bound.

A release channel **never takes another release channel's entry**, production's included, and an absent release channel (a caller that has none) is `prod`. A bare value (`mail: smtp-main`, or a list for a model slot) binds `prod` only.

This rule is how a bindings file (`bindings.yml`, the delivery channels and the model slots) is resolved: nothing is inherited, and a `*` takes effect only when it is written. A published version's slots follow a rule of their own: a slot declared `access: read` (a Runner package's connection slot, a Gateway model's data source) passes the publish or move with the binding of the first production channel its channel's `may_read` names when the channel has none (`DefinitionPublisher.ResolveSlots`); a write slot never does, and a write slot unbound in a channel refuses the version that needs it. A Runner's run resolves its slots by the same rule when it starts (`RunnerSlotResolver.Handles` asks `DefinitionPublisher.ResolveSlots`), so a version that publishes in a channel also runs there; a slot with neither binding refuses the run, naming the slot and the channel.

### A read slot reads production when its channel leaves it unbound

A read slot the channel leaves unbound uses the binding of the first channel of kind production that the channel's `may_read` names in the install's lifecycle ([docs/publishing.md](publishing.md#the-lifecycle)), with its read login only. A channel whose `may_read` names no production channel has no such fallback, and the unbound slot refuses the run like a write slot. A write slot unbound in the channel refuses the run, naming the slot. The connection is production's, so the run gets read access to it and nothing more:

- a slot that asks for its login in the environment (`env: build-login`) gets the read login: `DBDATAKIT_BUILD_<SLOT>_READ` and no `_WRITE` (`RunnerSlotResolver.EnvironmentAsync`);
- a task that opens the slot through the protocol, or as a hosted connection, gets the read login when it asks for the default one, and is refused when it asks for the write login, naming the slot and the channel (`TaskStart.ReadLoginOnlySlots`);
- a warning names the channel, each such slot, the connection and the production channel whose binding it is. The run goes ahead: the channel's `may_read` allows reading that production channel.

This fallback lasts until deployments arrive: a deployment fills every connection slot itself, and reads another deployment's data through that deployment's services, so the fallback goes then. `may_read` itself only allows a read; it never supplies a connection and never refuses one.

Where the warning shows:

- The task's panel on the Runner's Tasks page shows it above its run button.
- The answer of `task run`, of the run call the panel makes, and of the console's `POST /api/deploys/{id}/runs` carries it.
- Each Workspace screen that runs a task of a deployed version (`POST /api/deploys/{id}/runs`) shows it beside the button before the run, and shows the warning of the run it queued once the run is queued or answered:
  - every run button of a project's **Runs** tab;
  - **Preview rows** of a mapping, **Try** of a segmenting strategy and **Compare** of two tables;
  - **Apply** on the Provisioning tabs;
  - **Make a plan** of a Build project's deploy plan;
  - **Dry run**, **Deploy** and the contract step of a Store project's **Deploy** tab;
  - **Validate** on the Libraries tab.

  On the Runs tab a warning is that of the version its buttons run. A line of a Build operation has one warning, of the version the newest deploy put on the Runner, which **Dry run** and **Apply** (or **Run**) both run. Every other button there runs the version the channel serves, and its warning is that version's ([Runs of a deployed build](publishing.md#runs-of-a-deployed-build)).

  On the Deploy tab, **Dry run** (and the contract plan, when no dry run came first) stages a new version, and **Deploy** runs the version the dry run staged; on the Libraries tab, **Validate** stages one. Before that, the warning is the one of the newest version the console put on the chosen Runner and channel, when there is one. Once the new version is staged, the screen asks again for that version.

Example: `prod` binds the read slot `source` of `crm-sync` to `erp`, and `test` binds nothing. The task `refresh` of `crm-sync` in `test` shows "crm-sync/test/refresh reads production's data: the slot 'source' has no binding in 'test', so it reads the connection 'erp' that the production channel 'prod' binds it to. The run is given the read login of that connection only, never a write login." Its run reads `erp` with `erp`'s read login; a write it tries runs with that read login, so it fails unless the database lets that login write.

`*` is explicit, so it is visible in the file and on the screen ("* (every other)"). A `*` that binds production's connection for a slot that **sends or writes** is the case the next section is about.

## Production's connection in a non-production release channel (IX17)

For a slot that sends or writes (a delivery channel, a runner slot), a **non-production release channel that uses a connection production uses** is an explicit, confirmed, recorded choice: a test message that reaches production's Slack is what the rule exists to prevent. **Model slots are exempt**: a model slot only reads (a prompt leaves; nothing in the world changes; what may leave is the agent policy's rule), so it needs no confirmation.

* The server that keeps the binding refuses a save that would make one (HTTP 409 with `needsConfirmation`, each item naming the scope, the slot, the release channel, the connection and the effect) until it is confirmed, then writes the confirmation (who, when, a note) into the binding itself and records it in the audit log. In the combined list it is the setting `production_binding_on_non_production`, scoped `bindings/<section>/<slot>/<release channel>`; for a runner slot the section is `runner` and the slot `package/slot`.
* **Where the confirmation is kept.** Each server keeps the confirmations of the bindings it holds, because each is the one that enforces them. The **Runner** writes the confirmation into the channel's binding of the package in its `bindings.yaml` (`production_confirmed`, by slot, with who, when and a note): the Runner refuses the bind itself and refuses the run from its own copy, so neither a console, the command line, the API nor a file edited in the console's repository gets around it. The **console** writes the confirmation for a delivery channel into that channel's release entry in `bindings.yml` (`production_confirmed`, with who, when and a note; see the file below). Neither reads the other's file to enforce it; the console reads the Runner's through the relay (the `confirmed` of each binding in `GET /api/v1/definitions/integration/<name>`), so the Bindings page shows both. No confirmation is kept in a state database.
* **A file of an earlier release.** An earlier release kept the console's confirmations in `bindings-posture.json` in the console's folder. The console does not read it: while the file is there, the console does not start, and the message names the file and the confirmations it holds. Confirm those channels again on the Bindings page (or write `production_confirmed` into `bindings.yml`), then delete the file.
* **One combined, read-only list.** Enforcement stays with the server that holds the binding; the console shows the confirmations of both as one list (`GET /api/bindings/posture`, below).
* Moving the slot to its own (sandbox) connection takes the choice back.
* `*` with no `prod` entry binds production's connection for every other release channel and is the same case, scoped `.../*`; **a delivery `*` that binds production's connection is flagged like an explicit entry**. A runner binds per channel and has no `*`.
* **Which channels are production** is each channel's `kind` in the install's lifecycle ([docs/publishing.md](publishing.md#the-lifecycle)), not the name `prod`; with several production channels, a connection counts as production's when any of them binds it. The examples here use a new install's list, whose one production channel is `prod`.
* The Runner compares a channel with production's binding of the same slot, whichever is bound last: binding `dev` to what `prod` uses, or moving `prod` onto what `dev` already uses, needs the confirmation; a bind that needs none is not blocked by one that does (the screen's answer lists what is left to confirm, and the channels that needed none are bound).
* What is **not** built: a task's own outbound call is held to the rule only at the start of its run (see below), not per call.
* **The runner's backstop.** Besides the bind-time confirmation, the runner checks when a run starts (`RunnerSlotResolver.Handles`): a task in a channel that is not production is refused a connection a production channel binds the same slot to unless the channel's binding in the runner's `bindings.yaml` carries the confirmation for that slot. A read slot the channel leaves unbound, which uses the binding of the first production channel its `may_read` names, is not refused: `may_read` allows that read, and the run gets the slot's read login only ([A read slot reads production when its channel leaves it unbound](#a-read-slot-reads-production-when-its-channel-leaves-it-unbound)). `sudo dbdatakit runner package allow-production-binding <package> <slot> <channel> --confirm|--revoke` writes and takes out the same field, for a slot bound in that channel; there is no second mechanism.
* **The console's backstop for delivery channels.** The console checks again at the moment it takes a message and at each try to send it (`DeliveryChannels.Resolve`), so a `bindings.yml` edited by hand or by a commit to the console's configuration repository is held to the rule as much as one saved on the Bindings page. A message in a release channel that is not production whose entry names the connection a production channel resolves the same channel to is refused unless that entry of `bindings.yml` carries `production_confirmed` (the `test` entry, or the `*` entry when that is the one used). The caller that sends it is told at once and nothing is written to the outbox; a message already in the outbox when the file changed is parked as dead with the same words, and no try reaches production's far side. For example, with `alerts: { prod: slack-ops, test: slack-ops }` written by hand and no confirmation, an alert of a run in `test` is refused with "The delivery channel 'alerts' would send through 'slack-ops' in the release channel 'test' (its entry for 'test'), and that is the connection production uses"; confirming it on the Bindings page (saving the same file there asks for it) writes the confirmation into the entry and lets the alert through, and the confirmation is in the audit log. A confirmation written into the file by hand counts the same: the commit to the console's repository records who wrote it.

## The file: `bindings.yml` (format `bindings: 1`)

One file in the console's directory, read by one strict reader (`DbDataKit.Connections.Bindings`, in `DbDataKit.Connections.Abstractions`), with the file and line of every problem:

```yaml
bindings: 1
models:
  default:
    prod: [ { connection: anthropic-main, model: claude-sonnet }, { connection: ollama-local, model: "llama3.1:8b" } ]   # primary, then fallback
    "*":  [ { connection: ollama-local, model: "llama3.1:8b" } ]                                                          # every release channel without its own
  embeddings:
    prod: { connection: ollama-embed, model: nomic-embed-text }
delivery:
  mail: smtp-main                            # a name alone binds prod only
  alerts: { prod: slack-ops, test: slack-sandbox }
  pager:
    prod: pager-main
    test: { connection: pager-main, production_confirmed: { by: ana, at: "2026-12-19T09:00:00Z", note: "the vendor has no test account" } }
```

A delivery release entry is a connection's name, or a mapping with `connection` and, when that connection is the one `prod` uses, `production_confirmed`
(`by`, `at`, and an optional `note`). `production_confirmed` is refused on the entry of a production channel, and a confirmation whose `at` is not a time is refused,
each naming the line. The Bindings page writes and removes the field: moving `test` onto its own connection takes the confirmation out.

**Why one file and not two with one reader.** The models file (`models/_slots.yml`) and the delivery mapping (`delivery.channels` in `settings.yaml`) differed only in where they were written. One file is the smaller honest design: one reader, one writer, one screen, one place to read "what does `test` use?", and `settings.yaml` goes back to settings (the delivery section keeps the retry policy, the lease and the limits). Both earlier forms were **open and unreleased**, so it is a clean break, not silent: `models/_slots.yml` is reported by the screen naming the file, `model-slots:` and `provider:` are refused with `DBD-BIND-003` naming the new form, and `delivery.channels` in `settings.yaml` is refused naming the file and `bindings.yml`.

The checker (`DBD-BIND-004`) names a connection that does not exist or does not fit the slot (the wrong kind, the wrong purpose, a model the provider does not allow, a connection that cannot send), with the line.

Code: `Resolve(slot, releaseChannel)` returns the entries and where they came from (`prod`, or `*`), or the `Unbound` words; `BindingSet.Unbound(kind, needed, releaseChannel)` is what a promotion that needs slots is refused with.

## The file `bindings.yaml` of a server's configuration folder

A Runner keeps the bindings of its packages' slots in `bindings.yaml` of its configuration folder (`servers/<instance id>/bindings.yaml`
in the console's repository, and a local copy in the Runner's volume); a Gateway keeps those of its definitions in `gateway/bindings.yaml` of its
configuration folder. The format is `definition-bindings/1`. The server reads the file from its own copy, so its bindings hold while the console is down. A bind,
an unbind, a confirmation or an allowance made on the server writes the file whole and records the change in the copy in the person's name, and the
console takes it. The instances of a Runner group share one configuration folder, so a bind made on one instance reaches the others when the console takes the
change and sends the folder back to the group. A configuration folder the console sends with a file that does not read is refused, naming the file and the line.

```yaml
schema: definition-bindings/1
integration:                 # the kind
  crm-to-dw:                 # the package
    prod:
      slots:
        source: "crm-prod"
        target: "dw-prod"
    test:
      revision: 3            # counts the changes; a caller passes the revision it saw
      bound_by: "ana"
      bound_at: "2026-12-18T10:00:00.0000000Z"
      slots:
        source: "crm-prod"   # production's connection
        target: "dw-test"
      production_confirmed:  # by slot: the confirmation that this channel uses production's connection
        source:
          by: "ana"
          at: "2026-12-18T10:00:00.0000000Z"
          note: "reads only"
      run_without_sandbox:   # by version: allowed to run outside the sandbox in this channel
        "4":
          by: "ana"
          at: "2026-12-18T10:05:00.0000000Z"
```

- `production_confirmed` names only slots bound in that channel; another name is refused naming the line. A bind that moves the slot to a
  connection of its own takes the confirmation out, and so does an unbind.
- `run_without_sandbox` is per version and per channel: version 4 allowed in `test` still waits in `prod`, and version 5 waits in both.
- `revision`, `bound_by` and `bound_at` are optional in a file written by hand; a missing revision counts as 0.
- A Gateway's knowledge module keeps one slot in its file: `embeddings`, under the kind `embedding-model` and the name `knowledge`, bound to
  `builtin/<model>` per channel (`embeddings: "builtin/all-minilm-l6-v2"`). No embedding model is published under the name `knowledge`, because a
  model is published under its name in the product's catalog ([knowledge.md](knowledge.md#the-gateways-knowledge-module)).
- The server writes every text quoted and does not keep comments.

## The screen


Below the slots the page has the **compare** panel (a server picker, an "only what differs" switch, per item **Adopt** and **Publish** for an administrator, `BindingCompare.tsx`) and the **posture choices** list (read only, each choice once with its holders): see "Compare, adopt and publish" below.
**Bindings** (`/bindings`, `Shared/web/console/src/pages/BindingsPage.tsx`) lists every slot of every kind with, per release channel, the connection (and model), whether it can be used now, and for an administrator **Test**, **Change** (a connection per release channel, the fallback order, a release channel added or removed), **Remove the slot**, and the confirmation of the IX17 choice. The Models tab of Agents and the Channels tab of Delivery show **the same panel** for their kinds (no second editor); the file itself can be edited as text on the same page. The runner's package slots are read from the runner (each runner's `/api/v1/definitions/integration`, through the relay) and shown in the same shape with the runner's own Test; an administrator **changes** a runner slot's connection per channel (a console connection from the list, or a name the runner knows), sees the runner's copy of it against the console's file with **Send again**, the references the runner cannot resolve, and the IX17 confirmation (below), through `PUT /api/bindings/runner/<server>/<package>/<slot>`.

## The runner: what it keeps and how the console hands it a connection

The Runner is a separate server and **does not read the console's `connections/` folder**. A runner slot is bound (as `package/1` and the binding store say: `slot -> name`, per channel, nothing frozen changed) to a name the runner knows: a file `connections/<name>.yaml` in the runner's own directory (database slots, as before), a secret reference, or **a copy of a console connection** the console handed it. The hand-over below is the only way a Runner or a Gateway receives a console connection; the console copies no connection from one server to another:

1. **The hand-over.** When an administrator binds a runner slot on the Bindings page, or presses **Send again**, the console puts the connection's **definition with its secret references, never a value** on the runner: `PUT /api/v1/connection-copies/<name>` (an administrator's call, relayed to the runner), `GET` lists them. The runner checks the text with the shared strict loader (a secret written as itself is refused without being echoed), keeps it and audits `runner.connection.put` with the **name and version only**. A name the console does not keep (a runner's own connection, a reference) is bound by name and nothing is sent.
2. **The runner's own store.** The copy is a row of `connection_copy` in the runner module (migration 5: name, version, kind, definition text, who sent it, when): a table in the state the runner already has (a group shares it). It is additive: `package/1`, the slot declaration and the binding store are as they were. The **version** is `sha256:` and the first 16 hex digits of the definition's text (line endings and a byte-order mark do not count), computed by the same code (`ConnectionCopyVersion`) on both sides, so "is the runner's copy the console's" is a comparison of two short texts.
3. **Secrets resolve on the runner.** A reference resolves in the runner's own secret store, environment or credentials directory (`DbDataKit.Secrets`), like every login; the console never sends a value with the definition. A value is put in the runner's store on the Runner's Packages page in the console, which sends it with `PUT /api/v1/secrets/<name>`, or with `sudo dbdatakit runner secret set <name>` on the runner's machine. `GET connection-copies` says for **each reference whether it resolves on this runner** (`resolves`, `problem`, never a value), and the Bindings page says so on the slot's row ("The runner cannot resolve `secret:...`"); the reply to a save or to Send again lists the same. A reference that is missing at run time is the existing failure naming the slot, the connection and the reference.
4. **Slots resolve from the copy.** `RunnerSlotResolver` finds the name in the catalog: the runner's own `connections/` folder first (an operator's file on this machine is the stronger statement; the list says `shadowed_by_file`), then the copies. A copy of kind `http` gives a grant with the address, the sign-in method (`api_key`, `basic`, `oauth2_client_credentials`, `client_certificate`, `none`) and the secrets resolved here, and `OpenHttp` makes the client with `DbDataKit.Connections.Http` over the runner's own secrets. A copy of another kind that is not a database (`smtp`, `model-provider`) is refused for a slot, naming the kind. The grant also carries the definition text and every secret of it resolved on the runner (`HttpDefinition`, `HttpSecrets`, for this run only), and `DbDataKit.Jobs` makes the signed-in client in the task: `OutsideHttp.Open(grant, run)`, or a slot typed `Slot<OutsideHttp>`.
5. **A copy is what was sent.** This holds for the copy of a package's slot; the exception is the copy the console keeps current for alerts (below). Changing the console's connection does **not** change the runner's copy until it is sent again; the Bindings page shows the copy's version against the console's (`current`, `stale`, `missing`, a copy the console no longer keeps, or a name the runner knows itself) and offers **Send again**: the same rule as a package, what runs is what was published.

**The same hand-over for alerts.** A Runner and a Gateway send their own alerts through the connections of the delivery channels the alert rules name ([alerts.md](alerts.md#what-a-runner-and-a-gateway-keep)). The console puts those, and the vault connections they read, with the same calls and as itself, without a person pressing anything: a Gateway has `GET`, `PUT` and `DELETE /api/v1/connection-copies` (the group's table `connection_copy`), checked as the Runner's are. It sends a connection again when its file changes, except a copy that a package slot uses, which waits for **Send again**.

**The inventory (plan 28c ED17, E27).** `GET /api/v1/connections` of a runner (`RunnerConnections.Inventory`) lists every connection the runner holds or binds, not only the bound names: `engine`, `host` and `database` are read from the definition the runner resolves for the name (its own `connections/` file, else the copy; secret references only, never a value), `source` says where it came from (`file`, `copy`, `reference` for a slot bound straight to a secret reference, `unknown` for a bound name nothing is held under: a run would fail naming it), `version` is `ConnectionCopyVersion` of that text, and a file or a copy **nothing is bound to** is listed with no use. A file that does not load is named in `problems`, not echoed. The console's Connections table adds the column *Runner's copy*: the version against the console's file with the Bindings page's own comparison (`copyInfo`): `current`, `stale`, `missing` (the console has the file, the runner holds nothing under the name), or `runner's own` (a file of the runner's folder answers first, or the console keeps no such name); the filters *Exists on* (the server) and *Used by* (a task, plan or replication) narrow it.

The confirmation (above) is the Runner's own: `PUT /api/v1/bindings/<channel>/integration/<package>` refuses with 409 and `needsConfirmation` until the body's `confirm` names each scope, and the Runner writes it into the channel's binding in its `bindings.yaml`. The console's `PUT /api/bindings/runner/<server>/<package>/<slot>` sends the definitions first, binds each channel (`prod` first) and passes the 409 on.

A channel can be **emptied** (`DELETE /api/v1/bindings/<channel>/integration/<package>/<slot>`, `runner.package.unbind`, the confirmation it held taken out with it), refused (409) while the version the channel serves or has staged declares the slot. Not built: a runner screen of the copies beside the Bindings page, sending a secret **value** from the Bindings page (the Runner's Packages page does it).

### What a run learns of another package's binding

A run can ask which connection its own channel binds a slot of another package of its group to (`SlotBinding` of the runner protocol, `Run.SlotBindingAsync(package, slot)` in `DbDataKit.Jobs`). The answer is the connection's name, or that the slot is unbound, by the rule a run's own slots follow (a read slot the channel leaves unbound answers its production channel's binding). It carries no address and no login, and a run never asks about another channel. Build's `preflight` uses it to compare the slot a model reads a replication mapping's table through with the Sync package's target slot: `sales-dw`'s `warehouse` bound to `dw-test` and `erp-sync`'s `warehouse` bound to `dw-prod` is a warning naming both (`DbDataBuild/docs/models.md`, "Reading the table a replication mapping writes").

### A run starts a task of another package

A run can start a task of another package its Runner group serves in the run's own channel, and wait for that run's end (`StartTask` of the runner protocol, `Run.StartTaskAsync(package, task, inputs)` in `DbDataKit.Jobs`). The answer is the started run's id, its outcome as the run history names it (`succeeded`, `failed`, `stopped`), and the failure's words when it failed. Build's refresh uses it to run the replication mappings its models read before it builds them (`DbDataBuild/DESIGN.md`, "Mapping runs in a refresh").

A run can also ask whether a start would be allowed, without starting anything (`CheckStart`, `Run.StartRefusalAsync(package, task, inputs)`). The answer is null when the Runner would start it, or the sentence the start would fail with (below). Build's `preflight` asks it for each mapping the package's models read, so a Sync package the channel does not serve is a warning before the version is served, not a skipped model at the first refresh.

What a run may start comes from its own published package, never from a list an administrator writes. A Build package's `rendered/replications.json` (`build-replications/1`) records each replication mapping its models read, with the Sync package and the replication. The Runner reads that file from the calling run's version and allows one kind of start: the replication's task (it has the replication's name) with the inputs `run_all: true` and `mappings`, a JSON array of mapping names that a model of the package reads. `ReplicationStarts.Inputs(["orders"])` in `DbDataKit.Build.Models` gives those inputs.

For example, the model `fct_orders` of the package `sales-dw` reads the mapping `erp-sync/erp/orders`. A run of `sales-dw` in `prod` may start `erp-sync/prod/erp` with `mappings: ["orders"]`. The Runner refuses every other start, and the run's call fails with a sentence that names both tasks and the reason:

- another task or replication: `sales-dw/prod/refresh may not start erp-sync/prod/provision: none of its models reads a mapping of the replication 'provision' of the package 'erp-sync' (rendered/replications.json).`
- a mapping no model reads: `... none of its models reads the mapping 'invoices' of the replication 'erp'; they read 'orders'.`
- another input, such as `requests`, or no `mappings`: the sentence names the input.
- a package or task the channel does not serve: `... the package 'erp-sync' is not served in the channel 'prod'.`
- a run in the sandbox: `... runs in the sandbox, where a run cannot start another task, so erp-sync/prod/erp was not started.` (`CheckStart` answers `... would not be started.`) The Runner gives the call only to a run in a process of its own (the suite's engines, and author code an administrator allowed to run unsandboxed). A run of a version written for hosted connections cannot make it, in the sandbox or in its fallback process.

How the started run runs:

- It is a run of the started task like any other: it takes the task's queue, run lock, retries and labels, and its checkpoints move as a scheduled pass moves them. It is queued ahead of scheduled runs, as a run another server asked for is.
- When a run of the task is already queued or going, the start waits for that run's end and then starts its own, so what the caller reads afterwards is at least as new as the moment it asked. A run that would wait for itself (its own task, or a task whose going run started it) is refused.
- The started run records the run that started it. The Runner's run history and `run show` name it (`parent_run`), and the run's detail on the Runner's Runs page shows it as **Started by run**. The calling run's log says which run it started and how it ended.
- While the caller waits, the started run may take the caller's run slot: the Runner that holds the caller claims the started run past its `MaxConcurrentRuns` when no slot is free, so a Runner with one run slot runs both. Another instance of the group may claim it first, with a slot of its own.
- Cancelling the caller cancels the started run, and so does the caller's end, however it ends, while the started run is still going.
- A start is a link of the same chain as a trigger: the started run is one deeper than the caller, and a start past the chain depth (`TriggerOptions.MaxChainDepth`, 16) is refused, naming the depth and the limit.

### An agent's model slot on a Runner

An agent a package depends on is a definition of kind `agent` on the Runner, and its model slot is bound per channel like a package's slot:
`PUT /api/v1/bindings/<channel>/agent/<agent>` with `{"slots": {"model:default": "claude/claude-sonnet, local-llm/qwen"}}`. The value is a list of up
to 8 `connection/model` entries, tried in order. Each connection is a model-provider connection the console handed the Runner, and its key is a
secret reference that resolves on the Runner. A copy of kind `model-provider` is never given to a task as a slot: the Runner opens the model itself
and the task only calls it ([docs/agent-tools.md](agent-tools.md#unattended-agents-on-a-runner)). The Runner refuses to publish an agent to a
channel that does not bind its model slot.

### Putting a connection on a Runner for a channel from code

A service of the suite that sets up a connection on a Runner for a channel uses `RunnerChannelConnections` (`DbDataKit.Deploy`). It makes three of
the Runner's own calls through a link the caller gives. The console gives the link it makes as the signed-in person (`ConsolePromotions.LinkFor`), so
the Runner checks that person's roles and names the person in its audit and in the copy's `sent_by`.

- `SendLoginAsync` stores a login's value in the Runner's secret store (`PUT /api/v1/secrets/<name>`, the Runner's admin role).
- `PutCopyAsync` puts a connection's copy under a name (`PUT /api/v1/connection-copies/<name>`, admin role). The answer lists each secret reference of
  the copy and whether it resolves on the Runner.
- `BindAsync` binds one slot of a package in a channel to that name (`PUT /api/v1/bindings/<channel>/integration/<package>`). The Runner takes the bind
  before the package is deployed there, so a slot can be set up before the first deploy. A bind that would make a non-production channel use
  production's connection comes back unbound, with the scopes to confirm; the same call with those scopes in `confirm` binds it.

`SetUpAsync` does the three in that order. The login is stored before the copy, so the Runner can resolve the copy's reference to it when it checks the
copy. A copy that names a reference the Runner cannot resolve is kept and bound, and the steps carry a warning that names the reference. A refusal of
the Runner stops the set-up at that step, with the Runner's words and status. The login and the copy that were already sent stay on the Runner, and
running the same set-up again finishes it.

In the console, `ConsoleChannelConnections` finds the registered Runner, makes the link as the signed-in person and runs the set-up. It answers 200
with the copy's version and the steps, or 409 with `needsConfirmation`.

Example: Ana, an administrator of the Runner `runners-eu`, sets up the write slot `target` of the package `crm-to-dw` in `test`. The console stores her
password as `dbdatakit:runner:dev-login:crm-to-dw.test.target:password` and puts the copy `crm-to-dw-target-test`:

```yaml
schema: connection/1
name: crm-to-dw-target-test
engine: postgres
connection_string: 'Host=dw.example;Database=dw_test'
auth: { mode: sql, user: ana_test, password_secret: 'secret:dbdatakit:runner:dev-login:crm-to-dw.test.target:password' }
```

It then binds `target` in `test` to `crm-to-dw-target-test`. The Runner's Packages page shows the binding for `test`, and `GET connection-copies`
lists the copy as used by `crm-to-dw`, `test`, `target`. A person who is only a viewer on the Runner is refused (403) at the first call, and nothing
is stored.

## Compare, adopt and publish, and the combined posture list

The Bindings page ends with two panels, both over `ConsoleBindingCompare` (`DbDataKit.Server`), which has **no path of its own** to another server: every read and write of a Runner or a Gateway is plan 30's shared route (`DefinitionsClient` over the link `ConsolePromotions` makes **as the signed-in person**, so the server decides what the person may do and records the person as the actor).

**Compare** (`GET /api/bindings/compare?server=<id or name>`, any signed-in person; the server is a registered Runner or a registered Gateway; the console has no runner of its own since plan 35 I2). It lists **items** and marks each `same`, `differs`, `only-here` (the console holds a value, the other server none) or `only-there`:

| Item | The console's value | The other server's value | Kinds of server |
| --- | --- | --- | --- |
| `binding`: a slot of a definition the other server holds, in a release channel | what `bindings.yml` resolves for the slot in that channel (its own entry, else `*`) | the group's binding row (`bound_to`, read with `GET definitions/{kind}/{name}`) | a Runner (`integration`, `agent`), a Gateway (`agent`) |
| `connection`: a console connection and the copy of it a Runner holds | the version of the file (`ConnectionCopyVersion`) | the version of the runner's copy (`GET connection-copies`, which also carries the definition text, secret references only) | a Runner |

Which slots correspond is a naming rule, not a guess: a slot of another server's definition named **`model:<slot>`** (the name the registry gives an agent's model slot) stands for the console's model slot of that name, and **`delivery:<channel>`** for the delivery channel of that name; any other slot (a package's own `package/slot` connection slot) is bound on the other server only and is not an item. A binding's value is one text, `BindingValueText`: `connection/model, connection/model` for a model slot (a model slot's choices in order, the primary first), a connection's name for a delivery channel. A Gateway keeps its database connections as data sources (`data-source`) of its own, which the console does not compare; the copies it is handed serve its alerts only. So a Gateway is compared for its bindings only. A group's description lists the bindings of the channels that have a version served, so a channel the definition was never published to is not listed.

**Adopt** (`POST /api/bindings/compare/adopt`, administrators) makes the other server's value the console's: a binding is written into `bindings.yml` through the one writer (`ConsoleBindings.SetSlot`, so the strict reader and the checker decide and a connection that does not exist is refused naming the line; a value that would make production's connection serve a non-production release channel is refused, 409, and is bound on the Bindings page where it is confirmed), a connection into the console's `connections/<name>.yml` through `ConsoleConnections.Save`. It records who in the audit (`bindings.adopt`, `connection.adopt`: the person, the server, the value, what it replaced). **Publish** (`POST /api/bindings/compare/publish`, administrators) puts the console's value on the other server: a binding with `PUT /api/v1/bindings/{channel}/{kind}/{name}` (the console holding none for it empties the slot there with `DELETE .../{slot}`), a Runner's connection by the connection copy the Bindings page already sends (`PUT connection-copies/{name}`), the hand-over described above and not a second one. The other server audits it as it audits any bind, and the console records `bindings.publish` / `connection.publish` (who, which server, the value, what it replaced). The body of both names the item and the other side's value the screen showed (`expected`); when the other side changed since, nothing is done (409, "changed since you looked"). The other server's refusal comes back in its words. A Gateway that requires signed versions of a kind refuses what carries no signature; a binding is not a signed version, so publishing a binding is not affected.

### The combined list

`GET /api/bindings/posture` (any signed-in person) lists every default loosened in a bindings file, read from the console's repository:

- the `production_confirmed` entries of the console's `bindings.yml`;
- the `production_confirmed` slots and the `run_without_sandbox` versions of each registered server's `bindings.yaml` (`servers/<instance id>/bindings.yaml`, and `servers/<instance id>/gateway/bindings.yaml` for a Gateway).

The console merges them with `PostureListing`: **a choice is listed once** for its setting and scope whichever files hold it, with every holder named (`heldBy`); when several hold it the earliest record is shown. A version allowed without the sandbox is scoped `<package>@<version>:<channel>`, for example `orders@4:test`. A file that does not read is named in `sources` with its problem, and the rest is listed. A change made on a server is in the list after the console's next pass over the servers' configuration. The list is read only: confirming and revoking stay where they are made (the console's Bindings page for its own slots, the Runner's `PUT /api/v1/bindings`, `run-without-sandbox` and `allow-production-binding` for a runner's), and each server enforces its own file.

## What was merged

| Before | Now |
| --- | --- |
| `model-slots/1`, `models/_slots.yml`, `SlotBindingsLoader`, the Models tab's "Bind a slot" editor and slots text editor, `PUT /api/agents/models/slots` | `bindings.yml` section `models:`, `BindingsLoader`, the Bindings panel, `PUT /api/bindings/slots/models/<slot>` and `PUT /api/bindings` |
| `delivery.channels` of `settings.yaml`, `ChannelBinding` parsing in `DeliverySettings`, the mapping table of the Delivery tab, `PUT /api/delivery/channels` | `bindings.yml` section `delivery:`; `ChannelBinding` is a view of the shared `SlotBinding` and resolves through it; the same panel; `PUT /api/bindings/slots/delivery/<channel>` |
| runner package slots (a third, separate screen) | read from the runner and shown in the same panel |

Not merged, on purpose: the per-channel binding of an agent definition (`Publisher.Bindings(channel, 'agent', name)`) is kept in the same `bindings.yaml` of the server that holds the definition, under the kind `agent`; the screen for it is not built. A delivery channel's **limits** stay in `settings.yaml` (`delivery.limits`): a rate is not a binding.
