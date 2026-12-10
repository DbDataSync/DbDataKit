#!/usr/bin/env bash
# Starts a compose file of this folder from the images already built (dist/images) and checks that each server the console's settings list joined it at
# its start, with nothing typed: the console lists the server as ready, the join request it wrote is gone from the shared volume `join`, and a restart
# of the console writes no new one. It also checks that each service runs as its image's own user: not root, and not the user of another service.
# usage: dist/compose/check.sh <compose file> <product of a member, as the console lists it>...
set -euo pipefail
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
waiting=$(docker compose -f "$file" exec -T console find /join -name join-request.yaml)
[[ -z $waiting ]] || { echo "join requests were left in the shared volume: $waiting"; exit 1; }
# a member that joined gets no new request when the console starts again
docker compose -f "$file" restart console
docker compose -f "$file" up -d --wait console
waiting=$(docker compose -f "$file" exec -T console find /join -name join-request.yaml)
[[ -z $waiting ]] || { echo "the console wrote a join request again after its restart: $waiting"; exit 1; }
echo "no join request was written again after the console restarted"
