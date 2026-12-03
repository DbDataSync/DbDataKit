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
  processes; a Runner whose pinned port was held printed its startup-failure file; `stop` left no process and no port of 7800 to 7899 open.
- Development mode: each service's `server run --development` makes every request without credentials the development administrator, one person with
  the same user id and name (`Development administrator`) in every service, so neither a browser nor an agent signs in. The console makes the person
  at its start with the role admin, writes no first-run invitation, and its pages show a "Development mode" banner (`/api/auth/status` answers
  `"development": true`); the Workspace and the Runner take a management call without a token as that person with every server role; the Gateway
  makes the person in its identity home with every role on its server and writes their personal access token to `development-token` in its data
  folder (0600). A request that sends credentials is checked as before. The folder step refuses the flag, naming it, on a listener that is not
  loopback or under a service manager (a systemd unit, a Windows service); with it the Gateway's listeners that have no address take `127.0.0.1` and are pinned there; a data folder an earlier start pinned on `0.0.0.0` (a `.dev/gateway` made before the flag) is refused at the folder step, naming the flag and the listener, and `rm -rf .dev/gateway` then `start` joins a new Gateway. A Flight SQL connection still needs credentials (the user id `00000000000000000000000000000d0a` and the token from `.dev/token` as the password), and the pages the Gateway serves itself (the identity home's sign-in page, the apps host) have no banner; the banner is drawn by the console's web app, on every console page and the Workspace, Runner and Gateway screens it hosts. A request whose session cookie no longer resolves (a browser that signed in to an earlier `.dev/server`) is the development administrator, like one with no cookie; a console token or a user name with a token that is not valid is still refused.
  `dev-instance.sh start` runs every service with the flag, turns on the Gateway's Flight SQL and `mcp` modules on the command line (`--Gateway:Modules:0=flightsql --Gateway:Modules:1=mcp`; its `config/server.yaml` is left as the Gateway wrote it) and copies the Gateway's token to
  `.dev/token` (0600). Described in `Shared/src/DbDataKit.Web/README.md`, "Development mode". Checked in a cloud session (2026-11-29, other builds
  running): after `start`, `/api/auth/status` on `https://localhost:7800` answered the development administrator with `"development": true`,
  `/api/users` answered 200 without a cookie, no `FIRST-RUN.txt` was written, a project made through the console's relay to the Workspace was audited
  there under the development administrator's id, the Workspace answered a call without a token and refused a bad one (401), and the Gateway's `/mcp`
  answered `tools/list` with `.dev/token`, without credentials, and 401 with a wrong token. The built web app holds the banner; no browser could be
  run in that container, so the banner was not seen on screen.
- The preview: each time `scripts/dev-instance.sh start` starts the console it prints `dev-instance: preview: port 7800 (the console, https://localhost:7800)`, the port a session reports as
  its preview. The console's public address (`--public-url`: the address passkeys and invitation and setup links are made from) is
  `DBDATAKIT_DEV_PUBLIC_URL` when it is set, and the line then names it; unset, it is the address the console listens on. `start` with a console
  that runs with another public address prints `scripts/dev-instance.sh restart console applies it` and leaves the console running (the value is
  kept in `.dev/run/console.public`). Tests in `scripts/tests/test_dev_instance.py`. Checked in a cloud session (2026-12-02): a console run with
  `--development --public-url https://7800-preview.example` answered `/api/auth/status` as the development administrator, said `people open it at
  https://7800-preview.example/`, answered 200 to a request whose Host header was that name, and a headless Chromium (`$CHROME_BIN`, certificate
  errors ignored) showed its home page with the "Development mode" banner; a plain http request to its https port got no answer.
