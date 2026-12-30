#!/usr/bin/env bash
# The install on Linux (docs/host-service.md, "Install it on Linux"), from a release made on this machine: the services' images are pushed to a
# registry on this machine, so each is named by its digest in the release's images.json, as a release names them; the host's zip, images.json and
# SHA256SUMS are served as GitHub's releases API lists them (dist/tests/fake_releases.py); install.sh --system installs the host service from them.
# The release's state image (`state`) is the PostgreSQL image the host starts as the state database, and its host image (`host`) the image the host
# runs from: the install puts no program and no unit on the machine.
# First `install.sh --system --state-database none`: the release's files, host.yaml without a state section and the machine's dbdatakit command
# are in place, and no container is made. That install is removed, and then `install.sh --system` with the default state database: host.yaml names
# the state container, and the install starts the host's container of the host image itself. With nothing typed between, the four services answer their health checks on the state container, each with the
# login the host made, and the console lists the Gateway, the Runner and the Workspace as ready. Then a Build package runs as a task of the Runner:
# it copies a table of a source database into a target database, both on the state container, with the two connections in the Runner's catalog
# and their logins in the Runner's secret store, never in a variable (DbDataHost/tests/check-build-package.sh). The Runner's store is then given
# a password its login does not take, and `dbdatakit state reset runner` puts the two back in step (DbDataHost/tests/check-state-reset.sh). A
# second install changes nothing, leaves the host's container running and prints the upgrade to the release.
# Last, this machine stands for a second one: a console runs alone from the release's program (prefix ddk1), and `install.sh --system -- join` installs
# the host with a token for the Runner of the group eu. A refused join leaves the host stopped with the console's message; then, with the token on
# standard input, host.yaml names the Runner of group eu alone, no console container of this host runs, and the Runner joins the console.
# Run as root, as the install and the host service are, from the root of the repository, with the images built, the host's zip packaged
# (DbDataHost/scripts/package.sh <version> <release folder>; the release carries it, and the install on Linux does not use it) and the Build runtime
# package written (DbDataBuild/scripts/publish-runtime.sh linux-x64 <folder>):
#   sudo DbDataHost/tests/check-install.sh --build-runtime <folder> <release folder> <version> <commit> console=<image> gateway=<image> \
#     runner=<image> workspace=<image> runtime=<image> egress=<image> state=<image> host=<image>
# It installs into the places an install uses (/etc/dbdatakit, /usr/local/bin/dbdatakit, the container dbdatakit), so run it where the host service
# is not installed; it refuses to start when they are there, and removes them, the containers, their volumes and networks when it ends.
set -euo pipefail
[[ ${1:-} == --build-runtime && -f ${2:-}/package.yaml ]] || { echo "check-install.sh needs --build-runtime <the Build runtime package's folder> first" >&2; exit 2; }
build_runtime=$(cd "$2" && pwd)
shift 2
release=$(cd "$1" && pwd) version=$2 commit=$3
shift 3
[[ $(id -u) == 0 ]] || { echo "check-install.sh runs as root, as install.sh --system does" >&2; exit 2; }
root=$(pwd)
[[ -f $root/dist/install.sh ]] || { echo "run check-install.sh from the root of the repository" >&2; exit 2; }
for taken in /etc/dbdatakit /usr/local/bin/dbdatakit; do
  [[ ! -e $taken ]] || { echo "$taken is there: the check installs the host service in its own places, so run it on a machine without one" >&2; exit 2; }
done

