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
  with PostgreSQL state and the port each service takes from its block and pins. The state is one database of the checkout,
  `dbdatakit_dev_<checksum of its path>`, with a login per service, made through `DBDATAKIT_TEST_POSTGRES` (in a cloud session, when the
  variable is not set, the session-start hook's `postgres` role on localhost); each service's own `state init --topology install --apply` puts its
  state there before its first start and after each build; the logins' password is `.dev/state/password`, given to the services as
  `DBDATAKIT_DEV_STATE_PASSWORD`; `start` with no PostgreSQL answering builds and starts nothing and says how to start one (`docs/cloud-dev.md`,
  "The state in PostgreSQL"). Checked in a cloud session (2026-12-06): the four started on the machine's PostgreSQL 16 (`dbdatakit_dev_935841298`,
  no SQLite file under `.dev/`), the Gateway's login was refused the Runner's registry, a restart after a build ran `state init` again, and with
  the cluster stopped `start` said how to start it. A new `.dev/server` alone makes the Runner refuse to join the new console (its group secrets
  are under the old console's group key); a new instance deletes the four folders. `start` prepares first (a failed prepare starts nothing), starts the console, then the others; a service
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
  the committed tools of `scripts/dev-mcp-tools.json` (73 today) from the session's start, the console's MCP configuration as its administrator: the
  console's operations under their names (`user_list`, `approval_status`) and a managed server's operations as `<operation>_on_<service>`
  (`project_list_on_workspace`, `semantic_model_list_on_gateway`), nothing of the Gateway's `mcp` module. A call goes to the console's `/mcp` with
  `.dev/console-token` at the address the console pinned under `.dev/` (a loopback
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
- The development Gateway MCP proxy: `scripts/dev-gateway-mcp.py`, the stdio MCP server `dbdatakit-dev-gateway` of `.mcp.json`, a configuration of its
  own beside the console's. It lists the 24 tools of the Gateway's `mcp` module under the module's names (`scripts/dev-gateway-mcp-tools.json`, made
  by `--write-tools`; `scripts/check_dev_mcp_tools.py` checks it against the Gateway's golden) and calls the module's `/mcp` on the Gateway's public
  listener as the end user, the service account `development-end-user` (viewer, author), with `.dev/gateway-end-user-token`. `start` makes that
  token while the Gateway runs (the Gateway's `identity service-account-add`, `assign` and `token-create` on `.dev/gateway`), silent while the module
  takes it. It reuses the forwarder's helpers (addresses, the pinned TLS, the stdio loop). Described in `docs/cloud-dev.md`, "The development
  Gateway MCP server"; tests `scripts/tests/test_dev_gateway_mcp.py`. Checked in a cloud session (2026-12-05, console and Gateway only): `start` made
  the account and token, a second `start` printed nothing, a lost token was made again; `view_list` and `semantic_model_list` answered as the end user,
  `dashboard_draft` answered `pending approval <id>`, the request was listed by the Gateway's approvals through the console's relay (what the
  Approvals page reads), and `approval_status` said pending. It was not approved in that check.
  `scripts/dev-instance.sh approvals` lists the steps that wait in the Gateway's `mcp` inbox beside the console's, read through the console's relay
  (`relay/<gateway id>/api/v1/mcp/approvals`, the id from `.dev/server/instances.yaml`), and `approve <id>` / `deny <id>` answer one on the relay's
  `.../<id>/approve|deny` with no credentials, so the console takes the request as the development administrator at its screen and the relay's token
  says `signed_in`; no token is ever sent. Tests: `GatewayApprovalsFromTheChat` in `scripts/tests/test_dev_gateway_mcp.py`, on fake endpoints (a
  write through the proxy waits, `approvals` lists it, `approve` runs it through the relay, `approval_status` says it ran). Not run against a live
  instance.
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
  In a cloud session the hook also starts the machine's PostgreSQL cluster in the background (the first of `pg_lsclusters`, as root; 16/main on port
  5432 in the cloud environment, without pgvector), sets the `postgres` role's password from `~/.config/dbdatakit/postgres-password` (made once,
  0600) and writes `DBDATAKIT_TEST_POSTGRES` and its parts to `CLAUDE_ENV_FILE`, also with `DBDATAKIT_DEV_PREPARE_ON_START=0`; its log is
  `.dev/postgres.log`.
- The services' images from a checkout under the host service: `docs/cloud-dev.md`, "The images under the host service". Checked in a cloud
  session (2026-12-14): the programs were built on the machine (3 min 15 s) and given to `Dockerfile.base` with `--build-context build=<folder>`
  (36 s; its packages came from Ubuntu's mirror over http), the five images passed `dist/images/check-images.sh dev`, and the host service with
  `state.image` (postgres:17 by its id) started the four, each healthy and listed as ready by the console within 28 s. A rebuilt Runner image with
  its new id in `host.yaml` replaced the Runner's container at the host's next start, and the others were adopted. A plain build of
  `Dockerfile.base` there stopped at `npm ci` and at the https downloads of Bun, DuckDB and polyglot-sql (the proxy's certificate); Docker Hub
  answered 429.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |

## Needs from other subjects

None.

## Proposed decisions

### CLOUDDEV-P27: one copy of the steps that build the services' programs for the images (default, awaiting the owner)

Example: Ana adds a step to the stage `build` of `dist/images/Dockerfile.base` (a new file copied beside the Gateway). CI's images pass. A developer in
a cloud session follows `docs/cloud-dev.md`, "The images under the host service", whose step 2 runs the same commands on the machine because the
build's containers cannot download over https there. Ana's new step is not in the doc, so the developer's Gateway image lacks the file.

Options:

- (a) Built: the commands of the stage `build` are written out in `docs/cloud-dev.md` and say to compare them with the stage when it changes.
  Nothing else changes.
- (b) A script, `dist/images/build-programs.sh <folder>`, holds the steps once; the stage `build` runs it and the doc's step 2 is that one command.
  It changes `dist/images` and the Dockerfile, which this documentation task did not change, so it is a task of its own (about S).

Recommendation: (b), so the doc's route cannot fall behind the Dockerfile.

### CLOUDDEV-P28: what CLAUDE.md says a cloud session's image builds cannot do (awaiting the owner)

Example: a worker reads CLAUDE.md, "an `apt-get` inside a build fails with 403", and rewrites a Dockerfile to avoid apt. In the session of
2026-12-14 the base image's `apt-install.sh` installed its packages from Ubuntu's mirror over http inside `docker build`; what failed were the
downloads over https (`npm ci`, and `curl: (60) SSL certificate problem: self-signed certificate in certificate chain` for Bun, DuckDB and the
polyglot-sql library), because the build's containers do not trust the session proxy's certificate. `docs/cloud-dev.md` now says both, and the
route around them.

Options:

- (a) The owner changes CLAUDE.md's Docker note: downloads over https inside a build fail on the proxy's certificate, an `apt-get` over http may work
  or be refused depending on the environment's network, and the images are built as `docs/cloud-dev.md`, "The images under the host service" says.
- (b) CLAUDE.md stays as it is.

Recommendation: (a). CLAUDE.md changes only with the owner's approval, so no worker changes it.

## Shared areas touched

`.claude/settings.json` (new), `.mcp.json` (new; two servers), `.gitignore` (`.dev/`), `scripts/` (the scripts, the forwarder's tool list, their tests and check),
`Shared/src/DbDataKit.Web` (the development mode, shared by the four services), `CLAUDE.md`, `docs/` (a new page).
