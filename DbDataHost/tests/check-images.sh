#!/usr/bin/env bash
# The host service with the services' own images (dist/images): it starts the console and the services named here, each with the host's fixed
# options, and each service joins the console with nothing typed. The services keep their state in one PostgreSQL container, which stands in for an
# external database server: the containers reach it at this machine's address, as they would reach a database on another machine, and each
# service's settings file in its host folder names its database (an administrator writes that section today). The check then restarts the host
# service and checks that it adopts the running containers and makes no new join request.
# Run as root (the host makes each host folder for its service's account), with the images built and the host's program published:
#   sudo DbDataHost/tests/check-images.sh <the dbdatakit program> console=<image> runner=<image> [gateway=<image>] [workspace=<image>]
# It uses the names the host gives on any machine (the containers dbdatakit-<service>, their networks and volumes), so run it where no host service
# runs, and it removes them when it ends.
set -euo pipefail
program=$1; shift
[[ $(id -u) == 0 ]] || { echo "check-images.sh runs as root, as the host service does" >&2; exit 2; }

root=$(mktemp -d /tmp/dbdatakit-host-check.XXXXXX)
chmod 0755 "$root"
state=dbdatakit-check-state
password=check-$RANDOM$RANDOM
host_pid=
cleanup() {
  status=$?
  [[ -z $host_pid ]] || kill "$host_pid" 2> /dev/null || true
  wait 2> /dev/null || true
  echo "--- the host service's output"; cat "$root/host.log" 2> /dev/null || true
  if [[ $status != 0 ]]; then
    for container in $(docker ps -aq --filter label=dbdatakit.host=dbdatakit); do
      echo "--- $(docker inspect -f '{{.Name}}' "$container")"; docker logs --tail 60 "$container" 2>&1 || true
    done
  fi
  docker rm -f $(docker ps -aq --filter label=dbdatakit.host=dbdatakit) "$state" > /dev/null 2>&1 || true
  docker network rm $(docker network ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  docker volume rm $(docker volume ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  rm -rf "$root"
  exit $status
}
trap cleanup EXIT

declare -A images=() users=()
services=()
for given in "$@"; do
  service=${given%%=*}
  images[$service]=$(docker image inspect --format '{{.Id}}' "${given#*=}")
  users[$service]=$(docker image inspect --format '{{.Config.User}}' "${given#*=}")
  services+=("$service")
done
[[ -n ${images[console]:-} ]] || { echo "name the console's image: console=<image>" >&2; exit 2; }

# The state: one PostgreSQL with a database per service, published on this machine's address with a password made for this run
address=$(hostname -I | awk '{ print $1 }')
docker run -d --name "$state" -p "$address::5432" -e POSTGRES_PASSWORD="$password" postgres:17 > /dev/null
for _ in $(seq 1 60); do docker exec "$state" pg_isready -h 127.0.0.1 -U postgres > /dev/null 2>&1 && break; sleep 1; done
port=$(docker port "$state" 5432/tcp | head -1 | sed 's/.*://')
for service in "${services[@]}"; do docker exec "$state" psql -q -U postgres -c "CREATE DATABASE $service" > /dev/null; done

# Each service's host folder, owned by its image's account, with the settings file that names its state; the host checks them before each start
mkdir -m 0755 "$root/etc"
settings_file() {
  case $1 in
    console) echo settings.yaml ;;
    gateway) echo config/server.yaml ;;
    *) echo server.yaml ;;
  esac
}
for service in "${services[@]}"; do
  folder=$root/etc/$service file=$root/etc/$service/$(settings_file "$service")
  install -d -m 0700 -o "${users[$service]%%:*}" -g "${users[$service]##*:}" "$folder" "$(dirname "$file")"
  printf 'state:\n  engine: postgres\n  connection: "Host=%s;Port=%s;Database=%s;Username=postgres;Password=%s"\n' "$address" "$port" "$service" "$password" > "$file"
  chown "${users[$service]}" "$file"
  chmod 0600 "$file"
done

{
  echo "schema: host/1"
  echo "folders: $root/etc"
  echo "watch_seconds: 2"
  echo "services:"
  for service in "${services[@]}"; do
    echo "  $service:"
    echo "    image: ${images[$service]}"
    echo "    publish: []"
  done
} > "$root/host.yaml"

"$program" check --settings "$root/host.yaml"
"$program" serve --settings "$root/host.yaml" > "$root/host.log" 2>&1 &
host_pid=$!

console() { docker exec dbdatakit-console dbdatakit-console "$@"; }
# A member is joined when the console lists it at its container's host name and it answers as ready
for service in "${services[@]}"; do
  [[ $service != console ]] || continue
  for _ in $(seq 1 120); do
    listed=$(console instance list --format json 2> /dev/null || true)
    if jq -e --arg s "$service" '.data.instances[]? | select((.url | test("^https://" + $s + ":")) and .ready == true)' <<< "$listed" > /dev/null; then break; fi
    sleep 2
  done
  jq -e --arg s "$service" '.data.instances[]? | select((.url | test("^https://" + $s + ":")) and .ready == true)' <<< "$listed" > /dev/null \
    || { echo "the $service did not join the console: $listed"; exit 1; }
  [[ ! -e $root/etc/$service/join-request.yaml ]] || { echo "the $service's join request is still in its host folder"; exit 1; }
  echo "the $service joined the console with nothing typed, and its join request is gone"
done

# Each service runs as its image's own account, with the host's options
for service in "${services[@]}"; do
  uid=$(docker exec "dbdatakit-$service" awk '/^Uid:/ { print $2 }' /proc/1/status)
  [[ $uid == "${users[$service]%%:*}" ]] || { echo "the $service runs as $uid, not as its image's account ${users[$service]}"; exit 1; }
  [[ $(docker inspect -f '{{.HostConfig.ReadonlyRootfs}} {{.HostConfig.CapDrop}}' "dbdatakit-$service") == "true [ALL]" ]] \
    || { echo "the $service's container does not have the host's options"; exit 1; }
done
echo "each service runs as its own account, on a read-only root with no capability"
# A service writes only in /data, /volume and /tmp: a write anywhere else fails on the read-only root, and the service says so in its output
for service in "${services[@]}"; do
  if docker logs "dbdatakit-$service" 2>&1 | grep -i -E "read-only file system|EROFS" > "$root/erofs.txt"; then
    echo "the $service tried to write outside /data, /volume and /tmp:"; cat "$root/erofs.txt"; exit 1
  fi
done
echo "no service tried to write outside /data, /volume and /tmp"

# The host service restarts: it adopts the running containers and writes no join request
before=$(docker ps -q --no-trunc --filter label=dbdatakit.host=dbdatakit | sort)
kill "$host_pid"; wait "$host_pid" || true
"$program" serve --settings "$root/host.yaml" >> "$root/host.log" 2>&1 &
host_pid=$!
sleep 10
after=$(docker ps -q --no-trunc --filter label=dbdatakit.host=dbdatakit | sort)
[[ $before == "$after" ]] || { echo "the host did not adopt the running containers after its restart"; exit 1; }
for service in "${services[@]}"; do
  [[ ! -e $root/etc/$service/join-request.yaml ]] || { echo "the host wrote a join request for the $service again after its restart"; exit 1; }
done
echo "after its restart the host adopted the running containers and wrote no join request"
"$program" status --settings "$root/host.yaml"
