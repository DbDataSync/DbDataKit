#!/usr/bin/env bash
# The SessionStart hook of Claude Code (.claude/settings.json): starts `scripts/dev-instance.sh prepare` in the background and returns at once, so a
# session finds the development instance built a few minutes later without having waited for it.
#
# Usage: scripts/session-start.sh         the hook: starts the background run, prints one line for the session and exits 0
#        scripts/session-start.sh --run   the background run: prepare, its output in .dev/prepare.log
#
# It runs in a Claude Code cloud session only (the harness sets CLAUDE_CODE_REMOTE=true there). DBDATAKIT_DEV_PREPARE_ON_START=1 runs it on any
# machine, DBDATAKIT_DEV_PREPARE_ON_START=0 never.
#
# In a cloud session it also removes the IKVM packages from the NuGet cache (`${NUGET_PACKAGES:-~/.nuget/packages}/ikvm*`, about 4 GB): they are
# the runtime of the JDBC test projects, which no build in a session builds (scripts/build-slot.sh sets DBDATAKIT_TEST_SKIP_JDBC=true), and a JDBC
# build downloads them again. It says how much it freed. DBDATAKIT_KEEP_IKVM=true keeps them, for a session that builds JDBC on purpose. The folders
# are renamed out of the cache at once and deleted in the background, so the hook does not wait for the disk.
#
# In a cloud session it also starts the machine's PostgreSQL cluster in the background (pg_ctlcluster, as root; the first cluster pg_lsclusters
# lists), where the development instance keeps its state, and writes DBDATAKIT_TEST_POSTGRES (and _HOST, _PORT, _USER, _PASSWORD, _DB) to the
# session's environment file (CLAUDE_ENV_FILE): the postgres role on localhost, with the password in ~/.config/dbdatakit/postgres-password (made
# once, readable by its owner only), which the background run sets on the role. It does so also with DBDATAKIT_DEV_PREPARE_ON_START=0, since the
# state suites use it too. A machine with no cluster gets neither.
#
# It never fails a session: every path exits 0, and a failed prepare shows only in its log. The hook does not wait for prepare: the run is detached
# (its own session, no terminal, standard streams away from the harness's pipes), so the harness sees the hook end as soon as it has started it.
# A resumed session runs prepare again, which skips each step whose inputs did not change. One background run at a time per checkout
# (.dev/session-start.lock): a second session start while one runs leaves it and its log alone. A prepare run by hand at the same time is serialised
# by prepare's own lock (.dev/prepare.lock).
set -u

ROOT="$(cd "$(dirname "$0")/.." && pwd)" || exit 0
DEV="$ROOT/.dev"

run() {
  trap '' HUP
  exec 8>"$DEV/session-start.lock" || exit 0
  flock -n 8 || exit 0   # an earlier session start's prepare still runs and writes the log
  exec >"$DEV/prepare.log" 2>&1 </dev/null
  echo "session-start: prepare started $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  "$ROOT/scripts/dev-instance.sh" prepare 8>&-   # the builds do not hold this lock
  rc=$?
  echo "session-start: prepare ended $(date -u +%Y-%m-%dT%H:%M:%SZ), exit $rc"
  exit 0
}

if [ "${1:-}" = "--run" ]; then
  run
fi

cluster_port() { pg_lsclusters --no-header 2>/dev/null | awk -v v="$1" -v c="$2" '$1 == v && $2 == c { print $3; exit }'; }

# The background start of the machine's PostgreSQL cluster (scripts/session-start.sh --postgres <version> <cluster> <password file>): starts the
# cluster when it is down, waits until it answers, and sets the postgres role's password to the one in the file, so the connection string the hook
# wrote for the session signs in. Its output goes to .dev/postgres.log.
start_cluster() {
  local version=$1 cluster=$2 file=$3 port i
  trap '' HUP
  exec 8>"$DEV/postgres.lock" || exit 0
  flock -n 8 || exit 0   # an earlier session start is still starting it
  exec >"$DEV/postgres.log" 2>&1 </dev/null
  echo "session-start: PostgreSQL $version/$cluster $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  if ! pg_lsclusters --no-header 2>/dev/null | awk -v v="$version" -v c="$cluster" '$1 == v && $2 == c { print $4 }' | grep -qx online; then
    pg_ctlcluster "$version" "$cluster" start || { echo "session-start: pg_ctlcluster $version $cluster start failed"; exit 0; }
  fi
  port="$(cluster_port "$version" "$cluster")"
  for i in $(seq 1 30); do
    su postgres -c "psql -X -q -At -p $port -c 'select 1'" >/dev/null 2>&1 && break
    sleep 0.5
  done
  # the password goes to psql on standard input, never on a command line
  if printf "ALTER ROLE postgres PASSWORD '%s';\n" "$(cat "$file")" | su postgres -c "psql -X -q -v ON_ERROR_STOP=1 -p $port"; then
    echo "session-start: PostgreSQL $version/$cluster answers on port $port; the postgres role's password is the one in $file"
  else
    echo "session-start: the postgres role's password could not be set"
  fi
  exit 0
}

if [ "${1:-}" = "--postgres" ]; then
  start_cluster "$2" "$3" "$4"
fi

