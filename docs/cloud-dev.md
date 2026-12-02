# Developing the suite in a Claude Code session

A Claude Code session on this repository builds the four services (the console, the Gateway, the Runner and the Workspace) from the checkout and runs
them as one development instance. The session shows the console in its preview pane and calls the instance's MCP tools through a development MCP
server. The instance and the MCP server work the same in a cloud session and on a developer's own machine. None of it ships in a release.

## The loop

1. The session starts. In a cloud session the start hook builds the instance in the background (below).
2. You change code.
3. `scripts/dev-instance.sh restart <service>` rebuilds that service and serves the new build. `scripts/dev-instance.sh start` starts what is not
   running.
4. You look at the result in the preview, or call the instance's tools from the session.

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
  removed in a cloud session.
- `DBDATAKIT_KEEP_IKVM=true`: the IKVM packages stay.

## The development instance

`scripts/dev-instance.sh` builds and runs the instance from this checkout:

| Command | What it does |
| --- | --- |
| `prepare [service ...]` | Builds the console's web app and the services, or the ones named. A step whose inputs did not change is skipped. |
| `start [service ...]` | Prepares, then starts each service that is not running, the console first. A service that has not joined this console joins it. |
| `stop [service ...]` | Stops the services, the Workspace first and the console last. |
| `status [service ...]` | Shows each service's process and address. |
| `restart <service ...>` | Prepares the services named, then stops and starts only them. |

The services and their addresses:

| Service | Address | Data folder |
| --- | --- | --- |
| console | `https://localhost:7800` | `.dev/server` |
| Gateway | `https://127.0.0.1:7820` (its public listener) | `.dev/gateway` |
| Runner | `https://127.0.0.1:7840` | `.dev/runner` |
| Workspace | `https://127.0.0.1:7860` | `.dev/workspace` |

Each service keeps its state in SQLite in its data folder, and pins its port in its settings file there on its first start. A service's output is in
`.dev/run/<service>.log`, and its logs and startup-failure file are under `.dev/logs`.

Every service runs in development mode (`server run --development`): a request without credentials is the development administrator, so neither a
browser nor an agent signs in. The console's pages show a "Development mode" banner. `Shared/src/DbDataKit.Web/README.md`, "Development mode",
describes it.

`start` also writes the tokens an agent of the session uses:

- `.dev/token`: the development administrator's personal access token on the Gateway. A Flight SQL client signs in with the user id
  `00000000000000000000000000000d0a` and this token as the password.
- `.dev/console-token`: a token of the development administrator's MCP client `development-session` on the console, which the development MCP server
  uses (below). `start` registers the client through the external model connection `development-agents`, which it writes to
  `.dev/server/connections/development-agents.yml`, and makes the token again when it is missing or the console refuses it.

Both files are readable by their owner only.

## The preview

Each time `start` starts the console, it prints the port to show in the session's preview pane:

```
dev-instance: preview: port 7800 (the console, https://localhost:7800)
```

The session reports that port as its preview, and the console's pages open there as the development administrator, with no sign-in. Not every
Claude client shows a preview pane.

The console makes invitation links, setup links and passkeys from its public address. Unset, that is the address it listens on. When the preview
opens the console at another address, set `DBDATAKIT_DEV_PUBLIC_URL` to that https address before `start`:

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

`.mcp.json` gives the session the MCP server `dbdatakit-dev`: `scripts/dev-mcp.py`, a Python script with no dependencies that forwards each tool
call to the running instance. Claude Code asks before it uses the servers of a project's `.mcp.json`; answer yes to get these tools.

It lists its tools from the session's start, before the instance runs. They come from the file `scripts/dev-mcp-tools.json`:

| Tool name | What it calls |
| --- | --- |
| an operation of the console (`user_list`, `invite_create`, `approval_status`) | the console's MCP endpoint (`/mcp`) |
| `<operation>_on_<service>` (`project_list_on_workspace`, `semantic_model_list_on_gateway`) | that service's operation, through the console's MCP endpoint |
| `gateway_<tool>` (`gateway_list_semantic_models`, `gateway_approval_status`) | the Gateway's `mcp` module, on its public listener |

Every tool runs as the development administrator. A tool that changes something does not run at once:

- A tool called through the console waits in the console's inbox: the Agents page, Approvals, in the preview. You approve it there as the development
  administrator, and the agent asks `approval_status` with the request's id.
- A `gateway_` tool waits in the Gateway's own inbox. The Gateway takes an approval only from another person than the one who asked, signed in
  through its identity home, and the development instance has only the development administrator, so such a change cannot be approved there. Use
  the same operation through the console instead: `dashboard_draft_on_gateway` rather than `gateway_dashboard_draft`.

Example:

```
project_create_on_workspace {"project": "sales", "kind": "build"}
-> 'project create on workspace-cb25...' waits for 00000000000000000000000000000d0a's approval (request 01a238ec-...). It runs once when they approve it. Nothing ran yet.
```

The console names a server's tools after the server, and in the development instance every server has the machine's name. The forwarder finds
each service's server in the console's list of servers (`.dev/server/instances.yaml`) by its port, and calls the console's name for the tool, so
the session's names stay the same on every machine.

The forwarder calls only the addresses the services pinned under `.dev/`, and only loopback addresses. It trusts only the instance's own
certificates: the console's, whose SHA-256 `start` writes to `.dev/run/console.sha256` with `openssl`, and those the console recorded when the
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

## When a step fails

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
- **You want a new console.** Stop the instance, delete `.dev/server` and run `start`: the other services join the new console.
- **A service was removed on the console's Servers page.** `start` does not join it again. Delete its `.dev/run/<service>.joined` file and run
  `start`.
- **The Gateway refuses the development flag on `0.0.0.0`.** Its data folder was made before development mode pinned it on `127.0.0.1`. Delete
  `.dev/gateway` and run `start`.
- **A tool says the console refused the forwarder's token.** Run `start`, which makes `.dev/console-token` again.
- **A tool says a certificate is not one of the development instance's.** The console or a server was made again. Run `start`, which writes the
  console's certificate again and joins the servers again.
- **The development MCP server has no token for the console.** `start` prints why, for example that `openssl` or `python3` is not on the PATH.
  Install the missing program and run `start` again.
