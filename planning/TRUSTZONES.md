# TRUSTZONES: isolation by trust, the paths between places

## Goal

Work is placed by what it can touch (`docs/architecture.md`, "What runs where"). The console links each Gateway group with a Runner group. Serving
asks Work to run a task through a durable outbox and waits 10 seconds for the answer (path 1). Work tells Serving that data changed, publishes to it and
reads through it as a person (path 2). Structural tasks run only when Control starts them. Every service and group has a state login of its own.

## What exists today

- Built: the housekeeping library in every server (`StateHousekeeping`), the console's embedded runner deleted, evaluation of a Build model's checks
  in the refresh task and the `check` task (`QualityCheckTask`).
- The Runner and the Workspace have an outbound list per group, with its card, command and checks (`DbDataRunner/README.md`,
  "Where the Runner connects"; `DbDataWorkspace/README.md`, "Where the Workspace connects"). Each list is in the server's folder of the console's
  central configuration repository (`runner.yaml`, `workspace.yaml`), and each server keeps a local copy and checks against it.
- The console and the Gateway have an outbound list each (`DbDataKit/README.md`, "Where the console connects"; `DbDataGateway/README.md`, "Where the
  Gateway connects"): the console's `outbound.yml` and the Gateway's `gateway/outbound.yaml` in the central repository, each checked in process with
  refusals audited, edited on a card and with the operations `outbound show|check|set`, and given to the host for the gateway network. The console
  adds every server it manages and the identity home. The Gateway's data sources are checked against its list, and a connection saved from a
  connection string stores the string's host and port in `address:` (`Shared/src/DbDataKit.Outbound/README.md`, "Connections and data sources").
- The console makes every Gateway and Runner group's key and hands it in the join's answer (`ConsoleJoinGroups`).
- The console links each Gateway group with one Runner group, by default at a group's first join, and an administrator links, moves and unlinks
  them on the Servers page: each side's settings name the other's address (`gateways` in `runner.yaml`, `gateway/link.yaml`) and the policy has a
  rule for each direction (`docs/suite-trust.md`, "A Runner group and a Gateway group"). Monitoring warns of a group with no partner.
- Path 1: the Gateway's outbox of run requests to its linked Runner group (`DbDataKit.RunRequests`, on the `scheduling` work queue), the Runner's
  routes in the area `runs` that queue the run ahead of scheduled runs, and the 10-second wait (`docs/suite-trust.md`, "A Gateway group asks its
  Runner group to run a task").
- Path 2 for `data.changed`: a Runner tells the Gateway groups of its link (`gateways` in `runner.yaml`) that a dataset changed, calling with its
  suite certificate in the `data` area the rule names (`DbDataRunner/README.md`); the Runner has no command to pair with a Gateway.
- The console keeps the address of each instance of a group and calls the group at any instance that answers; the Servers page shows a group as one
  server with its instances (`docs/install.md`, "Joining the console").
- A view's `task` action starts a task the app's manifest lists under `runner`, through path 1, in the person's name (`docs/apps.md`, "Tasks an app
  may start").
- The Runner's webhook end exists (`POST /api/v1/webhooks/...`, the inbox, replay refusal); the Gateway does not receive webhooks.
- The contract guard (`ContractGuard`, `DbDataKit.Lineage`): the console asks the Gateways for their lineage before it runs a Store model's
  contract (`POST /api/deploys/{id}/contract`, `DeploysController.cs`); the Workspace's old route answers 410. Build's `apply_plan` on the Runner asks nobody.
- The tasks that change table structure (Build's `apply_plan`, `init`, `sample_data` and `seeds`, a Store model's `deploy` and `contract`) declare
  `ddl`: a Runner starts them only through the console's `task run` carrying the statements a person approved, signed by the console, and the task
  fails when it would run other statements (`docs/publishing.md`, "Runs of a deployed build"; `DbDataRunner/README.md`). Sync's `provision` creates
  and alters tables without declaring `ddl` (TRUSTZONES-18).
- The console reads a Runner's runs and quality checks as itself, with a viewer token sent for those routes only (`ConsoleRelay.ReadAsConsoleAsync`); the quality alert watcher uses it.
- Each service and group can have a state login of its own on the shared database server, with its own schemas and registry (`docs/state-logins.md`); an install that shares one login still works.
- The report-catalog snapshot sink over plan 30's route is built as a library only (`DefinitionStoreSnapshotSink`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| TRUSTZONES-6 | Webhooks on the Gateway (deferred: needed only when the Runner has no inbound address outside; the Runner receives signed webhooks itself today): the Gateway receives a signed webhook at an address per package and source, checks the signature, refuses replays and oversize bodies, and hands the body through path 1 to the Runner's inbox | none | M | a signed webhook to the Gateway becomes an inbox item a task takes exactly once; a replay is refused with nothing queued; the Runner has no inbound address outside |
| TRUSTZONES-8 | Path 2 for Build's `apply_plan`: the control service asks the linked Gateways before it starts `apply_plan` (the Runner starts `apply_plan` only through the console's signed `task run`), so it is refused, before the task is queued, when it drops a column a linked Gateway serves; the person sees the consumer on the build project's plan screen in the Workspace (AUTHORING-33), which offers to allow it by name. A Store model's contract already asks the Gateways the console manages (`POST /api/deploys/{id}/contract`) | AUTHORING-33 | M | Build conformance: `apply_plan` is refused naming the consumer and the Gateway; with the consumer allowed by name (the task input `allow_consumers`) it runs, and the allowance is audited; Playwright: the build project's plan screen shows the refused consumer and allows it by name |
| TRUSTZONES-9 | Path 2 for publishing from a Runner task: a task publishes a definition to its linked Gateway group as the link's publisher; the report-catalog snapshot (`DefinitionStoreSnapshotSink` in `DbDataKit.ReportCatalogs`) is the first user, so it is built in the same pull request as REPORTCATALOGS-2's read task, which depends on it; Why not now: until that task is built, nothing would publish through it | none | S | a Runner task publishes a `report-catalog` definition into the linked group's channel; the same bytes publish nothing; a failing group keeps the last snapshot and says why |
| TRUSTZONES-18 | Sync's `provision` declares `ddl` and runs only the statements a person approved, like Build's `init` and a Store model's `deploy`. It creates and alters target tables and enables change capture on the source, and a Runner starts it today from the Provisioning tab's **Apply** with no approval of statements. The tab shows statements planned offline from the draft's catalog cache, which holds no index, default or live change-capture state, so they can differ from the statements the task plans against the live databases when it runs. The task gets a dry run that plans with the read login and reports the statements as `statementText`; **Apply** runs that dry run on the Runner, shows its statements, and starts the run with the ones the person approved; the task checks them before it runs a step. Why not now: what a person approves (the live plan read on the Runner, as described here, or the offline plan with the run refusing any difference) changes the Provisioning tab's flow and is not settled; Build's and the Store's tasks went first | none | M | Sync integration on SQL Server and PostgreSQL: a dry run of `provision` changes nothing and reports the statements; a run approved for other statements fails and creates nothing; the approved run creates the table; the run route refuses `provision` without approval; vitest: **Apply** waits for the dry run and the person's approval |
| TRUSTZONES-10 | Path 2 governed reads: a Work task reads through the linked Gateway as a named person (for subscriptions and catalog reads), with that person's rules | none | M | two subscribers with different row rules read different rows through the link; a person with no access gets none |

## Needs from other subjects

## Proposed decisions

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

- `DbDataKit.Serving.Notify` (deleted pairing), `DbDataKit.Runner.Api` (start grants), `DbDataKit.Lineage` (`ContractGuard` callers), `DbDataKit.ReportCatalogs`.
- `docs/architecture.md`, `docs/ui-editors.md`, a state migration of the Runner's and the console's modules (`scripts/check_state_migrations.py`).
