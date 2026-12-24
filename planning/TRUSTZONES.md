# TRUSTZONES: isolation by trust, the paths between places

## Goal

Work is placed by what it can touch (`docs/architecture.md`, "What runs where"). The console links each Gateway group with a Runner group. Serving
asks Work to run a task through a durable outbox and waits 10 seconds for the answer (path 1). Work tells Serving that data changed, publishes to it and
reads through it as a person (path 2). Structural tasks run only when Control starts them. Every service and group has a state login of its own.

## What exists today

- Built: the housekeeping library in every server (`StateHousekeeping`), the console's embedded runner deleted, evaluation of a Build model's checks
  in the refresh task and the `check` task (`QualityCheckTask`).
- The Runner and the Workspace have an outbound list per group, with its card, command and checks (`DbDataRunner/README.md`,
  "Where the Runner connects"; `DbDataWorkspace/README.md`, "Where the Workspace connects"). Each list is in the server's part of the console's
  central configuration repository (`runner.yaml`, `workspace.yaml`), and each server keeps a local copy and checks against it. The console and the Gateway have no list yet.
- The console makes every Gateway and Runner group's key and hands it in the join's answer (`ConsoleJoinGroups`).
- The console links each Gateway group with one Runner group, by default at a group's first join, and an administrator links, moves and unlinks
  them on the Servers page: each side's settings name the other's address (`gateways` in `runner.yaml`, `gateway/link.yaml`) and the policy has a
  rule for each direction (`docs/suite-trust.md`, "A Runner group and a Gateway group"). The rule gives the Gateway group the Runner's area `runs`;
  no route of the Runner serves that area yet. Monitoring warns of a group with no partner.
- A view's `task` action (`DbDataKit.Views`) answers "not connected": the Gateway cannot start a Runner task.
- The Runner's webhook end exists (`POST /api/v1/webhooks/...`, the inbox, replay refusal); the Gateway does not receive webhooks.
- The contract guard (`ContractGuard`, `DbDataKit.Lineage`): the console asks the Gateways for their lineage before it runs a Store model's
  contract (`POST /api/deploys/{id}/contract`, `DeploysController.cs`); the Workspace's old route answers 410. Build's `apply_plan` on the Runner asks nobody.
