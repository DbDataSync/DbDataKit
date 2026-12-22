#!/usr/bin/env bash
# The host service from its own image on Docker (docs/host-service.md, "The host in its own image"): one `docker run` of the host image installs it
# (`dbdatakit host install` creates the host's container from host.yaml), and the host starts the console, the Gateway and the Runner on its state
# container. Then, each with its time:
#   - the machine's dbdatakit command (`dbdatakit host wrapper`) runs a command in the running host, and a command passed to the console;
#   - the platform restarts (systemctl restart docker) and the restart policy brings the host back, which starts the services again;
#   - the host's process is killed and the platform starts its container again;
#   - with the host's container stopped, the command runs in a one-off container of the image the host's record names, and the stopped host stays
#     stopped until it is started;
#   - the host's record is read back through the platform's API: from a time, after a cursor, and followed while a service's container stops and
#     the host starts it again (a warning);
#   - a handover to a second host image: the next host takes the lock, starts the services and becomes ready, and the first removes its own container;
#   - a handover to an image whose host fails at its start (it changes host.yaml first) is refused after its limit: the running host removes it, puts
#     host.yaml and the host folders back and starts the services again.
# Run as root (the host holds the platform's socket), on a machine with Docker under systemd, from the root of the repository:
#   sudo DbDataHost/tests/check-host-image.sh <host image> console=<image> gateway=<image> runner=<image> runtime=<image> state=<image>
# It uses the host's own places (/etc/dbdatakit, the prefix dbdatakit), so it refuses to start where /etc/dbdatakit is there, and removes the
# containers, volumes, networks and folders it made when it ends.
set -euo pipefail
[[ $# -ge 6 ]] || { sed -n '2,20p' "$0" >&2; exit 2; }
[[ $(id -u) == 0 ]] || { echo "check-host-image.sh runs as root, as the host does" >&2; exit 2; }
host_image=$1; shift
folders=/etc/dbdatakit
[[ ! -e $folders ]] || { echo "$folders is there: the check runs the host in its own places, so run it on a machine without one" >&2; exit 2; }
declare -A images=()
for given in "$@"; do images[${given%%=*}]=${given#*=}; done
for needed in console gateway runner runtime state; do
  [[ -n ${images[$needed]:-} ]] || { echo "name the image $needed=<image>" >&2; exit 2; }
done

work=$(mktemp -d /tmp/dbdatakit-host-image-check.XXXXXX)
second=dbdatakit-host:check-second broken=dbdatakit-host:check-broken
follower=
cleanup() {
  status=$?
  [[ -z $follower ]] || kill "$follower" 2> /dev/null || true
  if [[ $status != 0 ]]; then
    for container in $(docker ps -aq --filter label=dbdatakit.host.self=dbdatakit) $(docker ps -aq --filter label=dbdatakit.host=dbdatakit); do
      echo "--- $(docker inspect -f '{{.Name}} {{.State.Status}} {{.RestartCount}}' "$container")"; docker logs --tail 80 "$container" 2>&1 || true
    done
  fi
  docker rm -f $(docker ps -aq --filter label=dbdatakit.host.self=dbdatakit) $(docker ps -aq --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  docker network rm $(docker network ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  docker volume rm $(docker volume ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  docker rmi "$second" "$broken" > /dev/null 2>&1 || true
  rm -rf "$folders" "$work"
  exit $status
}
trap cleanup EXIT
trap "exit 143" TERM INT

declare -A took=()
clock() { date +%s; }
id_of() { docker image inspect --format '{{.Id}}' "$1"; }
state() {
  local seen
  seen=$(docker inspect -f '{{.State.Status}} {{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' "$1" 2> /dev/null) && echo "$seen" || echo gone
}
# waits until the container runs and its health check passes
ready() {
  local name=$1 limit=${2:-600} seen
  for _ in $(seq 1 "$limit"); do
    seen=$(state "$name")
    [[ $seen == "running healthy" ]] && return 0
    sleep 1
  done
  echo "the container $name is $seen, not running and healthy, after $limit s"
  return 1
}
# every service the host started runs and answers its health check
services_up() {
  for name in dbdatakit-console dbdatakit-gateway dbdatakit-runner; do
    [[ $(state "$name") == "running healthy" ]] || { echo "$name is $(state "$name") $1"; return 1; }
  done
}

# the settings: the three services and the state container from the images given, by their ids, and the runtime image of sandboxed runs
mkdir -p "$folders"
chmod 0755 "$folders"
{
  echo "schema: host/1"
  echo "runtime: $(id_of "${images[runtime]}")"
  echo "services:"
  for service in console gateway runner; do
    echo "  $service:"
    echo "    image: $(id_of "${images[$service]}")"
  done
  echo "state:"
  echo "  engine: postgres"
  echo "  image: $(id_of "${images[state]}")"
} > "$folders/host.yaml"
cp "$folders/host.yaml" "$work/host.yaml"

# the machine's command, as the host image prints it
docker run --rm "$host_image" host wrapper > "$work/dbdatakit"
chmod 0755 "$work/dbdatakit"
dbdatakit() { "$work/dbdatakit" "$@" < /dev/null; }

# 1. the install: one docker run of the host image, which creates the host's container and waits until it is ready
mark=$(clock)
docker run --rm --security-opt label=disable --volume /var/run/docker.sock:/var/run/docker.sock --volume "$folders:$folders" "$host_image" host install --wait 600
took[install]=$(( $(clock) - mark ))
ready dbdatakit 5
services_up "after the install"
[[ $(docker inspect -f '{{.HostConfig.RestartPolicy.Name}}' dbdatakit) == unless-stopped ]] || { echo "the host's restart policy is not unless-stopped"; exit 1; }
[[ $(< "$folders/host-container/image") == $(id_of "$host_image") ]] || { echo "the host's record names $(< "$folders/host-container/image"), not the host image"; exit 1; }
echo "the install made the host's container and the host started the services in ${took[install]} s"

# 2. the command with a host running: it runs in the host's container (where `host health` answers), and a console command passes to the console
dbdatakit host health || { echo "the command did not run in the running host's container"; exit 1; }
dbdatakit status | tee "$work/status.txt"
grep -q '^console  *running, healthy' "$work/status.txt" || { echo "status does not list the console as running and healthy"; exit 1; }
joined() {
  local listed
  for _ in $(seq 1 90); do
    listed=$(dbdatakit instance list --format json 2> /dev/null || true)
    if jq -e '[.data.instances[]? | select(.ready == true) | .url | capture("^https://(?<s>[a-z]+):").s] | (index("gateway") != null and index("runner") != null)' \
      <<< "$listed" > /dev/null 2>&1; then return 0; fi
    sleep 2
  done
  echo "the Gateway and the Runner are not both listed as ready by the console $1: $listed"
  return 1
}
joined "after the install"
echo "the command ran in the running host, and the console, asked through it, lists the Gateway and the Runner as joined"

# 3. the platform restarts: the restart policy brings the host back, and it starts the services again. Without systemd (a container that runs
# dockerd itself) the platform is not restarted, and the check says so; CI's runners have it
if [[ -d /run/systemd/system ]]; then
  mark=$(clock)
  systemctl restart docker
  ready dbdatakit 600
  for _ in $(seq 1 300); do services_up "" > /dev/null 2>&1 && break; sleep 1; done
  services_up "after the platform restarted"
  took[platform]=$(( $(clock) - mark ))
  echo "after the platform restarted, the host was back and the services answered in ${took[platform]} s"
else
  took[platform]="not run (no systemd)"
  echo "no systemd on this machine: the platform's restart is not checked"
fi

# 4. the host's process dies: the platform starts its container again
mark=$(clock)
restarts=$(docker inspect -f '{{.RestartCount}}' dbdatakit)
kill -9 "$(docker inspect -f '{{.State.Pid}}' dbdatakit)"
for _ in $(seq 1 120); do [[ $(docker inspect -f '{{.RestartCount}}' dbdatakit) -gt $restarts ]] && break; sleep 1; done
[[ $(docker inspect -f '{{.RestartCount}}' dbdatakit) -gt $restarts ]] || { echo "the platform did not start the host's container again after its process was killed"; exit 1; }
ready dbdatakit 300
services_up "after the host's process was killed"
took[crash]=$(( $(clock) - mark ))
echo "after its process was killed, the host was back and ready in ${took[crash]} s"

# 5. no host runs: the command runs in a one-off container of the recorded image, and the stopped host stays stopped
# the time is taken in whole seconds, so it is taken 2 s after the last entry it must leave out, and 1 s before the first it must keep
sleep 2
since=$(date -u +%Y-%m-%dT%H:%M:%SZ)
sleep 1
docker stop dbdatakit > /dev/null
mark=$(clock)
before=$(docker ps -aq | wc -l)
dbdatakit status | tee "$work/status-alone.txt"
grep -q '^runner  *running' "$work/status-alone.txt" || { echo "status in a one-off container does not list the Runner"; exit 1; }
if dbdatakit host health 2> /dev/null; then echo "the command ran in a host that is ready, and no host runs"; exit 1; fi
[[ $(docker ps -aq | wc -l) == "$before" ]] || { echo "the one-off container is left behind"; exit 1; }
took[oneoff]=$(( $(clock) - mark ))
sleep 5
[[ $(state dbdatakit) == "exited "* ]] || { echo "the stopped host is $(state dbdatakit); the restart policy brought it back"; exit 1; }
docker start dbdatakit > /dev/null
ready dbdatakit 300
echo "with the host stopped, the command ran in a one-off container of the recorded image (${took[oneoff]} s), and the host stayed stopped until started"

# 6. the host's record through the platform's API: from a time, after a cursor, and followed
mark=$(clock)
dbdatakit journal --since "$since" --no-follow > "$work/since.txt"
dbdatakit journal --boot --no-follow > "$work/boot.txt"
# the host became ready at the install, after the platform's restart (where it ran), after the crash and at the start after the stop
starts=3
[[ ${took[platform]} == "not run"* ]] || starts=4
python3 -I - "$work/since.txt" "$work/boot.txt" "$starts" <<'PY'
import json, sys
def entries(path):
    found = [json.loads(line) for line in open(path) if line.strip()]
    for entry in found:
        assert set(entry) == {"MESSAGE", "PRIORITY", "__CURSOR"}, entry
    return found
since, boot = entries(sys.argv[1]), entries(sys.argv[2])
ready = lambda found: [e for e in found if "is ready after" in e["MESSAGE"]]
# from the time on: the start after the stop alone; from the machine's start: every start
assert len(ready(since)) == 1, f"{len(ready(since))} entries of the host becoming ready from the time on, not 1"
assert len(ready(boot)) == int(sys.argv[3]), f"{len(ready(boot))} entries of the host becoming ready since the machine's start, not {sys.argv[3]}"
assert all(e["PRIORITY"] == "6" for e in ready(boot)), "an entry of information is not at priority 6"
print(f"the journal from the time: {len(since)} entries; from the machine's start: {len(boot)}")
PY
cursor=$(python3 -I -c 'import json,sys; print([json.loads(l) for l in open(sys.argv[1]) if l.strip()][-1]["__CURSOR"])' "$work/since.txt")
dbdatakit journal --after "$cursor" --no-follow > "$work/after.txt"
if grep -qF "\"__CURSOR\":\"$cursor\"" "$work/after.txt"; then echo "the journal after a cursor gives the cursor's own entry again"; exit 1; fi
# followed: a service's container stops, and the host's warning that it starts it again arrives while the journal follows
docker exec dbdatakit timeout 120 /opt/dbdatakit/dbdatakit journal > "$work/follow.txt" &
follower=$!
sleep 3
docker stop dbdatakit-runner > /dev/null
stopped_warning() { grep '"PRIORITY":"4"' "$work/follow.txt" | grep -q 'container dbdatakit-runner stopped'; }
for _ in $(seq 1 60); do stopped_warning && break; sleep 1; done
stopped_warning || { cat "$work/follow.txt"; echo "the followed journal has no warning that the Runner's container stopped"; exit 1; }
kill "$follower" 2> /dev/null || true
follower=
docker exec dbdatakit pkill -f 'dbdatakit journal' || true
for _ in $(seq 1 120); do services_up "" > /dev/null 2>&1 && break; sleep 1; done
took[journal]=$(( $(clock) - mark ))
echo "the journal read the host's log from a time, after a cursor, and followed it to the warning that the Runner stopped (${took[journal]} s)"

# 7. a handover to a second host image
printf 'FROM %s\nLABEL org.dbdatakit.check=second-host\n' "$host_image" | docker build -q -t "$second" - > /dev/null
mark=$(clock)
dbdatakit host handover --image "$second" --wait 600 | tee "$work/handover.txt"
took[handover]=$(( $(clock) - mark ))
for _ in $(seq 1 30); do [[ $(state dbdatakit) == gone ]] && break; sleep 1; done
[[ $(state dbdatakit) == gone ]] || { echo "the first host's container is $(state dbdatakit), not removed"; exit 1; }
ready dbdatakit-next 5
[[ $(docker inspect -f '{{.Image}}' dbdatakit-next) == $(id_of "$second") ]] || { echo "the next host does not run the second image"; exit 1; }
[[ $(< "$folders/host-container/name") == dbdatakit-next && $(< "$folders/host-container/image") == $(id_of "$second") ]] \
  || { echo "the host's record names $(< "$folders/host-container/name") on $(< "$folders/host-container/image")"; exit 1; }
services_up "after the handover"
joined "after the handover"
dbdatakit host health || { echo "after the handover the command does not run in the next host"; exit 1; }
handover_says=$(grep -o 'The handover took [0-9]* s' "$work/handover.txt" || true)
echo "the handover to the second image took ${took[handover]} s ($handover_says); the first host removed its own container"

# 8. a handover to a host that fails at its start: refused after its limit, and the way back put in place
printf 'FROM %s\nENTRYPOINT ["/bin/sh", "-c", "echo \\"# written by a host that fails\\" >> /etc/dbdatakit/host.yaml; exit 1"]\n' "$second" | docker build -q -t "$broken" - > /dev/null
cp "$folders/host.yaml" "$work/host-before.yaml"
mark=$(clock)
if dbdatakit host handover --image "$broken" --wait 45 | tee "$work/refused.txt"; then echo "the handover to a host that fails at its start was not refused"; exit 1; fi
took[refused]=$(( $(clock) - mark ))
grep -q 'The handover is refused' "$work/refused.txt" || { echo "the refused handover does not say so"; exit 1; }
[[ $(state dbdatakit) == gone ]] || { echo "the failed host's container is $(state dbdatakit), not removed"; exit 1; }
cmp -s "$folders/host.yaml" "$work/host-before.yaml" || { diff "$work/host-before.yaml" "$folders/host.yaml"; echo "host.yaml is not as it was before the refused handover"; exit 1; }
ready dbdatakit-next 300
for _ in $(seq 1 300); do services_up "" > /dev/null 2>&1 && break; sleep 1; done
services_up "after the refused handover"
joined "after the refused handover"
[[ $(< "$folders/host-container/image") == $(id_of "$second") ]] || { echo "after the refused handover the record names another image"; exit 1; }
took[back]=$(( $(clock) - mark ))
echo "the handover to a failing host was refused after its limit; host.yaml was put back and the services answered again ${took[back]} s after it began"

[[ ${took[platform]} == "not run"* ]] || took[platform]="${took[platform]} s"
summary="| ${took[install]} s | ${took[platform]} | ${took[crash]} s | ${took[oneoff]} s | ${took[journal]} s | ${took[handover]} s | ${took[back]} s |"
echo "install, platform restart, crash, one-off command, journal, handover, refused handover and back: $summary"
if [[ -n ${GITHUB_STEP_SUMMARY:-} ]]; then
  {
    echo "### The host service from its own image on Docker"
    echo
    echo "| Install | Platform restart to services up | Crash to ready | One-off command | Journal | Handover | Refused handover (limit 45 s) to services up |"
    echo "| --- | --- | --- | --- | --- | --- | --- |"
    echo "$summary"
  } >> "$GITHUB_STEP_SUMMARY"
fi
