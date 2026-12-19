#!/usr/bin/env bash
# The development instance: the four services of the suite (the console, the Workspace, the Runner, the Gateway) built and run from this checkout.
#
# Usage: scripts/dev-instance.sh prepare|start|stop|status [console|workspace|runner|gateway ...]
#        scripts/dev-instance.sh restart console|workspace|runner|gateway ...
#        scripts/dev-instance.sh approvals | approve <id> | deny <id>
#   prepare   installs the web packages and builds what the instance runs: the four services, or the ones named. The console brings its web app
#             (Shared/web/console/dist), the Gateway and the Workspace the DuckDB engine their builds copy (scripts/fetch-duckdb.sh). Each build runs through
#             scripts/build-slot.sh, so it waits for a free slot when other builds run. A step is skipped when it finished after the last change to its
#             inputs, and a prepare with nothing to do prints nothing. A failed step ends its service's steps; the other services are still built,
#             and the exit code is 1.
#   start     prepares the services, then starts each one that is not running, console first, as a process of its own from its build output
#             (`server run`). Its data folder is under .dev/ (.dev/server, .dev/gateway, .dev/runner, .dev/workspace): SQLite state, and the port the
#             service took from its block of the suite's ports and pinned in its settings. A service that has not joined this console joins it the way
#             an install does: `dbdatakit-console setup invite <service>` makes a single-use token, the service's own `pair --no-restart` writes the join request (the token piped to it),
#             and the service joins at its start; the console is started for that when it is not running. start waits until each service answers its
#             `health check`; a service that stops on the way is reported with its startup-failure file. A start with nothing to do prints nothing; a
#             running service whose build is newer than its process is named, with the restart that serves the new build.
#   stop      stops the services, or the ones named (the Workspace first, the console last), each with the processes it started.
#   status    one line per service: running, with its process and address, or stopped. The exit code is 0 when every service named runs, 1 otherwise.
#   restart   prepares the services named, then stops and starts each of them, and only them.
#   approvals lists the steps that wait for the development administrator, the agents' steps of the console's Approvals page: those of the
#             console's inbox and those of the Gateway's mcp inbox, read through the console's relay. One block per step, with its id, the operation
#             and the server it runs on, and what it does.
#   approve   answers one step yes as the development administrator (a person), and says whether it ran; deny answers it no, and it never runs.
#             A Gateway step is answered through the console's relay, as the Approvals page answers it. Both send no credentials, which the console
#             in development mode takes as that person at its screen; never the MCP client's token (.dev/console-token) or a Gateway token.
#             A session runs approve only when the person names the id in the chat.
#
# The preview: when start starts the console it prints a line `dev-instance: preview: port <port> ...`, the port a session reports as its preview, so
# the console's web app shows in the harness's preview pane. The console's public address (its `--public-url`: the address passkeys, invitation and
# setup links are made from) is DBDATAKIT_DEV_PUBLIC_URL when it is set, the https address the preview opens; unset, it is the address the console
# listens on. A running console started with another public address is named, with the restart that applies the new one.
#
# Each service runs with the development flag (`server run --development`): every request without credentials is the development administrator, so
# neither a browser nor an agent signs in. The Gateway writes that person's personal access token at its start; start copies it to .dev/token (readable
# by its owner only), the token an agent sends to the Gateway's mcp module.
#
# start also makes what the development MCP forwarder (scripts/dev-mcp.py) signs in to the console with: .dev/console-token, a token of the
# development administrator's MCP client, and .dev/run/console.sha256, the console's certificate it trusts. And what the development Gateway MCP
# proxy (scripts/dev-gateway-mcp.py) signs in to the Gateway's mcp module with, as an end user: .dev/gateway-end-user-token, a token of the Gateway's
# service account development-end-user (roles viewer and author).
#
# The services' output is in .dev/run/<service>.log, their logs and startup-failure files under .dev/logs.
#
# A step's inputs are the files git sees under its paths (tracked, or untracked and not ignored), so outputs such as bin, obj, node_modules and dist
# never count. A step is up to date when its output exists, no input changed after the step started, and the list of inputs is the one it saw then (a
# deleted or renamed file changes the list). Its stamp, under .dev/prepare/ (gitignored), is written when the step starts and kept when it succeeds,
# so a file edited while the step ran makes the next prepare run it again.
set -u
set -f   # input paths are git pathspecs, never shell globs

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
STAMPS="$ROOT/.dev/prepare"
SLOT="$ROOT/scripts/build-slot.sh"
TFM=net10.0   # TargetFramework of the root Directory.Build.props

RUN="$ROOT/.dev/run"
LOGS="$ROOT/.dev/logs"
# How long a service may take to start, in seconds.
START_SECONDS="${DBDATAKIT_DEV_START_SECONDS:-180}"

