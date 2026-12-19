#!/usr/bin/env bash
# Installs the four services on a real Linux machine with systemd from a dry run's packages, with each product's install.sh --system, and checks that each
# service owns its data (docs/install.md, "A service owns its data"):
#   - install.sh makes one system user per service, named as the program, in the group dbdatakit, and a unit that runs as it; a second run changes nothing;
#   - the install makes nothing under /var/lib/dbdatakit or /var/log/dbdatakit: systemd makes each service's folders at its start;
#   - each service's state database is named before its first start, as docs/install.md ("The state database of a service installed on its own") says: a
#     PostgreSQL on this machine (a container on 127.0.0.1:15432), a database per service, /etc/<program>/state.env, read by the unit through a drop-in,
#     with the engine and the connection, which names the login's password as secret:dbdatakit:server:state:host, and the password stored once in the
#     service's own secret store by `<program> secret set`, the password piped in, run as the service's user;
#   - after the first start every file under each service's data and logs folders is owned by its user, and /var/log/dbdatakit/<program> is mode 0700;
#   - the sandbox launcher that install.sh sets up for the Runner and the Workspace is running: its start probes the runtime image the release pins (a dry
#     run's image is served by a registry on the machine, which DBDATAKIT_TEST_RUNTIME_REGISTRY names);
#   - a failed start (the Runner's port held) leaves /var/log/dbdatakit/dbdatakit-runner/startup-failure-dbdatakit-runner.txt, and a start after the fix removes it.
# Run by the job suite-install-linux of .github/workflows/suite-release.yml (a dry run), as a user with passwordless sudo, on a machine with the .NET 10
# runtime (ASP.NET Core) in /usr/share/dotnet and Docker. It leaves the state container running for dist/tests/suite-single-server-e2e.sh.
#   dist/tests/suite-systemd-e2e.sh <packages folder> <version>
set -euo pipefail

PACKAGES="$(cd "$1" && pwd)"
VERSION="$2"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
WORK="${RUNNER_TEMP:-/tmp}/suite-systemd"
PORT=8098
REPO=dbdatakit-test/suite
GROUP=dbdatakit
STATE_PORT=15432
STATE_CONTAINER=dbdatakit-suite-state
# the secret the connection names for the login's password (docs/install.md, "The state database of a service installed on its own")
STATE_SECRET=dbdatakit:server:state:host
# program (the service's user, its unit and its logs folder), product folder, data folder under /var/lib/dbdatakit; in start order (SuiteServices)
SERVICES=("dbdatakit-console DbDataKit server" "dbdatakit-gateway DbDataGateway gateway" "dbdatakit-runner DbDataRunner runner" "dbdatakit-workspace DbDataWorkspace workspace")

ok() { echo "ok: $*"; }
fail() { echo "FAILED: $*" >&2; exit 1; }

