#!/usr/bin/env bash
# The install on Linux (docs/host-service.md, "Install it on Linux"), from a release made on this machine: the services' images are pushed to a
# registry on this machine, so each is named by its digest in the release's images.json, as a release names them; the host's zip, images.json and
# SHA256SUMS are served as GitHub's releases API lists them (dist/tests/fake_releases.py); install.sh --system installs the host service from them.
# The check then writes each service's state section in its host folder, starts the unit and waits until the four services answer their health
# checks and the Gateway, the Runner and the Workspace are listed as ready by the console. A second install changes nothing.
# The services keep their state in one PostgreSQL container that trusts every connection from the machine's address, so no password is written
# anywhere; it stands in for an external database server, which the containers reach at this machine's address.
# Run as root, as the install and the host service are, from the root of the repository, with the images built and the host's zip packaged
# (DbDataHost/scripts/package.sh <version> <release folder>, self-contained, so the machine needs no .NET runtime):
#   sudo DbDataHost/tests/check-install.sh <release folder> <version> <commit> console=<image> gateway=<image> runner=<image> \
#     workspace=<image> runtime=<image>
# It installs into the places an install uses (/opt/dbdatakit, /etc/dbdatakit, the unit dbdatakit), so run it where the host service is not installed;
# it refuses to start when they are there, and removes them, the containers, their volumes and networks when it ends.
set -euo pipefail
release=$(cd "$1" && pwd) version=$2 commit=$3
shift 3
[[ $(id -u) == 0 ]] || { echo "check-install.sh runs as root, as install.sh --system does" >&2; exit 2; }
root=$(pwd)
[[ -f $root/dist/install.sh ]] || { echo "run check-install.sh from the root of the repository" >&2; exit 2; }
for taken in /opt/dbdatakit /etc/dbdatakit /etc/systemd/system/dbdatakit.service; do
  [[ ! -e $taken ]] || { echo "$taken is there: the check installs the host service in its own places, so run it on a machine without one" >&2; exit 2; }
done