usage() {
  echo "usage: scripts/dev-instance.sh prepare|start|stop|status [console|workspace|runner|gateway ...]" >&2
  echo "       scripts/dev-instance.sh restart console|workspace|runner|gateway ..." >&2
  echo "       scripts/dev-instance.sh approvals | approve <id> | deny <id>" >&2
  exit 2
}

# The services in their start order (SuiteServices.StartOrder: the console first, since the others join it).
ALL="console gateway runner workspace"

# The service's project folder, its program's assembly name and its product folder.
service() {
  case "$1" in
    console)   echo "DbDataKit/src/DbDataKit.Server dbdatakit-console DbDataKit" ;;
    workspace) echo "DbDataWorkspace/src/DbDataWorkspace.Server dbdatakit-workspace DbDataWorkspace" ;;
    runner)    echo "DbDataRunner/src/DbDataRunner.Server dbdatakit-runner DbDataRunner" ;;
    gateway)   echo "DbDataGateway/src/DbDataGateway.Server dbdatakit-gateway DbDataGateway" ;;
    *) return 1 ;;
  esac
}

if git -C "$ROOT" rev-parse --is-inside-work-tree >/dev/null 2>&1; then in_git=true; else in_git=false; fi

inputs() { # pathspec... -> the input files, NUL-separated
  git -C "$ROOT" ls-files -z --cached --others --exclude-standard -- "$@"
}

fingerprint() { # pathspec... -> a checksum of the list of inputs; a file deleted but still in the index is listed a second time, so it counts
  { inputs "$@"; git -C "$ROOT" ls-files -z --deleted -- "$@"; } | cksum
}

up_to_date() { # stamp output pathspec...
  local stamp=$1 output=$2 newer
  shift 2
  [ "$in_git" = true ] && [ -e "$ROOT/$output" ] && [ -f "$stamp" ] || return 1
  [ "$(fingerprint "$@")" = "$(cat "$stamp")" ] || return 1
  newer="$(cd "$ROOT" && inputs "$@" | xargs -0 sh -c 'find "$@" -prune -newer "$0" -print 2>/dev/null' "$stamp" | head -n 1)"
  [ -z "$newer" ]
}

step() { # name output "pathspec..." -- command...
  local name=$1 output=$2 paths=$3 stamp rc started
  shift 4
  stamp="$STAMPS/$name"
  # shellcheck disable=SC2086  # the pathspecs are split on purpose
  if up_to_date "$stamp" "$output" $paths; then return 0; fi
  echo "dev-instance: $name"
  mkdir -p "$STAMPS"
  # shellcheck disable=SC2086
  fingerprint $paths > "$stamp.new"
  started=$SECONDS
  if "$@" 9>&-; then   # the build does not hold the prepare lock
    mv -f "$stamp.new" "$stamp"
    echo "dev-instance: $name done ($(( SECONDS - started )) s)"
  else
    rc=$?
    rm -f "$stamp.new"
    echo "dev-instance: $name failed (exit $rc)" >&2
    return "$rc"
  fi
}

in_web() { (cd "$ROOT/Shared/web" && "$@"); }

prepare_service() { # service
  local project assembly product
  read -r project assembly product <<EOF
$(service "$1")
EOF
  if [ "$1" = console ]; then
    step web-install Shared/web/node_modules "Shared/web/package.json Shared/web/package-lock.json Shared/web/*/package.json" -- \
      env DBDATAKIT_BUILD_POOL=node "$SLOT" "$ROOT/scripts/web-install.sh" || return
    step web-console Shared/web/console/dist/index.html "Shared/web" -- \
      in_web env DBDATAKIT_BUILD_POOL=node "$SLOT" npm run build -w @dbdatakit/console || return
  fi
  if [ "$1" = gateway ] || [ "$1" = workspace ]; then
    # The Gateway's and the Workspace's builds copy the DuckDB engine of duckdb.pin into their output and stop when it is missing. A download, not a
    # build: it does not take a build slot.
    step duckdb .duckdb "duckdb.pin" -- "$ROOT/scripts/fetch-duckdb.sh" || return
  fi
  # A service's project references reach only its own product's src and Shared/src; the root files are the build settings and the pins that
  # libraries embed.
  step "$1" "$project/bin/Debug/$TFM/$assembly.dll" \
    "Shared/src $product/src $product/Directory.Build.props $product/Directory.Build.targets $product/Directory.Packages.props $product/global.json Directory.Build.props Directory.Packages.props global.json :(glob)*.pin" -- \
    env MSBUILDDISABLENODEREUSE=1 DBDATAKIT_TEST_SKIP_JDBC=true \
      "$SLOT" dotnet build "$ROOT/$project/$(basename "$project").csproj" -p:UseSharedCompilation=false -nologo -v:quiet
}