diagnose() {
  echo '--- units'
  for s in "${SERVICES[@]}"; do set -- $s; sudo systemctl status "$1" --no-pager -l 2>&1 | head -30 || true; sudo journalctl -u "$1" --no-pager -n 60 2>&1 || true; done
  echo '--- the sandbox launcher'
  sudo systemctl status dbdatakit-sandbox --no-pager -l 2>&1 | head -30 || true; sudo journalctl -u dbdatakit-sandbox --no-pager -n 60 2>&1 || true
  sudo cat /etc/dbdatakit-sandbox/sandbox.yaml 2>&1 || true
  echo '--- folders'
  sudo ls -laR /var/lib/dbdatakit /var/log/dbdatakit 2>&1 | head -200 || true
  for f in /var/log/dbdatakit/*/startup-failure-*.txt; do sudo test -f "$f" && { echo "## $f"; sudo cat "$f"; }; done 2>/dev/null || true
}
trap 'status=$?; [ $status -eq 0 ] || diagnose; [ -n "${SERVER_PID:-}" ] && kill "$SERVER_PID" 2>/dev/null; [ -n "${HOLDER_PID:-}" ] && kill "$HOLDER_PID" 2>/dev/null; exit $status' EXIT

rm -rf "$WORK"; mkdir -p "$WORK"
python3 -I "$ROOT/dist/tests/fake_releases.py" --packages "$PACKAGES" --version "$VERSION" --repo "$REPO" --port "$PORT" &
SERVER_PID=$!
sleep 2

install_all() { # install_all <run name>: each product's output in $WORK/install-<service>-<run name>.txt
  local run="$1"
  for s in "${SERVICES[@]}"; do
    set -- $s
    out="$WORK/$1"
    [ -f "$out/install.sh" ] || python3 -I "$ROOT/dist/dist.py" bind --meta "$ROOT/$2/dist.json" --out "$out" --repo "$REPO" > /dev/null
    sudo bash "$out/install.sh" --system --api-base "http://127.0.0.1:$PORT" --repo "$REPO" --version "$VERSION" 2>&1 | tee "$WORK/install-$1-$run.txt"
  done
}

echo '=== install.sh --system for each service'
install_all first
getent group "$GROUP" > /dev/null || fail "the group $GROUP exists"
ok "the group $GROUP exists"
for s in "${SERVICES[@]}"; do
  set -- $s
  id -u "$1" > /dev/null 2>&1 || fail "the system user $1 exists"
  [ "$(id -gn "$1")" = "$GROUP" ] || fail "$1's group is $GROUP (it is $(id -gn "$1"))"
  [ "$(getent passwd "$1" | cut -d: -f3)" -lt 1000 ] || fail "$1 is a system user"
  unit="/etc/systemd/system/$1.service"
  grep -qx "User=$1" "$unit" || fail "$unit runs as $1"
  grep -qx "Group=$GROUP" "$unit" || fail "$unit runs in the group $GROUP"
  grep -qx "LogsDirectory=dbdatakit/$1" "$unit" || fail "$unit names its logs folder dbdatakit/$1"
  grep -qx "StateDirectory=dbdatakit/$3" "$unit" || fail "$unit names its data folder dbdatakit/$3"
  ok "$1 is a system user in $GROUP and its unit runs as it"
done
for d in /var/lib/dbdatakit /var/log/dbdatakit; do
  [ ! -e "$d" ] || [ -z "$(sudo ls -A "$d")" ] || fail "the install made nothing under $d (found: $(sudo ls -A "$d"))"
done
ok 'the install made nothing under /var/lib/dbdatakit or /var/log/dbdatakit'

echo '=== a second run changes nothing'
before="$(getent passwd dbdatakit-console dbdatakit-gateway dbdatakit-runner dbdatakit-workspace; getent group "$GROUP"; sha256sum /etc/systemd/system/dbdatakit-*.service)"
install_all second
after="$(getent passwd dbdatakit-console dbdatakit-gateway dbdatakit-runner dbdatakit-workspace; getent group "$GROUP"; sha256sum /etc/systemd/system/dbdatakit-*.service)"
[ "$before" = "$after" ] || fail "a second install.sh --system changes no user, group or unit"
for s in "${SERVICES[@]}"; do set -- $s; grep -q "is up to date" "$WORK/install-$1-second.txt" || fail "the second run of $1's install.sh says its unit is up to date"; done
ok 'a second run changes no user, group or unit'

echo '=== the state database of each service, named before its first start'
docker rm -f "$STATE_CONTAINER" > /dev/null 2>&1 || true
STATE_PASSWORD="$(python3 -I -c 'import secrets; print(secrets.token_hex(16))')"
docker run -d --name "$STATE_CONTAINER" -p "127.0.0.1:$STATE_PORT:5432" -e POSTGRES_PASSWORD="$STATE_PASSWORD" postgres:17 > /dev/null
for i in $(seq 1 60); do docker exec "$STATE_CONTAINER" pg_isready -h 127.0.0.1 -U postgres > /dev/null 2>&1 && break; sleep 1; done
docker exec "$STATE_CONTAINER" pg_isready -h 127.0.0.1 -U postgres > /dev/null || fail 'the state container answers'
for s in "${SERVICES[@]}"; do
  set -- $s
  service="${1#dbdatakit-}"; upper="$(printf '%s' "$3" | tr '[:lower:]' '[:upper:]')"
  docker exec "$STATE_CONTAINER" psql -h 127.0.0.1 -U postgres -v ON_ERROR_STOP=1 -qc "CREATE DATABASE dbdatakit_$service" > /dev/null || fail "the database dbdatakit_$service was made"
  # the engine and the connection, which names the login's password in the service's own secret store; quoted, so systemd and a shell (an
  # administrator's command, `set -a; . state.env`) read the same values
  sudo install -d -m 0755 "/etc/$1"
  printf '%s="%s"\n' "DBDATAKIT_STATE_${upper}_ENGINE" postgres \
    "DBDATAKIT_STATE_${upper}_CONNECTION" "Host=127.0.0.1;Port=$STATE_PORT;Database=dbdatakit_$service;Username=postgres;Password=secret:$STATE_SECRET" \
    | sudo sh -c 'umask 077; cat > "$1"' sh "/etc/$1/state.env"
  sudo install -d -m 0755 "/etc/systemd/system/$1.service.d"
  printf '[Service]\nEnvironmentFile=/etc/%s/state.env\n' "$1" | sudo sh -c 'umask 022; cat > "$1"' sh "/etc/systemd/system/$1.service.d/state.conf"
  # the password goes into the service's own store once, as the service's user, so the key ring is that user's; the folder is the one systemd
  # gives the unit (StateDirectory), made here before the first start
  sudo install -d -o "$1" -g "$GROUP" -m 0700 "/var/lib/dbdatakit/$3"
  printf '%s' "$STATE_PASSWORD" | sudo -u "$1" env DBDATAKIT_DATA=/var/lib/dbdatakit "/opt/$1/$1" secret set "$STATE_SECRET" \
    || fail "$1 secret set stored the state password as $1"
done
sudo systemctl daemon-reload
for s in "${SERVICES[@]}"; do
  set -- $s
  [ "$(sudo stat -c '%U %a' "/etc/$1/state.env")" = 'root 600' ] || fail "/etc/$1/state.env is root's with mode 0600"
  ! sudo grep -q "$STATE_PASSWORD" "/etc/$1/state.env" || fail "/etc/$1/state.env does not hold the state password"
  ! systemctl show -p Environment "$1" | grep -q "$STATE_PASSWORD" || fail "the unit of $1 does not show the state password"
  others="$(sudo find "/var/lib/dbdatakit/$3" ! -user "$1" -printf '%u %p\n')"
  [ -z "$others" ] || fail "the store secret set made under /var/lib/dbdatakit/$3 is $1's; these are not: $others"
done
ok "each service has its own state database, its password in the service's own secret store"

echo '=== the sandbox launcher runs for the Runner and the Workspace'
SANDBOX_SETTINGS=/etc/dbdatakit-sandbox/sandbox.yaml
sudo test -f "$SANDBOX_SETTINGS" || fail "install.sh wrote $SANDBOX_SETTINGS (Docker answers on this machine)"
if [ -n "${DBDATAKIT_TEST_RUNTIME_REGISTRY:-}" ]; then
  # a dry run published no image: the same image, with the digest the packages pin, is in a registry on this machine
  # the install writes the image quoted (dotnet: "ghcr.io/...") or bare; the registry's host replaces ghcr.io either way
  sudo sed -i -E "s#^(  dotnet: \"?)ghcr\.io/#\1$DBDATAKIT_TEST_RUNTIME_REGISTRY/#" "$SANDBOX_SETTINGS"
  sudo grep -qE "^  dotnet: \"?$DBDATAKIT_TEST_RUNTIME_REGISTRY/" "$SANDBOX_SETTINGS" \
    || fail "the launcher's runtime image points at $DBDATAKIT_TEST_RUNTIME_REGISTRY ($(sudo grep -E '^  dotnet:' "$SANDBOX_SETTINGS"))"
fi
sudo systemctl reset-failed dbdatakit-sandbox || true
sudo systemctl restart dbdatakit-sandbox || fail 'the sandbox launcher starts (its probe ran on the runtime image)'
systemctl is-active --quiet dbdatakit-sandbox || fail 'the sandbox launcher is running'
ok 'the sandbox launcher is running, its probe ran on the release'"'"'s runtime image'

echo '=== each service starts as its own user'
for s in "${SERVICES[@]}"; do
  set -- $s
  sudo systemctl start "$1" || fail "systemctl start $1"
  pid="$(systemctl show -p MainPID --value "$1")"
  [ "$pid" != 0 ] || fail "$1 is running"
  [ "$(ps -o user= -p "$pid" | tr -d ' ')" = "$1" ] || fail "$1 runs as $1 (it runs as $(ps -o user= -p "$pid"))"
  ok "$1 is running as $1"
done

echo '=== every file under each service''s folders is its own'
for s in "${SERVICES[@]}"; do
  set -- $s
  data="/var/lib/dbdatakit/$3"; logs="/var/log/dbdatakit/$1"
  [ "$(sudo stat -c '%U %a' "$logs")" = "$1 700" ] || fail "$logs is owned by $1 with mode 0700 (it is $(sudo stat -c '%U %a' "$logs"))"
  [ "$(sudo stat -c '%U' "$data")" = "$1" ] || fail "$data is owned by $1"
  [ -n "$(sudo find "$data" -mindepth 1 -print -quit)" ] || fail "$1 made its data under $data"
  others="$(sudo find "$data" "$logs" ! -user "$1" -printf '%u %p\n')"
  [ -z "$others" ] || fail "every file under $data and $logs is owned by $1; these are not: $others"
  ok "everything under $data and $logs is owned by $1 ($(sudo find "$data" "$logs" | wc -l) entries)"
done

echo '=== a failed start leaves its reason in the service''s own logs folder'
failure=/var/log/dbdatakit/dbdatakit-runner/startup-failure-dbdatakit-runner.txt
listen="$(sudo grep -E '^listen:' /var/lib/dbdatakit/runner/server.yaml || true)"
port="$(printf '%s' "$listen" | grep -oE '[0-9]+/?$' | tr -d '/')"
[ -n "$port" ] || fail "the Runner pinned its port in /var/lib/dbdatakit/runner/server.yaml (found '$listen')"
sudo systemctl stop dbdatakit-runner
python3 -I -c 'import socket, sys, time
s = socket.socket(socket.AF_INET6, socket.SOCK_STREAM)
s.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 0)
# Connections the service closed leave the port in TIME_WAIT, which refuses a bind without SO_REUSEADDR; a listening socket still refuses it.
s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
s.bind(("::", int(sys.argv[1]))); s.listen(); time.sleep(600)' "$port" &
HOLDER_PID=$!
sleep 1
kill -0 "$HOLDER_PID" 2>/dev/null || fail "another program holds the port $port"
if sudo systemctl start dbdatakit-runner; then fail "the Runner does not start while its port $port is held"; fi
sudo test -f "$failure" || fail "$failure was written"
[ "$(sudo stat -c '%U %a' "$failure")" = "dbdatakit-runner 600" ] || fail "$failure is owned by dbdatakit-runner with mode 0600 (it is $(sudo stat -c '%U %a' "$failure"))"
sudo grep -q 'failed at the ports step' "$failure" || fail "$failure names the ports step"
ok "the failed start wrote $failure, naming the ports step"
kill "$HOLDER_PID"; wait "$HOLDER_PID" 2>/dev/null || true; HOLDER_PID=
sudo systemctl reset-failed dbdatakit-runner
sudo systemctl start dbdatakit-runner || fail "the Runner starts once its port is free"
sudo test ! -e "$failure" || fail "the start after the fix removed $failure"
ok 'the start after the fix removed the failure file'

echo '=== stop and remove'
for s in "${SERVICES[@]}"; do set -- $s; sudo systemctl stop "$1"; done
echo 'Suite install on systemd: OK'