work=$(mktemp -d /tmp/dbdatakit-install-check.XXXXXX)
port=${DBDATAKIT_TEST_RELEASES_PORT:-8099}
registry_port=${DBDATAKIT_TEST_REGISTRY_PORT:-5000}
registry=localhost:$registry_port
repo=dbdatakit-test/host
server_pid= console_pid=
cleanup() {
  status=$?
  if [[ -n $console_pid ]]; then
    kill "$console_pid" 2> /dev/null || true
    [[ $status == 0 ]] || { echo "--- the console of the second machine's join"; cat "$work/console.log" 2> /dev/null || true; }
    docker rm -f $(docker ps -aq --filter label=dbdatakit.host=ddk1) > /dev/null 2>&1 || true
    docker network rm $(docker network ls -q --filter label=dbdatakit.host=ddk1) > /dev/null 2>&1 || true
    docker volume rm $(docker volume ls -q --filter label=dbdatakit.host=ddk1) > /dev/null 2>&1 || true
  fi
  if [[ $status != 0 ]]; then
    for container in $(docker ps -aq --filter label=dbdatakit.host.self=dbdatakit) $(docker ps -aq --filter label=dbdatakit.host=dbdatakit); do
      echo "--- $(docker inspect -f '{{.Name}}' "$container")"; docker logs --tail 100 "$container" 2>&1 || true
    done
  fi
  [[ -z $server_pid ]] || kill "$server_pid" 2> /dev/null || true
  wait 2> /dev/null || true
  docker rm -f $(docker ps -aq --filter label=dbdatakit.host.self=dbdatakit) > /dev/null 2>&1 || true
  docker rm -f $(docker ps -aq --filter label=dbdatakit.host=dbdatakit) dbdatakit-check-registry > /dev/null 2>&1 || true
  docker network rm $(docker network ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  docker volume rm $(docker volume ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  docker rmi $(docker images --format '{{.Repository}}:{{.Tag}}' | grep "^$registry/") > /dev/null 2>&1 || true
  rm -rf /etc/dbdatakit /usr/local/bin/dbdatakit "$work"
  exit $status
}
trap cleanup EXIT
# a stop by a signal (a time limit) also cleans up
trap "exit 143" TERM INT

# The release: each image pushed to the registry on this machine and named by the digest the push gives, then images.json and SHA256SUMS
docker run -d --name dbdatakit-check-registry -p "127.0.0.1:$registry_port:5000" "${DBDATAKIT_TEST_REGISTRY_IMAGE:-registry:2}" > /dev/null
for _ in $(seq 1 30); do curl -sf "http://127.0.0.1:$registry_port/v2/" > /dev/null && break; sleep 1; done
declare -A images=()
entries=()
for given in "$@"; do
  name=${given%%=*}
  docker tag "${given#*=}" "$registry/dbdatakit-$name:$version"
  docker push "$registry/dbdatakit-$name:$version" > "$work/push.log"
  digest=$(sed -n 's/.*digest: \(sha256:[0-9a-f]\{64\}\).*/\1/p' "$work/push.log" | tail -n 1)
  [[ -n $digest ]] || { cat "$work/push.log"; echo "the push of $name gave no digest"; exit 1; }
  images[$name]=$registry/dbdatakit-$name@$digest
  entries+=("$name=${images[$name]}")
  # the program built for this test trusts only the suite's own releases, so the host would refuse to pull an image this test's release names;
  # each is on the machine by its digest before the host starts, as an administrator pulls an image no suite release attests
  docker pull "${images[$name]}" > /dev/null
done
packages=$work/packages/release-dbdatakit
mkdir -p "$packages"
cp "$release/dbdatakit-v$version-linux-x64.zip" "$packages/"
python3 -I dist/release_images.py write --version "$version" --commit "$commit" --out "$packages/images.json" "${entries[@]}"
(cd "$packages" && sha256sum -- * > SHA256SUMS)
# The release's attestation, signed by a test Sigstore whose trust is bound into install.sh in place of the suite's; a second one signed for
# another workflow is swapped in to check that the install refuses it
image_args=()
for name in "${!images[@]}"; do image_args+=(--image "${images[$name]}"); done
python3 -I dist/tests/sign_release.py trust "$work/sigstore"
subjects=(--file "$packages/dbdatakit-v$version-linux-x64.zip" --file "$packages/images.json" --file "$packages/SHA256SUMS" "${image_args[@]}")
python3 -I dist/tests/sign_release.py sign "$work/sigstore" "$packages/release.sigstore.json" --commit "$commit" "${subjects[@]}"
python3 -I dist/tests/sign_release.py sign "$work/sigstore" "$work/fork.sigstore.json" --signer "https://github.com/someone/fork/.github/workflows/suite-release.yml@refs/heads/main" --commit "$commit" "${subjects[@]}"
python3 -I dist/tests/fake_releases.py --packages "$work/packages" --version "$version" --repo "$repo" --port "$port" &
server_pid=$!
for _ in $(seq 1 30); do curl -sf "http://127.0.0.1:$port/repos/$repo/releases" > /dev/null && break; sleep 1; done
python3 -I dist/dist.py bind --meta DbDataHost/dist.json --out "$work/bound" --repo "$repo" --trust "$work/sigstore/trust.json" > /dev/null
[[ -n ${images[state]:-} ]] || { echo "the release needs the state database's image: state=<image>" >&2; exit 2; }
[[ -n ${images[host]:-} ]] || { echo "the release needs the host image: host=<image>" >&2; exit 2; }

run_install() { local name=$1; shift; bash "$work/bound/install.sh" --system --api-base "http://127.0.0.1:$port" --repo "$repo" --version "$version" "$@" 2>&1 | tee "$work/install-$name.txt"; }
releases=/etc/dbdatakit/releases/$version
# the host's container: the one container of the host image, labelled as the host's own
host_container() { docker ps -aq --filter label=dbdatakit.host.self=dbdatakit; }
# what every install puts in place: the release's files, the machine's command and host.yaml with each image of the release by its digest, and no
# program and no unit
installed() {
  # the release's image list, its hashes and its attestation, which `dbdatakit upgrade --images` and the host read and check
  for file in images.json SHA256SUMS release.sigstore.json; do
    [[ -f $releases/$file ]] || { echo "the release's $file is not in $releases"; exit 1; }
  done
  [[ $(stat -c '%U %a' /etc/dbdatakit/releases) == "root 700" ]] || { echo "/etc/dbdatakit/releases is not root's alone: $(stat -c '%U %a' /etc/dbdatakit/releases)"; exit 1; }
  # the machine's command: the wrapper that runs each command in the host's container, on the host image of the release
  [[ -f /usr/local/bin/dbdatakit && ! -L /usr/local/bin/dbdatakit && -x /usr/local/bin/dbdatakit ]] || { echo "the machine's dbdatakit command is not /usr/local/bin/dbdatakit"; exit 1; }
  grep -q "dbdatakit: the host service's command on this machine" /usr/local/bin/dbdatakit || { cat /usr/local/bin/dbdatakit; echo "/usr/local/bin/dbdatakit is not the host's wrapper"; exit 1; }
  grep -qF "${images[host]}" /usr/local/bin/dbdatakit || { cat /usr/local/bin/dbdatakit; echo "the machine's command does not name the release's host image"; exit 1; }
  [[ ! -e /opt/dbdatakit ]] || { echo "the install put a program in /opt/dbdatakit"; exit 1; }
  [[ ! -e /etc/systemd/system/dbdatakit.service ]] || { echo "the install wrote a unit"; exit 1; }
  for name in console gateway runner workspace; do
    grep -qx "    image: ${images[$name]}" /etc/dbdatakit/host.yaml || { cat /etc/dbdatakit/host.yaml; echo "host.yaml does not name the $name's image of the release"; exit 1; }
  done
  grep -qx "runtime: ${images[runtime]}" /etc/dbdatakit/host.yaml || { cat /etc/dbdatakit/host.yaml; echo "host.yaml does not name the runtime image of the release"; exit 1; }
  [[ $(stat -c '%U %a' /etc/dbdatakit) == "root 755" ]] || { echo "/etc/dbdatakit is not root's with mode 755: $(stat -c '%U %a' /etc/dbdatakit)"; exit 1; }
}

echo "=== install.sh --system of a release attested by another workflow"
cp "$packages/release.sigstore.json" "$work/suite.sigstore.json"
cp "$work/fork.sigstore.json" "$packages/release.sigstore.json"
! run_install fork || { echo "the install of a release attested by another workflow succeeded"; exit 1; }
grep -q "another repository or workflow than" "$work/install-fork.txt" || { echo "the install did not say who signed the release"; exit 1; }
[[ ! -e /etc/dbdatakit && ! -e /usr/local/bin/dbdatakit ]] || { echo "the refused install left files in place"; exit 1; }
cp "$work/suite.sigstore.json" "$packages/release.sigstore.json"
echo "a release attested by another workflow was refused and nothing was installed"

echo "=== install.sh --system --state-database none"
run_install none --state-database none
installed
! grep -q "^state:" /etc/dbdatakit/host.yaml || { cat /etc/dbdatakit/host.yaml; echo "with no state database, host.yaml has a state section"; exit 1; }
[[ -z $(host_container) && -z $(docker ps -aq --filter label=dbdatakit.host=dbdatakit) ]] || { echo "with no state database, the install made a container"; exit 1; }
grep -q "Before the first start, name the state database in host.yaml" "$work/install-none.txt" || { echo "the install did not print the steps for the administrator's database"; exit 1; }
# the machine's command runs in a one-off container of the host image while no host runs
dbdatakit --help > /dev/null || { echo "the machine's command did not run in a one-off container of the host image"; exit 1; }
echo "with no state database the install put the release's files, the machine's command and host.yaml without a state section in place, and started nothing"
rm -rf /etc/dbdatakit /usr/local/bin/dbdatakit

echo "=== install.sh --system"
run_install first
installed
grep -qx "  engine: postgres" /etc/dbdatakit/host.yaml && grep -qx "  image: ${images[state]}" /etc/dbdatakit/host.yaml \
  || { cat /etc/dbdatakit/host.yaml; echo "host.yaml does not name the state container of the release's PostgreSQL image"; exit 1; }
echo "the install put the release's files, the machine's command and host.yaml with each image by its digest and the state container in place"
# the install started the host's container of the release's host image, which the platform starts again at each boot, and waited until it was ready
[[ $(docker inspect -f '{{.Config.Image}} {{.HostConfig.RestartPolicy.Name}} {{.State.Running}}' "$(host_container)") == "${images[host]} unless-stopped true" ]] \
  || { echo "the host's container is $(docker inspect -f '{{.Config.Image}} {{.HostConfig.RestartPolicy.Name}} {{.State.Running}}' "$(host_container)")"; exit 1; }
dbdatakit container health || { echo "the machine's command did not run in the host's container"; exit 1; }
echo "the host runs in its container of the release's host image, and the machine's command runs in it"

# Each service answers its health check, and the console lists the Gateway, the Runner and the Workspace at their containers' host names as ready
for _ in $(seq 1 100); do
  status=$(dbdatakit status 2>&1 || true)
  [[ $(grep -cE "^(console|gateway|runner|workspace) +running, healthy" <<< "$status") == 4 ]] && break
  sleep 3
done
echo "$status"
[[ $(grep -cE "^(console|gateway|runner|workspace) +running, healthy" <<< "$status") == 4 ]] || { echo "the four services did not all answer their health checks"; exit 1; }
grep -q "^state  *running" <<< "$status" || { echo "the state container does not run"; exit 1; }
# the state container runs the release's copy of PostgreSQL's image, pulled from the registry every other image of the release is in
[[ $(docker inspect --format '{{.Config.Image}}' dbdatakit-state) == "${images[state]}" && ${images[state]} == "$registry/dbdatakit-state@"* ]] \
  || { echo "the state container does not run the release's state image ${images[state]}: $(docker inspect --format '{{.Config.Image}}' dbdatakit-state)"; exit 1; }
# each service wrote its state section with the login the host made on the state container, whose password the host put in its store
declare -A logins=([console]=dbdatakit_console [gateway]=dbdatakit_gateway_main [runner]=dbdatakit_runner_main [workspace]=dbdatakit_workspace_main)
for name in console gateway runner workspace; do
  case $name in console) file=settings.yaml ;; gateway) file=config/server.yaml ;; *) file=server.yaml ;; esac
  grep -q "Host=state;Port=5432;Database=dbdatakit;Username=${logins[$name]};Password=secret:dbdatakit:server:state:host" "/etc/dbdatakit/$name/$file" \
    || { echo "the $name's state section does not name the state container and its login ${logins[$name]}:"; cat "/etc/dbdatakit/$name/$file"; exit 1; }