prepare() {
  local s lock failed
  [ $# -gt 0 ] || set -- console workspace runner gateway
  for s in "$@"; do service "$s" >/dev/null || usage; done
  mkdir -p "$ROOT/.dev"
  # One prepare at a time per checkout: two would build the same obj folders at once.
  lock="$ROOT/.dev/prepare.lock"
  exec 9>"$lock"
  if ! flock -n 9; then
    echo "dev-instance: waiting for another prepare of this checkout"
    flock 9
  fi
  # A failed step ends its service's steps; the other services are still built, and the exit code says something failed.
  failed=""
  for s in "$@"; do prepare_service "$s" || failed="$failed $s"; done
  if [ -n "$failed" ]; then
    echo "dev-instance: prepare failed for:$failed" >&2
    exit 1
  fi
}

# The service's data folder under .dev/ (its folder name in SuiteServices, so its logs and startup-failure file go to .dev/logs, beside it), its
# settings file in that folder (SuiteService.SettingsFile) and its word in `dbdatakit-console setup invite`.
data() {
  case "$1" in
    console)   echo "server settings.yaml -" ;;
    gateway)   echo "gateway config/server.yaml gateway" ;;
    runner)    echo "runner server.yaml runner" ;;
    workspace) echo "workspace server.yaml workspace" ;;
  esac
}

dll_of() { # service -> the program prepare built
  local project assembly product
  read -r project assembly product <<EOF
$(service "$1")
EOF
  echo "$ROOT/$project/bin/Debug/$TFM/$assembly.dll"
}

program_of() { basename "$(dll_of "$1")" .dll; }

folder_of() { local folder settings word; read -r folder settings word <<EOF
$(data "$1")
EOF
  echo "$ROOT/.dev/$folder"; }

settings_of() { local folder settings word; read -r folder settings word <<EOF
$(data "$1")
EOF
  echo "$ROOT/.dev/$folder/$settings"; }

word_of() { local folder settings word; read -r folder settings word <<EOF
$(data "$1")
EOF
  echo "$word"; }

run_program() { local s=$1; shift; dotnet "$(dll_of "$s")" "$@"; }

# The startup-failure file of a service: in the shared logs folder on Windows, in the service's own folder of it elsewhere (SuiteService.FailureFileIn).
failure_file() {
  local program; program="$(program_of "$1")"
  if [ -f "$LOGS/startup-failure-$program.txt" ]; then echo "$LOGS/startup-failure-$program.txt"; else echo "$LOGS/$program/startup-failure-$program.txt"; fi
}