- The development MCP forwarder: `scripts/dev-mcp.py` (Python, standard library only), the stdio MCP server `dbdatakit-dev` of `.mcp.json`. It lists
  the committed tools of `scripts/dev-mcp-tools.json` (48 today) from the session's start: the console's operations under their names (`user_list`,
  `approval_status`), a managed server's operations as `<operation>_on_<service>` (`project_list_on_workspace`, `semantic_model_list_on_gateway`),
  and the Gateway's `mcp` module's tools as `gateway_<tool>` (`gateway_list_semantic_models`). A call goes to the console's `/mcp` with
  `.dev/console-token`, or to the Gateway's public listener's `/mcp` with `.dev/token`, at the address the service pinned under `.dev/` (a loopback
  address only), over TLS that trusts only the console's certificate (`.dev/run/console.sha256`) and those the console pinned when the servers
  joined (`.dev/server/instances.yaml`). The console names a server's tools after the server's name, which here is the machine's (the second server of
  the same name by its id: `project_list_on_workspace_cb25...`), so the forwarder finds each service's server in `instances.yaml` by its port and calls
  that name. With no instance a call answers "the development instance is not running; run `scripts/dev-instance.sh start`"; the forwarder never
  starts it. `start` (each time the console runs, silent when nothing is to do) makes `.dev/console-token`: the external model connection
  `development-agents` (`.dev/server/connections/development-agents.yml`), the development administrator's MCP client `development-session` through
  it, and a token of that client (365 days), and writes the console certificate's SHA-256 with `openssl`. `python3 -I scripts/dev-mcp.py
  --write-tools` makes the list from a running instance with the SHA-256 of the four goldens of MCP tools; `scripts/check_dev_mcp_tools.py` (in
  Repository checks) fails when a golden changed since, or when a tool sent to the console names an operation missing from its service's golden.
  Tests: `scripts/tests/test_dev_mcp.py`, `scripts/tests/test_dev_instance.py`. Checked in a cloud session (2026-12-02): from the running instance
  the forwarder answered `user_list`, `project_list_on_workspace`, `view_list_on_gateway` and `gateway_list_views`, and `project_create_on_workspace`
  waited in the console's inbox. The Runner did not start in a worktree under the session's scratchpad folder: its socket path
  (`.dev/runner/run/runner.sock`) was 114 characters, over the limit of about 108; from `/home/user/DbDataKit` it is far shorter.
- Each service has `server run` with `--repo` and `--listen` (the console, Workspace and Runner take a port of their block of 7800 to 7899, pinned as the `listen:`
  line of their settings file; the Gateway's listeners take free ports of 7820 to 7839 and pin them as `listen` settings).
- Pairing today is by code, announcement or the bundle token, and by the command the console generates (`dbdatakit setup invite` prints the servers' `pair` command, which replaces the bundle; `docs/install.md`, "Pairing"); INSTALLER's design removes the first three. (The startup sequence, its failure file and the suite ports are built: `DbDataKit.Hosting.Startup`.)
- People sign in to the console with passkeys; agents with identity-home tokens (`ddk_...`, personal or a service account's) on the Gateway.
- The Gateway's `mcp` module and the console's MCP endpoint (`POST /mcp`, signed in with an MCP client's `ddka_...` token; `docs/agent-tools.md`, "The console's MCP endpoint") are built.
- The harness: Docker is installed with its daemon stopped; a port is shown in the preview pane when the session reports it (not every client shows one);
  `.mcp.json` servers start with the session, alongside `SessionStart` hooks; the harness sets `CLAUDE_CODE_REMOTE=true` in a cloud session. The
  repository's `.claude/settings.json` holds the protection of the owner's files (ask rules and a Bash hook) and the session-start hook below; there is
  no `.mcp.json`.
- At the start or resume of a cloud session, the `SessionStart` hook (`scripts/session-start.sh`) starts `dev-instance.sh prepare` detached and returns
  at once (0.04 s in a cloud session, 2026-11-28); prepare's output goes to `.dev/prepare.log`, between a start line and an end line with its exit code.
  It always exits 0, also when prepare fails or is missing. One background prepare runs at a time per checkout (`.dev/session-start.lock`): a second
  start while one runs leaves it and its log alone. The hook builds in every cloud session (the harness sets `CLAUDE_CODE_REMOTE=true` there), at start
  and at resume, not after `/clear` or a compaction. On a developer's machine it builds only when `DBDATAKIT_DEV_PREPARE_ON_START=1`;
  `DBDATAKIT_DEV_PREPARE_ON_START=0` turns it off everywhere, for example in a cloud environment used only for planning.
  In a cloud session the hook also removes the IKVM packages from the NuGet cache (`${NUGET_PACKAGES:-~/.nuget/packages}/ikvm*`, the JDBC test
  projects' runtime, about 4 GB, which no build in a session needs) and prints `The IKVM packages were removed from the NuGet cache (3.9 GB freed)`;
  it renames them out of the cache at once and deletes them in the background, so the hook still returns at once. `DBDATAKIT_KEEP_IKVM=true` keeps
  them, for a session that builds JDBC on purpose; `DBDATAKIT_DEV_PREPARE_ON_START` does not change it. Its tests are
  `scripts/tests/test_session_start.py`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CLOUDDEV-4 | The preview, checked by hand: what is left of the task is the check in the Claude app. `start` prints the console's port for the preview and `DBDATAKIT_DEV_PUBLIC_URL` sets the console's public address (What exists today); the check finds out what the preview opens (a plain http or an https connection to the port, and its address), and CLOUDDEV-P15 decides what changes if it is plain http | none | S | by hand: the console's page in the preview of the Claude app, as the development administrator, with the development mode banner |
| CLOUDDEV-7 | The pointer from `CLAUDE.md` to `docs/cloud-dev.md`: what is left of the task, since `CLAUDE.md` changes only with the owner's approval (the page is written, and `Shared/src/DbDataKit.Web/README.md` links it) | none | S | `check_doc_inputs.py` passes |

## Needs from other subjects

None.

## Proposed decisions

### CLOUDDEV-P14: where the console's public address comes from in the development instance (default, awaiting the owner)

A session starts the instance and reports port 7800 as its preview; the Claude app opens the console through its own address for that port (for example
`https://7800-<session>.<preview host>`, not known to the script). An invitation link made on the Users page, and a passkey a developer registers, use the
console's public address.

