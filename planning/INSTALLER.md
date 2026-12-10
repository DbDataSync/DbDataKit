# INSTALLER: install, startup and pairing

## Goal

Each service starts through one shared sequence, writes a failed start to one known file, listens on a port of the suite range, and joins the console
by a single-use command the console generates. No pairing code is read out of a program's output or typed between services. The design rules are in
[docs/install.md](../docs/install.md).

How the suite is installed and hosted moves to the plan [CONTAINERS](plans/CONTAINERS.md) (owner, 2026-12-06): the host service and the service
images replace the MSI, the per-service installs and the per-service Windows and systemd hosting. The tasks that served those paths left this subject
for CONTAINERS: the Scoop scripts' rewrite (now CTRHOST-2), the Runner's MSI and Windows service (no replacement), images for the Runner and the
Workspace (now CTRIMAGE-2), and the clean-break rows about Windows registrations and folders, which CTRIMAGE-5 removes with the code they check
(`planning/plans/CONTAINERS/PHASES.md`, "Retired"). "What exists today" still describes the Windows and systemd paths until CTRIMAGE-5 removes them.

## What exists today

- `dbdatakit-full` (Scoop, `dist/suite-scripts.ps1`, `dist/suite.json`) copies the programs to `%ProgramData%\DbDataKit\bin\<version>`, runs each
  member's `service install` elevated, pairs each member by `server pair` and `dbdatakit instance add --code`, and prints the setup link.
- Services own their data (`docs/install.md`, "A service owns its data"): `service install` of the four servers (run by the MSIs, `install.ps1
  -InstallService` and the Scoop package) creates only the top folder, owned by the Administrators group, with its access list; the Gateway writes its
  starter `config/server.yaml` at its first start; a configuration repository git refuses for its owner stops the Gateway's start naming the folder, its
  owner and the fix (no allow list). On Linux `install.sh --system` makes the service's system user (named as the program, group `dbdatakit`) and its
  unit, which runs as that user with `StateDirectory=` and `LogsDirectory=dbdatakit/<program>` (mode 0700), and the failure file is
  `/var/log/dbdatakit/<program>/startup-failure-<program>.txt`. The Scoop package starts each member before `server pair` writes in its folder.
  `suite-install-windows` (both legs) and `suite-install-linux` (`dist/tests/suite-systemd-e2e.sh`) of a dry run check it.