pid_of() { # service -> the process of its running server; fails when there is none (a pid file whose process ended, or is another program now)
  local pid
  [ -f "$RUN/$1.pid" ] || return 1
  pid="$(cat "$RUN/$1.pid")"
  [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null || return 1
  ps -p "$pid" -o args= 2>/dev/null | grep -qF "$(dll_of "$1")" || return 1
  echo "$pid"
}

address_of() { # service -> the address its settings file pins (the first of a list), or nothing; for the Gateway its public listener's
  local file key=listen; file="$(settings_of "$1")"
  [ -f "$file" ] || return 0
  [ "$1" = gateway ] && key=public.listen
  awk -v key="$key" '
    /^[^[:space:]#]/ { section = $1; sub(/:.*/, "", section) }
    { line = $0; sub(/^[[:space:]]+/, "", line) }
    line ~ /^listen:/ && ((key == "listen" && $0 ~ /^listen:/) || (key == section ".listen" && $0 ~ /^[[:space:]]/)) {
      sub(/^listen:[[:space:]]*/, "", line); gsub(/[]["'"'"']/, "", line); sub(/^[[:space:]]+/, "", line); sub(/[,[:space:]].*/, "", line); print line; exit
    }' "$file"
}

# The console's certificate as a checksum. A service joined a console with that certificate; when the console's folder is made again (a new
# certificate), the service joins the new console.
console_mark() {
  [ -f "$ROOT/.dev/server/tls.pfx" ] && cksum < "$ROOT/.dev/server/tls.pfx"
}

joined() { # service -> whether it joined the console of .dev/server
  [ "$1" = console ] && return 0
  [ -f "$RUN/$1.joined" ] && [ -f "$(settings_of "$1")" ] && [ "$(cat "$RUN/$1.joined")" = "$(console_mark)" ]
}

report_failure() { # service: why its start failed, from its startup-failure file or, when it wrote none, the end of its output
  local file; file="$(failure_file "$1")"
  echo "dev-instance: $1 did not start" >&2
  if [ -f "$file" ]; then
    echo "--- $file" >&2
    cat "$file" >&2
  else
    echo "--- it wrote no startup-failure file ($file); the end of its output, $RUN/$1.log:" >&2
    tail -n 30 "$RUN/$1.log" >&2 2>/dev/null
  fi
}

wait_ready() { # service pid: waits until the service answers its health check and has used its join request; fails when its process ends first
  local s=$1 pid=$2 until=$(( SECONDS + START_SECONDS )) request
  request="$(folder_of "$s")/join-request.yaml"
  while [ "$SECONDS" -lt "$until" ]; do
    if ! kill -0 "$pid" 2>/dev/null; then report_failure "$s"; return 1; fi
    # A first start writes its address to the settings file once it listens; before that `health check` asks the service's default port, where
    # another instance on this machine may answer. The join is the last step of a start, after the listeners answer: the service deletes its
    # join request once it joined.
    if [ -n "$(address_of "$s")" ] && [ ! -f "$request" ] && run_program "$s" health check --repo "$(folder_of "$s")" >/dev/null 2>&1; then return 0; fi
    sleep 0.5
  done
  if [ -f "$request" ]; then
    echo "dev-instance: $s has not joined the console within $START_SECONDS s (DBDATAKIT_DEV_START_SECONDS): its join request is still in $(folder_of "$s"); it still runs as process $pid, its output is in $RUN/$s.log" >&2
  else
    echo "dev-instance: $s did not answer its health check within $START_SECONDS s (DBDATAKIT_DEV_START_SECONDS); it still runs as process $pid, its output is in $RUN/$s.log" >&2
  fi
  return 1
}

pair() { # service: a single-use token from the console and the service's own pair command, as a server is joined to the console on its machine
  local s=$1 out command token
  if ! out="$(run_program console setup invite "$(word_of "$s")" --repo "$(folder_of console)" 2>&1)"; then
    echo "dev-instance: the console made no join token for $s:" >&2
    echo "$out" >&2
    return 1
  fi
  # The command setup invite prints: `<program> pair --host <console> --token - --console-thumbprint sha256:<hex>`, run with the build's program,
  # and the token it reads on standard input, on a line of its own.
  command="$(printf '%s\n' "$out" | sed -n "s/^[[:space:]]*$(program_of "$s") \(pair --host .*\)\$/\1/p" | head -n 1)"
  token="$(printf '%s\n' "$out" | sed -n 's/^It asks for the token; type or paste: \([^ ]*\)$/\1/p' | head -n 1)"
  if [ -z "$command" ] || [ -z "$token" ]; then
    echo "dev-instance: setup invite printed no pair command for $s:" >&2
    echo "$out" >&2
    return 1
  fi
  mkdir -p -m 700 "$(folder_of "$s")"
  # shellcheck disable=SC2086  # the command's words hold no spaces
  # --no-restart: an installed service of the same program on this machine is left running; this one joins at the start below
  if ! out="$(printf '%s\n' "$token" | run_program "$s" $command --repo "$(folder_of "$s")" --no-restart 2>&1)"; then
    echo "dev-instance: the pair command of $s failed:" >&2
    echo "$out" >&2
    return 1
  fi
}

# The console's public address: the address the preview opens, or nothing (the address it listens on). It holds no spaces: it is one argument.
PUBLIC_URL="${DBDATAKIT_DEV_PUBLIC_URL:-}"

run_args() { # service -> the arguments of its `server run`; --development makes every request without credentials the development administrator
  case "$1" in
    console) echo "server run --repo $(folder_of console) --web-root $ROOT/Shared/web/console/dist${PUBLIC_URL:+ --public-url $PUBLIC_URL} --development" ;;
    # the Gateway serves Flight SQL and the mcp module, which an agent of the session reaches with .dev/token
    gateway) echo "server run --repo $(folder_of gateway) --Gateway:Modules:0=flightsql --Gateway:Modules:1=mcp --development" ;;
    *) echo "server run --repo $(folder_of "$1") --development" ;;
  esac
}

# The token an agent sends to the Gateway's mcp module: the development administrator's personal access token, which the Gateway writes to its data
# folder at each start in development mode. A copy readable by its owner only.
TOKEN="$ROOT/.dev/token"

copy_token() {
  local from; from="$(folder_of gateway)/development-token"
  if [ ! -s "$from" ]; then
    echo "dev-instance: the gateway wrote no development token ($from)" >&2
    return 1
  fi
  (umask 077 && rm -f "$TOKEN" && cp "$from" "$TOKEN")
}

preview_line() { # the console's port, for the session to report as its preview port
  local address port
  address="$(address_of console)"
  port="${address##*:}"
  port="${port%%/*}"
  echo "dev-instance: preview: port $port (the console, $address${PUBLIC_URL:+; its public address is $PUBLIC_URL})"
}