done
echo "each service runs on the state container with its own login"
for name in gateway runner workspace; do
  for _ in $(seq 1 60); do
    listed=$(docker exec dbdatakit-console dbdatakit-console instance list --format json 2> /dev/null || true)
    if jq -e --arg s "$name" '.data.instances[]? | select((.url | test("^https://" + $s + ":")) and .ready == true)' <<< "$listed" > /dev/null; then break; fi
    sleep 2
  done
  jq -e --arg s "$name" '.data.instances[]? | select((.url | test("^https://" + $s + ":")) and .ready == true)' <<< "$listed" > /dev/null \
    || { echo "the $name did not join the console: $listed"; exit 1; }
  # the console lists it under the instance id the service tells, which the host asks the console for
  id=$(docker exec "dbdatakit-$name" "dbdatakit-$name" server id) || { echo "the $name's server id did not answer: $id"; exit 1; }
  jq -e --arg id "$id" '.data.instances[]? | select(.id == $id)' <<< "$listed" > /dev/null || { echo "the console does not list the $name under its id $id: $listed"; exit 1; }
  echo "the $name joined the console as $id"
done
echo "the four services answer their health checks and the console lists its three services as ready"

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

echo "=== a Build package runs as a task of the Runner, its connections in the Runner's catalog and their logins in its secret store"
DbDataHost/tests/check-build-package.sh "$build_runtime" "$work/build"

