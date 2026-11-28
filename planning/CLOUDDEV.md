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
  with SQLite state and the port each service takes from its block and pins. `start` prepares first, starts the console, then the others; a service
  that has not joined this console gets a token from `dbdatakit setup invite <service>` and runs its own `pair` command, then joins at its start.
  `start` waits for each service's `health check` and for its join request to be used, and prints the startup-failure file of a service that stops;
  with nothing to do it prints nothing. `restart workspace` prepares and restarts the Workspace alone; `stop` ends each process group, Workspace
  first. `status` shows each service's process and pinned address (the Gateway's public listener). Checked in a cloud session (2026-11-28, other
  builds running): the four started in 12 s once built and `dbdatakit instance list --repo .dev/server` listed the Gateway, Runner and Workspace as
  ready; `restart workspace` after a change to its code rebuilt it (253 s on the busy machine) and served the new build, the other three kept their
  processes; a Runner whose pinned port was held printed its startup-failure file; `stop` left no process and no port of 7800 to 7899 open. The
  Gateway's `server run` takes its data folder as `--Gateway:DataDirectory=<folder>`, not `--repo` as its other commands and the other servers do.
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
| CLOUDDEV-3 | The development mode: each service started by `dev-instance.sh` with a development flag treats every request as the development administrator (a person made on first start, holding every role), so neither the browser nor an agent signs in; the flag is refused, with a message, when the service listens on anything but loopback or runs as an installed service, and every page shows a "development mode" banner. The agent's token for the Gateway's `mcp` module (`.dev/token`, 0600) is that person's personal access token | none | M | a test per service: with the flag and a loopback listener, an unauthenticated request is the development administrator; with a non-loopback listener the service refuses to start naming the flag; without the flag nothing changes |
| CLOUDDEV-4 | The preview: `start` prints the console's address for the session to report as a preview port, and the console's public address is set to what the preview opens | CLOUDDEV-3 | S | by hand: the console's page in the preview of the Claude app, as the development administrator |
| CLOUDDEV-5 | The development MCP forwarder: a Python script (standard library only) in `.mcp.json`, a stdio MCP server that forwards each request to the dev instance's MCP endpoints (the Gateway's `mcp`, the console's from AGENTTOOLS-5) with `.dev/token`, trusting only the instance's own certificates and no other address. It answers `initialize` and `tools/list` from a committed list of the instance's tools (generated from the products' goldens of MCP tools, kept current by a repository check), so the session sees the tools from the start; a call while no instance answers returns a tool error "the development instance is not running; run `scripts/dev-instance.sh start`"; it does not start the instance itself | CLOUDDEV-3, AGENTTOOLS-5 | M | a test in `scripts/tests` drives the forwarder over stdio: `tools/list` with no instance matches the committed list; a call with no instance returns the not-running error; against a fake endpoint a call is forwarded and answered; the check fails when a golden changes and the list does not |
| CLOUDDEV-7 | Docs: `docs/cloud-dev.md` (the loop, the instance, the preview, the forwarder, what to do when a step fails) and a pointer from `CLAUDE.md` | CLOUDDEV-5 | S | `check_doc_inputs.py` passes |

## Proposed decisions

### CLOUDDEV-P5: pairing a development service restarts an installed service of the same program (default, awaiting the owner)

`start` joins a service the way an install does, with the product's own `pair` command, and `pair` restarts the service registered on the machine for
that program (a systemd unit or a Windows service). On a developer's machine that has the suite installed, the first `start` of the development
instance therefore restarts the installed `dbdatarunner` (and the others) while it pairs the development Runner; the installed services come back
and nothing of theirs changes, but they are interrupted. In a cloud session no service is installed, so nothing happens there.

- (a) Keep it: `pair` as it is (the default taken).
- (b) `pair --no-restart`: the command writes the join request and restarts nothing; `dev-instance.sh` passes it.
- (c) The script writes `join-request.yaml` itself and does not run `pair` (a second writer of the format).

Recommendation: (b), a small flag that keeps one writer of the join request.

### CLOUDDEV-P6: `start` builds first, and leaves a running service on its older build (default, awaiting the owner)

`start` runs `prepare` for the services it starts, so after a `git pull` one command rebuilds what changed and runs it; with nothing to build it
prints nothing, and a failed prepare starts nothing. A service that already runs is left alone even when its build is newer: `start` prints "runner
runs an older build than the one prepared; scripts/dev-instance.sh restart runner serves the new one".

- (a) As built.
- (b) `start` also restarts a running service whose build is newer than its process.
- (c) `start` does not build; a missing build is an error naming `prepare`.

Recommendation: (a): a restart stays something the person or agent asks for, and `start` stays safe to run twice.

### CLOUDDEV-P7: how the script knows a service joined (default, awaiting the owner)

The script records a join in `.dev/run/<service>.joined`: the checksum of the console's certificate file at the join. A service joins again when the
record is missing, when its settings file is gone (its folder was removed), or when the console's certificate changed (`rm -rf .dev/server`
makes a new console, and the next `start` joins the three to it with new tokens). It does not ask the console, so a server removed on the console's
Servers page is not joined again by `start`.

- (a) As built.
- (b) Ask the console at each `start` (`dbdatakit instance list --offline`), about a second more per start, and join any service it does not list.

Recommendation: (a), with `rm .dev/run/<service>.joined` as the way to join one again.

### CLOUDDEV-P8: how long start and stop wait (default, awaiting the owner)

A service has 180 s to answer its health check and use its join request (`DBDATAKIT_DEV_START_SECONDS` changes it); after that `start` says which
of the two it is still waiting for and leaves the process running. `stop` sends SIGTERM to the service's process group, waits 30 s, then kills it.
Example: a Workspace that hangs at shutdown is killed after 30 s and `stop` says so.

- (a) As built.
- (b) Other times, or no kill after the wait.

Recommendation: (a).

## Needs from other subjects

- AGENTTOOLS-5: the console's MCP endpoint, the forwarder's second target.
- AGENTTOOLS-14: the goldens of MCP tools of every product, which CLOUDDEV-5's tool list is generated from (the console's golden exists today).

## Shared areas touched

`.claude/settings.json` (new), `.mcp.json` (new), `.gitignore` (`.dev/`), `scripts/` (the scripts, the forwarder's tool list, their tests and check),
`Shared/src/DbDataKit.Web` (the development mode, shared by the four services), `CLAUDE.md`, `docs/` (a new page).