# The development MCP forwarder (scripts/dev-mcp.py, in .mcp.json) signs in to the console's MCP endpoint with a token of an MCP client of the
# development administrator, .dev/console-token, and trusts the console's certificate by its SHA-256, .dev/run/console.sha256. start makes both while
# the console runs; with both current it prints nothing.
console_mcp() {
  local out
  if ! command -v python3 >/dev/null 2>&1; then
    echo "dev-instance: python3 is not on the PATH, so the development MCP forwarder has no token for the console (.dev/console-token)" >&2
    return 0
  fi
  if ! out="$(python3 -I "$ROOT/scripts/dev-mcp.py" --console-token 2>&1)"; then
    echo "dev-instance: the development MCP forwarder has no token for the console:" >&2
    echo "$out" >&2
  elif [ -n "$out" ]; then
    echo "$out"
  fi
}

# The development Gateway MCP proxy (scripts/dev-gateway-mcp.py, in .mcp.json) signs in to the Gateway's mcp module as an end user with
# .dev/gateway-end-user-token, which it makes with the Gateway's own `identity` commands. start makes sure of it while the Gateway runs; with the
# token current it prints nothing.
gateway_mcp() {
  local out
  if ! command -v python3 >/dev/null 2>&1; then
    echo "dev-instance: python3 is not on the PATH, so the development Gateway MCP proxy has no end user's token (.dev/gateway-end-user-token)" >&2
    return 0
  fi
  if ! out="$(python3 -I "$ROOT/scripts/dev-gateway-mcp.py" --end-user-token dotnet "$(dll_of gateway)" 2>&1)"; then
    echo "dev-instance: the development Gateway MCP proxy has no end user's token:" >&2
    echo "$out" >&2
  elif [ -n "$out" ]; then
    echo "$out"
  fi
}

# ---- The state: PostgreSQL
#
# Each service keeps its state in one PostgreSQL database of this checkout, dbdatakit_dev_<checksum of the checkout's path> (two checkouts on one
# machine never share one), with a login of its own, <database>_<service>, the way an install puts a suite in one database (docs/state-logins.md):
# the service's own `state init --topology install --login <login> --admin-connection env:DBDATAKIT_DEV_STATE_ADMIN --apply` makes its schemas
# (dbdatakit_console_<module>, dbdatakit_gateway_main_<module>, ...) as the administrator, applies its modules and grants the login its rights. It
# runs again when the service's build is newer than its last run, so the administrator, who owns the tables, applies a new build's migrations.
#
# The administrator's connection is DBDATAKIT_TEST_POSTGRES, the PostgreSQL of the state suites: testenv's (`testenv/testenv.sh up postgres`, then
# `eval "$(testenv/testenv.sh env dbdatakit)"`), or in a cloud session the machine's, which the session-start hook starts. A cloud session whose
# shell did not get the variable uses the hook's: the postgres role on localhost, its password in ~/.config/dbdatakit/postgres-password. The
# logins' password is .dev/state/password; the services read it from DBDATAKIT_DEV_STATE_PASSWORD (Password=env:DBDATAKIT_DEV_STATE_PASSWORD in
# their connection strings), which this script sets for everything it runs. psql, the PostgreSQL client, makes the database and the logins.

STATE="$ROOT/.dev/state"
DATABASE="dbdatakit_dev_$(printf '%s' "$ROOT" | cksum | cut -d ' ' -f 1)"
HOOK_PASSWORD="${XDG_CONFIG_HOME:-$HOME/.config}/dbdatakit/postgres-password"
# The settings files say where each service's state is; an install-wide or service variable would win over them.
unset DBDATAKIT_STATE_ENGINE DBDATAKIT_STATE_CONNECTION
for v in SERVER GATEWAY RUNNER WORKSPACE IDENTITY; do unset "DBDATAKIT_STATE_${v}_ENGINE" "DBDATAKIT_STATE_${v}_CONNECTION"; done

login_of() { echo "${DATABASE}_$1"; }

# The start of the names of a service's schemas (the default login's name, docs/state-logins.md): what a new data folder of the service drops.
schemas_of() {
  case "$1" in
    console) echo dbdatakit_console_ ;;
    *) echo "dbdatakit_$1_main_" ;;
  esac
}

admin_part() { # key... -> the value of the first of these keys (lower case, no spaces) in the administrator's connection string
  printf '%s' "${DBDATAKIT_TEST_POSTGRES:-}" | awk -v keys="$*" 'BEGIN { RS = ";"; n = split(keys, k, " ") }
    { i = index($0, "="); if (!i) next; key = tolower(substr($0, 1, i - 1)); gsub(/[[:space:]]/, "", key)
      v = substr($0, i + 1); sub(/^[[:space:]]+/, "", v); sub(/[[:space:]]+$/, "", v); gsub(/^"|"$/, "", v)
      for (j = 1; j <= n; j++) if (key == k[j] && !(j in found)) found[j] = v }
    END { for (j = 1; j <= n; j++) if (j in found) { print found[j]; exit } }'
}

ssl_mode() { # the administrator's SSL Mode in libpq's words (verify-full), or nothing
  admin_part sslmode | tr 'A-Z' 'a-z' | sed 's/^verify\(ca\|full\)$/verify-\1/'
}