echo "=== dbdatakit state reset puts the Runner's login and its store back in step"
DbDataHost/tests/check-state-reset.sh

echo "=== a second install.sh --system changes nothing"
before=$(sha256sum /etc/dbdatakit/host.yaml)
running=$(docker inspect -f '{{.Id}} {{.State.StartedAt}}' "$(host_container)")
run_install second
# the host that runs keeps running, the same container since the same start, and answers
[[ $(docker inspect -f '{{.Id}} {{.State.StartedAt}}' "$(host_container)") == "$running" ]] || { echo "the second install started the host's container again or made another"; exit 1; }
grep -q "^console  *running, healthy" <<< "$(dbdatakit status)" || { echo "after the second install, the console is not running and healthy"; exit 1; }
[[ $before == "$(sha256sum /etc/dbdatakit/host.yaml)" ]] || { echo "the second install changed host.yaml"; exit 1; }
grep -qF 'Kept `host.yaml` in the settings folder of the host service (`dbdatakit`)' "$work/install-second.txt" || { echo "the second install did not keep host.yaml"; exit 1; }
grep -q "The install started nothing" "$work/install-second.txt" || { echo "the second install did not say it started nothing"; exit 1; }
grep -qF "dbdatakit upgrade --images $releases/images.json" "$work/install-second.txt" || { echo "the second install did not print the upgrade to its release"; exit 1; }
echo "the second install kept host.yaml and printed the upgrade, and the host's container ran on through it"