- Option 1 (built as the default): the session sets `DBDATAKIT_DEV_PUBLIC_URL` to the address the preview opens before `start`; unset, the public
  address is `https://localhost:7800`. `start` names a running console whose public address differs and the restart that applies it.
- Option 2: the script finds the preview's address itself, from a variable the harness sets. No such variable was found in a cloud session
  (2026-12-02), so this needs the harness to offer one.
- Option 3: no public address in development mode: links stay `https://localhost:7800`, which nobody outside the container opens.

Recommendation: option 1 until the harness names the preview's address; the by-hand check of CLOUDDEV-4 says whether it does.

### CLOUDDEV-P15: if the preview reaches the port over plain http (question, awaiting the owner)

The console listens only on https, with its own certificate. If the Claude app's preview connects to port 7800 over plain http, or refuses a certificate
it does not trust, the pane shows an error: in a cloud session a plain http request to the console's port got no answer.

- Option 1: in development mode only, the console also listens on a plain http loopback port (for example 7809) for the preview; `start` prints that
  port. A change to the console's listeners, refused outside development mode like the flag itself.
- Option 2: the script runs a small forwarder on a loopback http port that passes each request to the console's https port, trusting only the console's
  certificate; the console is unchanged.
- Option 3: nothing changes; a developer opens the console another way (a tunnel of their own).

Recommendation: option 2 if the check shows plain http (no product change, development only); nothing if the preview opens https.

### CLOUDDEV-P16: where the session start removes IKVM packages (default, awaiting the owner)

A developer runs Claude Code on their own machine with `DBDATAKIT_DEV_PREPARE_ON_START=1`, and their NuGet cache holds the IKVM packages because they
build the JDBC test projects there.

- Option 1 (built as the default): the hook removes them only in a cloud session (`CLAUDE_CODE_REMOTE=true`), whatever `DBDATAKIT_DEV_PREPARE_ON_START`
  says; on a developer's machine they stay. In a cloud environment used only for planning (`DBDATAKIT_DEV_PREPARE_ON_START=0`) they are still removed.