admin_psql() { # database: runs the SQL on standard input as the administrator
  local vars=() value
  value="$(admin_part host server)" && [ -z "$value" ] || vars+=("PGHOST=$value")
  value="$(admin_part port)" && [ -z "$value" ] || vars+=("PGPORT=$value")
  value="$(admin_part username userid user uid)" && [ -z "$value" ] || vars+=("PGUSER=$value")
  value="$(admin_part password pwd)" && [ -z "$value" ] || vars+=("PGPASSWORD=$value")
  value="$(ssl_mode)" && [ -z "$value" ] || vars+=("PGSSLMODE=$value")
  env "${vars[@]}" PGCONNECT_TIMEOUT=5 psql -X -q -At -w -v ON_ERROR_STOP=1 -d "${1:-postgres}"
}

no_postgres() { # reason: why the instance has no PostgreSQL, and how to start one
  echo "dev-instance: the development instance keeps its state in PostgreSQL, and $1. Nothing was started." >&2
  echo "  In a cloud session the session-start hook starts the machine's PostgreSQL (its log: .dev/postgres.log); start it again with" >&2
  echo "  CLAUDE_CODE_REMOTE=true DBDATAKIT_DEV_PREPARE_ON_START=0 scripts/session-start.sh" >&2
  echo "  On your own machine: testenv/testenv.sh up postgres, then eval \"\$(testenv/testenv.sh env dbdatakit)\" in the shell that runs $(basename "$0")," >&2
  echo "  or set DBDATAKIT_TEST_POSTGRES to the connection string of a PostgreSQL role that may create roles and databases." >&2
  return 1
}

postgres_ready() { # the administrator's connection answers; fails saying how to start a PostgreSQL
  local out port
  if [ -z "${DBDATAKIT_TEST_POSTGRES:-}" ] && [ "${CLAUDE_CODE_REMOTE:-}" = true ] && [ -s "$HOOK_PASSWORD" ]; then
    port="$(pg_lsclusters --no-header 2>/dev/null | awk 'NR == 1 { print $3 }')"
    export DBDATAKIT_TEST_POSTGRES="Host=localhost;Port=${port:-5432};Username=postgres;Password=$(cat "$HOOK_PASSWORD");Database=postgres"
  fi
  [ -n "${DBDATAKIT_TEST_POSTGRES:-}" ] || { no_postgres "DBDATAKIT_TEST_POSTGRES is not set"; return 1; }
  command -v psql >/dev/null 2>&1 || { no_postgres "psql, the PostgreSQL client, is not on the PATH (on Debian and Ubuntu: apt-get install postgresql-client)"; return 1; }
  if ! out="$(echo 'select 1;' | admin_psql "$(admin_part database db)" 2>&1)"; then
    no_postgres "the PostgreSQL of DBDATAKIT_TEST_POSTGRES ($(admin_part host server):$(admin_part port)) does not answer: $(printf '%s' "$out" | head -n 1)"
    return 1
  fi
}

use_password() { # makes the logins' password when there is none, and sets it for everything this script runs
  if [ ! -s "$STATE/password" ]; then
    (umask 077 && mkdir -p "$STATE" && od -An -tx1 -N16 /dev/urandom | tr -d ' \n' > "$STATE/password") || return 1
  fi
  DBDATAKIT_DEV_STATE_PASSWORD="$(cat "$STATE/password")"
  export DBDATAKIT_DEV_STATE_PASSWORD
}

prepare_database() { # makes the database and the four logins (again with the password of .dev/state/password)
  local s out
  use_password || return 1
  use_admin_connection
  if ! out="$( {
      echo "SELECT 'CREATE DATABASE $DATABASE' WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = '$DATABASE') \\gexec"
      for s in $ALL; do
        echo "DO \$\$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '$(login_of "$s")') THEN CREATE ROLE $(login_of "$s") LOGIN; END IF; END \$\$;"
        echo "ALTER ROLE $(login_of "$s") LOGIN PASSWORD '$DBDATAKIT_DEV_STATE_PASSWORD';"
        echo "GRANT CONNECT ON DATABASE $DATABASE TO $(login_of "$s");"
      done
    } | admin_psql "$(admin_part database db)" 2>&1)"; then
    echo "dev-instance: the database $DATABASE and its logins could not be made on the PostgreSQL of DBDATAKIT_TEST_POSTGRES:" >&2
    echo "$out" >&2
    return 1
  fi
}

# The administrator's connection to this checkout's database, for `state init --apply`: it makes the schemas and applies the modules where it
# connects, so DBDATAKIT_TEST_POSTGRES with its Database replaced.
use_admin_connection() {
  DBDATAKIT_DEV_STATE_ADMIN="$(printf '%s' "$DBDATAKIT_TEST_POSTGRES" | awk 'BEGIN { RS = ";"; ORS = "" }
    { key = tolower(substr($0, 1, index($0, "=") - 1)); gsub(/[[:space:]]/, "", key); if (key != "database" && key != "db" && $0 != "") print $0 ";" }')Database=$DATABASE"
  export DBDATAKIT_DEV_STATE_ADMIN
}

