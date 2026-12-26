# CHANNELS: channels, previews and test targets

## Goal

A test channel is usable end to end: Build writes into a test target created by a Runner task and bound to the test channel's write slot by the console, a Sync trial run copies a
limited number of rows into an overridden target, both as Runner tasks started from the Workspace; a preview is removed when its branch is merged or
abandoned. How channels work is `docs/publishing.md` and `docs/channel-bindings.md`.

## What exists today

- Channels in every published version's key; promotion with dependency and slot checks; bindings per channel; releases with one approval (the console's
  Releases screen and its browser story, `releases.spec.ts`); read slots resolve to production's binding, write slots never inherit.
- The Store's draft layer; idle previews expire with a notice; the Workspace does not remove a preview when a branch is merged or abandoned.
- The contract guard over the lineage graph and its callers.
- The Runner's connection copies and the console's Bindings page; a back end cannot put a connection on a Runner by itself (the console only). The
  console puts a login, a copy and a channel's bind of a package's slot on a Runner as the signed-in person (`RunnerChannelConnections`,
  `ConsoleChannelConnections`; `docs/channel-bindings.md`, "Putting a connection on a Runner for a channel from code").
- No Build test-target task; no row-limited Sync trial run.
- Lineage does not show a dataset reached through a channel override as its own node; the override's table is not a node of its own.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CHANNELS-2 | Build's channel targets: a Runner task makes the target (`dw_test`); it declares `ddl` and starts only after the one approval of its exact statements on `task run` (AGENTTOOLS-7). The console puts a copy of the target's connection on the Runner, its login a `vault:` reference (`RunnerChannelConnections.PutCopyAsync`), and binds the write slot in `test` to it (`BindAsync`); no login value is sent (`SendLoginAsync` is not used); the task opens the connection the channel's binding gives. A test-channel version then runs with that binding, and only the changed models and their dependents are built (the rest are read from production's target) | AUTHORING-1, AGENTTOOLS-7 | L | Build conformance on SQL Server and PostgreSQL: the target task for `test` makes `dw_test`, a test-channel refresh writes there and reads unchanged models from production |
| CHANNELS-3 | Sync trial run: a manual task `trial` of the sync set, with an input `rows`, run from the project's Runs tab; it writes at most that many rows into the write slot's override in a test channel, the run record carries the limit, and the run is never scheduled. Like every successful run outside production, it counts as a trial run (`docs/integrations.md`) | none | M | Sync integration tests (`Category=Integration`) on SQL Server and PostgreSQL: a trial writes at most N rows into the override, and production's watermark is unchanged |
| CHANNELS-4 | The table of a channel override as a lineage node of its own, marked with the channel | CHANNELS-2, CHANNELS-3 | S | a `DbDataKit.Lineage` test records `dw_test.orders` with `channel: test` beside `dw.orders`, and a vitest of the lineage page shows the channel |
| CHANNELS-5 | After it relays a draft's merge or abandon, the console removes, as the person, each preview its deploy records hold for that Workspace draft, with the preview's Store draft layer (the Gateway's route that removes a preview is part of the task: only `PUT .../channels/preview` exists today); if the person cannot remove it on the Gateway, it stays and the draft's page says so | none | S | a console test (`DbDataKit.Server.Tests`) merges a draft and the Gateway reports the preview and its draft gone |
| CHANNELS-7 | A channel carries a `production` setting that an administrator sets on the Runner and on the Gateway; more than one channel may have it. Every rule that treats a channel as production reads the setting instead of the name `prod`: the preflight before a version is activated, the rule that keeps a non-production channel off production's connections, the catalog read's warning and the channel picker's default, the contract check. `prod` is only the name of the channel a new group starts with, and it starts with the setting on | none | M | a group with channels `live-eu` and `live-us` marked production holds a served deploy to either for its preflight; a channel named `prod` with the setting off does not hold it; a test lists no rule that compares a channel's name to `prod` |

## Needs from other subjects

- AUTHORING-1: the operations package published from the Workspace.

## Proposed decisions

None.

## Open designs

### The tabs that run a deployed build, when a draft goes to several channels

The Runs, Provisioning and Deploy tabs of a Workspace project run the newest deploy of the draft that a Runner took. When a draft is often deployed to more than one Runner or channel, the tabs list every Runner and channel it was deployed to, and the person picks one.

## Shared areas touched

- `DbDataKit.Runner.Client`, `DbDataKit.Authoring.Server`, Build's and Sync's runtime packages, `DbDataKit.Lineage`.
- `docs/channel-bindings.md`, `docs/ui-editors.md`.