- Option 2: wherever the hook builds (a cloud session, or a machine with `DBDATAKIT_DEV_PREPARE_ON_START=1`), so the developer above loses them at each
  session start unless they also set `DBDATAKIT_KEEP_IKVM=true`.
- Option 3: everywhere the hook runs, a developer's machine included.

Recommendation: option 1: the 4 GB matter on the small disk of a cloud session, and a developer's own cache is theirs.

### CLOUDDEV-P17: how the forwarder signs in to the console's MCP endpoint (default, awaiting the owner)

The console's `/mcp` takes only a token of an MCP client (`ddka_...`); the Gateway's token in `.dev/token` gets 403 there, and so does a request
without credentials in development mode. A session that calls `user_list` through the forwarder needs such a token.

- Option 1 (built as the default): `start` writes the external model connection `development-agents` (locality `cloud`) into the console's folder,
  registers the development administrator's client `development-session` through it with the development mode's sign-in, issues a token for 365
  days to `.dev/console-token` (0600), and makes it again when the console refuses it. The agent data rules of an install see the client as an
  outside agent through `development-agents`.
- Option 2: the console in development mode takes a `/mcp` request without credentials as the development administrator through a built-in client:
  no files written by the script, but a product change to the endpoint.
- Option 3: the forwarder offers only the Gateway's `mcp` module, which takes `.dev/token`.

Recommendation: option 1; it uses the console as an installed one is used and changes no product code.

### CLOUDDEV-P18: what the forwarder's list of tools is made from (default, awaiting the owner)

The goldens of MCP tools hold a name and traits per line, with no description or input schema, and the Gateway's `mcp` module names its tools
differently from its operations, so a list a client can call cannot be made from the goldens alone. A developer adds an operation to the Workspace:
its golden changes, and Repository checks fail until the list is made again.

- Option 1 (built as the default): the list is made from a running instance (`python3 -I scripts/dev-mcp.py --write-tools`) and records the
  goldens' SHA-256; `scripts/check_dev_mcp_tools.py` fails on a changed golden. The developer above starts the instance on their code (a build of
  the four services) and commits the new list.
- Option 2: the goldens carry each tool's description and input schema, so the list is generated from them without an instance; a change to the
  four products' command-surface tests and their golden files.
- Option 3: the forwarder answers `tools/list` from the running instance when it answers and from the committed list otherwise, and the check
  compares only names; a stale list then shows only before the instance starts.

Recommendation: option 1 now; option 3 if making the list again proves a burden on operation changes.

### CLOUDDEV-P19: the forwarder's tool names (default, awaiting the owner)

The console names a managed server's tools after the server, which in the development instance is the machine (`project_list_on_vm`, then the
Workspace by its id because the Gateway took the name first). The Gateway's operations are reachable two ways: through the console
(`view_list_on_gateway`, a change waiting in the console's inbox) and through the Gateway's own `mcp` module (`list_views`, a change waiting in the
Gateway's inbox).

- Option 1 (built as the default): stable names `<operation>_on_<service>` for the console's relay, mapped to the console's names at each call, and
  the module's tools as `gateway_<tool>`; both ways are listed.
- Option 2: the same names, without the module's tools: one way to the Gateway, one inbox.
- Option 3: the console's own names as they are (the machine's name in them); the list then differs per machine and cannot be committed.

A change through the module waits in the Gateway's inbox, which takes an approval only from another person than the requester, signed in through the
Gateway's identity home (`McpApprovals.DecideAsync`, read in the code, not tried): in the development instance, where the development administrator is
the only person, such a change can never be approved, while reads through the module work.

Recommendation: option 1, since the module's reads are what an end user's agent sees and are worth trying in development; option 2 if listing tools
whose changes cannot be approved confuses more than it helps.

## Shared areas touched

`.claude/settings.json` (new), `.mcp.json` (new), `.gitignore` (`.dev/`), `scripts/` (the scripts, the forwarder's tool list, their tests and check),
`Shared/src/DbDataKit.Web` (the development mode, shared by the four services), `CLAUDE.md`, `docs/` (a new page).