connection_of() { # service -> its state connection string
  local mode host port; mode="$(ssl_mode)"
  host="$(admin_part host server)"; port="$(admin_part port)"
  echo "Host=${host:-localhost};Port=${port:-5432};Database=$DATABASE;Username=$(login_of "$1")${mode:+;SSL Mode=$mode};Password=env:DBDATAKIT_DEV_STATE_PASSWORD"
}

state_init() { # service: puts its state in the database, when its folder is new, its connection changed or its build is newer than the last run
  local s=$1 connection marker out first=""
  connection="$(connection_of "$s")"
  marker="$RUN/$s.state"
  if [ -f "$(settings_of "$s")" ] && [ "$(cat "$marker" 2>/dev/null)" = "$connection" ] && ! [ "$(dll_of "$s")" -nt "$marker" ]; then return 0; fi
  [ -f "$marker" ] && [ -f "$(settings_of "$s")" ] || first=yes   # a new data folder, or the first run of this script
  if [ ! -f "$(settings_of "$s")" ]; then
    # a new data folder is a new service: the schemas an earlier folder left in the database go
    if ! out="$(echo "DO \$\$ DECLARE s text; BEGIN FOR s IN SELECT nspname FROM pg_namespace WHERE starts_with(nspname, '$(schemas_of "$s")') LOOP EXECUTE format('DROP SCHEMA %I CASCADE', s); END LOOP; END \$\$;" \
        | admin_psql "$DATABASE" 2>&1)"; then
      echo "dev-instance: the earlier schemas of $s could not be dropped from $DATABASE:" >&2
      echo "$out" >&2
      return 1
    fi
  fi
  mkdir -p -m 700 "$(folder_of "$s")"
  if ! out="$(run_program "$s" state init --topology install --engine postgres --connection "$connection" --login "$(login_of "$s")" \
      --admin-connection env:DBDATAKIT_DEV_STATE_ADMIN --apply --repo "$(folder_of "$s")" 2>&1)"; then
    echo "dev-instance: $s's state could not be put in PostgreSQL (state init):" >&2
    echo "$out" >&2
    if printf '%s' "$out" | grep -q "already holds data"; then
      echo "dev-instance: $(folder_of "$s") holds a state from before (SQLite); delete that folder and run start again to make $s anew on PostgreSQL" >&2
    fi
    return 1
  fi
  echo "$connection" > "$marker"
  [ -z "$first" ] || echo "dev-instance: $s keeps its state in PostgreSQL: database $DATABASE, login $(login_of "$s")"
}

start_service() { # service: starts it unless it runs, and waits until it answers
  local s=$1 pid mark="" args
  if pid="$(pid_of "$s")"; then
    if [ "$(dll_of "$s")" -nt "$RUN/$s.pid" ]; then
      echo "dev-instance: $s runs an older build than the one prepared; scripts/dev-instance.sh restart $s serves the new one"
    fi
    if [ "$s" = console ] && [ "$(cat "$RUN/console.public" 2>/dev/null)" != "$PUBLIC_URL" ]; then
      echo "dev-instance: the console runs with another public address than DBDATAKIT_DEV_PUBLIC_URL (${PUBLIC_URL:-none}); scripts/dev-instance.sh restart console applies it"
    fi
    return 0
  fi
  state_init "$s" || return 1
  if ! joined "$s"; then
    mark="$(console_mark)"
    pair "$s" || return 1
  fi
  mkdir -p -m 700 "$(folder_of "$s")"
  args="$(run_args "$s")"
  echo "dev-instance: starting $s"
  # The server runs in a process group of its own, so stop also ends what it started (a Runner's tasks, a Workspace's builds); it does not keep the
  # prepare lock's descriptor.
  # shellcheck disable=SC2086  # the arguments are split on purpose
  if command -v setsid >/dev/null 2>&1; then
    (cd "$ROOT" && exec setsid dotnet "$(dll_of "$s")" $args < /dev/null > "$RUN/$s.log" 2>&1 9>&-) &
  else
    (cd "$ROOT" && exec dotnet "$(dll_of "$s")" $args < /dev/null > "$RUN/$s.log" 2>&1 9>&-) &
  fi
  pid=$!
  echo "$pid" > "$RUN/$s.pid"
  wait_ready "$s" "$pid" || return 1
  [ -z "$mark" ] || echo "$mark" > "$RUN/$s.joined"
  echo "dev-instance: $s is on $(address_of "$s")"
  if [ "$s" = console ]; then
    printf '%s\n' "$PUBLIC_URL" > "$RUN/console.public"
    preview_line
  fi
  if [ "$s" = gateway ]; then copy_token || return 1; fi
}