- The four servers' `server run` start through the startup library `Shared/src/DbDataKit.Hosting.Startup`: a failed start writes
  `startup-failure-<program>.txt` (an install's data folder: the shared `logs` folder beside it; any other data folder keeps them with its data) and the Application
  event log for a Windows service, says the step and the file on standard error, and exits non-zero; a port that cannot be bound fails the ports step
  naming the port and Windows' excluded ranges; `service check` prints the file. Each server fills in the folder, certificate, state and ports steps
  with the work its start already did; the keys and join steps are empty. The library: `StartupSequence` (the six steps in order, a failed
  step stops the start and returns exit code 1), `StartupStepException` (what each step's failure names), `StartupPorts` (a refused listener as the ports step's failure), `startup-failure-<program>.txt` (the
  progress line, the full reason, deleted after a clean start; 0600 on Linux, its account, SYSTEM and Administrators on Windows), the service's own
  logs subfolder, `SharedLogsFolder` (the shared folder's protection) and `SuiteServices` (program, Windows name and account, description, data
  folder, start order, and the suite range and port sub-blocks).
- The four servers' `service install` register `DbDataKit`, `DbDataGateway`, `DbDataRunner` and `DbDataWorkspace`, each as `NT SERVICE\<name>`, with
  the description of `SuiteServices` (also in their systemd units); `dist.py` and `msi.py` read the names from the table (`dist/suite_services.py`),
  and the Scoop e2e reads them back with `sc qc` and `sc qdescription` (`docs/install.md`, "Service names, accounts and descriptions").
- Ports: the console, Runner and Workspace take their port from `--listen`, else the `listen:` line of their settings file, else the first free port of their sub-block of 7800 to 7899 (defaults 7800, 7840, 7860), which they write as that line once they listen on it (`ListenPorts` in the startup library; `docs/install.md`, "Ports"); the identity home on its own defaults to 7819; the Gateway's public, Flight SQL and management listeners take free ports of 7820 to 7839 and pin them as `listen` settings. `scripts/check_default_ports.py` checks the range, the sub-blocks, the defaults and Windows' default ports. A bare `health check` (`HealthNoun`) asks the address of the server's `listen:` line (`--repo`, or the default folder), else the default address. The console's and the Gateway's images and the compose files of `dist/compose` use the suite's ports (the console 7800, the Gateway's Flight SQL 7821 and management 7822), and both images' health checks are a bare `health check`.
- Pairing by code, everywhere: `server pair` and `dbdatakit instance add --code` (`ConsoleCli.cs`); `dbdatagateway apps instance-save|list|rollback|approve --to --code`
  (`AppsCommand.cs`); `gateway add --code`
  of the Runner and of `dbdatastore` (`GatewayNoun` in `DbDataKit.Serving.Notify`, `StoreAdminCommand.cs`). Also announcement (`ConsoleAnnouncer`,
  `--announce-listen`, `DBDATAKIT_ANNOUNCE_URL`) and the bundle token (`bundle/1`).
- The join library in `DbDataKit.Web` (`Shared/src/DbDataKit.Web/README.md`, "Joining the console"): `JoinTokens` (128 random bits, scope, 15
  minutes by default and at most 24 hours, five refused tries; the console keeps a verifier made from the token), `JoinService` (the console's checks, the
  callback, the audit `server.join` with who made the token and never its value), `JoinClient` (the join over TLS pinned to the console's
  thumbprint, signed with a key derived from the token), `JoinEndpoint` (`POST /api/v1/join`), `JoinCallbackEndpoint` and `PendingJoins` (the
  server's answer to the callback), `JoinRequestFile` (`join-request/1`).
- Reversed pairing is built beside pairing by code: `dbdatakit setup invite <gateway|runner|workspace> [--role] [--group] [--minutes] [--url]` makes a
  join token (a row of the `join_token` table of the console's `trust` state module, `StateJoinTokenStore`) and prints the server's command; the
  console's `POST /api/v1/join` is outside its sign-in (`ConsoleJoins`) and records a joined server in `instances.yaml` with its certificate pinned;
  `pair --host --token --console-thumbprint [--address] [--repo]` of the Gateway, Runner and Workspace (`JoinPairCommand`, a one-word command of the
  shared router) writes the request and restarts the registered service; their join step (`ServerJoin`) joins while the listener answers the
  callback, keeps the console as a paired client and its thumbprint in the group's settings (`JoinedConsoles`), and a refused join fails the start at
  the join step (`StartupStepException.JoinFailed`). The Servers suite joins a real Gateway, Runner and Workspace on SQLite, SQL Server and PostgreSQL
  (`JoinByTokenTests`).
- The console's Add a server screen (`/add-server`, an administrators' entry of the Servers group; `AddServerPage.tsx`) makes the same token as
  `setup invite` through `POST /api/join-tokens` (the server, the role ceiling, a group, the minutes and the console's address, which starts as the
  browser's), shows the command once with Copy, and lists the waiting tokens (`GET /api/join-tokens`, never a value) with Cancel (`DELETE
  /api/join-tokens/<id>`, audited as `server.invite.cancel`). The story `join-by-command.spec.ts` joins a real Runner by the command it makes.
- `dbdatakit setup single-server` registers, starts and joins every suite service installed beside `dbdatakit` (`SingleServerSetup` in
  `DbDataKit.Hosting.Cli`, the console's half `ConsoleSingleServer`): it finds the programs in the folders next to the console's (named for the service, as
  the zips and the Scoop package lay them out, or for the program, as `install.sh` does), registers each by calling the registration every
  server's own `service install` and `service unit` now use (`SuiteServiceRegistration`), gives its top folder its owner and access list and its program
  folder an access list only administrators can change, writes a join request with a single-use token,
  starts it, waits for it to listen and to be listed by the console, prints `registered · started · listening · joined` per service and
  the startup-failure file of one that fails, and ends with what is ready, what is not, the console's address and the setup link; a second run leaves
  what is ready alone. On Windows it uses the service control manager (`WindowsSuiteServiceHost`), on Linux systemd
  (`SystemdSuiteServiceHost`: the system user, the unit, enabled). `--skip-folder-permissions-check` goes on each registered command
  line; `--stop` stops every suite service of the machine. Tested with fakes (`DbDataKit.Hosting.Cli.Tests`), with the real programs in the Servers suite
  (`SingleServerSetupTests`), and in the suite dry run on Windows from the extracted zips (`suite-single-server-windows`,
  `dist/tests/suite-single-server-e2e.ps1`) and on systemd (`suite-install-linux`, `dist/tests/suite-single-server-e2e.sh`); their first dry run
  found two faults, both fixed (`docs/ci-lessons.md`, "Windows services"). The Scoop package does not call it.
- The console's publisher key (`docs/install.md`, "The console's publisher key"): `ConsolePublisherKeyStore` keeps an Ed25519 key of the console's own in its
  secret store (`dbdatakit:server:identity:publisher-key`, apart from the key that signs its tokens); `ConsoleTrust` reads the kinds a
  server takes (`GET /api/v1/trust`, a new read of the shared `DefinitionsApi`, mapped on the Runner and served by the Gateway's management API) and adds the key for each kind that does not list it (`PUT /api/v1/trust/{kind}/keys`, labelled `dbdatakit console <console id>`), as
  the console itself (`ConsoleRelay.CallAsConsoleAsync`: a token of kind `console`, the administrator role within the ceiling);
  `ConsoleTrustService` runs it over every registered Runner and Gateway 15 seconds after the console starts, at once after a join, and again for a
  server that did not answer (2 s, 5 s, 15 s, 1 min, 5 min, then every 10 min). A revoked key is not added again; a refusal is in the console's audit
  (`server.trust`). Tests: `ConsoleTrustTests` (an in-process Runner and a Gateway's trust calls; a version the console signs verifies on the Runner
  with signatures required), `JoinByTokenTests` (the real Runner and Gateway trust the key after their join, and a signed version verifies on the
  Runner), `DefinitionsApiTests`, `PublishTrustTests`, `ManagementDefinitionsTests`.
- Command lines do not publish to a Runner or a Gateway, and the forms that did are unknown to them (exit 2): `dbdatarunner package pair`,
  `package publish` and `package promote` are not verbs (`PublishApiTests` publish with `RunnerPublishClient`); `dbdatasync package publish --to runner`
  refuses `--server` and `--code` as unknown options (`--out` and `--check` stay; the real-runner staging tests and the Servers suite's `SyncOnRunner` write the package with
  `--out` and send it with `RunnerPublishClient`); `dbdatabuild project publish` does not take `--server`, `--code`, `--promote-from`, `--channel`, `--bind`,
  `--serve`, `--expected-version` or `--client-dir` (`--to runner --out` stays; `ProjectPublishOnRunnerTests` and `BuildOperationsOnRunnerTests` write
  the package with `--out` and send it with `RunnerPublishClient`); `dbdatagateway apps publish --to` is a usage error (`apps publish --dir` stays; `AppsRemoteTests`
  send an app version with `AppsRemote`). One test per command: `RunnerCliTests`, `PackageCommandTests`, `ProjectPublishTests`, `AppsRemoteTests`.
  The Playwright stories `runner.spec.ts`, `runner-schedule.spec.ts` and `runner-checkpoints.spec.ts` publish the sample package through the console's
  relay as the signed-in administrator (`tests/runner-publish.ts`). Nothing writes Sync's published marker (`PublishedDefinition.Record`) any more; only the removed form did.
- Groups through the token (`docs/install.md`, "Pairing", "Groups"): the console keeps one key per Gateway or Runner group, by the group's instance id
  (`ConsoleGroupKeyRing`, `dbdatakit:server:group-key:<instance id>` in its store), and hands it in the join's answer (`ConsoleJoinGroups`, the
  `IJoinGroups` of `JoinService`); the instance keeps it in its own store (`GroupSessionKey.Join`, `RunnerGroupSecrets.Key`). A Gateway with a join
  request waiting makes no key and serves its own certificate until the join. A further Gateway instance gets the first one's `public.listen`, `listen`
  and `management.listen` ports, writes them to its `config/server.yaml` (`GatewayListeners.TakeGroup`) and starts again on them in the same process; a
  held port fails the ports step naming it. A token for a named group is refused for an instance of another state database, or one the console knows
  under another group. The answer has a place for the group's link (`JoinAnswer.Link`). Tests: `GroupJoinByTokenTests` (Servers suite, SQL Server and
  PostgreSQL), `ConsoleJoinGroupsTests`, `JoinGroupTests`, `ServerJoinStepTests`, `GroupListenersTests`. A second Runner instance can still be joined
  by a code made on it (`POST /api/instances/{id}/join`, and the console's `server join` operation when it is given a code), which INSTALLER-20 deletes.
- The folder step of the four servers checks the data folder (`FolderPermissions` in the startup library) and fails
  naming the folder, its owner, what is wrong, the flag and the setting. `--skip-folder-permissions-check` on `server run` and
  `startup.skip_folder_permissions_check: true` in the server's settings file skip it, with a warning on standard error at every start (and the
  Application event log for a Windows service); `service install --skip-folder-permissions-check` puts the flag on the registered command line
 ; `service check` has a line `startup.folder-permissions` naming the service and the switch; each server lists the skipped check in
  `loosened` of its `/version` answer, and the console's Bindings page names each server that skips it under "Posture choices". `dbdatakit setup single-server` passes the flag on to the services it registers.
- `service check` checks a service's registration, account and folder permissions in every program and prints its startup-failure file; the verb's
  earlier name is gone from every command, type, test, doc and plan, and `scripts/check_docs_commands.py` (`FORBIDDEN_WORDS`) fails when a tracked file
  uses it again.
- Docker Compose joins through the join request (`docs/install.md`, "Docker Compose"): the console's `settings.yaml` lists its members under `setup.members`
  (`ConsoleSetupMembers`: each member's server, the folder its request is written to, its group; `link_lifetime_hours` shares the section), and the
  console's join step writes a request for each member with no token yet or whose last token ended unused, with an admin token audited as
  `server.invite`. `dist/compose/gateway.yml` and `quickstart.yml` mount `console-settings.yaml` as the console's settings and a shared volume `join`;
  the Gateway starts once the console is healthy, through `dist/compose/take-join-request.sh`, which moves its request into its data folder. The
  compose files no longer announce. `dist/compose/check.sh` (CI's `compose` job) checks the Gateway is listed as ready with nothing typed, the request
  is gone from the volume and a restart of the console writes none (`ConsoleSetupMembersTests`).
- Enterprise (AD CS) certificates, their renewal and rollover are the subject CERTIFICATES.
- Build's release and the Gateway's Windows build are self-contained; the other programs are framework-dependent.
- The Runner's Windows service job is written and has never run a task under the real service; no Runner release was cut with the release workflow.
- The Windows install test (`suite-install-windows` of `suite-release.yml`, `dist/tests/suite-scoop-e2e.ps1`) has a leg `workstation`, run in every dry
  run: the install runs with a Windows client's owner (`nodefaultadminowner=1`, and the same default owner on the test's process token), so what the
  administrator makes is owned by that user, and the runner's `safe.directory=*` is removed, so git checks the owner of the Gateway's repository as on a
  client. Both legs print the owner of everything under the data folder (`docs/ci-lessons.md`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| INSTALLER-7 | Admin commands through the local API (`DbDataKit.Hosting.Local`) for all four servers: `secret`, `cert`, `state`, `setup link`, `user invite` and the rest call the running service through its local channel; opening the files is `--recovery`, refused while the service runs. Under the host service the command runs inside the service's container (the host's `exec` of the service's program), so the channel never leaves the container (CTRIMAGE-3) | none | M | with the service running, `secret set` adds the value through the channel; a direct open while it runs is refused naming `--recovery`; a test runs the command through the host in a container |
| INSTALLER-19 | Clean break messages for what leaves with the old pairing (`docs/install.md`, "Clean break"): `bundle.json` and `--announce-listen` (the console refuses to start), `DBDATAKIT_ANNOUNCE_URL` (a warning at every start), the old default ports (the release notes, `docs/suite-single-server-install.md` and the Servers page), a `server.yaml` listing a console paired the old way (a warning at start; the pairing not used), old `instances.yaml` entries (marked on the Servers page with the generated command), `server pair`, `instance add --code`, `instance pending`, `instance confirm`, `bundle init` (answered as unknown commands, exit 2). The rows about Windows registrations, `bin\<version>` copies and folder owners go with CTRIMAGE-5 | none | S | one test per row: each finding gives its message, exit code or warning; the old-port row is checked by `check_docs_commands.py` and a test that the Servers page shows the reported address |
| INSTALLER-38 | The identity home of a Gateway group protects its signing keys with the group's session key (`dbdatakit:gateway:state:session-key`, the key the console hands at the join), so no second key is copied by hand between instances: an instance that holds `dbdatakit:gateway:identity:signing-keys` reads the signing keys once with it at its next start, protects them again with the session key and removes that secret; an instance whose state still has keys protected with the old secret, and which does not hold it, refuses to start naming it; `DbDataGateway/README.md` and `docs/install.md` stop telling the administrator to copy it | none | S | Servers suite (`GroupJoinByTokenTests`): a second Gateway instance joined to a group by token starts its identity home and accepts a token the first instance's home issued, with no secret copied; a Gateway test: a state whose signing keys are protected with `dbdatakit:gateway:identity:signing-keys` opens after the change with the session key alone and the old secret is gone |
| INSTALLER-20 | Delete the old pairing and install code: `PairingCodes`, `pairing-codes.json`, the code verbs (`server pair`, `instance add --code`), `PairingClient`'s code exchange, the announcement, the bundle (`bundle/1` leaves `docs/formats.json` and `docs/ui-editors.md`), the group join route, and the console's operations that pair by a code or the announcement (`server pair`, `server pending-list`, `server confirm`, `server reject`, and `server join`'s code input, in `ServerAreaOperations.cs`) with their tools on the console's `/mcp`. Voids: the Gateway pairing of the Store command line (`dbdatastore gateway add`, with PUBLISHING-2). With it: `DbDataKit/docs/scale-out.md` is rewritten for joins by token (state move, another Gateway instance, a server on another machine) | INSTALLER-19 | M | the suites pass with those types gone; the removed verbs are answered as unknown verbs; `check_formats.py` and `check_ui_editors.py` pass without `bundle`; `ConsoleScaleOutTests` follow the document's commands |
| INSTALLER-21 | A service writes its own `state:` settings at its first start from what the host service passes (CTRHOST-1: the engine, and the connection with a secret reference), never a password, by `state init --topology install` (`docs/state-logins.md`): the login `dbdatakit_<service>[_<group>]`, its schemas and registry; one login per service and group | CTRHOST-1 | M | a test starts a service container with the host's state settings on SQL Server and on PostgreSQL, and it starts with the login it names; a password in the settings is refused |
| INSTALLER-28 | Serving groups upgrade rolling, draining first, by image under the host service (waits for the first stable release) | TESTING-5, CTRHOST-4 | L | the servers suite upgrades a two-instance group with a query running; no query fails; the second instance waits for the first |

## Needs from other subjects

- TRUSTZONES-1: the link the join answer carries; the answer has its place (`JoinAnswer.Link`, which the console fills through `JoinGroupHandover.Link` in `ConsoleJoinGroups`), empty until the console makes links.
- TESTING-5: two Gateway instances behind a balancer in CI, before INSTALLER-28.
- PUBLISHING-2: the Store command line's `gateway add` goes with `dbdatastore model publish --proxy`.

## Open designs

### From the Gateway's listeners: the clean break for old ports, and traces

Moved from ENDPOINTS, whose listeners are built, because each overlaps this subject's work: the quickstart's compose files change with CTRIMAGE-2, and which console calls carry `traceparent` depends on what INSTALLER-20 leaves. Each keeps its task text and test so it can become a task of this subject once those land.

**Clean break for clients on the old ports.** Clean break for clients: the release notes, `docs/suite-listeners-and-auth.md` and `docs/quickstart.md` list each old port and where its new one is read (the console's Servers page, or the Gateway's pinned settings); the app manifest's and the views' absolute addresses, the identity issuer and the redirect URIs follow the public listener; `dist/compose/quickstart-apps.yml` and its scripts move to the public listener, dropping the two module `listen` settings (identity 8817, apps 8818) for one published port with the modules under their prefixes, and the redirect URI they register becomes `https://localhost:<public port>/apps/-/callback`

*Its test was:* a test signs in through the public listener and an app's redirect URI resolves under it; a test reads the quickstart: no module has a `listen` of its own, one port is published and the registered redirect URI is under the apps prefix; `check_docs_commands.py` passes; no doc names 8817 to 8822 as a current port

*Why here:* `dist/compose` is also changed by CTRIMAGE-2; the quickstart should change once, in an order the two agree.

**Traces through the public listener and a module.** Traces through the public listener and a module: the serving contract's `TraceId` is the W3C trace id; a request through the public listener and into a module is one trace; spans carry the person's user id (never a name, a secret or a parameter value); the console's status and pairing calls to a server carry `traceparent` like its relayed calls

*Its test was:* a test with an in-memory exporter finds one trace with the listener's span and the module's span as its child, and the contract's id equal to it; a span names the caller's user id and no parameter value; a status call's server span shares the console's trace id

*Why here:* "The console's status and pairing calls" include code pairing, which INSTALLER-20 deletes; which calls carry `traceparent` depends on what survives.

## Proposed decisions

### INSTALLER-P71: how a member's container takes its join request from the shared volume (default, awaiting the owner)

**Context.** The console writes the Gateway's request to `/join/gateway/join-request.yaml` in the shared volume `join`. Every server reads its request
from its own data folder (`/data/join-request.yaml`), so something has to move it there before the server starts. The console's settings reach the
console as a file: `dist/compose/console-settings.yaml`, mounted read-only at `/data/settings.yaml`.

**Scenario.** Ana runs `docker compose -f dist/compose/quickstart.yml up -d --build --wait`. The console starts, writes the request, and turns healthy.
The Gateway's container starts and its entry point, `/bin/sh /compose/take-join-request.sh /join/gateway /data dotnet /app/dbdatakit-gateway.dll server run`,
moves the request into `/data` and runs the server, which joins and deletes it. Ana types nothing.

**Options.**

1. As built (the default): a shell entry point in the compose file (`dist/compose/take-join-request.sh`, mounted from the checkout). No server code
   changes and no new setting. A compose file that starts a member must name the script, and `quickstart-apps.yml` chains it before
   `apps-gateway.sh`.
2. Each server reads its request from a second folder named by a setting (for example `join.request_folder: /join/gateway` in its settings, or a
   variable), so the compose file sets one value and keeps the image's entry point. It adds a setting to the four servers (a task of its own: a new
   setting, and code in the Gateway, the Runner and the Workspace).
3. The images (CTRIMAGE-2) carry the script as their entry point, with the folder as a variable, so a compose file only mounts the volume.

**What the images need either way.** The request is written readable by its owner only, and the console's image runs as user 1654. Today's Gateway
image runs as root, so it can move the file. Once each image has its own user (CTRIMAGE-2), the member cannot read a request the console wrote: the
console would have to write it for a group both users share, or the host service (CTRHOST-9) writes it into the member's own folder.

**Recommendation.** Option 1 now; decide between 1 and 3 with CTRIMAGE-2, which also has to settle who may read the request.

### INSTALLER-P72: when the console writes a member's join request again (default, awaiting the owner)

**Context.** The task says the console writes the requests "at its first start". A start of the console cannot tell from the volume alone whether a
member joined: the member deletes its request either way.

**Scenario.** Ana starts the quickstart; the Gateway joins. She restarts the console: it writes nothing, because the Gateway's token was spent. Bo
starts only the console (`up console`) and starts the Gateway an hour later: the Gateway's token ended after 15 minutes, so the Gateway's start fails
at the join step with the console's answer that the token ended. Bo restarts the console, which writes a new request, then the Gateway, which joins.

**Options.**

1. As built (the default): the console writes a member's request when it made no token for the member yet, or when the member's last token ended
   unused. A spent token (joined), a waiting token, and a token a person cancelled on the Add a server screen get none. The token lives 15 minutes,
   the default of every join token. The console finds a member's tokens by their label, `setup.members <folder>`.
2. Only the first start with the member listed writes one; a member that missed its token needs a person (`setup invite` and `pair`).
3. Option 1 with a longer token for members (up to 24 hours), so a member started later still joins without a restart of the console. The token then
   waits longer in the volume.

**Recommendation.** Option 1.

### INSTALLER-P73: the address the members reach the console at (default, awaiting the owner)

**Context.** The console listens on `https://0.0.0.0:7800` in its container. The request has to name an address a member can reach.

**Scenario.** The console writes `console: https://console:7800` into the Gateway's request, because the compose file gives the console's container
the host name `console` (`hostname: console`) and the console names itself by its host name, as `setup single-server` does. The Gateway joins
`https://console:7800`, and the console calls the Gateway back at `https://gateway:7822`, the Gateway's own host name.

**Options.**

1. As built (the default): the host name of the console's container; a compose file sets `hostname:` on the console.
2. A setting beside the members, `setup.console: https://console:7800`, for a console that members reach by another name (a new setting).

**Recommendation.** Option 1.

## Shared areas touched

- New `Shared/src/DbDataKit.Hosting.Startup`; `DbDataKit.Web` (pairing, join), `DbDataKit.Hosting.Cli` (`ServiceCommand`, `HostingNouns`),
  `DbDataKit.Hosting.WindowsService`, `DbDataKit.Hosting.Local`, `DbDataKit.Hosting.Certificates.Windows`, `DbDataKit.Serving.Notify` (pairing verbs).
- `dist/` (suite scripts, `dist.json` files, compose), `scripts/check_default_ports.py`.
- `docs/formats.json` (`join-request/1` added, the entry is in place; `bundle/1` removed), `docs/ci-lessons.md`,
  `docs/release-notes-pending.md`, `DbDataKit.slnx` (the new project).
- `docs/ui-editors.md` rows: **`join-request/1`** (`join-request.yaml`): in place, "none (a one-time file the `pair` command writes and the service deletes
  at its next start; the token in it must not pass through a browser; the console's Servers page shows the join)"; **pinned ports**: the console's, Runner's and Workspace's
  `listen:` line (in `settings.yaml` or `server.yaml`, files no entry of `docs/formats.json` covers) is in place, "none (no settings screen; the Servers
  page shows the address)"; the Gateway's (`listen`, `public.listen` and `management.listen` in its `server.yaml`, which no entry of `docs/formats.json` covers): the
  server's settings screen edits them, the Servers page shows the address; **`startup.skip_folder_permissions_check`** (with the flag
  `--skip-folder-permissions-check`): in place, "none (a switch the user sets by hand on purpose; `service check` and the posture page show it)";
  `bundle/1` leaves with INSTALLER-20.
- The console's state: join tokens are the `join_token` table of the `trust` module (kept under the group `console`); the console's Add a server
  screen lists the waiting ones and cancels them.
- `DbDataKit.Cli` (one-word commands: `Noun.Command`), `DbDataKit.State` (`StateLogins.Name`: the console's login names no group).
- `DbDataKit.State.Api` (`GET trust`: every kind with its keys), `DbDataKit.Runner.Api` (its route on the Runner); `docs/release-notes-pending.md` (the console's publisher key, the command lines that stopped publishing).
