#!/usr/bin/env bash
# A machine's services join a console on another machine (docs/host-service.md, "Joining a console on another machine"), with two host services on
# one machine standing for two machines: the first (prefix ddk1) runs the console alone, the second (prefix ddk2) a Runner. The console makes one
# single-use token for the second machine's services; `dbdatakit join` spends it, writes the console into the second host's settings, and each
# service joins at the host's next start, called back at this machine's address. Then:
#   - a token that names another service, one that was used, and one that has expired are refused, each naming why;
#   - a Gateway added to the second host's services later joins at the host's next start, with no command.
# Run as root (the hosts make each host folder for its service's account), with the images built and the host's program published:
#   sudo DbDataHost/tests/check-remote-join.sh <the dbdatakit program> console=<image> runner=<image> gateway=<image>
# The state containers' image is postgres:17 unless DBDATAKIT_TEST_STATE_IMAGE names another. The second host's services publish the ports the console
# calls them at (7840, 7822), and the console 7800 and its listener for peers 7802, on this machine's addresses; it removes what it made when it ends.
set -euo pipefail
program=$1; shift
[[ $(id -u) == 0 ]] || { echo "check-remote-join.sh runs as root, as the host service does" >&2; exit 2; }

root=$(mktemp -d /tmp/dbdatakit-remote-join.XXXXXX)
chmod 0755 "$root"
one_pid= two_pid=
cleanup() {
  status=$?
  for pid in $one_pid $two_pid; do kill "$pid" 2> /dev/null || true; done
  wait 2> /dev/null || true
  echo "--- the console's host service"; cat "$root/one.log" 2> /dev/null || true
  echo "--- the second machine's host service"; cat "$root/two.log" 2> /dev/null || true
  for prefix in ddk1 ddk2; do
    if [[ $status != 0 ]]; then
      for container in $(docker ps -aq --filter label=dbdatakit.host=$prefix); do
        echo "--- $(docker inspect -f '{{.Name}}' "$container")"; docker logs --tail 60 "$container" 2>&1 || true
      done
    fi
    docker rm -f $(docker ps -aq --filter label=dbdatakit.host=$prefix) > /dev/null 2>&1 || true
    docker network rm $(docker network ls -q --filter label=dbdatakit.host=$prefix) > /dev/null 2>&1 || true
    docker volume rm $(docker volume ls -q --filter label=dbdatakit.host=$prefix) > /dev/null 2>&1 || true
  done
  rm -rf "$root"
  exit $status
}
trap cleanup EXIT

declare -A images=()
for given in "$@"; do images[${given%%=*}]=$(docker image inspect --format '{{.Id}}' "${given#*=}"); done
for service in console runner gateway; do [[ -n ${images[$service]:-} ]] || { echo "name the $service's image: $service=<image>" >&2; exit 2; }; done
state_image=$(docker image inspect --format '{{.Id}}' "${DBDATAKIT_TEST_STATE_IMAGE:-postgres:17}")
# the address the console and the services reach this machine at, as two machines would reach each other
machine=$(hostname -I | awk '{ print $1 }')
console_url=https://$machine:7800
# where a peer joins: the console's listener for peers
peers_url=https://$machine:7802
mkdir -m 0755 "$root/one" "$root/two"

cat > "$root/one.yaml" <<EOF
schema: host/1
prefix: ddk1
folders: $root/one
watch_seconds: 2
services:
  console:
    image: ${images[console]}
state:
  engine: postgres
  image: $state_image
EOF
# the second machine's settings: its services, then the console section `dbdatakit join` adds at the end
two_settings() {
  echo "schema: host/1"
  echo "prefix: ddk2"
  echo "folders: $root/two"
  echo "watch_seconds: 2"
  echo "state:"
  echo "  engine: postgres"
  echo "  image: $state_image"
  echo "services:"
  for service in "$@"; do
    echo "  $service:"
    echo "    image: ${images[$service]}"
  done
}
two_settings runner > "$root/two.yaml"

"$program" serve --settings "$root/one.yaml" > "$root/one.log" 2>&1 &
one_pid=$!
for _ in $(seq 1 90); do curl --noproxy "*" -skf "$console_url/version" > /dev/null && break; sleep 2; done
curl --noproxy "*" -skf "$console_url/version" | grep -q '"product":"dbdatakit-console"' || { echo "the console does not answer at $console_url"; exit 1; }

# the console's command line, through the first host: a machine's token and the command that spends it
invite() { "$program" setup invite host "$@" --machine "$machine" --url "$console_url" --format json --settings "$root/one.yaml"; }
made=$(invite runner gateway)
token=$(jq -r .data.token <<< "$made")
thumbprint=$(jq -r .data.suite_root <<< "$made")
jq -e --arg c "sudo dbdatakit join --console $peers_url --token $token --suite-root $thumbprint --machine $machine" '.data.command == $c' <<< "$made" > /dev/null \
  || { echo "the console printed another command: $made"; exit 1; }
