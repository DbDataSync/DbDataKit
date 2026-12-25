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
- The console reads a Runner's runs and quality checks as itself, with a viewer token sent for those routes only (`ConsoleRelay.ReadAsConsoleAsync`); the quality alert watcher uses it.
- Each service and group can have a state login of its own on the shared database server, with its own schemas and registry (`docs/state-logins.md`); an install that shares one login still works.
- The report-catalog snapshot sink over plan 30's route is built as a library only (`DefinitionStoreSnapshotSink`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| TRUSTZONES-3 | Mark the tasks that change table structure with the capability `ddl` (Build's `apply_plan`, the Store model's `deploy` and `contract`); their approval is the one AGENTTOOLS-7 builds on the operation `task run`, where the person reads the exact statements and approves. The Runner's refusal of an unsigned DDL run, the console's signature and the Runner screens without a run button exist (`DbDataRunner/README.md`, "Tasks that change table structure"). The Workspace's run and contract routes are already gone (the console's `/api/deploys/{id}/runs` and `.../contract`); the approval screen makes the plan's text an input of the run, so the task checks that the statements it runs have the digest the person approved | AGENTTOOLS-7 | S | Build conformance and `StoreDeployOnRunnerTests`: `apply_plan`, `deploy` and `contract` are refused with no signature and run through the console's approved run |
| TRUSTZONES-6 | Webhooks on the Gateway (deferred: needed only when the Runner has no inbound address outside; the Runner receives signed webhooks itself today): the Gateway receives a signed webhook at an address per package and source, checks the signature, refuses replays and oversize bodies, and hands the body through path 1 to the Runner's inbox | none | M | a signed webhook to the Gateway becomes an inbox item a task takes exactly once; a replay is refused with nothing queued; the Runner has no inbound address outside |
| TRUSTZONES-8 | Path 2 for Build's `apply_plan`: the control service asks the linked Gateways before it starts `apply_plan` (the Runner runs only a control-signed structural task, TRUSTZONES-3), so it is refused, before the task is queued, when it drops a column a linked Gateway serves; the person sees the consumer on the build project's plan screen in the Workspace (AUTHORING-33), which offers to allow it by name. A Store model's contract already asks the Gateways the console manages (`POST /api/deploys/{id}/contract`) | AUTHORING-33 | M | Build conformance: `apply_plan` is refused naming the consumer and the Gateway; with the consumer allowed by name (the task input `allow_consumers`) it runs, and the allowance is audited; Playwright: the build project's plan screen shows the refused consumer and allows it by name |
| TRUSTZONES-9 | Path 2 for publishing from a Runner task: a task publishes a definition to its linked Gateway group as the link's publisher; the report-catalog snapshot (`DefinitionStoreSnapshotSink` in `DbDataKit.ReportCatalogs`) is the first user, so it is built in the same pull request as REPORTCATALOGS-2's read task, which depends on it; Why not now: until that task is built, nothing would publish through it | none | S | a Runner task publishes a `report-catalog` definition into the linked group's channel; the same bytes publish nothing; a failing group keeps the last snapshot and says why |
| TRUSTZONES-10 | Path 2 governed reads: a Work task reads through the linked Gateway as a named person (for subscriptions and catalog reads), with that person's rules | none | M | two subscribers with different row rules read different rows through the link; a person with no access gets none |

## Needs from other subjects

## Proposed decisions

### TRUSTZONES-P14: who may start a task from a view (awaiting the owner)

**Scenario.** Ada opens the app `billing-portal` and clicks "Resend invoice" on order SO-1001. Bob has the same document as a dashboard published
to the Gateway outside any app, on the console's views pages, and clicks the same link.

**What is built.** Ada's click starts `billing/resend-invoice`, because the app's manifest lists it under `runner`. Bob's click is refused (`403`): a
task starts only from an app whose manifest lists it. Who sees the link is decided by what already decides what a person sees: a person with no role
on the app's instance cannot open it, and a row their access rules hide shows no button. There is no rule per link or per task.

**Options.**

1. As built: tasks only from apps, the manifest is the grant, the instance role and row rules decide who sees the link. Per-task grants to people
   are ACTIONS-3's run grants.
2. Also let a published dashboard start any task its author names, with the viewer role as the only check.
3. Add a Gateway setting listing the tasks published dashboards may start, edited on the Gateway's screens.

**Recommendation.** Option 1. The manifest is a list a publisher reviews and the app check refuses what it leaves out (`DBD-VIEW-065`); a dashboard
outside an app has no such list, so option 2 lets any author start any task of the Runner group. Option 3 is a second grant list beside ACTIONS-3's run grants.

### TRUSTZONES-P15: the console writes the linked Runner group into the Gateway's outbound list (awaiting the owner)

**Scenario.** The Gateway group `edge` has the outbound list `[tcp://erp-db.internal:1433]` and runs under the host service with `network:
gateway`, whose egress sidecar lets it reach only what that list names. The console links it with the Runner group `eu` at
`runner-a.internal:7443`. A person starts a task from an app.

**What is built.** When the console links the groups, it adds `https://runner-a.internal:7443` to `gateway/outbound.yaml` (unless the list allows
it already in another form), the same way it adds a Gateway group's instances to a linked Runner group's list. When the link moves to another
Runner group or ends, it takes that entry out; an entry the administrator wrote in another form stays. A Gateway group with no list connects
anywhere and gets none. The request reaches `eu` through the Gateway's own check and through the sidecar, which applies the same list.

**Options.**

1. The Gateway adds the linked instances to its own checks in its process, with no entry in the list. The sidecar does not see them, so under
   `network: gateway` every request would wait until it expires, and it is a second way out beside the list.
2. As built: the console writes the entries when it links the groups and removes them when it unlinks them, as it does for the Runner's list.
3. Nothing is added: the administrator adds the entries, and until then each request waits in the outbox with the refusal in the Gateway's audit.

**Recommendation.** Option 2. The list stays the one place that says where the Gateway may connect, the sidecar enforces the same entries, and an
administrator sees the Runner group's address on the outbound card. Option 3 leaves requests waiting with no sign in the app until someone reads
the audit.

### TRUSTZONES-P16: how long a run request may wait (awaiting the owner)

**Scenario.** Ada clicks "Resend invoice" at 9:00 while the Runner group `eu` is down for an upgrade that runs late. The popup says the Runner
group cannot be reached. `eu` comes back at 17:00.

**What is built.** A request the Runner group has not taken within one hour (`RunRequestProtocol.Expiry`) expires: it leaves the outbox without
being sent, the Gateway's audit records `run-request.expired` with the task, the request's id and Ada, and **Check again** says the task was not
run. The popup says, while the request waits, that it is not run if it has not started within an hour. At 17:00 nothing runs; Ada clicks again if
the invoice still needs sending. A request the Runner group took before the hour is a queued run and runs whenever the Runner gets to it.

**Options.**

1. No limit: the request waits until the Runner group takes it, however long that is.
2. As built: one hour for every request, one constant.
3. A limit per task, declared in the app's manifest beside the task under `runner` (`billing/resend-invoice: {expires: 15m}`), with one hour when
   none is given.

**Recommendation.** Option 2. A person who clicked expects an answer in minutes; a run that starts eight hours later surprises them and may repeat
something they did another way meanwhile. One hour covers a restart or an upgrade of the Runner group. Option 3 can be added to the manifest later
without changing what is stored.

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
