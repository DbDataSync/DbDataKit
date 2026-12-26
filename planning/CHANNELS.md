# CHANNELS: channels, previews and test targets

## Goal

A test channel is usable end to end: Build writes into a test target created by a Runner task and recorded with the binding operation (`binding set`), a Sync trial run copies a
limited number of rows into an overridden target, both as Runner tasks started from the Workspace; a preview is removed when its branch is merged or
abandoned; a release is proven in a browser. How channels work is `docs/publishing.md` and `docs/channel-bindings.md`.

## What exists today

- Channels in every published version's key; promotion with dependency and slot checks; bindings per channel; releases with one approval (the console's
  Releases screen, no browser story); read slots resolve to production's binding, write slots never inherit.
- The Store's draft layer; idle previews expire with a notice; the Workspace does not remove a preview when a branch is merged or abandoned.
- The contract guard over the lineage graph and its callers.
- The Runner's connection copies and the console's Bindings page; a back end cannot put a connection on a Runner by itself (the console only). The
  console puts a login, a copy and a channel's bind of a package's slot on a Runner as the signed-in person (`RunnerChannelConnections`,
  `ConsoleChannelConnections`; `docs/channel-bindings.md`, "Putting a connection on a Runner for a channel from code").
- No Build test target command; no Sync trial run.
- Lineage does not show a dataset reached through a channel override as its own node; the override's table is not a node of its own.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CHANNELS-2 | Build's channel targets: a Runner task, started from a Workspace build project's screens through the control service, creates the target, and the override is recorded with the existing `binding set` operation (no `channel target` operation); a staged or test-channel version runs on the Runner with that channel's binding; production deferral (only changed models built) | AUTHORING-1 | L | Build conformance on SQL Server and PostgreSQL: the target task for `test` makes `dw_test`, a test-channel refresh writes there and reads unchanged models from production |
| CHANNELS-3 | Sync trial run: a one-off run limited to N rows into an overridden target in a test channel, started from the Workspace screens through the control service, the run record says `trial`, never scheduled, excluded from "last success"; it is a limited trial run in SANDBOX's terms, and a successful one counts as the trial run an administrator may require before promotion | none | M | Sync conformance: a trial writes at most N rows into the override; production's watermark is unchanged; the run is marked `trial` |
| CHANNELS-4 | The table of a channel override as a lineage node of its own, marked with the channel | CHANNELS-2 | S | the console's graph shows `dw_test.orders` beside `dw.orders` with `channel: test` |
| CHANNELS-5 | A preview and its draft are removed when the Workspace merges or abandons the branch | none | S | a Workspace test merges a branch and the Gateway reports the preview and its draft gone |
| CHANNELS-6 | A Playwright story of the Releases screen | none | S | the story makes a release of two items, approves it, runs it and resumes after a failure |
| CHANNELS-7 | A channel carries a `production` setting that an administrator sets on the Runner and on the Gateway; more than one channel may have it. Every rule that treats a channel as production reads the setting instead of the name `prod`: the preflight before a version is activated, the rule that keeps a non-production channel off production's connections, the catalog read's warning and the channel picker's default, the contract check, the trial run a Runner can require before a version is promoted (`HasTrialRun` and `RequireTrialRunFor` in `RunnerPublishing`), the warning before a recorded run starts and on a recording's review (`RunnerScheduler.RecordingWarning`, `recordingWarning` in the Runner's screens, `productionRecordingWarning` in `@dbdatakit/shell`). Each of these compares with the one name, `ReleaseChannelNames.Production` in `DbDataKit.Dialect.Abstractions` and `PRODUCTION` in `@dbdatakit/shell`. `prod` is only the name of the channel a new group starts with, and it starts with the setting on | none | M | a group with channels `live-eu` and `live-us` marked production holds a served deploy to either for its preflight; a channel named `prod` with the setting off does not hold it; a test lists no rule that compares a channel's name to `prod` |

## Needs from other subjects

- AUTHORING-1: the operations package published from the Workspace.

## Proposed decisions

None.

## Open designs

### The tabs that run a deployed build, when a draft goes to several channels

The Runs, Provisioning and Deploy tabs of a Workspace project run the newest deploy of the draft that a Runner took. When a draft is often deployed to more than one Runner or channel, the tabs list every Runner and channel it was deployed to, and the person picks one.

## Shared areas touched

- `DbDataKit.Runner.Client`, `DbDataKit.Authoring.Server`, Build's and Sync's runtime packages, `DbDataKit.Lineage`, `Shared/web/console` (Releases).
- `docs/channel-bindings.md`, `docs/ui-editors.md`.
