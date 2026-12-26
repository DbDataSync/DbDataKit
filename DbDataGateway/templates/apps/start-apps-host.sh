#!/usr/bin/env bash
# Starts the console and a Gateway with its identity home and apps host through the host service, on this machine, and publishes the sample apps:
# the setup of the apps test (docs/apps-testing.md, "Start the suite with the apps host"). Run it as root from anywhere; run it again to start what
# stopped, and with --stop to remove everything it made.
#
#   sudo DbDataGateway/templates/apps/start-apps-host.sh [--host <program>] [--folders <folder>] [--console <image>] [--gateway <image>] [--state <image>]
#   sudo DbDataGateway/templates/apps/start-apps-host.sh --stop [--host <program>] [--folders <folder>]
#
# --host      the host service's program (default /tmp/host/dbdatakit: `dotnet publish DbDataHost/src/DbDataHost -c Release -o /tmp/host`)
# --folders   the folder of the host's settings, the services' host folders and the host's log (default /tmp/apps-host)
# --console, --gateway   the services' images, built on this machine (default dbdatakit-console:dev and dbdatakit-gateway:dev); the host's
#             settings name each by its id
# --state     the PostgreSQL image of the state container the host starts for both services (default postgres:17)
#
# What it does, step by step:
#  1. writes the host's settings (host.yaml): the two services, each image by its id, the Gateway's public listener (7820) as the one port it
#     publishes, and the state database in a PostgreSQL container the host starts, which gives each service its own login;
#  2. writes the Gateway's server.yaml with the module flightsql (the identity home is on in every Gateway that serves https, at /-/identity on
#     the public listener), and starts the host service in the background (its log is <folders>/host.log); the host joins the Gateway to the
#     console, and the console signs people in through that home;
#  3. registers the apps host as a public client of the identity home with the return address https://localhost:7820/-/apps/-/callback, writes
#     its client id into the Gateway's server.yaml, adds the module apps and restarts the Gateway: the apps host needs the client id at its start.
#     No module has a listen of its own: the identity home and the apps host answer under /-/ on the public listener;
#  4. copies the sample apps into the Gateway's container and publishes them (publish-samples.sh): the instances notes, front and views.
# A run on a machine where this already ran keeps the Gateway's server.yaml and its client id, and starts the host service when it stopped.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
host=/tmp/host/dbdatakit
folders=/tmp/apps-host
console_image=dbdatakit-console:dev
gateway_image=dbdatakit-gateway:dev
state_image=postgres:17
stop=false
while [[ $# -gt 0 ]]; do
  case "$1" in
    --host) host=$2; shift 2 ;;
    --folders) folders=$2; shift 2 ;;
    --console) console_image=$2; shift 2 ;;
    --gateway) gateway_image=$2; shift 2 ;;
    --state) state_image=$2; shift 2 ;;
    --stop) stop=true; shift ;;
    *) sed -n '2,13p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//' >&2; exit 2 ;;
  esac
done
[[ $(id -u) == 0 ]] || { echo "Run it as root (sudo): the host service starts containers and owns the services' host folders." >&2; exit 2; }
[[ -x $host ]] || { echo "No host service's program at $host. Publish it: dotnet publish DbDataHost/src/DbDataHost -c Release -o /tmp/host" >&2; exit 2; }
settings=$folders/host.yaml
config=$folders/gateway/config/server.yaml
pid_file=$folders/host.pid

running() { [[ -f $pid_file ]] && kill -0 "$(cat "$pid_file")" 2> /dev/null; }

if [[ $stop == true ]]; then
  if running; then
    kill "$(cat "$pid_file")"
    for _ in $(seq 1 30); do running || break; sleep 1; done
  fi
  # what the host made for these two services: their containers and the state container, their volumes, their networks
  docker rm -f dbdatakit-console dbdatakit-gateway dbdatakit-state > /dev/null 2>&1 || true
  docker volume rm dbdatakit-console dbdatakit-gateway dbdatakit-state > /dev/null 2>&1 || true
  docker network rm dbdatakit-console-gateway dbdatakit-state-console dbdatakit-state-gateway > /dev/null 2>&1 || true
  rm -rf "$folders"
  echo "Stopped the host service and removed its containers, volumes and networks, and $folders."
  exit 0
fi