echo "=== install.sh --system -- join: a second machine joins a console with one command and nothing to edit"
docker rm -f $(docker ps -aq --filter label=dbdatakit.host.self=dbdatakit) > /dev/null
docker rm -f $(docker ps -aq --filter label=dbdatakit.host=dbdatakit) > /dev/null
docker network rm $(docker network ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null
docker volume rm $(docker volume ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null
rm -rf /etc/dbdatakit /usr/local/bin/dbdatakit
# the console's machine: the release's program runs a console alone, as `serve` on a machine of its own would
unzip -q "$packages/dbdatakit-v$version-linux-x64.zip" -d "$work/console-program"
program=$work/console-program/dbdatakit
chmod 0755 "$work" "$program"
mkdir -m 0755 "$work/console-machine"
cat > "$work/console.yaml" <<EOF
schema: host/1
prefix: ddk1
folders: $work/console-machine
watch_seconds: 2
services:
  console:
    image: $(docker image inspect --format '{{.Id}}' "${images[console]}")
state:
  engine: postgres
  image: $(docker image inspect --format '{{.Id}}' "${images[state]}")
EOF
"$program" serve --settings "$work/console.yaml" > "$work/console.log" 2>&1 &
console_pid=$!
# the address the two machines reach each other at
machine=$(hostname -I | awk '{ print $1 }')
for _ in $(seq 1 90); do curl --noproxy "*" -skf "https://$machine:7800/version" > /dev/null && break; sleep 2; done
made=$("$program" setup invite host runner:eu --machine "$machine" --url "https://$machine:7800" --format json --settings "$work/console.yaml")
token=$(jq -r .data.token <<< "$made")
thumbprint=$(jq -r .data.suite_root <<< "$made")
join_words=(join --console "https://$machine:7802" --token - --suite-root "$thumbprint")

# refused: the token is for another machine, so it is not spent, the host is not started and the console's message says why
if run_install refused -- "${join_words[@]}" --machine other.example.com <<< "$token"; then echo "a refused join ended the install well"; exit 1; fi
grep -q "The join token was made for the machine $machine" "$work/install-refused.txt" || { echo "the refused join did not say why"; exit 1; }
[[ -z $(host_container) && -z $(docker ps -aq --filter label=dbdatakit.host=dbdatakit) ]] || { echo "after a refused join a container of the host is there"; exit 1; }
[[ -f /etc/dbdatakit/join-pending ]] || { echo "after a refused join the host does not have the join to make"; exit 1; }
echo "a refused join ended the install with the console's message and no host container"

run_install joined -- "${join_words[@]}" --machine "$machine" <<< "$token"
[[ $(sed -n '/^services:/,/^[a-z]*:/p' /etc/dbdatakit/host.yaml | grep -E '^  [a-z]') == "  runner:" ]] && grep -qx "    group: eu" /etc/dbdatakit/host.yaml \
  || { cat /etc/dbdatakit/host.yaml; echo "services: does not name the Runner of group eu alone"; exit 1; }
[[ ! -e /etc/dbdatakit/join-pending && ! -e /etc/dbdatakit/console ]] || { echo "the join left its mark, or a console started"; exit 1; }
[[ -z $(docker ps -aq --filter label=dbdatakit.host=dbdatakit --filter name=console) ]] || { echo "a console container of the joined machine is there"; exit 1; }
for _ in $(seq 1 120); do
  listed=$(docker exec ddk1-console dbdatakit-console instance list --format json 2> /dev/null || true)
  if jq -e --arg u "https://$machine:7840" '.data.instances[]? | select((.url | startswith($u)) and .ready == true)' <<< "$listed" > /dev/null; then break; fi
  sleep 2
done
jq -e --arg u "https://$machine:7840" '.data.instances[]? | select((.url | startswith($u)) and .ready == true)' <<< "$listed" > /dev/null \
  || { echo "the runner of the second machine did not join the console: $listed"; exit 1; }
echo "the second machine installed with one command: services: names the Runner of group eu alone, no console started, and the Runner joined the console"