# In a cloud session the machine's PostgreSQL (the first cluster pg_lsclusters lists) keeps the development instance's state and is the engine of the
# state suites. The hook writes DBDATAKIT_TEST_POSTGRES and its parts (the names testenv.sh env prints) to the session's environment file, the password
# read from its file each time the session's shell reads the line, and starts the cluster in the background.
postgres() {
  local version cluster port file
  command -v pg_lsclusters >/dev/null 2>&1 && command -v pg_ctlcluster >/dev/null 2>&1 || return 0
  read -r version cluster port <<EOF
$(pg_lsclusters --no-header 2>/dev/null | awk 'NR == 1 { print $1, $2, $3 }')
EOF
  [ -n "${port:-}" ] || return 0
  [ "$(id -u)" = 0 ] || return 0   # starting a cluster and setting its password take root (su postgres)
  command -v flock >/dev/null 2>&1 && mkdir -p "$DEV" 2>/dev/null || return 0
  file="${XDG_CONFIG_HOME:-$HOME/.config}/dbdatakit/postgres-password"
  if [ ! -s "$file" ]; then
    (umask 077 && mkdir -p "$(dirname "$file")" && od -An -tx1 -N16 /dev/urandom | tr -d ' \n' > "$file") || return 0
  fi
  if [ -n "${CLAUDE_ENV_FILE:-}" ]; then
    {
      echo "export DBDATAKIT_TEST_POSTGRES_HOST=localhost DBDATAKIT_TEST_POSTGRES_PORT=$port DBDATAKIT_TEST_POSTGRES_USER=postgres DBDATAKIT_TEST_POSTGRES_DB=postgres"
      echo "export DBDATAKIT_TEST_POSTGRES_PASSWORD=\"\$(cat '$file' 2>/dev/null)\""
      echo "export DBDATAKIT_TEST_POSTGRES=\"Host=localhost;Port=$port;Username=postgres;Password=\$DBDATAKIT_TEST_POSTGRES_PASSWORD;Database=postgres\""
    } >> "$CLAUDE_ENV_FILE"
  fi
  if command -v setsid >/dev/null 2>&1; then
    setsid bash "$ROOT/scripts/session-start.sh" --postgres "$version" "$cluster" "$file" </dev/null >/dev/null 2>&1 &
  else
    nohup bash "$ROOT/scripts/session-start.sh" --postgres "$version" "$cluster" "$file" </dev/null >/dev/null 2>&1 &
  fi
  # A SessionStart hook's standard output reaches the session's context: fixed wording, the version and the port only.
  echo "PostgreSQL $version starts on localhost:$port in the background (its log: .dev/postgres.log): the development instance keeps its state there, and DBDATAKIT_TEST_POSTGRES points the state suites at it."
}

remove_ikvm() {
  local packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}" found=() d kb trash size
  [ "${DBDATAKIT_KEEP_IKVM:-}" = "true" ] && return 0
  for d in "$packages"/ikvm*; do
    [ -d "$d" ] && found+=("$d")
  done
  [ "${#found[@]}" -gt 0 ] || return 0
  kb="$(du -sk "${found[@]}" 2>/dev/null | awk '{ s += $1 } END { print s + 0 }')"
  # a folder beside the cache, on the same volume, so the move is a rename and the cache no longer holds the packages when the hook returns
  trash="$(dirname "$packages")/.ikvm-removed.$$"
  if mkdir -p "$trash" 2>/dev/null && mv "${found[@]}" "$trash"/ 2>/dev/null; then
    found=("$trash")
  fi
  if command -v setsid >/dev/null 2>&1; then
    setsid rm -rf "${found[@]}" </dev/null >/dev/null 2>&1 &
  else
    nohup rm -rf "${found[@]}" </dev/null >/dev/null 2>&1 &
  fi
  size="$(awk -v kb="$kb" 'BEGIN { if (kb >= 1048576) printf "%.1f GB", kb / 1048576; else printf "%d MB", kb / 1024 }')"
  # A SessionStart hook's standard output reaches the session's context: fixed wording and the size only.
  echo "The IKVM packages were removed from the NuGet cache ($size freed): no build in a session needs them; DBDATAKIT_KEEP_IKVM=true keeps them."
}

if [ "${CLAUDE_CODE_REMOTE:-}" = "true" ]; then
  remove_ikvm
  postgres
fi

case "${DBDATAKIT_DEV_PREPARE_ON_START:-}" in
  1) ;;
  0) exit 0 ;;
  *) [ "${CLAUDE_CODE_REMOTE:-}" = "true" ] || exit 0 ;;
esac
# prepare takes its lock with flock (util-linux; not on macOS by default): without it there is nothing to start.
command -v flock >/dev/null 2>&1 || exit 0
mkdir -p "$DEV" 2>/dev/null || exit 0

if command -v setsid >/dev/null 2>&1; then
  setsid bash "$ROOT/scripts/session-start.sh" --run </dev/null >/dev/null 2>&1 &
else
  nohup bash "$ROOT/scripts/session-start.sh" --run </dev/null >/dev/null 2>&1 &
fi
# A SessionStart hook's standard output reaches the session's context: fixed wording only.
echo "The development instance's builds (scripts/dev-instance.sh prepare) run in the background; their log is .dev/prepare.log."
exit 0