- The console reads a Runner's runs and quality checks as itself, with a viewer token sent for those routes only (`ConsoleRelay.ReadAsConsoleAsync`); the quality alert watcher uses it.
- Each service and group can have a state login of its own on the shared database server, with its own schemas and registry (`docs/state-logins.md`); an install that shares one login still works.
- The report-catalog snapshot sink over plan 30's route is built as a library only (`DefinitionsClientSnapshotSink`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| TRUSTZONES-3 | Mark the tasks that change table structure with the capability `ddl` (Build's `apply_plan`, the Store model's `deploy` and `contract`); their approval is the one AGENTTOOLS-7 builds on the operation `task run`, where the person reads the exact statements and approves. The Runner's refusal of an unsigned DDL run, the console's signature and the Runner screens without a run button exist (`DbDataRunner/README.md`, "Tasks that change table structure"). The Workspace's run and contract routes are already gone (the console's `/api/deploys/{id}/runs` and `.../contract`); the approval screen makes the plan's text an input of the run, so the task checks that the statements it runs have the digest the person approved | AGENTTOOLS-7 | S | Build conformance and `StoreDeployOnRunnerTests`: `apply_plan`, `deploy` and `contract` are refused with no signature and run through the console's approved run |
| TRUSTZONES-4 | Path 1: the Gateway's outbox of run requests to its linked Runner group, the high-priority run, the 10-second wait, then an answer with a link to the run; requests wait in the outbox while the Runner is down | none | M | a test: a request returns the run's result within the wait; with the Runner down it is kept, then runs once when the Runner is back; a request past the wait answers with the run's link |
| TRUSTZONES-5 | A view's `task` action on path 1: the app manifest lists the tasks it may name (`runner:`), the app's access rules show the link, and the linked Runner group starts a listed task for its linked Gateway group; the action names the viewer and an idempotency key, and the person is recorded, never given a Runner role. Per-task grants and their screens come with the security model | TRUSTZONES-4 | M | vitest and a Playwright story: a click on a view's action starts a listed task as the viewer and shows the result or the link; a task the manifest does not list is refused before the Runner is asked; a person whose access rules hide the link does not see it |
| TRUSTZONES-6 | Webhooks on Serving (deferred: needed only when the Runner has no inbound address outside; the Runner receives signed webhooks itself today): the Gateway receives a signed webhook at an address per package and source, checks the signature, refuses replays and oversize bodies, and hands the body through path 1 to the Runner's inbox | TRUSTZONES-4 | M | a signed webhook to the Gateway becomes an inbox item a task takes exactly once; a replay is refused with nothing queued; the Runner has no inbound address outside |
| TRUSTZONES-7 | Path 2 for `data.changed` under the policy's rule (the code pairing is gone; today a Runner tells the Gateways its `runner.yaml` lists under `gateways`, calling with its suite certificate in the `data` area the policy's rule names): the Runner tells the Gateways of its linked group, at the addresses the link gives it | none | M | a refresh on the Runner clears the linked Gateway's cache for that dataset with no pairing made by hand; `dbdatarunner gateway add` is an unknown command |
| TRUSTZONES-8 | Path 2 for Build's `apply_plan`: the control service asks the linked Gateways before it starts `apply_plan` (the Runner runs only a control-signed structural task, TRUSTZONES-3), so it is refused, before the task is queued, when it drops a column a linked Gateway serves; the person sees the consumer on the build's page, which offers to allow it by name. A Store model's contract already asks the Gateways the console manages (`POST /api/deploys/{id}/contract`) | AUTHORING-33 | M | Build conformance: `apply_plan` is refused naming the consumer and the Gateway; with the consumer allowed by name (the task input `allow_consumers`) it runs, and the allowance is audited; Playwright: the build's page shows the refused consumer and allows it by name |
| TRUSTZONES-9 | Path 2 for publishing from Work: a Runner task publishes a definition to its linked Gateway group as the link's publisher; the report-catalog snapshot (`DefinitionsClientSnapshotSink`) is the first user | none | S | a Runner task publishes a `report-catalog` definition into the linked group's channel; the same bytes publish nothing; a failing group keeps the last snapshot and says why |
| TRUSTZONES-10 | Path 2 governed reads: a Work task reads through the linked Gateway as a named person (for subscriptions and catalog reads), with that person's rules | none | M | two subscribers with different row rules read different rows through the link; a person with no access gets none |
| TRUSTZONES-11 | A Gateway group shown as one node with its instances on the console, and a group's data sources as the group lists them; the console keeps each instance's address and calls any live instance of the group, so a moved instance is followed without being removed and joined again (today it calls the instance that joined first, `docs/install.md`, "Which instance of a group the console calls") | none | S | Playwright: a group of two instances is one node listing both; Servers suite: with the first instance of a group stopped, the console's calls to the group reach the second |
| TRUSTZONES-12 | Every secret value and login kept in a DbDataKit service's own store has an optional expiration date (the secrets in OpenBao or the customer's vault get theirs from OPENBAO-3): stored with the secret (each service's own store, the console's store), shown and edited where the secret is, warned of before it expires; a run that uses an expired login fails naming it (owner, 2026-11-15; queued) | none | M | tests on each store: an expiry round-trips; a warning is raised N days before; a task using an expired login fails naming the secret |
| TRUSTZONES-17 | Outbound lists in the console and the Gateway, as the Runner and the Workspace have them (`DbDataRunner/README.md`, "Where the Runner connects"; `Shared/src/DbDataKit.Outbound/README.md`): (1) each list lives in the console's central configuration repository with the other services' lists, and the service checks against its local copy (as the Runner's list is in its group's `runner.yaml` and the Workspace's in its `workspace.yaml`; an `outbound:` line left in `settings.yaml` or `server.yaml` still stops the start through `OutboundSettings.RefuseInFile`), edited on the console's screen for that service's list (the shell's `OutboundList` card) and with the console's operation; (2) each gives its `OutboundGate` to the shared host (`DbDataHostOptions.Outbound`), passes it to `ServerJoin.RunAsync` (the Gateway) and sends its own outbound connections through it, with refusals in its audit (an `IOutboundAudit`); (3) the console adds every server it manages as an entry labelled "added by the service" (`OutboundReasons.ManagedServer`); (4) the Gateway's data sources are checked at four points, as the Runner's connections are: when one is created or published an unlisted address is refused naming it, so a publishing client cannot widen the list, and an administrator creating a data source on an unlisted host is offered, on the same screen, to add the host to the list; when the Gateway loads its configuration (start and reload) a data source off the list, or whose secret no longer matches its stored host and port, is flagged on the settings card and in health and audited; before a list is saved the screen shows the data sources it would cut off and asks to confirm (`POST .../outbound/check`, `confirm`), and all are checked again after; each connect is refused and audited; (5) when a connection is created or saved on any screen (the console's connections, the Workspace's connection pages, the Gateway's data sources), its host and port are read from the connection string with the engine's provider (`IConnectionStringComposer.ReadEndpoint`) and stored, visible, in the connection's `address:`; (6) the Runner's check at its start and after a change of the list also compares each connection's secret with its stored host and port (today it checks the stored address against the list, and the secret is compared when a binding test connects) (the row "Outbound list" of `docs/ui-editors.md`) |  | L | a test per service: a listed destination connects; an unlisted one is refused, and the audit names it and the operation; a data source published on an unlisted host is refused naming it; a data source whose secret names another address is flagged at load and refused at connect, naming both; a connection saved from a connection string stores its host and port in `address:`; a Runner connection whose secret names another address is flagged at the start; a story edits the Gateway's list, confirms a list that cuts off a data source, and adds a host from the data source screen |
| TRUSTZONES-16 | The `group` topology writes per-login schema names too: `state init --topology group` writes `dbdatakit_<service>_<group>_{module}` and the registry schema `dbdatakit_<service>_<group>_registry`, as `--topology install` does, and the login is granted those schemas (`state grants`). Nothing is migrated. A group setup that still names the old built-in schemas (`dbdatakit_<module>`) fails at start with a message naming the settings file and the `state:` setting (a clean break, never silent); `state init` on it points to the new names. Creating the login and database on request is parked (`planning/PARKED.md`). Owner's answer: per-login names everywhere, no migration, consistency over keeping old names | none | M | tests on SQL Server and on PostgreSQL: `state init --topology group` writes the per-login names, the grants cover exactly them, and a setup on the old names fails naming the file |