work=$(mktemp -d /tmp/dbdatakit-install-check.XXXXXX)
port=${DBDATAKIT_TEST_RELEASES_PORT:-8099}
registry_port=${DBDATAKIT_TEST_REGISTRY_PORT:-5000}
registry=localhost:$registry_port
repo=dbdatakit-test/host
state=dbdatakit-check-install-state
systemd=false
[[ -d /run/systemd/system ]] && command -v systemctl > /dev/null && systemd=true
server_pid= host_pid=
cleanup() {
  status=$?
  if [[ $status != 0 ]]; then
    echo "--- the host service's output"
    if [[ $systemd == true ]]; then journalctl -u dbdatakit --no-pager -n 200 2>&1 || true; else cat "$work/host.log" 2> /dev/null || true; fi
    for container in $(docker ps -aq --filter label=dbdatakit.host=dbdatakit); do
      echo "--- $(docker inspect -f '{{.Name}}' "$container")"; docker logs --tail 60 "$container" 2>&1 || true
    done
  fi
  if [[ $systemd == true ]]; then systemctl disable --now dbdatakit > /dev/null 2>&1 || true; fi
  [[ -z $host_pid ]] || kill "$host_pid" 2> /dev/null || true
  [[ -z $server_pid ]] || kill "$server_pid" 2> /dev/null || true
  wait 2> /dev/null || true
  docker rm -f $(docker ps -aq --filter label=dbdatakit.host=dbdatakit) "$state" dbdatakit-check-registry > /dev/null 2>&1 || true
  docker network rm $(docker network ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  docker volume rm $(docker volume ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  docker rmi $(docker images --format '{{.Repository}}:{{.Tag}}' | grep "^$registry/") > /dev/null 2>&1 || true
  rm -rf /opt/dbdatakit /etc/dbdatakit /usr/local/bin/dbdatakit /etc/systemd/system/dbdatakit.service /etc/systemd/system/dbdatakit.service.d "$work"
  if [[ $systemd == true ]]; then systemctl daemon-reload || true; fi
  exit $status
}
trap cleanup EXIT
# a stop by a signal (a time limit) also cleans up
trap "exit 143" TERM INT

# The release: each image pushed to the registry on this machine and named by the digest the push gives, then images.json and SHA256SUMS
docker run -d --name dbdatakit-check-registry -p "127.0.0.1:$registry_port:5000" "${DBDATAKIT_TEST_REGISTRY_IMAGE:-registry:2}" > /dev/null
for _ in $(seq 1 30); do curl -sf "http://127.0.0.1:$registry_port/v2/" > /dev/null && break; sleep 1; done
declare -A images=() users=()
entries=()
for given in "$@"; do
  name=${given%%=*}
  docker tag "${given#*=}" "$registry/dbdatakit-$name:$version"
  docker push "$registry/dbdatakit-$name:$version" > "$work/push.log"
  digest=$(sed -n 's/.*digest: \(sha256:[0-9a-f]\{64\}\).*/\1/p' "$work/push.log" | tail -n 1)
  [[ -n $digest ]] || { cat "$work/push.log"; echo "the push of $name gave no digest"; exit 1; }
  images[$name]=$registry/dbdatakit-$name@$digest
  users[$name]=$(docker image inspect --format '{{.Config.User}}' "${given#*=}")
  entries+=("$name=${images[$name]}")
done
packages=$work/packages/release-dbdatakit
mkdir -p "$packages"
cp "$release/dbdatakit-v$version-linux-x64.zip" "$packages/"
python3 -I dist/release_images.py write --version "$version" --commit "$commit" --out "$packages/images.json" "${entries[@]}"
(cd "$packages" && sha256sum -- * > SHA256SUMS)
python3 -I dist/tests/fake_releases.py --packages "$work/packages" --version "$version" --repo "$repo" --port "$port" &
server_pid=$!
for _ in $(seq 1 30); do curl -sf "http://127.0.0.1:$port/repos/$repo/releases" > /dev/null && break; sleep 1; done
python3 -I dist/dist.py bind --meta DbDataHost/dist.json --out "$work/bound" --repo "$repo" > /dev/null

run_install() { bash "$work/bound/install.sh" --system --api-base "http://127.0.0.1:$port" --repo "$repo" --version "$version" 2>&1 | tee "$work/install-$1.txt"; }
echo "=== install.sh --system"
run_install first
[[ -x /opt/dbdatakit/dbdatakit && -f /opt/dbdatakit/relay/dbdatakit-relay.dll ]] || { echo "the program and its relay are not in /opt/dbdatakit"; exit 1; }
[[ $(readlink /usr/local/bin/dbdatakit) == /opt/dbdatakit/dbdatakit ]] || { echo "dbdatakit is not on the PATH"; exit 1; }
unit=/etc/systemd/system/dbdatakit.service
grep -qx "ExecStart=/opt/dbdatakit/dbdatakit serve --settings /etc/dbdatakit/host.yaml" "$unit" || { cat "$unit"; echo "the unit does not run the host service"; exit 1; }
grep -qx "User=root" "$unit" || { echo "the unit does not run as root"; exit 1; }
for name in console gateway runner workspace; do
  grep -qx "    image: ${images[$name]}" /etc/dbdatakit/host.yaml || { cat /etc/dbdatakit/host.yaml; echo "host.yaml does not name the $name's image of the release"; exit 1; }
done
grep -qx "runtime: ${images[runtime]}" /etc/dbdatakit/host.yaml || { cat /etc/dbdatakit/host.yaml; echo "host.yaml does not name the runtime image of the release"; exit 1; }
[[ $(stat -c '%U %a' /etc/dbdatakit) == "root 755" ]] || { echo "/etc/dbdatakit is not root's with mode 755: $(stat -c '%U %a' /etc/dbdatakit)"; exit 1; }
echo "the install put the program, the unit and host.yaml with each image by its digest in place"

# The state: one PostgreSQL with a database per service, published on this machine's address, trusting connections (no password is written)
address=$(hostname -I | awk '{ print $1 }')
docker run -d --name "$state" -p "$address::5432" -e POSTGRES_HOST_AUTH_METHOD=trust "${DBDATAKIT_TEST_POSTGRES_IMAGE:-postgres:17}" > /dev/null
for _ in $(seq 1 60); do docker exec "$state" pg_isready -h 127.0.0.1 -U postgres > /dev/null 2>&1 && break; sleep 1; done
state_port=$(docker port "$state" 5432/tcp | head -1 | sed 's/.*://')
for name in console gateway runner workspace; do docker exec "$state" psql -q -U postgres -c "CREATE DATABASE $name" > /dev/null; done
# Each service's state section, written by the administrator in its host folder before the first start; the folder is the image's account's
for name in console gateway runner workspace; do
  case $name in console) file=settings.yaml ;; gateway) file=config/server.yaml ;; *) file=server.yaml ;; esac
  folder=/etc/dbdatakit/$name
  install -d -m 0700 -o "${users[$name]%%:*}" -g "${users[$name]##*:}" "$folder" "$(dirname "$folder/$file")"
  printf 'state:\n  engine: postgres\n  connection: "Host=%s;Port=%s;Database=%s;Username=postgres"\n' "$address" "$state_port" "$name" > "$folder/$file"
  chown "${users[$name]}" "$folder/$file"
  chmod 0600 "$folder/$file"
