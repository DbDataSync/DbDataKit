#!/usr/bin/env bash
# Starts a compose file of this folder from the images already built (dist/images) and checks that each server the console's settings list joined it at
# its start, with nothing typed: the console lists the server as ready, the join request it wrote is gone from the shared volume `join`, and a restart
# of the console writes no new one. It also checks that each service runs as its image's own user: not root, and not the user of another service, that
# each service's files are in its data folder or its volume as docs/install.md lists them, and that no container mounts another service's folders.
# With --build-refresh, it then runs a Build refresh as a task of the compose file's Runner (build-refresh.sh, with the Build runtime package
# that DbDataBuild/scripts/publish-runtime.sh linux-x64 writes).
# usage: dist/compose/check.sh [--build-refresh <the Build runtime package's folder>] <compose file> <product of a member, as the console lists it>...
set -euo pipefail
runtime=
if [[ ${1:-} == --build-refresh ]]; then runtime=$2; shift 2; fi
file=$1; shift
console() { docker compose -f "$file" exec -T console dbdatakit-console "$@"; }
trap 'docker compose -f "$file" logs --no-color | tail -60; docker compose -f "$file" down -v -t 2' EXIT
docker compose -f "$file" up -d --wait
# Output is captured and matched in the shell: with pipefail, "cmd | grep -q" fails when grep exits on its first match and the writer is cut off by SIGPIPE.
# A line of `instance list` is "<name>  <address>  <product> <version>  ready ..."; "not ready" has one space before "ready".
for product in "$@"; do
  for _ in $(seq 1 60); do
    listed=$(console instance list 2>&1 || true)
    if [[ $listed =~ (^|$'\n')[^$'\n']*" $product "[^$'\n']*"  ready" ]]; then break; fi
    sleep 2
  done
  [[ $listed =~ (^|$'\n')[^$'\n']*" $product "[^$'\n']*"  ready" ]] || { echo "$product did not join the console:"; echo "$listed"; exit 1; }
  echo "$product joined the console and is ready"
done
# The user each server's process runs as (its process 1): the service of a product is its name without "dbdatakit-".
declare -A users=()
for service in console "${@#dbdatakit-}"; do
  uid=$(docker compose -f "$file" exec -T "$service" awk '/^Uid:/ { print $2 }' /proc/1/status)
  [[ $uid =~ ^[0-9]+$ ]] || { echo "the user of $service's process could not be read: $uid"; exit 1; }
  [[ $uid != 0 ]] || { echo "$service runs as root"; exit 1; }
  for other in "${!users[@]}"; do
    [[ ${users[$other]} != "$uid" ]] || { echo "$service and $other run as the same user, $uid"; exit 1; }
  done
  users[$service]=$uid
  echo "$service runs as the user $uid"
done
# Each service's files are where docs/install.md ("The data folder and the volume") puts them: the settings, the first-run file and the startup logs in
# its data folder (/data), the certificate, the secret store and the rest in its volume (/volume). `find` prints what is in the wrong place.
for service in console "${@#dbdatakit-}"; do
  run() { docker compose -f "$file" exec -T "$service" sh -c "$1"; }
  case $service in
    console) settings=/data/settings.yaml; extra='test -f /data/FIRST-RUN.txt && test -f /volume/instances.yaml && test -d /volume/secrets/keys' ;;
    gateway) settings=/data/config/server.yaml; extra='test -S /volume/run/local/channel.sock' ;;
    runner) settings=; extra='test -d /volume/run && test -d /volume/cache && test -d /volume/scratch' ;;
    *) settings=; extra=true ;;
  esac
  [[ -z $settings ]] || run "test -f $settings" || { echo "$service has no settings file $settings in its data folder"; exit 1; }
  run "test -d /data/logs/dbdatakit-$service" || { echo "$service has no startup logs folder /data/logs/dbdatakit-$service in its data folder"; exit 1; }
  run 'ls /volume/*.pfx > /dev/null' || { echo "$service has no certificate in its volume"; exit 1; }
  run "$extra" || { echo "$service is missing a file of its volume or data folder: $extra"; exit 1; }
  misplaced=$(run 'find /data \( -name "*.pfx" -o -name tls-pfx-password -o -name secrets -o -name dataprotection -o -name state.db -o -name "*.duckdb" -o -name instances.yaml -o -name "*.sock" \) -print')
  [[ -z $misplaced ]] || { echo "$service keeps files of its volume in its data folder: $misplaced"; exit 1; }
  echo "$service keeps its settings and logs in /data and its certificate and keys in /volume"
done
# No container mounts another service's folders: <service>-volume is mounted by <service> alone, <service>-data by <service> and its one-off
# <service>-join; the Gateway's local admin channel is in gateway-volume, so no other container reaches it.
while read -r owner names; do
  for name in $names; do
    folder=${name#*_}
    [[ $folder =~ ^(console|gateway|runner|workspace)-(data|volume)$ ]] || continue
    service=${BASH_REMATCH[1]}
    if [[ ${BASH_REMATCH[2]} == volume ]]; then allowed=$service; else allowed="$service $service-join"; fi
    [[ " $allowed " == *" $owner "* ]] || { echo "the container of $owner mounts $folder, which is $service's own"; exit 1; }
  done
done <<< "$(docker inspect -f '{{index .Config.Labels "com.docker.compose.service"}}{{range .Mounts}} {{.Name}}{{end}}' $(docker compose -f "$file" ps -a -q))"
echo "no container mounts another service's data folder or volume"
if [[ " $* " == *" dbdatakit-gateway "* ]]; then
  # a command in the Gateway's container reaches the running Gateway through the socket in its volume
  answer=$(docker compose -f "$file" exec -T gateway dbdatakit-gateway access mask-key-status 2>&1) || { echo "the Gateway's local admin channel did not answer: $answer"; exit 1; }
  echo "the Gateway's local admin channel answers in its container: $answer"
fi
waiting=$(docker compose -f "$file" exec -T console find /join -name join-request.yaml)
[[ -z $waiting ]] || { echo "join requests were left in the shared volume: $waiting"; exit 1; }
# a member that joined gets no new request when the console starts again
docker compose -f "$file" restart console
docker compose -f "$file" up -d --wait console
waiting=$(docker compose -f "$file" exec -T console find /join -name join-request.yaml)
[[ -z $waiting ]] || { echo "the console wrote a join request again after its restart: $waiting"; exit 1; }
echo "no join request was written again after the console restarted"
if [[ -n $runtime ]]; then
  # the package and the script are copied into the Runner's container and run there as the Runner's user
  docker compose -f "$file" cp "$runtime" runner:/tmp/build-runtime
  docker compose -f "$file" cp "$(dirname "$0")/build-refresh.sh" runner:/tmp/build-refresh.sh
  docker compose -f "$file" exec -T runner sh /tmp/build-refresh.sh /tmp/build-runtime /tmp/build-refresh
fi
