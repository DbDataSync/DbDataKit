# CHANNELS: channels, previews and test targets

## Goal

A test channel is usable end to end: a Sync trial run copies a limited number of rows into an overridden target, as a Runner task started from the
Workspace, and a preview is removed when its branch is merged or abandoned. Build's test target, and how a test refresh reads the models it does not
build, moved to [RELEASES, "Slim dev and test environments"](RELEASES.md#slim-dev-and-test-environments-a-later-design). How channels work is
`docs/publishing.md` and `docs/channel-bindings.md`.

## What exists today

- Channels in every published version's key; promotion with dependency and slot checks; bindings per channel; releases with one approval (the console's
  Releases screen and its browser story, `releases.spec.ts`); read slots resolve, when a version is published or moved and when a run starts (read login only), to the binding of the production channel the channel reads from; write slots never inherit.
- The Store's draft layer; idle previews expire with a notice; when the console relays a draft's merge or abandon, it retires the draft's previews and their draft layers as the person (`ConsolePreviewRetirement`; `docs/publishing.md`, "Channels").
- Production is a setting of the install's channels list (`channels.yaml`, `channels/1`; `ReleaseChannelList`), edited on the console's Channels page and copied to every Gateway and Runner; `scripts/check_production_channel.py` keeps code from deciding production by a channel's name (`docs/publishing.md`, "The channels list").
- The Channels page's list of what is left under a channel off the list, where an administrator moves or removes each item (`ConsoleChannelOrphans`; `docs/publishing.md`, "What is left under a channel off the list").
- The compatibility check of a step that drops columns, over the nodes of every channel (`CompatibilityCheck`; `docs/lineage.md`, "The compatibility check").
- The Runner's connection copies and the console's Bindings page; a back end cannot put a connection on a Runner by itself (the console only). The
  console puts a login, a copy and a channel's bind of a package's slot on a Runner as the signed-in person (`RunnerChannelConnections`,
  `ConsoleChannelConnections`; `docs/channel-bindings.md`, "Putting a connection on a Runner for a channel from code").
- A replication set's task `trial`: one row-limited run of a replication into the connections the run's channel binds, keeping no position, started with **Try** on the Runs tab (`DbDataRunner/README.md`, "A Sync trial run").
- No Build test-target task.
- Lineage does not show a dataset reached through a channel override as its own node; the override's table is not a node of its own.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CHANNELS-4 | The table of a channel override as a lineage node of its own, marked with the channel. Held on RELEASES, whose "Slim dev and test environments" replaces this approach. | none | S | a `DbDataKit.Lineage` test records `dw_test.orders` with `channel: test` beside `dw.orders`, and a vitest of the lineage page shows the channel |

## Needs from other subjects

## Proposed decisions

None.

## Open designs

How a test refresh reads the models it does not build, and where Build's test target is: carried forward in [RELEASES, "Slim dev and test environments"](RELEASES.md#slim-dev-and-test-environments-a-later-design).

### The tabs that run a deployed build, when a draft goes to several channels

The Runs, Provisioning and Deploy tabs of a Workspace project run the newest deploy of the draft that a Runner took. When a draft is often deployed to more than one Runner or channel, the tabs list every Runner and channel it was deployed to, and the person picks one.

### A stable id for each channel

The channel name is the key in six tables of every group's state database (`definition_serving`, `definition_binding`, `definition_instance_status`,
`definition_activation_hold`, `definition_staged_hold`, `definition_event`), in an app instance's `channel` field, and in the console's and the servers'
files (`bindings.yml`, a Runner group's `runner.yaml` and `bindings.yaml`). The channels list is a file (`channels.yaml`), so no foreign key reaches it, and a
rename leaves everything under the old name. A stable id for each channel in `channels.yaml`, with the name as its label, the tables keyed by the id, and
the console rewriting its own files in the rename's commit would make a rename change only the label and keep each version's events under the channel's id across renames. When a channel is taken off the list, the Channels page lists what is left under it, and an administrator moves or removes each item there (`docs/publishing.md`). Open: whether the files carry the id or the name, and when it is worth doing.

## Shared areas touched

- `DbDataKit.Runner.Client`, `DbDataKit.Authoring.Server`, Build's and Sync's runtime packages, `DbDataKit.Lineage`.
- `docs/channel-bindings.md`, `docs/ui-editors.md`.
