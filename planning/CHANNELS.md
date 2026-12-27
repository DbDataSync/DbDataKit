# CHANNELS: channels, previews and test targets

## Goal

A test channel is usable end to end: Build writes into a test target created by a Runner task and bound to the test channel's write slot by the console, a Sync trial run copies a
limited number of rows into an overridden target, both as Runner tasks started from the Workspace; a preview is removed when its branch is merged or
abandoned. How channels work is `docs/publishing.md` and `docs/channel-bindings.md`.

## What exists today

- Channels in every published version's key; promotion with dependency and slot checks; bindings per channel; releases with one approval (the console's
  Releases screen and its browser story, `releases.spec.ts`); read slots resolve, when a version is published or moved, to the binding of the production channel the channel reads from; write slots never inherit.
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
| CHANNELS-2 | Build's channel targets: a Runner task makes the target (`dw_test`); it declares `ddl` and starts only after the one approval of its exact statements on `task run` (`docs/publishing.md`, "Runs of a deployed build"). The console puts a copy of the target's connection on the Runner, its login a `vault:` reference (`RunnerChannelConnections.PutCopyAsync`), and binds the write slot in `test` to it (`BindAsync`); no login value is sent (`SendLoginAsync` is not used); the task opens the connection the channel's binding gives. A test-channel version then runs with that binding, and only the changed models and their dependents are built (the rest are read from production's target) | none | L | Build conformance on SQL Server and PostgreSQL: the target task for `test` makes `dw_test`, a test-channel refresh writes there and reads unchanged models from production |
| CHANNELS-3 | Sync trial run: a manual task `trial` of the sync set, with an input `rows`, run from the project's Runs tab; it writes at most that many rows into the write slot's override in a test channel, the run record carries the limit, and the run is never scheduled. Like every successful run outside production, it counts as a trial run (`docs/integrations.md`) | none | M | Sync integration tests (`Category=Integration`) on SQL Server and PostgreSQL: a trial writes at most N rows into the override, and production's watermark is unchanged |
| CHANNELS-4 | The table of a channel override as a lineage node of its own, marked with the channel | CHANNELS-2, CHANNELS-3 | S | a `DbDataKit.Lineage` test records `dw_test.orders` with `channel: test` beside `dw.orders`, and a vitest of the lineage page shows the channel |
| CHANNELS-5 | After it relays a draft's merge or abandon, the console retires, as the person, each preview instance its deploy records name for that Workspace draft (by name, `AppInstanceStore.RetireInstance`), then the preview's Store draft layer; if the person cannot retire it on the Gateway, it stays and the draft's page says so | none | S | a console test (`DbDataKit.Server.Tests`) merges a draft and the Gateway reports the preview and its draft gone |
| CHANNELS-7 | **The production setting.** An install-wide channels list in the console's configuration repository, copied into the configuration folder of every Gateway and Runner (`servers/<instance id>/channels.yaml`; the console and the Workspace read it through the console), names every channel; a channel can be marked `production`, and more than one may be. Each non-production channel names the production channel it reads from (`reads_from`): it defaults to the only production channel when there is one, and with several, leaving it out fails naming the channel. Each Runner group keeps choosing the channels it serves in `runner.yaml` (`channels`), from the list; a name not on the list fails naming the channel. Every rule that treats a channel as production reads the setting instead of the name `prod`, through `ReleaseChannelNames.IsProduction`, which takes the channels list (today it is static and compares the name), and the screens take it from the server instead of comparing with `PRODUCTION` (`Shared/web/shell`): the preflight and trial run a Runner can require before promotion; the production-connection check that keeps a non-production channel off production's connections (the Runner, the console's bindings and delivery channels); read-slot inheritance, which follows `reads_from`; the console's deploy preflight (`ConsoleDeployPreflight`); the `production` flag of the development-login, draft-binding-test and deploy-run answers; the catalog read's warning and the channel picker's default; the recording warning and the recording review, which reads the channel a recording names (`RecordingReview`, also in the console's approval, where no run is at hand); the contract check's default label (`ContractGuard`); the identity of a Gateway lineage consumer; the Gateway's app rules, which read an instance's `channel` field (`AppInstanceStore`: a preview never runs in production, which instances may be bound to a host name (production only), and the channel instance definitions are kept in (`AppInstanceStore.Kept`, today `DefinitionStore.Production`), which becomes the production channel the install marks; `GatewayApps`: an instance bound to a name stays in production; `AppDeploy`: a preview's channel); the Runner command line's refusal for production. What stays tied to the name `prod` is the default for a new install and the channel a publish or read with no channel goes to; in an install with no `prod`, such a call fails naming the channels. The channels list is a new format, versioned from its first release. The console's settings get the list's editor screen, and `docs/ui-editors.md` changes in the same commit (owner, 2026-12-26) | none | L | a script check `scripts/check_production_channel.py` fails on a comparison with `prod` or with a production constant (`ReleaseChannelNames.Production`, `DefinitionStore.Production`, `ConsoleCatalogRead.Production`, `PRODUCTION`) outside the listed defaults, in `Shared/src`, the products and `Shared/web`; Runner, Gateway and console tests run an install whose production channels are `live-eu` and `live-us` |

## Needs from other subjects

## Proposed decisions

None.

## Open designs

### The tabs that run a deployed build, when a draft goes to several channels

The Runs, Provisioning and Deploy tabs of a Workspace project run the newest deploy of the draft that a Runner took. When a draft is often deployed to more than one Runner or channel, the tabs list every Runner and channel it was deployed to, and the person picks one.

## Shared areas touched

- `DbDataKit.Runner.Client`, `DbDataKit.Authoring.Server`, Build's and Sync's runtime packages, `DbDataKit.Lineage`; for CHANNELS-7 also `DbDataKit.Dialect.Abstractions`, `DbDataKit.Runner.Api` (`runner.yaml`), `DbDataKit.Apps.Instances`, `Shared/web/shell`, `docs/formats.json`, `docs/configuration.md` and `scripts/`.
- `docs/channel-bindings.md`, `docs/ui-editors.md`.
