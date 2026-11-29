# CLOUDDEV: a full development instance in a cloud session, with a preview and a development MCP

## Goal

A Claude Code session on this repository (in the cloud first, on a developer's machine the same way) builds and runs the four services (the console,
the Workspace, the Runner, the Gateway) from the checkout as one paired development instance, shows the console's web app in the harness's preview, and
offers the running instance's MCP endpoints to the session through a development-only MCP forwarder. Nothing here ships in a release.

## What exists today

- From a restored checkout the console builds and runs (checked in a cloud session, 2026-11-19): `scripts/web-install.sh`, `npm run build -w
  @dbdatakit/console` in `Shared/web` (about 30 s), `dotnet build DbDataKit/src/DbDataKit.Server` (about 55 s), then `dbdatakit server run --repo <dir>
  --listen https://localhost:8480 --web-root Shared/web/console/dist`: SQLite state, a self-signed certificate, `/` answers 200. The other three were not
  tried.
- `scripts/dev-instance.sh prepare [console|workspace|runner|gateway ...]` installs the web packages (`scripts/web-install.sh`), builds the console's web
  app and the four services in Debug through `scripts/build-slot.sh`, and fetches the DuckDB engine the Gateway's build copies; each step is skipped
  while no input changed since it last succeeded (stamps in `.dev/prepare/`), a run with nothing to do prints nothing, and one prepare runs at a time
  per checkout (`.dev/prepare.lock`). The programs are `<project>/bin/Debug/net10.0/<program>.dll`. From a fresh worktree in a cloud session
  (2026-11-28, other builds running): about 12 minutes in all; the second run took 0.3 s and built nothing; a changed file of the Runner rebuilt
  the Runner alone (81 s).