image_id() { docker image inspect --format '{{.Id}}' "$1" 2> /dev/null || { echo "There is no image $1 on this machine. Build it as dist/images/Dockerfile.base says, or pull it." >&2; exit 2; }; }
console_id=$(image_id "$console_image")
gateway_id=$(image_id "$gateway_image")
state_id=$(image_id "$state_image")
gateway_user=$(docker image inspect --format '{{.Config.User}}' "$gateway_id")

# 1. the host's settings; the folder that holds the services' host folders is root's and closed to other accounts' writes
install -d -m 0755 "$folders"
cat > "$settings" <<YAML
schema: host/1
folders: $folders
services:
  console:
    image: $console_id
  gateway:
    image: $gateway_id
    publish: [7820]
state:
  engine: postgres
  image: $state_id
YAML
echo "Wrote $settings."

# 2. the Gateway's settings before its first start: no apps host yet, since it cannot start without its client at the home
if [[ ! -f $config ]]; then
  install -d -m 0700 -o "${gateway_user%%:*}" -g "${gateway_user##*:}" "$folders/gateway" "$folders/gateway/config"
  printf 'modules: [flightsql]\n' > "$config"
  chown "$gateway_user" "$config"
  chmod 0600 "$config"
  echo "Wrote $config; the identity home answers at https://localhost:7820/-/identity."
fi
if running; then
  echo "The host service runs already (process $(cat "$pid_file"))."
else
  # in a session of its own, so a Ctrl+C in this terminal does not stop it
  setsid "$host" serve --settings "$settings" >> "$folders/host.log" 2>&1 < /dev/null &
  echo $! > "$pid_file"
  echo "Started the host service (process $!); its log is $folders/host.log."
fi

# both services answer their health checks; the host started the console first and joined the Gateway to it
healthy() {
  local status
  for _ in $(seq 1 200); do
    running || { tail -n 20 "$folders/host.log" >&2; echo "The host service stopped; its log is $folders/host.log." >&2; exit 1; }
    status=$("$host" status --settings "$settings" 2> /dev/null || true)
    [[ $(grep -cE "^(console|gateway) +running, healthy" <<< "$status") == 2 ]] && { echo "$status"; return; }
    sleep 3
  done
  echo "$status" >&2
  echo "The console and the Gateway did not both answer their health checks within 10 minutes; the host's log is $folders/host.log." >&2
  exit 1
}
healthy

DP=(docker exec dbdatakit-gateway dbdatakit-gateway)
# 3. the apps host's client at the identity home, once; then the module apps with that client
if ! grep -q '^modules:.*apps' "$config"; then
  client=$("${DP[@]}" identity client-add --name "Apps host" --public --redirect https://localhost:7820/-/apps/-/callback --format json \
    | python3 -I -c 'import json, sys; print(json.load(sys.stdin)["data"]["client_id"])')
  sed -i 's/^modules: \[flightsql\]$/modules: [flightsql, apps]/' "$config"
  grep -q '^modules: \[flightsql, apps\]$' "$config" || { echo "$config has another modules: line than this script wrote; add apps to it by hand." >&2; exit 1; }
  printf 'apps: { home: { clientId: %s } }\n' "$client" >> "$config"
  echo "Registered the apps host at the identity home as the client $client and turned on the apps host at https://localhost:7820/-/apps."
  docker restart dbdatakit-gateway > /dev/null
  healthy
fi
# the apps host answers once its script is served
for _ in $(seq 1 60); do curl -skf https://localhost:7820/-/apps/-/shell.js > /dev/null && break; sleep 2; done
curl -skf https://localhost:7820/-/apps/-/shell.js > /dev/null || { echo "The apps host does not answer at https://localhost:7820/-/apps/-/shell.js." >&2; exit 1; }

# 4. the sample apps, copied into the Gateway's /tmp and published there
docker exec dbdatakit-gateway rm -rf /tmp/apps
tar -C "$(dirname "$here")" -c "$(basename "$here")" | docker exec -i dbdatakit-gateway tar -x -C /tmp
docker exec dbdatakit-gateway env DBDATAGATEWAY=dbdatakit-gateway bash /tmp/apps/publish-samples.sh /tmp/apps

cat <<TEXT

The console is on https://localhost:7800 and the Gateway's apps host on https://localhost:7820/-/apps/ (identity home: https://localhost:7820/-/identity).
The sample apps are published as the instances notes, front and views. Go on with step 3 of docs/apps-testing.md.
Stop and remove everything: sudo $0 --stop --host $host --folders $folders
TEXT
