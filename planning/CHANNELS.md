# CHANNELS: channels, previews and test targets

## Goal

A test channel is usable end to end: Build writes into a test target created by a Runner task and bound to the test channel's write slot by the console, a Sync trial run copies a
limited number of rows into an overridden target, both as Runner tasks started from the Workspace; a preview is removed when its branch is merged or
abandoned. How channels work is `docs/publishing.md` and `docs/channel-bindings.md`.

## What exists today

- Channels in every published version's key; promotion with dependency and slot checks; bindings per channel; releases with one approval (the console's
  Releases screen and its browser story, `releases.spec.ts`); read slots resolve, when a version is published or moved, to the binding of the production channel the channel reads from; write slots never inherit.
- The Store's draft layer; idle previews expire with a notice; when the console relays a draft's merge or abandon, it retires the draft's previews and their draft layers as the person (`ConsolePreviewRetirement`; `docs/publishing.md`, "Channels").
- Production is a setting of the install's channels list (`channels.yaml`, `channels/1`; `ReleaseChannelList`), edited on the console's Channels page and copied to every Gateway and Runner; `scripts/check_production_channel.py` keeps code from deciding production by a channel's name (`docs/publishing.md`, "The channels list").
- The contract guard over the lineage graph and its callers.
- The Runner's connection copies and the console's Bindings page; a back end cannot put a connection on a Runner by itself (the console only). The
  console puts a login, a copy and a channel's bind of a package's slot on a Runner as the signed-in person (`RunnerChannelConnections`,
  `ConsoleChannelConnections`; `docs/channel-bindings.md`, "Putting a connection on a Runner for a channel from code").
- No Build test-target task; no row-limited Sync trial run.
- Lineage does not show a dataset reached through a channel override as its own node; the override's table is not a node of its own.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CHANNELS-2 | Build's channel targets: a Runner task makes the target (`dw_test`); it declares `ddl` and starts only after the one approval of its exact statements on `task run` (`docs/publishing.md`, "Runs of a deployed build"). The console puts a copy of the target's connection on the Runner, its login a `vault:` reference (`RunnerChannelConnections.PutCopyAsync`), and binds the write slot in `test` to it (`BindAsync`); no login value is sent (`SendLoginAsync` is not used); the task opens the connection the channel's binding gives. A test-channel version then runs with that binding, and only the changed models and their dependents are built (the rest are read from production's target) | none | L | Build conformance on SQL Server and PostgreSQL: the target task for `test` makes `dw_test`, a test-channel refresh writes there and reads unchanged models from production |
| CHANNELS-3 | Sync trial run: a manual task `trial` of the sync set, with an input `rows`, run from the project's Runs tab; it writes at most that many rows into the write slot's override in a test channel, the run record carries the limit, and the run is never scheduled. Like every successful run outside production, it counts as a trial run (`docs/integrations.md`) | none | M | Sync integration tests (`Category=Integration`) on SQL Server and PostgreSQL: a trial writes at most N rows into the override, and production's watermark is unchanged |
| CHANNELS-4 | The table of a channel override as a lineage node of its own, marked with the channel | CHANNELS-2, CHANNELS-3 | S | a `DbDataKit.Lineage` test records `dw_test.orders` with `channel: test` beside `dw.orders`, and a vitest of the lineage page shows the channel |

## Needs from other subjects

## Proposed decisions

### CHANNELS-P1: where a Gateway keeps its app instances, whatever the channels list says (awaiting the owner)

A Gateway keeps every app instance's definition in one place of its definition store, whatever channel the instance runs. The first version of this
branch used the first production channel of the install's channels list. Two parts of the Gateway read the list differently: the apps module reads it
once at start (`GatewayAppsModule`), the management routes read it at each call. So when the first production channel changes, the instances' addresses
keep answering until the Gateway restarts, while the Apps screen lists no instance, and a save made then lands in the new channel and splits the
instances across two places. The first production channel changes in more ways than a reorder (the Channels page has no reorder control): a rename,
unmarking it as production, taking it off the list, a hand edit of `channels.yaml`, or `channels set` from an agent.

Example: an install lists `live-eu` and `live-us`, both production. The administrator renames `live-eu` to `eu`. With A, the Apps screen at once shows
no instance, `billing-eu` still opens until the Gateway restarts and then answers 404, and an instance saved meanwhile is kept under `live-us`.

- **A. The first production channel**, with a warning on the Channels page before such a save (the first version of this branch).
- **B. The console refuses a save** that changes the first production channel while a Gateway holds instances. This refuses an action that can work,
  against "Risky actions" in `docs/architecture.md`, and no tool exists to move the instances first.
- **C. The Gateway moves the definitions** to the new first production channel when its copy of the list changes. Two parts of the Gateway would have to
  agree on when that happens, and a failed move leaves them split.
- **D. A fixed storage key that is not a channel** (`~app-instances`, `AppInstanceStore.Kept` in `DbDataKit.Apps.Instances`): the channel-name rule can never
  produce it, so no list, publish route or binding reaches it, and `scripts/check_production_channel.py` lists it as storage. A save checks the app in the
  instance's own channel (or its pinned version). At start a Gateway moves the instances an earlier release kept in `prod` there, once.

Recommendation: D, as built on the branch. Nothing about the list moves the instances, so there is no warning to give and no state to split. It is a
change of where instances are stored; the release notes say what moves at start.

### CHANNELS-P2: what happens to what is stored under a channel that is renamed or taken off the list (awaiting the owner)

Everything a Gateway or Runner stores for a channel is keyed by its name: the versions published to it and the tasks they schedule, its connection
bindings, a delivery channel's bindings, and the app instances that run it (their `channel` field). The Channels page lets an administrator rename a
channel or remove it, and nothing moves with it.

Example: the administrator renames `test` to `staging`. Every package version, binding and preview instance of `test` stays under `test`; `staging` is
empty, nothing serves or runs what `test` held, and a preview instance still names `test`.

- **A. Warn at the operation**, listing each channel left out and what stays under its name; the save goes on once the person confirms.
- **B. Move it:** the console renames the channel on every Gateway and Runner (versions, bindings, instances) in the same save. A move across several
  servers is not one transaction, so a server that does not answer is left on the old name, and the save has to say which.
- **C. Refuse the save** while anything is stored under the channel. A person who wants the rename then has no way to do it.

Recommendation: A, as built on the branch: `channels set` refuses with code `confirm` and the message, the Channels page shows it with **Save the list
anyway**, and the operation goes on with `confirm_leaving`. B is the step to take when renames turn out to be common.

## Open designs

### The tabs that run a deployed build, when a draft goes to several channels

The Runs, Provisioning and Deploy tabs of a Workspace project run the newest deploy of the draft that a Runner took. When a draft is often deployed to more than one Runner or channel, the tabs list every Runner and channel it was deployed to, and the person picks one.

## Shared areas touched

- `DbDataKit.Runner.Client`, `DbDataKit.Authoring.Server`, Build's and Sync's runtime packages, `DbDataKit.Lineage`.
- `docs/channel-bindings.md`, `docs/ui-editors.md`.
