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
| CHANNELS-8 | What is left under a channel that is not on the list: an operation `channels orphans` (written once in `DbDataKit.Operations`, with the Channels page and an agent tool on it) that lists every item kept under a channel the install's channels list does not hold, with its server and channel: in the console's `bindings.yml`; in each Gateway and Runner group's state database, through a read call each server answers with the shared definitions library (`definition_serving`, `definition_binding`, staged and activation holds); app instances whose `channel` names it; and the `channels` of a Runner group's `runner.yaml` and its `bindings.yaml`. A server that does not answer is named, not skipped. The Channels page shows the list, and each item can be removed or moved to a channel of the list through the operations that already change it (publish or switch, bind, instance save, retire) | none | M | a console test renames a channel that has a package version and a binding on a Runner and an app instance on a Gateway under it, and the operation lists all three and moves each to the new name; a vitest of the Channels page shows the list and a server that did not answer |

## Needs from other subjects

## Proposed decisions

## Open designs

### The tabs that run a deployed build, when a draft goes to several channels

The Runs, Provisioning and Deploy tabs of a Workspace project run the newest deploy of the draft that a Runner took. When a draft is often deployed to more than one Runner or channel, the tabs list every Runner and channel it was deployed to, and the person picks one.

### A stable id for each channel

The channel name is the key in six tables of every group's state database (`definition_serving`, `definition_binding`, `definition_instance_status`,
`definition_activation_hold`, `definition_staged_hold`, `definition_event`), in an app instance's `channel` field, and in the console's and the servers'
files (`bindings.yml`, a Runner group's `runner.yaml` and `bindings.yaml`). The channels list is a file (`channels.yaml`), so no foreign key reaches it, and a
rename leaves everything under the old name. A stable id for each channel in `channels.yaml`, with the name as its label, the tables keyed by the id, and
the console rewriting its own files in the rename's commit would make a rename change only the label and keep the history true. Taking a channel off the
list stays the case CHANNELS-8 handles. Open: whether the files carry the id or the name, and when it is worth doing.

## Shared areas touched

- `DbDataKit.Runner.Client`, `DbDataKit.Authoring.Server`, Build's and Sync's runtime packages, `DbDataKit.Lineage`.
- `docs/channel-bindings.md`, `docs/ui-editors.md`.
