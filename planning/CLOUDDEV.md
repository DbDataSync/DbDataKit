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
  start while one runs leaves it and its log alone. It does nothing outside a cloud session; `DBDATAKIT_DEV_PREPARE_ON_START=1` runs it on any machine,
  `0` never (CLOUDDEV-P5). Its tests are `scripts/tests/test_session_start.py`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CLOUDDEV-2 | `dev-instance.sh start|stop|status|restart <service>`: the four services as processes from the build output, for interactive rework and testing (a service is rebuilt and restarted alone), with data folders under `.dev/` (gitignored), SQLite state, ports from `SuiteServices`, paired the way INSTALLER pairs them; a failed start prints the service's startup failure file | none | M | by hand in a cloud session: `start` gives four ready services, the console lists the three as paired; `restart workspace` after a change serves the new build; `stop` leaves no process |
| CLOUDDEV-3 | The development mode: each service started by `dev-instance.sh` with a development flag treats every request as the development administrator (a person made on first start, holding every role), so neither the browser nor an agent signs in; the flag is refused, with a message, when the service listens on anything but loopback or runs as an installed service, and every page shows a "development mode" banner. The agent's token for the Gateway's `mcp` module (`.dev/token`, 0600) is that person's personal access token | CLOUDDEV-2 | M | a test per service: with the flag and a loopback listener, an unauthenticated request is the development administrator; with a non-loopback listener the service refuses to start naming the flag; without the flag nothing changes |
| CLOUDDEV-4 | The preview: `start` prints the console's address for the session to report as a preview port, and the console's public address is set to what the preview opens | CLOUDDEV-3 | S | by hand: the console's page in the preview of the Claude app, as the development administrator |
| CLOUDDEV-5 | The development MCP forwarder: a Python script (standard library only) in `.mcp.json`, a stdio MCP server that forwards each request to the dev instance's MCP endpoints (the Gateway's `mcp`, the console's from AGENTTOOLS-5) with `.dev/token`, trusting only the instance's own certificates and no other address. It answers `initialize` and `tools/list` from a committed list of the instance's tools (generated from the products' goldens of MCP tools, kept current by a repository check), so the session sees the tools from the start; a call while no instance answers returns a tool error "the development instance is not running; run `scripts/dev-instance.sh start`"; it does not start the instance itself | CLOUDDEV-3, AGENTTOOLS-5 | M | a test in `scripts/tests` drives the forwarder over stdio: `tools/list` with no instance matches the committed list; a call with no instance returns the not-running error; against a fake endpoint a call is forwarded and answered; the check fails when a golden changes and the list does not |
| CLOUDDEV-7 | Docs: `docs/cloud-dev.md` (the loop, the instance, the preview, the forwarder, what to do when a step fails) and a pointer from `CLAUDE.md` | CLOUDDEV-5 | S | `check_doc_inputs.py` passes |

## Needs from other subjects

- AGENTTOOLS-5: the console's MCP endpoint, the forwarder's second target.
- AGENTTOOLS-14: the goldens of MCP tools of every product, which CLOUDDEV-5's tool list is generated from (the console's golden exists today).

## Proposed decisions

### CLOUDDEV-P5: when the session-start hook builds (default, awaiting the owner)

The hook starts a full prepare (about 12 minutes of builds and some gigabytes of `bin`, `obj` and `node_modules` on a fresh checkout) at the start and
resume of every cloud session of this repository, also a session that only plans or reviews; on a developer's machine it does nothing.

Example: the owner opens a cloud session to talk about planning. The hook starts prepare at once; the builds take the build slots for the first minutes
(another worker's build in that container waits for a slot), and the disk holds the four services' builds afterwards. A developer who opens Claude Code
on a laptop gets no build unless they set `DBDATAKIT_DEV_PREPARE_ON_START=1`.

Options:
- A (the default built): cloud sessions only, told apart by `CLAUDE_CODE_REMOTE=true`, which the harness sets; `DBDATAKIT_DEV_PREPARE_ON_START=1`
  turns it on on any machine, `0` turns it off (for example in a cloud environment's variables for planning-only sessions). It runs at `startup` and
  `resume`, not after `/clear` or a compaction.
- B: as A, and also on a developer's machine by default (the Goal says "on a developer's machine the same way"), with `0` to turn it off.
- C: off everywhere unless `DBDATAKIT_DEV_PREPARE_ON_START=1`, set in the cloud environment that is used for development work.

Recommendation: A. A laptop build started by opening Claude Code is a surprise, and a cloud session that does not want it sets one variable.

## Shared areas touched

`.claude/settings.json` (new), `.mcp.json` (new), `.gitignore` (`.dev/`), `scripts/` (the scripts, the forwarder's tool list, their tests and check),
`Shared/src/DbDataKit.Web` (the development mode, shared by the four services), `CLAUDE.md`, `docs/` (a new page).