# a token that ends in a minute, spent at the end of the check once it has ended
expiring=$(invite runner --minutes 1 | jq -r .data.token)
expiring_made=$SECONDS
# join reads the token piped in (--token -); the machine's own join below runs the command as printed, the token after --token
join() { "$program" join --console "$peers_url" --token - --suite-root "$thumbprint" --machine "$machine" --settings "$root/two.yaml"; }

# a token for the Workspace alone does not join a machine that runs a Runner, and the refusal names both
workspace=$(invite workspace | jq -r .data.token)
if join <<< "$workspace" > "$root/refused.txt" 2>&1; then echo "a token for the workspace joined the runner's machine"; exit 1; fi
grep -q "the runner is not among the services the token names (workspace)" "$root/refused.txt" || { echo "the refusal does not say why:"; cat "$root/refused.txt"; exit 1; }
! grep -q '^console:' "$root/two.yaml" || { echo "a refused join wrote the console into the settings"; exit 1; }
echo "a token that names another service is refused, naming the services it names"

"$program" join --console "$peers_url" --token "$token" --suite-root "$thumbprint" --machine "$machine" --settings "$root/two.yaml"
grep -q "^  address: $peers_url\$" "$root/two.yaml" && grep -q "^  suite_root: $thumbprint\$" "$root/two.yaml" && grep -q "^  machine: $machine\$" "$root/two.yaml" \
  || { echo "the join did not write the console into the settings:"; cat "$root/two.yaml"; exit 1; }
echo "the second machine joined the console, and its settings name the console and the suite's root"

if join <<< "$token" > "$root/refused.txt" 2>&1; then echo "the token joined a second time"; exit 1; fi
grep -q "The join token was already used" "$root/refused.txt" || { echo "the refusal does not say why:"; cat "$root/refused.txt"; exit 1; }
echo "a token that was used is refused, saying so"

# a second token for a machine that holds a host's certificate joins nothing: the machine is forgotten on the console first
again=$(invite runner | jq -r .data.token)
if join <<< "$again" > "$root/refused.txt" 2>&1; then echo "a second token joined a machine that holds a certificate"; exit 1; fi
grep -q "holds a host's certificate already" "$root/refused.txt" || { echo "the refusal does not say why:"; cat "$root/refused.txt"; exit 1; }
echo "a second join of a machine that holds a certificate is refused, saying so"

console() { docker exec ddk1-console dbdatakit-console "$@"; }
# a service joined when the console lists it at this machine's address and its port, ready
wait_joined() {
  local service=$1 port=$2 listed=
  for _ in $(seq 1 120); do
    listed=$(console instance list --format json 2> /dev/null || true)
    if jq -e --arg u "https://$machine:$port" '.data.instances[]? | select((.url | startswith($u)) and .ready == true)' <<< "$listed" > /dev/null; then break; fi
    sleep 2
  done
  jq -e --arg u "https://$machine:$port" '.data.instances[]? | select((.url | startswith($u)) and .ready == true)' <<< "$listed" > /dev/null \
    || { echo "the $service did not join the console at https://$machine:$port: $listed"; exit 1; }
  [[ ! -e $root/two/$service/join-request.yaml ]] || { echo "the $service's join request is still in its host folder"; exit 1; }
}

"$program" serve --settings "$root/two.yaml" > "$root/two.log" 2>&1 &
two_pid=$!
wait_joined runner 7840
console host list --format json | jq -e --arg m "$machine" '.data.hosts[] | select(.machine == $m)' > /dev/null || { echo "the console does not list the machine"; exit 1; }
echo "the runner joined the console on the other machine, called back at https://$machine:7840"

# a Gateway added to the machine's services joins at the host's next start, with no command
kill "$two_pid"; wait "$two_pid" || true
console_section=$(sed -n '/^console:/,$p' "$root/two.yaml")
{ two_settings runner gateway; echo "$console_section"; } > "$root/two.yaml"
"$program" serve --settings "$root/two.yaml" >> "$root/two.log" 2>&1 &
two_pid=$!
wait_joined gateway 7822
echo "a Gateway added to the machine's services later joined with no command"

# the token made at the start has ended by now
(( SECONDS - expiring_made > 65 )) || sleep $(( 66 - (SECONDS - expiring_made) ))
if join <<< "$expiring" > "$root/refused.txt" 2>&1; then echo "an expired token joined"; exit 1; fi
grep -q "The join token expired at" "$root/refused.txt" || { echo "the refusal does not say why:"; cat "$root/refused.txt"; exit 1; }
echo "a token that has expired is refused, saying when it ended"
