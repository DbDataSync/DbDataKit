# Developing the suite in a Claude Code session

A Claude Code session on this repository builds the four services (the console, the Gateway, the Runner and the Workspace) from the checkout and runs
them as one development instance. You see the console through screenshots from the session or on a local run ("Seeing the console"),
and the session calls the instance's MCP tools through two development MCP servers: the console's tools as its administrator, and the Gateway's `mcp` module as an end user. The instance and the MCP servers work the same in a
cloud session and on a developer's own machine. None of it ships in a release.

The same checkout also builds the services' images and starts them under the host service, as an install runs them
([The images under the host service](#the-images-under-the-host-service)).

## The loop

1. The session starts. In a cloud session the start hook builds the instance in the background (below).
2. You change code.
3. `scripts/dev-instance.sh restart <service>` rebuilds that service and serves the new build. `scripts/dev-instance.sh start` starts what is not
   running.
4. You look at the result in the console ("Seeing the console"), or call the instance's tools from the session.

Example, after a change to the Workspace's code:

```
$ scripts/dev-instance.sh restart workspace
dev-instance: workspace
dev-instance: workspace done (88 s)
dev-instance: stopping workspace
dev-instance: starting workspace
dev-instance: workspace is on https://127.0.0.1:7860
```

## What the session start does

In a cloud session, the `SessionStart` hook (`scripts/session-start.sh`, set in `.claude/settings.json`) runs at the start and at the resume of a
session:

- It starts `scripts/dev-instance.sh prepare` in the background and returns at once. Prepare's output goes to `.dev/prepare.log`, between a start
  line and an end line that gives its exit code. A first build of the four services takes about 12 minutes; a later one rebuilds only what changed.
  One background prepare runs at a time per checkout: a second start or resume while one runs leaves it and its log alone. The hook exits 0 also
  when prepare fails, so a failed build never stops the session from starting; read `.dev/prepare.log`.
- It starts the machine's PostgreSQL in the background, where the development instance keeps its state ([below](#the-state-in-postgresql)), and
  gives every command of the session its connection in `DBDATAKIT_TEST_POSTGRES`:

  ```
  PostgreSQL 16 starts on localhost:5432 in the background (its log: .dev/postgres.log): the development instance keeps its state there, and DBDATAKIT_TEST_POSTGRES points the state suites at it.
  ```

- It removes the IKVM packages from the NuGet cache (`~/.nuget/packages/ikvm*`, or under `NUGET_PACKAGES` when that is set) and says how much it
  freed:

  ```
  The IKVM packages were removed from the NuGet cache (3.9 GB freed): no build in a session needs them; DBDATAKIT_KEEP_IKVM=true keeps them.
  ```

  They are the runtime of the JDBC test projects, about 4 GB on a small disk. Builds in a session leave the JDBC projects out
  (`scripts/build-slot.sh` sets `DBDATAKIT_TEST_SKIP_JDBC=true`), and a JDBC build downloads the packages again. Set `DBDATAKIT_KEEP_IKVM=true` in a
  session that builds the JDBC projects on purpose.

What the variables change:

- `DBDATAKIT_DEV_PREPARE_ON_START=1`: the hook also builds on a developer's machine. Without it, the hook does nothing outside a cloud session.
- `DBDATAKIT_DEV_PREPARE_ON_START=0`: the hook never builds, for example in a cloud environment used only for planning. The IKVM packages are still
  removed and PostgreSQL still starts in a cloud session.
- `DBDATAKIT_KEEP_IKVM=true`: the IKVM packages stay.

## The development instance

`scripts/dev-instance.sh` builds and runs the instance from this checkout:

| Command | What it does |
| --- | --- |
| `prepare [service ...]` | Builds the console's web app and the services, or the ones named. A step whose inputs did not change is skipped. One prepare runs at a time per checkout. |
| `start [service ...]` | Prepares, then starts each service that is not running, the console first. A service that has not joined this console joins it. |
| `stop [service ...]` | Stops the services, the Workspace first and the console last. A service that has not stopped 30 seconds after it was asked to is killed, and `stop` says so. |
| `status [service ...]` | Shows each service's process and address. |
| `restart <service ...>` | Prepares the services named, then stops and starts only them. |
| `approvals` | Lists the steps that wait for the development administrator, in the console's inbox and in the Gateway's `mcp` inbox ([below](#answering-a-step-from-the-sessions-chat)). |
| `approve <id>`, `deny <id>` | Answers one of those steps as the development administrator. An approved step runs then. |

The services and their addresses:

| Service | Address | Data folder |
| --- | --- | --- |
| console | `https://localhost:7800` | `.dev/server` |
| Gateway | `https://127.0.0.1:7820` (its public listener) | `.dev/gateway` |
| Runner | `https://127.0.0.1:7840` | `.dev/runner` |
| Workspace | `https://127.0.0.1:7860` | `.dev/workspace` |

Each service keeps its state in PostgreSQL ([below](#the-state-in-postgresql)) and pins its port in its settings file on its first start. A service's output is in
`.dev/run/<service>.log`, and its logs and startup-failure file are under `.dev/logs`.

Every service runs in development mode (`server run --development`): a request without credentials is the development administrator, so neither a
browser nor an agent signs in. The console's pages show a "Development mode" banner. `Shared/src/DbDataKit.Web/README.md`, "Development mode",
describes it.

`start` turns on the Gateway's Flight SQL and `mcp` modules on its command line (`--Gateway:Modules:0=flightsql --Gateway:Modules:1=mcp`), so the
Gateway's `config/server.yaml` stays as the Gateway wrote it.

`start` also writes the tokens an agent of the session uses:

- `.dev/token`: the development administrator's personal access token on the Gateway. A Flight SQL client signs in with the user id
  `00000000000000000000000000000d0a` and this token as the password.
- `.dev/console-token`: a token of the development administrator's MCP client `development-session` on the console, which the development MCP server
  uses (below). `start` registers the client through the external model connection `development-agents`, which it writes to
  `.dev/server/connections/development-agents.yml`, and makes the token again when it is missing or the console refuses it.
- `.dev/gateway-end-user-token`: a token of the Gateway's service account `development-end-user`, which the development Gateway MCP server uses
  (below). `start` makes it with the Gateway's own commands, and makes it again when it is missing or the Gateway refuses it.

The three files are readable by their owner only.

## The state in PostgreSQL

The four services keep their state in one PostgreSQL database of the checkout, each with a login of its own, the way an install puts a suite in one
database ([state-logins.md](state-logins.md)). `start` needs a PostgreSQL that answers, and the PostgreSQL client `psql`. It finds the server in
`DBDATAKIT_TEST_POSTGRES`, the connection string the state test suites use, of a role that may create roles and databases:

- In a cloud session, the session-start hook starts the machine's PostgreSQL and sets the variable for the session's commands. The role is
  `postgres` on `localhost`, and its password is in `~/.config/dbdatakit/postgres-password`. A command whose shell lacks the variable, such as one
  of a worker the session started, still finds the server: `start` reads the same file.
  The cloud environment's setup script installs pgvector (`postgresql-16-pgvector`) when a session's machine is built, so the console's
  knowledge index keeps its vectors there too. A machine resumed from before that line was added has none, and the index keeps words only.
- On your own machine, start testenv's PostgreSQL and set the variable in the shell that runs `start`:

  ```
  $ testenv/testenv.sh up postgres
  $ eval "$(testenv/testenv.sh env dbdatakit)"
  $ scripts/dev-instance.sh start
  ```

- Any other PostgreSQL works too: set `DBDATAKIT_TEST_POSTGRES` to an Npgsql connection string of a role that may create roles and databases.

What `start` makes on that server:

| What | Name | Example |
| --- | --- | --- |
| the checkout's database | `dbdatakit_dev_<checksum of the checkout's path>` | `dbdatakit_dev_935841298` |
| a login per service | `<database>_<service>` | `dbdatakit_dev_935841298_runner` |
| a service's schemas | the default login's name, then the module | `dbdatakit_runner_main_runs` |

Two checkouts on one machine get two databases, so their instances never share state. The logins' password is in `.dev/state/password`, readable by
its owner only. A service reads it from the variable `DBDATAKIT_DEV_STATE_PASSWORD`, which `start` sets for each service it runs. The settings file
of each service holds the connection, with the password as a reference:

```
state:
  engine: postgres
  connection: "Host=localhost;Port=5432;Database=dbdatakit_dev_935841298;Username=dbdatakit_dev_935841298_runner;Password=env:DBDATAKIT_DEV_STATE_PASSWORD"
```

Before a service's first start, `start` runs that service's `state init --topology install --apply` as the administrator. It makes the service's
schemas and tables, and grants the service's login only the rights to read and write them. It runs again after a build of the service,
so the administrator applies the build's changes to the tables. The first time it says where the state is:

```
dev-instance: runner keeps its state in PostgreSQL: database dbdatakit_dev_935841298, login dbdatakit_dev_935841298_runner
```

A command you run by hand on a service's data folder needs the password too:

```
$ export DBDATAKIT_DEV_STATE_PASSWORD="$(cat .dev/state/password)"
$ dotnet DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll instance list --repo .dev/server
```

When a service's data folder is new, `start` drops the schemas an earlier folder of that service left in the database, so the service starts empty.

## Seeing the console

A cloud session shows no preview pane, and no tunnel can carry the console out of it: the session's network proxy passes no WebSocket or
HTTP/2-only connections and breaks clients that pin certificates, so dev tunnels, ngrok, cloudflared and Tailscale cannot host one there. See the
console in one of two ways:

- From the session: open its pages with Playwright (Chromium is installed in the session) and take screenshots. The pages open as the development
  administrator, with no sign-in.
- On your own machine: run the same `scripts/dev-instance.sh start` in a local Claude Code session and open `https://localhost:7800` in your
  browser, accepting the console's self-signed certificate.

Each time `start` starts the console, it prints the console's port:

```
dev-instance: preview: port 7800 (the console, https://localhost:7800)
```

The console makes invitation links, setup links and passkeys from its public address. Unset, that is the address it listens on. When you open
the console at another address (a proxy of your own, for example), set `DBDATAKIT_DEV_PUBLIC_URL` to that https address before `start`:

```
$ DBDATAKIT_DEV_PUBLIC_URL=https://7800-preview.example scripts/dev-instance.sh restart console
dev-instance: preview: port 7800 (the console, https://localhost:7800; its public address is https://7800-preview.example)
```

A console already running with another public address is left running, and `start` says how to apply the new one:

```
dev-instance: the console runs with another public address than DBDATAKIT_DEV_PUBLIC_URL (none); scripts/dev-instance.sh restart console applies it
```

The console listens only on https, with its own self-signed certificate.

## The development MCP server

`.mcp.json` gives the session two MCP servers, each a Python script with no dependencies that forwards each tool call to the running instance:

| Server | Script | What the session sees |
| --- | --- | --- |
| `dbdatakit-dev` | `scripts/dev-mcp.py` | the console's tools, as the development administrator (this section) |
| `dbdatakit-dev-gateway` | `scripts/dev-gateway-mcp.py` | the Gateway's `mcp` module, as an end user ([below](#the-development-gateway-mcp-server)) |

Claude Code asks before it uses the servers of a project's `.mcp.json`; answer yes to get these tools.

`dbdatakit-dev` is the console's MCP configuration, as its administrator: the console's operations and the `<operation>_on_<service>` tools, and
nothing of the Gateway's `mcp` module.

It lists its tools from the session's start, before the instance runs. They come from the file `scripts/dev-mcp-tools.json`:

| Tool name | What it calls |
| --- | --- |
| an operation of the console (`user_list`, `invite_create`, `approval_status`) | the console's MCP endpoint (`/mcp`) |
| `<operation>_on_<service>` (`project_list_on_workspace`, `semantic_model_list_on_gateway`) | that service's operation, through the console's MCP endpoint |

Every tool runs as the development administrator. A tool that changes something does not run at once: it waits in the console's inbox, the
Agents page, Approvals. You approve it there as the development administrator, and the agent asks `approval_status` with the
request's id. A Gateway operation such as `dashboard_draft_on_gateway` waits there too.

Example:

```
project_create_on_workspace {"project": "sales", "kind": "build"}
-> 'project create on workspace-cb25...' waits for 00000000000000000000000000000d0a's approval (request 01a238ec-...). It runs once when they approve it. Nothing ran yet.
```

### Answering a step from the session's chat

In a cloud session nobody can open the console's Approvals page, so the session answers the steps for you, on your word in the chat. The steps
are those the page lists: the ones that wait in the console's inbox, asked through `dbdatakit-dev`, and the ones that wait in the Gateway's own
inbox, asked through `dbdatakit-dev-gateway`.

1. The session runs `scripts/dev-instance.sh approvals` and shows you each step that waits: its id, the operation, the server it runs on and what it
   does.
2. You name the id of the step to answer in the chat: "approve 01a26199-e8ab-...", or "deny" it.
3. The session runs `scripts/dev-instance.sh approve <id>` or `deny <id>` for that id. It answers only the steps you name.

Example:

```
$ scripts/dev-instance.sh approvals
01a26199-e8ab-786b-803e-4d127addf323  project_create on the workspace (workspace-29b8e5355b8841b7ad81fa2ebb294de1)
  project create on workspace-29b8e5355b8841b7ad81fa2ebb294de1 {"project":"sales","kind":"build"}  [reads-definitions, writes-definitions]
  asked 2026-12-10T20:16:46.251014+00:00 by development-session
dev-instance: 1 waiting; scripts/dev-instance.sh approve <id> or deny <id> answers one, on the person's word
$ scripts/dev-instance.sh approve 01a26199-e8ab-786b-803e-4d127addf323
dev-instance: approved 01a26199-e8ab-786b-803e-4d127addf323, project_create on the workspace (workspace-29b8e5355b8841b7ad81fa2ebb294de1): it ran
```

The agent then asks `approval_status` with the id and gets what the step returned. A denied step never runs, and `approval_status` says it was
denied.

`approvals`, `approve` and `deny` read the console's inbox, `api/agents/approvals`, and answer on the same route the Approvals page uses. They
read the Gateway's inbox through the console's relay, `relay/<the Gateway's id>/api/v1/mcp/approvals`, and answer a Gateway step on the relay's
`.../<id>/approve` or `.../<id>/deny`, as the page does. The Gateway's id is the one the console gave it when it joined, in
`.dev/server/instances.yaml`.

The commands send no credentials, so the console takes each request as the development administrator, the person the steps wait for. A request
with no token is a person's own call at the console's screen, so the relay's token tells the Gateway that the person signed in, and the Gateway
takes the answer. The commands never send the MCP client's token (`.dev/console-token`) or a Gateway token (`.dev/token`,
`.dev/gateway-end-user-token`). The console refuses the MCP client's token on its own routes. Through the relay, a request with a token never
counts as the person's answer, and the Gateway refuses it.

When no Gateway has joined the console, or its `mcp` module is off, `approvals` lists the console's steps alone. When the relay answers with an
error, `approvals` says so on a line of its own and still lists the console's steps.

The console names a server's tools after the server, and in the development instance every server has the machine's name. The forwarder finds
each service's server in the console's list of servers (`.dev/server/instances.yaml`) by its port, and calls the console's name for the tool, so
the session's names stay the same on every machine.

The forwarder calls only the addresses the services pinned under `.dev/`, and only loopback addresses. It trusts only the instance's own
certificates: the console's, whose SHA-256 `start` writes to `.dev/run/console.sha256` from the console's public `.dev/server/tls.cer`, and those the console recorded when the
servers joined it. It never starts the instance.

### Keeping the list of tools current

When an operation is added, renamed or removed, its product's golden of MCP tools changes (`golden/mcp-tools.txt` in the console's, the Runner's and
the Workspace's tests, `Hosting/Golden/mcp-tools.txt` in the Gateway's). `scripts/check_dev_mcp_tools.py`, in Repository checks, then fails and names
the golden:

```
check_dev_mcp_tools: DbDataWorkspace/tests/DbDataWorkspace.Tests/golden/mcp-tools.txt changed since scripts/dev-mcp-tools.json was made: start the development instance on this code (scripts/dev-instance.sh start), then run python3 -I scripts/dev-mcp.py --write-tools and commit scripts/dev-mcp-tools.json
```

To make the list again, start the instance on the changed code and run:

```
$ python3 -I scripts/dev-mcp.py --write-tools
dev-mcp: 48 tools written to scripts/dev-mcp-tools.json
```

The file records the SHA-256 of each golden it was made with. The session's MCP server reads the list when it starts, so a new list shows in the
next session.

## The development Gateway MCP server

`dbdatakit-dev-gateway` (`scripts/dev-gateway-mcp.py`) is the Gateway's own MCP configuration. It signs in to the Gateway's `mcp` module as an end
user, so the session sees what an end user's agent sees on the Gateway, under the module's names (`semantic_model_list`, `entity_row_write`,
`approval_status`). None of the console's tools are in its list, and none of its calls go to the console. The module's tools are described in
[serving-layer.md](serving-layer.md#the-mcp-module).

The end user is the Gateway's service account `development-end-user`, with the roles viewer and author on the Gateway. It reads the semantic and
master data models, and drafts dashboards, reports and changes. It cannot answer an approval, and it never holds the administrator's token
(`.dev/token`). It is a service account, not a person: `start` puts it in no home group, so the data sources and row rules a group gives
cannot be tried through it, while an end user's own agent signs in with the person's token and gets the person's groups. `start` makes the account the first time with the Gateway's own commands, gives it its roles again each time it makes a token, and
writes the token to `.dev/gateway-end-user-token`:

```
dotnet DbDataGateway/src/DbDataGateway.Server/bin/Debug/net10.0/dbdatakit-gateway.dll identity service-account-add --name development-end-user --repo .dev/gateway
dotnet DbDataGateway/src/DbDataGateway.Server/bin/Debug/net10.0/dbdatakit-gateway.dll identity assign --user <its id> --server <the Gateway's instanceId> --roles viewer,author --repo .dev/gateway
dotnet DbDataGateway/src/DbDataGateway.Server/bin/Debug/net10.0/dbdatakit-gateway.dll identity token-create --account development-end-user --name "development Gateway MCP proxy" --days 365 --repo .dev/gateway
```

A read runs at once. A tool that changes something waits in the Gateway's own inbox. The console's Approvals page (`/approvals`, in the preview)
lists it as an agent step, and you approve or reject it there as the development administrator. In a cloud session, `scripts/dev-instance.sh
approvals` lists it too, and the session runs `approve <id>` or `deny <id>` for the id you name in the chat
([Answering a step from the session's chat](#answering-a-step-from-the-sessions-chat)). The page and the script send the answer through the
console's relay, and the Gateway runs the step once, as the end user. The agent then asks `approval_status` with the request's id.

Example:

```
view_list {}
-> {"views":[]}
dashboard_draft {"name": "notes", "document": {"schemaVersion": 1, "kind": "dashboard", "title": "Notes", "widgets": {...}, "layouts": [...]}}
-> pending approval 01a24776-7fba-7f8a-...
approval_status {"id": "01a24776-7fba-7f8a-..."}
-> {"id": "01a24776-...", "status": "pending", "tool": "dashboard_draft", "summary": "Save a dashboard 'notes' ('Notes') as a draft of the one who asked."}
```

The same step from the session's chat:

```
$ scripts/dev-instance.sh approvals
01a24776-7fba-7f8a-9c3e-5b0a6f1d2e33  dashboard_draft on the gateway's mcp module (dev-box)
  Save a dashboard 'notes' ('Notes') as a draft of the one who asked.
  asked 2026-12-12T09:01:43.1234567+00:00 by development-end-user
dev-instance: 1 waiting; scripts/dev-instance.sh approve <id> or deny <id> answers one, on the person's word
$ scripts/dev-instance.sh approve 01a24776-7fba-7f8a-9c3e-5b0a6f1d2e33
dev-instance: approved 01a24776-7fba-7f8a-9c3e-5b0a6f1d2e33, dashboard_draft on the gateway's mcp module (dev-box): it ran
```

A call goes to `/-/mcp` on the Gateway's public listener, the address the Gateway pinned in `.dev/gateway/config/server.yaml`, and only when it is a
loopback address. The server trusts only the instance's own certificates, as `dbdatakit-dev` does, and never starts the instance.

Its list of tools is the file `scripts/dev-gateway-mcp-tools.json`, so the tools show from the session's start. When the Gateway's golden of MCP
tools changes, `scripts/check_dev_mcp_tools.py` names this file too. Start the instance on the changed code and make the list again:

```
$ python3 -I scripts/dev-gateway-mcp.py --write-tools
dev-gateway-mcp: 24 tools written to scripts/dev-gateway-mcp-tools.json
```

## The images under the host service

The development instance runs the services as processes. To try what an install runs instead, build the services' images from the checkout and
start them with the host service ([host-service.md](host-service.md)): the images of `dist/images`, the host's fixed options for each container, the
join of each service to the console, and the PostgreSQL container the host starts for their state. In a cloud session the whole of it takes about
five minutes.

The host runs as root. In a cloud session the session's commands already run as root. On your own machine, run the commands below in a root shell
(`sudo -s`), with Docker or rootful Podman installed.

### What a cloud session cannot do

- **Pull from Docker Hub.** Docker Hub answers an anonymous pull with `429 Too Many Requests`. Pull its images through `mirror.gcr.io` and tag them
  with their usual name:

  ```
  $ docker pull mirror.gcr.io/library/postgres:17 && docker tag mirror.gcr.io/library/postgres:17 postgres:17
  ```

  The .NET images come from `mcr.microsoft.com`, which answers.
- **Download over https in an image's build.** The session's proxy answers each https connection with a certificate of its own, and the containers
  of a build do not trust it. A plain `docker build -f dist/images/Dockerfile.base .` stops at its first download: `npm ci` fails, and Bun, DuckDB and
  the polyglot-sql library fail with `curl: (60) SSL certificate problem: self-signed certificate in certificate chain`. So you build the programs on
  the machine, whose tools trust the proxy, and hand them to the image's build (below).
- **Install packages from a mirror the session's network refuses.** The base image's last stage installs its packages from Ubuntu's mirror over
  plain http (`apt-install: installed unixodbc ... from the package mirror`). In a session whose network refuses that, `apt-get` fails with
  `403 Forbidden` and the base image cannot be built there. Build it on a machine that reaches Ubuntu's mirror.

### Build the images

1. Start Docker when `docker info` cannot connect (a cloud session starts with its daemon stopped), and pull PostgreSQL through the mirror:

   ```
   $ (nohup dockerd > /tmp/dockerd.log 2>&1 &); sleep 8; docker info
   $ docker pull mirror.gcr.io/library/postgres:17 && docker tag mirror.gcr.io/library/postgres:17 postgres:17
   ```

2. Build the programs on the machine with `dist/images/build-programs.sh`. The stages of `dist/images/Dockerfile.base` that build the programs run the
   same script, so the folder holds what those stages would put in the image. Keep the folder outside the checkout: the base image's build reads the
   whole checkout and would copy the folder each time.

   ```
   $ dist/images/build-programs.sh /tmp/dbdatakit-images
   build-programs: the DuckDB engine and the polyglot-sql library
   ...
   build-programs: done: /tmp/dbdatakit-images
   ```

   The script publishes the four programs into `out/<service>`, builds the console's web app and the Gateway's app of views beside them, adds the
   pinned Bun beside the Workspace and puts the licences in `licenses`. It runs `npm ci` in `Shared/web`, which replaces the folder's `node_modules`.
   When other builds run on the machine, run it through `scripts/build-slot.sh` ([agent-workflow.md](agent-workflow.md)). In a cloud session it takes
   about 3 minutes.

3. Build the base image from that folder, then the four services' images, the runtime image of sandboxed runs and the egress image, and check them:

   ```
   $ docker build -f dist/images/Dockerfile.base --build-context build=/tmp/dbdatakit-images -t dbdatakit-base:dev .
   $ for image in console gateway runner workspace; do
       docker build -f "dist/images/Dockerfile.$image" -t "dbdatakit-$image:dev" dist/images
     done
   $ docker build -f dist/images/Dockerfile.runtime -t dbdatakit-runtime:dev dist/images
   $ docker build -f dist/images/Dockerfile.egress -t dbdatakit-egress:dev .
   $ dist/images/check-images.sh dev
   check-images.sh: the images :dev passed
   ```

   `--build-context build=<folder>` takes the place of the stage `build`, so Docker builds neither that stage nor the stages `web` and `bun` it
   reads. The base image's last stage still installs its packages and makes the services' users. On a machine whose containers reach npm, GitHub and
   NuGet, leave out step 2 and `--build-context`, and the Dockerfile builds the programs itself.

4. Publish the host service's program:

   ```
   $ dotnet publish DbDataHost/src/DbDataHost -c Release -o /tmp/dbdatakit-host
   ```

   The program runs on the machine's .NET. When .NET is installed for your own account only, give a root shell its folder:
   `export DOTNET_ROOT=<the folder that holds dotnet>`.

### Start them under the host service

Write the host's settings file. It names each image by its id, since the host refuses a tag, and has the host start its own PostgreSQL container
for the services' state. Keep it in a folder of its own, owned by root and written by root alone ([host-service.md](host-service.md#the-host-folders)),
so `/etc/dbdatakit` stays free for an install of the host service:

```
$ mkdir -m 0755 /etc/dbdatakit-dev
$ image() { docker image inspect --format '{{.Id}}' "$1"; }
$ cat > /etc/dbdatakit-dev/host.yaml <<EOF
schema: host/1
folders: /etc/dbdatakit-dev
runtime: $(image dbdatakit-runtime:dev)
services:
  console:
    image: $(image dbdatakit-console:dev)
    publish: [7800]
  gateway:
    image: $(image dbdatakit-gateway:dev)
  runner:
    image: $(image dbdatakit-runner:dev)
  workspace:
    image: $(image dbdatakit-workspace:dev)
state:
  engine: postgres
  image: $(image postgres:17)
EOF
$ /tmp/dbdatakit-host/dbdatakit check --settings /etc/dbdatakit-dev/host.yaml
The settings in /etc/dbdatakit-dev/host.yaml are right, and the container platform answers on /var/run/docker.sock.
```

The console publishes port 7800, the port of the development instance's console. Stop the development instance first
(`scripts/dev-instance.sh stop`), or write `publish: []` to publish nothing.

Start the host, with its output in a file:

```
$ /tmp/dbdatakit-host/dbdatakit serve --settings /etc/dbdatakit-dev/host.yaml > /tmp/dbdatakit-host.log 2>&1 &
```

The host starts the state container and the console, makes each service's login in the state database, writes each service's join request and
starts the Gateway, the Runner and the Workspace. In a cloud session the four answered their health checks within 30 seconds, and each had joined the
console:

```
$ /tmp/dbdatakit-host/dbdatakit status --settings /etc/dbdatakit-dev/host.yaml
console    running, healthy
gateway    running, healthy
runner     running, healthy
workspace  running, healthy
state      running
$ /tmp/dbdatakit-host/dbdatakit console instance list --settings /etc/dbdatakit-dev/host.yaml
gateway  https://gateway:7822/  dbdatakit-gateway 1.0.0  ready  generation 1  id gateway-05f7d38768784929a5ead6bc8fc3d36e
runner  https://runner:7840/  dbdatakit-runner 0.1.0  ready  generation 1  id runner-6ae03c6b0e84440d849bcb8fa434de7d
workspace  https://workspace:7860/  dbdatakit-workspace 0.1.0  ready  generation 1  id workspace-4914810555dc44b38e91ea796a6eaddb
```

The services run as an install runs them, without development mode. The console at `https://localhost:7800` asks people to sign in, and its first
administrator comes in through the setup link in `/etc/dbdatakit-dev/console/FIRST-RUN.txt`. The development MCP servers reach the development
instance only, never these containers.

### After a change

Build the programs and the images again (steps 2 and 3), put the new image ids in `host.yaml`, and start the host again. Stopping the host leaves
the containers running. At its start the host replaces the container of each service whose image changed, keeps that service's volume, and adopts
the others:

```
$ pkill -f 'dbdatakit serve --settings /etc/dbdatakit-dev/host.yaml'
$ /tmp/dbdatakit-host/dbdatakit serve --settings /etc/dbdatakit-dev/host.yaml > /tmp/dbdatakit-host.log 2>&1 &
$ cat /tmp/dbdatakit-host.log
info: DbDataKit.Host.ServiceHost[0] The host adopts the console's running container dbdatakit-console.
...
info: DbDataKit.Host.ServiceHost[0] The host replaces the runner's container dbdatakit-runner: the settings changed (image sha256:b4dc575be728...).
info: DbDataKit.Host.ServiceHost[0] The host started the runner (sha256:b4dc575be728...) in the container dbdatakit-runner.
...
```

The Runner keeps its join and its login: the console still lists it as ready.

### Remove them

Stop the host, then remove what it made (each carries the label `dbdatakit.host`), its folder, the build's folders and the images:

```
$ pkill -f 'dbdatakit serve --settings /etc/dbdatakit-dev/host.yaml'
$ docker rm -f $(docker ps -aq --filter label=dbdatakit.host)
$ docker network rm $(docker network ls -q --filter label=dbdatakit.host)
$ docker volume rm $(docker volume ls -q --filter label=dbdatakit.host)
$ rm -rf /etc/dbdatakit-dev /tmp/dbdatakit-images /tmp/dbdatakit-host /tmp/dbdatakit-host.log
$ docker rmi dbdatakit-base:dev dbdatakit-console:dev dbdatakit-gateway:dev dbdatakit-runner:dev dbdatakit-workspace:dev dbdatakit-runtime:dev dbdatakit-egress:dev
```

The containers have fixed names (`dbdatakit-console`, `dbdatakit-state`), so one host runs on a machine at a time. `DbDataHost/tests/check-images.sh`
uses the same names: run it once these are removed.

## When a step fails

- **No PostgreSQL answers.** `start` builds and starts nothing, and says how to start one:

  ```
  dev-instance: the development instance keeps its state in PostgreSQL, and DBDATAKIT_TEST_POSTGRES is not set. Nothing was started.
    In a cloud session the session-start hook starts the machine's PostgreSQL (its log: .dev/postgres.log); start it again with
    CLAUDE_CODE_REMOTE=true DBDATAKIT_DEV_PREPARE_ON_START=0 scripts/session-start.sh
    On your own machine: testenv/testenv.sh up postgres, then eval "$(testenv/testenv.sh env dbdatakit)" in the shell that runs dev-instance.sh,
    or set DBDATAKIT_TEST_POSTGRES to the connection string of a PostgreSQL role that may create roles and databases.
  ```

- **A data folder holds a SQLite state.** A folder made before the instance kept its state in PostgreSQL cannot be moved there by `start`, which
  says so: `.dev/runner holds a state from before (SQLite); delete that folder and run start again`. Delete the folder and run `start`.
- **The instance is not built yet.** A tool call answers "the development instance is not running; run `scripts/dev-instance.sh start`". In a cloud
  session the start hook may still be building: `.dev/prepare.log` has no end line yet. `start` waits for that prepare, then starts the services.
- **Prepare failed.** `.dev/prepare.log` ends with a non-zero exit, and `prepare` names the services it could not build. Run
  `scripts/dev-instance.sh prepare` to see the build's errors. A failed prepare starts nothing.
- **A service did not start.** `start` prints its startup-failure file, which names the step that failed and why. A port held by another program
  is the most common cause: stop that program, or the other instance, and run `start` again.
- **The Runner did not start because its socket path is too long.** The Runner's socket is `.dev/runner/run/runner.sock`, and a Unix socket path is
  limited to about 108 characters. Run the instance from a checkout with a short path, such as the session's own checkout rather than a worktree
  under a temporary folder.
- **A service runs an older build.** `start` says so and names the command: `scripts/dev-instance.sh restart runner`.
- **A service waits for its join or its health check.** `start` waits up to 180 seconds for each service (`DBDATAKIT_DEV_START_SECONDS` changes
  it), then says which of the two it is still waiting for and leaves the process running. Its output is in `.dev/run/<service>.log`.
- **You want a new instance.** Stop it, delete the four data folders and run `start`:

  ```
  $ scripts/dev-instance.sh stop
  $ rm -rf .dev/server .dev/gateway .dev/runner .dev/workspace
  $ scripts/dev-instance.sh start
  ```

  Deleting only `.dev/server` makes a new console, but the Runner then refuses to join it: its state holds group secrets protected with the old
  console's group key, and its start fails with "The group's secrets are protected with another key than the one in
  dbdatakit:runner:state:group-key".
- **A service was removed on the console's Servers page.** `start` does not join it again. Delete its `.dev/run/<service>.joined` file and run
  `start`.
- **The Gateway refuses the development flag on `0.0.0.0`.** Its data folder was made before development mode pinned it on `127.0.0.1`. Delete
  `.dev/gateway` and run `start`.
- **A tool says the console refused the forwarder's token.** Run `start`, which makes `.dev/console-token` again.
- **A tool says a certificate is not one of the development instance's.** The console or a server was made again. Run `start`, which writes the
  console's certificate again and joins the servers again.
- **The development MCP server has no token for the console.** `start` prints why, for example that `python3` is not on the PATH or the console has no certificate yet.
  Install the missing program and run `start` again.
- **The development Gateway MCP server has no end user's token.** `start` prints `the development Gateway MCP proxy has no end user's token:` and
  the Gateway command that failed. Run `start` again once the Gateway runs.
- **A Gateway tool says the module refused the proxy's token.** The token expired or was revoked. Run `start`, which makes
  `.dev/gateway-end-user-token` again.