- `scripts/dev-instance.sh start|stop|status [service ...]` and `restart <service ...>` run the four services as processes from that build output
  (`dotnet <program>.dll server run`, each in a process group of its own, its output in `.dev/run/<service>.log`), on the data folders `.dev/server`,
  `.dev/gateway`, `.dev/runner` and `.dev/workspace` (the folder names of `SuiteServices`, so the logs and startup-failure files go to `.dev/logs`),
  with SQLite state and the port each service takes from its block and pins. `start` prepares first (a failed prepare starts nothing), starts the console, then the others; a service
  that has not joined this console gets a token from `dbdatakit setup invite <service>` and runs its own `pair` command, then joins at its start.
  The script records a finished join in `.dev/run/<service>.joined` (the checksum of the console's certificate file at the join) and does not ask
  the console: a service joins again when that file is missing, when its settings file is gone, or when the console's certificate changed
  (`rm -rf .dev/server` makes a new console); a service removed on the console's Servers page is not joined again by `start`, and deleting its
  `.joined` file joins it again.
  `start` waits up to 180 s for each service's `health check` and for its join request to be used (`DBDATAKIT_DEV_START_SECONDS` changes it);
  after that it says which of the two it is still waiting for and leaves the process running. It prints the startup-failure file of a service that stops;
  with nothing to do it prints nothing. A service that already runs an older build than the one prepared keeps running, and `start` prints the
  command that serves the new one ("runner runs an older build than the one prepared; scripts/dev-instance.sh restart runner serves the new
  one"). `restart workspace` prepares and restarts the Workspace alone; `stop` ends each process group, Workspace
  first: SIGTERM, then a kill after 30 s, and it says when it had to kill one (a Workspace that hangs at shutdown). `status` shows each service's process and pinned address (the Gateway's public listener). Checked in a cloud session (2026-11-28, other
  builds running): the four started in 12 s once built and `dbdatakit instance list --repo .dev/server` listed the Gateway, Runner and Workspace as
  ready; `restart workspace` after a change to its code rebuilt it (253 s on the busy machine) and served the new build, the other three kept their
  processes; a Runner whose pinned port was held printed its startup-failure file; `stop` left no process and no port of 7800 to 7899 open. The
  Gateway's `server run` takes its data folder as `--Gateway:DataDirectory=<folder>`, not `--repo` as its other commands and the other servers do.
- Development mode: each service's `server run --development` makes every request without credentials the development administrator, one person with
  the same user id and name (`Development administrator`) in every service, so neither a browser nor an agent signs in. The console makes the person
  at its start with the role admin, writes no first-run invitation, and its pages show a "Development mode" banner (`/api/auth/status` answers
  `"development": true`); the Workspace and the Runner take a management call without a token as that person with every server role; the Gateway
  makes the person in its identity home with every role on its server and writes their personal access token to `development-token` in its data
  folder (0600). A request that sends credentials is checked as before. The folder step refuses the flag, naming it, on a listener that is not
  loopback or under a service manager (a systemd unit, a Windows service); with it the Gateway's listeners that have no address take `127.0.0.1` (CLOUDDEV-P12). Flight SQL and the Gateway's own pages are covered as CLOUDDEV-P11 says, and a session the console no longer knows as CLOUDDEV-P13.
  `dev-instance.sh start` runs every service with the flag, turns on the Gateway's `mcp` module (CLOUDDEV-P10) and copies the Gateway's token to
  `.dev/token` (0600). Described in `Shared/src/DbDataKit.Web/README.md`, "Development mode". Checked in a cloud session (2026-11-29, other builds
  running): after `start`, `/api/auth/status` on `https://localhost:7800` answered the development administrator with `"development": true`,
  `/api/users` answered 200 without a cookie, no `FIRST-RUN.txt` was written, a project made through the console's relay to the Workspace was audited
  there under the development administrator's id, the Workspace answered a call without a token and refused a bad one (401), and the Gateway's `/mcp`
  answered `tools/list` with `.dev/token`, without credentials, and 401 with a wrong token. The built web app holds the banner; no browser could be
  run in that container, so the banner was not seen on screen.
- Each service has `server run` with `--repo` and `--listen` (the console, Workspace and Runner take a port of their block of 7800 to 7899, pinned as the `listen:`
  line of their settings file; the Gateway's listeners take free ports of 7820 to 7839 and pin them as `listen` settings).
- Pairing today is by code, announcement or the bundle token, and by the command the console generates (`dbdatakit setup invite` prints the servers' `pair` command, which replaces the bundle; `docs/install.md`, "Pairing"); INSTALLER's design removes the first three. (The startup sequence, its failure file and the suite ports are built: `DbDataKit.Hosting.Startup`.)
- People sign in to the console with passkeys; agents with identity-home tokens (`ddk_...`, personal or a service account's) on the Gateway.
- The Gateway's `mcp` module is built; the console's MCP endpoint is AGENTTOOLS-5.
- The harness: Docker is installed with its daemon stopped; a port is shown in the preview pane when the session reports it (not every client shows one);
  `.mcp.json` servers start with the session, alongside `SessionStart` hooks; the harness sets `CLAUDE_CODE_REMOTE=true` in a cloud session. The
  repository's `.claude/settings.json` holds the protection of the owner's files (ask rules and a Bash hook) and the session-start hook below; there is
  no `.mcp.json`.
- At the start or resume of a cloud session, the `SessionStart` hook (`scripts/session-start.sh`) starts `dev-instance.sh prepare` detached and returns
  at once (0.04 s in a cloud session, 2026-11-28); prepare's output goes to `.dev/prepare.log`, between a start line and an end line with its exit code.
  It always exits 0, also when prepare fails or is missing. One background prepare runs at a time per checkout (`.dev/session-start.lock`): a second
  start while one runs leaves it and its log alone. The hook builds in every cloud session (the harness sets `CLAUDE_CODE_REMOTE=true` there), at start
  and at resume, not after `/clear` or a compaction. On a developer's machine it builds only when `DBDATAKIT_DEV_PREPARE_ON_START=1`;
  `DBDATAKIT_DEV_PREPARE_ON_START=0` turns it off everywhere, for example in a cloud environment used only for planning. Its tests are
  `scripts/tests/test_session_start.py`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CLOUDDEV-4 | The preview: `start` prints the console's address for the session to report as a preview port, and the console's public address is set to what the preview opens | none | S | by hand: the console's page in the preview of the Claude app, as the development administrator |
| CLOUDDEV-5 | The development MCP forwarder: a Python script (standard library only) in `.mcp.json`, a stdio MCP server that forwards each request to the dev instance's MCP endpoints (the Gateway's `mcp`, the console's from AGENTTOOLS-5) with `.dev/token`, trusting only the instance's own certificates and no other address. It answers `initialize` and `tools/list` from a committed list of the instance's tools (generated from the products' goldens of MCP tools, kept current by a repository check), so the session sees the tools from the start; a call while no instance answers returns a tool error "the development instance is not running; run `scripts/dev-instance.sh start`"; it does not start the instance itself | AGENTTOOLS-5 | M | a test in `scripts/tests` drives the forwarder over stdio: `tools/list` with no instance matches the committed list; a call with no instance returns the not-running error; against a fake endpoint a call is forwarded and answered; the check fails when a golden changes and the list does not |
| CLOUDDEV-7 | Docs: `docs/cloud-dev.md` (the loop, the instance, the preview, the forwarder, what to do when a step fails) and a pointer from `CLAUDE.md` | CLOUDDEV-5 | S | `check_doc_inputs.py` passes |
| CLOUDDEV-8 | `pair --no-restart`: each service's `pair` command takes `--no-restart`, which writes the join request without restarting an installed service of the same program (a systemd unit or a Windows service), and `dev-instance.sh start` passes it, so a development instance never touches an installed suite | none | S | a test shows `pair --no-restart` writes the join request and restarts nothing, and the script's tests show `start` passes the flag, in CI |

## Proposed decisions

### CLOUDDEV-P10: the development Gateway serves the `mcp` module (default, awaiting the owner)

A Gateway started with no settings serves Flight SQL only, so `.dev/token` would have no `mcp` module to reach. `dev-instance.sh` starts the Gateway
with `--Gateway:Modules:0=flightsql --Gateway:Modules:1=mcp` on the command line; its `config/server.yaml` is left as the Gateway wrote it. Example: an
agent posts `tools/list` to `https://127.0.0.1:7820/mcp` with `Authorization: Bearer $(cat .dev/token)` and gets the Gateway's tools.

- (a) As built: the script turns on Flight SQL and `mcp` on the command line.
- (b) The development flag turns on `mcp` (and other modules) in the Gateway itself.
- (c) The script writes the modules into `.dev/gateway/config/server.yaml` once.

Recommendation: (a): the Gateway's own defaults stay as they are, and CLOUDDEV-5's forwarder finds the module in every development instance.

### CLOUDDEV-P11: what "every request" and "every page" cover (default, awaiting the owner)

With the flag, a request without credentials is the development administrator on the console's API, the management APIs of the four services and
the Gateway's HTTP modules (`mcp`, store, feeds, views, apps). Two things stay as they were:

- A Flight SQL connection without a user name and password is refused as before; a client sends the user id `00000000000000000000000000000d0a` and
  the token from `.dev/token` as the password.
- The banner is drawn by the console's web app (every console page, and the Workspace, Runner and Gateway screens it hosts). The pages the Gateway
  serves itself (the identity home's sign-in page, the apps host) have no banner.

- (a) As built.
- (b) Flight SQL also takes a connection without credentials as the development administrator, and the Gateway's own pages show the banner too.

Recommendation: (a): no person and no agent needs the Gateway's sign-in page in a development instance, and every Flight SQL client sends credentials.

### CLOUDDEV-P12: the Gateway's listeners in development mode (default, awaiting the owner)

A Gateway with no `listen` settings takes `0.0.0.0` for its public and Flight SQL listeners. With the flag, the listeners that have no address take
`127.0.0.1` instead, and are pinned there as always. A data folder an earlier start pinned on `0.0.0.0` (a `.dev/gateway` made before the flag) is
refused at the folder step, naming the flag and the listener. Example: `dev-instance.sh start` on an old `.dev/gateway` stops with "The server would
listen on https://0.0.0.0:7820, which is not a loopback address"; `rm -rf .dev/gateway` and `start` again join a new Gateway.

- (a) As built: loopback by default with the flag; an old folder is refused and the developer removes it.
- (b) The flag rewrites a pinned `0.0.0.0` to `127.0.0.1` in `server.yaml`.
- (c) `dev-instance.sh` passes every listener of the Gateway on the command line.

Recommendation: (a): a server never moves an address someone pinned, and the refusal says what to do.

### CLOUDDEV-P13: a session the console no longer knows (default, awaiting the owner)

With the flag, a request whose session cookie no longer resolves (a browser that signed in to this console before, or a console folder made again)
is the development administrator, like a request with no cookie. A console token or a user name with a token that is not valid is still refused.
Example: a browser kept the cookie of an earlier `.dev/server`; after `rm -rf .dev/server` it opens the console and is the development
administrator, without clearing its cookies.

- (a) As built.
- (b) A session that does not resolve is refused (401), and the browser must drop the cookie.

Recommendation: (a).

## Needs from other subjects

- AGENTTOOLS-5: the console's MCP endpoint, the forwarder's second target.
- AGENTTOOLS-14: the goldens of MCP tools of every product, which CLOUDDEV-5's tool list is generated from (the console's golden exists today).

## Shared areas touched

`.claude/settings.json` (new), `.mcp.json` (new), `.gitignore` (`.dev/`), `scripts/` (the scripts, the forwarder's tool list, their tests and check),
`Shared/src/DbDataKit.Web` (the development mode, shared by the four services), `CLAUDE.md`, `docs/` (a new page).