## Needs from other subjects

## Proposed decisions

### TRUSTZONES-P13: which groups the console links by default (awaiting the owner)

An install has the Runner groups `eu` (joined first) and `us`. The Gateway group `edge` joins: the console links `edge` with `eu`, the Runner group
that joined first, with no setting. Later the Gateway group `dmz` joins, and the policy puts `dmz` in the zone `dmz` and `eu` and `us` in the zone
`work`: the console does not link `dmz`, and Monitoring warns that it has no Runner group until an administrator links it on the Servers page. A
new Runner group `asia` joins: it is linked with every Gateway group that has no Runner group yet. An administrator who links `edge` with `us` moves
it: `eu`'s entry and rules for `edge` go in the same commit.

- A (built, recommended): each Gateway group has one Runner group, and a Runner group may serve several Gateway groups. A new group is linked only at
  its first join, with the group of the other kind that joined first, and only inside a common zone when the policy names zones. A link an
  administrator removed stays removed when an instance joins again. Path 1 then has one Runner group to send a Gateway group's runs to.
- B: link every Gateway group with every Runner group of its zone. No choice is made at a join, but a Gateway group's run request needs a rule for
  which Runner group runs it, and every Runner group can call every Gateway group.
- C: make no link by default; an administrator links each pair. Nothing is trusted without a person, but a new install's Gateway and Runner do not
  work together until someone finds the Servers page.


## Open designs

Not scheduled. Each becomes tasks only when the owner schedules it.

### Admin lock-down settings

**What.** Settings an administrator may turn on later to restrict risky actions that the suite allows by default with a clear warning
(`docs/architecture.md`, "Risky actions"). The first is production reads for authoring: discovery and describe in
`prod` (`docs/authoring-metadata.md`), which anyone with access to the project may run after a production warning. Others follow as
they are found (a run started in `prod` from a draft, a structural task, overwriting another person's file).

**Why.** Some organisations' rules require that only named roles touch production, even to read its shape. The default stays open, so the suite is not
crippled for everyone else; a setting is a hardening follow-up an administrator chooses.

**Where a setting lives.** Each setting is configuration, so it lives in the console's central configuration repository and reaches the server that
enforces it as part of that server's local copy (CONFIG, "One source"). The repository may scope a setting to the whole suite, a Runner group, a
channel or a project.

**Open questions.** Which of those scopes each setting needs; whether it restricts to a role
(the project's approvers, an administrator) or turns the action off; which server enforces it (the Runner, which runs the read, so a caller cannot skip
it, and the Workspace, which hides or explains the button); how a refused person learns who may do it; and that the audit records a change of the setting.

## Shared areas touched

- `DbDataKit.Serving.Notify` (deleted pairing), `DbDataKit.Runner.Api` (start grants, run route), `DbDataKit.Views`
  (the `task` action), `DbDataKit.Lineage` (`ContractGuard` callers), `DbDataKit.ReportCatalogs`, `DbDataKit.State` (logins, grants),
  `DbDataKit.Secrets.*` (expiry).
- `docs/architecture.md`, `docs/ui-editors.md`, a state migration of the Runner's and the console's modules (`scripts/check_state_migrations.py`).