done

echo "=== the host service starts"
if [[ $systemd == true ]]; then
  # the unit is of type notify: this returns once the host started the services
  systemctl enable --now dbdatakit
  systemctl is-active --quiet dbdatakit || { echo "the unit dbdatakit is not active"; exit 1; }
else
  echo "no systemd on this machine: the unit's command runs in the background"
  $(sed -n 's/^ExecStart=//p' "$unit") > "$work/host.log" 2>&1 &
  host_pid=$!
fi

# Each service answers its health check, and the console lists the Gateway, the Runner and the Workspace at their containers' host names as ready
for _ in $(seq 1 100); do
  status=$(dbdatakit status 2>&1 || true)
  [[ $(grep -c "running, healthy" <<< "$status") == 4 ]] && break
  sleep 3
done
echo "$status"
[[ $(grep -c "running, healthy" <<< "$status") == 4 ]] || { echo "the four services did not all answer their health checks"; exit 1; }
for name in gateway runner workspace; do
  for _ in $(seq 1 60); do
    listed=$(docker exec dbdatakit-console dbdatakit-console instance list --format json 2> /dev/null || true)
    if jq -e --arg s "$name" '.data.instances[]? | select((.url | test("^https://" + $s + ":")) and .ready == true)' <<< "$listed" > /dev/null; then break; fi
    sleep 2
  done
  jq -e --arg s "$name" '.data.instances[]? | select((.url | test("^https://" + $s + ":")) and .ready == true)' <<< "$listed" > /dev/null \
    || { echo "the $name did not join the console: $listed"; exit 1; }
  echo "the $name joined the console"
done
echo "the four services answer their health checks and the console lists its three members as ready"

# Each service keeps its files where docs/install.md ("The data folder and the volume") puts them: the settings, the first-run file and the startup
# logs in its host folder (/data), the certificate, the secret store and the rest in its volume (/volume). `find` prints what is in the wrong place.
for name in console gateway runner workspace; do
  run() { docker exec "dbdatakit-$name" sh -c "$1"; }
  case $name in
    console) extra='test -f /data/FIRST-RUN.txt && test -f /volume/instances.yaml && test -d /volume/secrets/keys' ;;
    gateway) extra='test -S /volume/run/local/channel.sock' ;;
    runner) extra='test -d /volume/run && test -d /volume/cache && test -d /volume/scratch' ;;
    *) extra=true ;;
  esac
  run "test -d /data/logs/dbdatakit-$name" || { echo "the $name has no startup logs folder /data/logs/dbdatakit-$name in its host folder"; exit 1; }
  run 'ls /volume/*.pfx > /dev/null' || { echo "the $name has no certificate in its volume"; exit 1; }
  run "$extra" || { echo "the $name is missing a file of its volume or host folder: $extra"; exit 1; }
  misplaced=$(run 'find /data \( -name "*.pfx" -o -name tls-pfx-password -o -name secrets -o -name dataprotection -o -name "*.duckdb" -o -name instances.yaml -o -name "*.sock" \) -print')
  [[ -z $misplaced ]] || { echo "the $name keeps files of its volume in its host folder: $misplaced"; exit 1; }
done
echo "each service keeps its settings and logs in its host folder and its certificate and keys in its volume"
# a command in the Gateway's container reaches the running Gateway through the socket in its volume
answer=$(docker exec dbdatakit-gateway dbdatakit-gateway access mask-key-status 2>&1) || { echo "the Gateway's local admin channel did not answer: $answer"; exit 1; }
echo "the Gateway's local admin channel answers in its container"

echo "=== a second install.sh --system changes nothing"
before=$(sha256sum "$unit" /etc/dbdatakit/host.yaml)
run_install second
[[ $before == "$(sha256sum "$unit" /etc/dbdatakit/host.yaml)" ]] || { echo "the second install changed the unit or host.yaml"; exit 1; }
grep -q "The unit $unit is up to date." "$work/install-second.txt" || { echo "the second install did not say its unit is up to date"; exit 1; }
grep -q "Kept /etc/dbdatakit/host.yaml" "$work/install-second.txt" || { echo "the second install did not keep host.yaml"; exit 1; }
echo "the second install kept the unit and host.yaml"
