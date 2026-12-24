#!/usr/bin/env bash
# The host service with the services' own images (dist/images): it starts the console and the services named here, each with the host's fixed
# options, and each service joins the console with nothing typed. The services keep their state in the PostgreSQL container the host starts itself
# (`state.image`): the host makes each service's login and stores its password in the service's own store, and each service writes its state
# section and connects with that login, with nothing typed. The check then restarts the host service and checks that it adopts the running containers,
# makes no new join request and changes no login.
# Run as root (the host makes each host folder for its service's account), with the images built and the host's program published:
#   sudo DbDataHost/tests/check-images.sh <the dbdatakit program> console=<image> runner=<image> [gateway=<image>] [workspace=<image>]
# The state container's image is postgres:17 unless DBDATAKIT_TEST_STATE_IMAGE names another.
# It uses the names the host gives on any machine (the containers dbdatakit-<service>, their networks and volumes), so run it where no host service
# runs, and it removes them when it ends.
set -euo pipefail
program=$1; shift
[[ $(id -u) == 0 ]] || { echo "check-images.sh runs as root, as the host service does" >&2; exit 2; }

root=$(mktemp -d /tmp/dbdatakit-host-check.XXXXXX)
chmod 0755 "$root"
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
  docker rm -f $(docker ps -aq --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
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

# The state: a PostgreSQL container the host starts from this image, pinned by its id; nothing in the services' host folders names it
state_image=$(docker image inspect --format '{{.Id}}' "${DBDATAKIT_TEST_STATE_IMAGE:-postgres:17}")
mkdir -m 0755 "$root/etc"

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
  echo "state:"
  echo "  engine: postgres"
  echo "  image: $state_image"
} > "$root/host.yaml"

"$program" check --settings "$root/host.yaml"
"$program" serve --settings "$root/host.yaml" > "$root/host.log" 2>&1 &
host_pid=$!

console() { docker exec dbdatakit-console dbdatakit-console "$@"; }
# A service is joined when the console lists it at its container's host name and it answers as ready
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

# Each service connects to the state container with its own login, which owns its schemas, and no password is in a settings file or a variable
psql_state() { docker exec -i dbdatakit-state psql -X -qtA -v ON_ERROR_STOP=1 -U postgres -d dbdatakit; }
sessions=$(psql_state <<< "SELECT DISTINCT usename FROM pg_stat_activity WHERE datname = 'dbdatakit' AND usename IS NOT NULL AND pid <> pg_backend_pid() ORDER BY 1")
for service in "${services[@]}"; do
  login=dbdatakit_$service; [[ $service == console ]] || login=${login}_main
  grep -qx "$login" <<< "$sessions" || { echo "the $service has no session of its login $login on the state database: $sessions"; exit 1; }
  owners=$(psql_state <<< "SELECT DISTINCT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname LIKE '${login}\\_%'")
  [[ $owners == "$login" ]] || { echo "the $service's schemas are not its login's own: $owners"; exit 1; }
  if grep -rq -i "password=[^s]" "$root/etc/$service"; then echo "the $service's host folder holds a password:"; grep -r -i "password=" "$root/etc/$service"; exit 1; fi
  docker inspect -f '{{range .Config.Env}}{{println .}}{{end}}' "dbdatakit-$service" | grep -qi password && { echo "the $service's container has a password in a variable"; exit 1; }
done
[[ $(wc -l <<< "$sessions") == "${#services[@]}" ]] || { echo "other logins than the services' have sessions on the state database: $sessions"; exit 1; }
echo "each service keeps its state in the host's state container with its own login, which owns its schemas"
# The state container's superuser signs in over the container's own socket only: over the network it has no password
if docker run --rm --network dbdatakit-state-console -e PGCONNECT_TIMEOUT=5 "$state_image" psql -h state -U postgres -d dbdatakit -c 'SELECT 1' < /dev/null > "$root/superuser.txt" 2>&1; then
  echo "the state container's superuser signed in over the network"; exit 1
fi
grep -q "password authentication failed\|no password supplied" "$root/superuser.txt" || { echo "the superuser's sign-in failed for another reason:"; cat "$root/superuser.txt"; exit 1; }
echo "the state container's superuser cannot sign in over the network"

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

# A service's own secret command, through the host: the host runs the service's program in its container, which calls the running service on its
# local channel; opening the store's files directly (--recovery) is refused while the service runs
for service in "${services[@]}"; do
  [[ $service == runner ]] || continue
  name=dbdatakit:runner:connection:host_check:read
  stored=$(printf 'check-value' | "$program" runner secret set "$name" --settings "$root/host.yaml")
  [[ $stored == "stored $name" ]] || { echo "runner secret set through the host answered: $stored"; exit 1; }
  "$program" runner secret list --settings "$root/host.yaml" 2>&1 | grep -Eq "^$name( |$)" || { echo "the runner does not list $name after secret set"; exit 1; }
  if printf 'other' | "$program" runner secret set "$name" --recovery --settings "$root/host.yaml" > "$root/recovery.txt" 2>&1; then
    echo "secret set --recovery was not refused while the runner runs"; exit 1
  fi
  grep -q "The runner is running, so --recovery would change its store under it" "$root/recovery.txt" \
    || { echo "the refusal of --recovery does not say why:"; cat "$root/recovery.txt"; exit 1; }
  "$program" runner secret delete "$name" --settings "$root/host.yaml" > /dev/null
  echo "runner secret set through the host reached the running runner on its local channel, and --recovery was refused while it runs"
done

# The host service restarts: it adopts the running containers, writes no join request and sets no login's password again
before=$(docker ps -q --no-trunc --filter label=dbdatakit.host=dbdatakit | sort)
verifiers=$(psql_state <<< "SELECT rolname || ' ' || rolpassword FROM pg_authid WHERE rolname LIKE 'dbdatakit\\_%' ORDER BY 1")
kill "$host_pid"; wait "$host_pid" || true
"$program" serve --settings "$root/host.yaml" >> "$root/host.log" 2>&1 &
host_pid=$!
sleep 10
after=$(docker ps -q --no-trunc --filter label=dbdatakit.host=dbdatakit | sort)
[[ $before == "$after" ]] || { echo "the host did not adopt the running containers after its restart"; exit 1; }
for service in "${services[@]}"; do
  [[ ! -e $root/etc/$service/join-request.yaml ]] || { echo "the host wrote a join request for the $service again after its restart"; exit 1; }
done
[[ $(psql_state <<< "SELECT rolname || ' ' || rolpassword FROM pg_authid WHERE rolname LIKE 'dbdatakit\\_%' ORDER BY 1") == "$verifiers" ]] \
  || { echo "the host set a login's password again after its restart"; exit 1; }
echo "after its restart the host adopted the running containers, wrote no join request and changed no login"
"$program" status --settings "$root/host.yaml"