stop_service() { # service: ends its process group and waits for it
  local s=$1 pid i
  if ! pid="$(pid_of "$s")"; then
    rm -f "${RUN:?}/${s:?}.pid"
    return 0
  fi
  echo "dev-instance: stopping $s"
  kill -TERM -- "-$pid" 2>/dev/null || kill -TERM "$pid" 2>/dev/null
  for i in $(seq 1 150); do
    kill -0 "$pid" 2>/dev/null || break
    sleep 0.2
  done
  if kill -0 "$pid" 2>/dev/null; then
    echo "dev-instance: $s did not stop within 30 s; killing it" >&2
    kill -KILL -- "-$pid" 2>/dev/null || kill -KILL "$pid" 2>/dev/null
  fi
  rm -f "${RUN:?}/${s:?}.pid"
}

in_order() { # service... -> the services named, in start order, each once
  local s n
  for s in $ALL; do
    for n in "$@"; do
      if [ "$n" = "$s" ]; then echo "$s"; break; fi
    done
  done
}

reversed() { local out="" s; for s in "$@"; do out="$s $out"; done; echo "$out"; }

check_names() { local s; for s in "$@"; do service "$s" >/dev/null || usage; done; }

named() { # service... -> the services named, or all four, in start order
  # shellcheck disable=SC2086
  if [ $# -gt 0 ]; then in_order "$@"; else in_order $ALL; fi
}

start() {
  local services s failed="" to_start
  check_names "$@"
  services="$(named "$@")"
  # a service that has to join needs the console running
  for s in $services; do
    if ! pid_of "$s" >/dev/null && ! joined "$s"; then
      # shellcheck disable=SC2086
      services="$(in_order console $services)"
      break
    fi
  done
  # a service to start needs its state database: without a PostgreSQL that answers, nothing is built or started
  to_start=""
  for s in $services; do pid_of "$s" >/dev/null || to_start="$to_start $s"; done
  if [ -n "$to_start" ]; then postgres_ready || exit 1; fi
  # shellcheck disable=SC2086
  if ! (prepare $services); then
    echo "dev-instance: nothing was started, since prepare failed" >&2
    exit 1
  fi
  mkdir -p "$RUN"
  if [ -n "$to_start" ]; then
    prepare_database || exit 1
  elif [ -s "$STATE/password" ]; then
    use_password   # the Gateway's own commands below open its state
  fi
  for s in $services; do
    if ! start_service "$s"; then
      failed="$failed $s"
      # the others join the console: without it they are not started
      [ "$s" = console ] && break
    fi
  done
  if pid_of console >/dev/null; then console_mcp; fi
  if pid_of gateway >/dev/null; then gateway_mcp; fi
  if [ -n "$failed" ]; then
    echo "dev-instance: start failed for:$failed" >&2
    exit 1
  fi
}

stop() {
  local s services
  check_names "$@"
  services="$(named "$@")"
  # shellcheck disable=SC2086
  for s in $(reversed $services); do stop_service "$s"; done
}

status() {
  local s pid rc=0
  check_names "$@"
  for s in $(named "$@"); do
    if pid="$(pid_of "$s")"; then
      printf '%-10s running, process %s, %s\n' "$s" "$pid" "$(address_of "$s")"
    else
      printf '%-10s stopped\n' "$s"
      rc=1
    fi
  done
  exit $rc
}

restart() {
  local s services
  [ $# -gt 0 ] || usage
  check_names "$@"
  services="$(named "$@")"
  # shellcheck disable=SC2086
  if ! (prepare $services); then
    echo "dev-instance: nothing was restarted, since prepare failed" >&2
    exit 1
  fi
  # shellcheck disable=SC2086
  for s in $(reversed $services); do stop_service "$s"; done
  # shellcheck disable=SC2086
  start $services
}

# The steps that wait for the development administrator, and the answer to one: scripts/dev-mcp.py reads the console as that person, with the
# console's certificate pinned the way its forwarder pins it.
inbox() { # --approvals | --approve <id> | --deny <id>
  if ! command -v python3 >/dev/null 2>&1; then
    echo "dev-instance: python3 is not on the PATH; the inbox is read with scripts/dev-mcp.py" >&2
    exit 1
  fi
  exec python3 -I "$ROOT/scripts/dev-mcp.py" "$@"
}

[ $# -gt 0 ] || usage
command=$1
shift
case "$command" in
  prepare) prepare "$@" ;;
  start) start "$@" ;;
  stop) stop "$@" ;;
  status) status "$@" ;;
  restart) restart "$@" ;;
  approvals) [ $# -eq 0 ] || usage; inbox --approvals ;;
  approve|deny) [ $# -eq 1 ] || usage; inbox "--$command" "$1" ;;
  *) usage ;;
esac
