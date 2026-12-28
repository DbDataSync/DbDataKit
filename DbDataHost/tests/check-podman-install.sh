#!/usr/bin/env bash
# The install on rootful Podman with AppArmor (docs/host-service.md, "Install it on Linux" and "What the platform needs"), on a machine where
# Podman runs alone, as root: Ubuntu, whose Podman stacks each container's profile on crun's under no-new-privileges.
# A release is made on this machine as check-install.sh makes it: each image pushed to a registry on this machine and named by its digest in
# images.json, the host's zip, SHA256SUMS and an attestation of a test Sigstore bound into install.sh. install.sh --system then writes and loads the
# host's AppArmor profile /etc/apparmor.d/dbdatakit-container and starts the host's container, which starts the state container and the four
# services. The check then shows:
#   - each container the host started runs under the profile, and in each a process ends another of the same container with a signal;
#   - `dbdatakit check` passes with the profile loaded, and fails naming Podman's error when it is not;
#   - the Runner cancels a running task of the sample package (the task `holds`, which ignores the stop request): the task runs in a container
#     the host starts for the run under the profile, and the Runner ends it after the grace period.
# Run as root from the root of the repository, with Docker stopped, Podman's socket started and the images in Podman's store:
#   sudo DbDataHost/tests/check-podman-install.sh <release folder> <version> <commit> <the sample package's folder> console=<image> \
#     gateway=<image> runner=<image> workspace=<image> runtime=<image> egress=<image> state=<image> host=<image>
# It installs into the places an install uses (/etc/dbdatakit, /usr/local/bin/dbdatakit, /etc/apparmor.d/dbdatakit-container), so run it where the
# host service is not installed; it removes them, the containers, their volumes and networks when it ends.
set -euo pipefail
release=$(cd "$1" && pwd) version=$2 commit=$3 sample=$(cd "$4" && pwd)
shift 4
[[ $(id -u) == 0 ]] || { echo "check-podman-install.sh runs as root, as install.sh --system does" >&2; exit 2; }
root=$(pwd)
[[ -f $root/dist/install.sh ]] || { echo "run check-podman-install.sh from the root of the repository" >&2; exit 2; }
[[ -f $sample/DbDataKit.Runner.TestPackage.dll ]] || { echo "$sample is not the published sample package (DbDataKit.Runner.TestPackage.dll)" >&2; exit 2; }
! docker info > /dev/null 2>&1 || { echo "Docker answers on this machine: the check runs Podman alone, so stop Docker first" >&2; exit 2; }
[[ $(podman info --format '{{.Host.Security.AppArmorEnabled}}') == true ]] || { echo "Podman does not use AppArmor on this machine" >&2; exit 2; }
for taken in /etc/dbdatakit /usr/local/bin/dbdatakit /etc/apparmor.d/dbdatakit-container; do
  [[ ! -e $taken ]] || { echo "$taken is there: the check installs the host service in its own places, so run it on a machine without one" >&2; exit 2; }
done

work=$(mktemp -d /tmp/dbdatakit-podman-check.XXXXXX)
port=${DBDATAKIT_TEST_RELEASES_PORT:-8099}
registry_port=${DBDATAKIT_TEST_REGISTRY_PORT:-5000}
registry=localhost:$registry_port
repo=dbdatakit-test/host
profile=/etc/apparmor.d/dbdatakit-container
insecure=/etc/containers/registries.conf.d/99-dbdatakit-check.conf
server_pid=
cleanup() {
  status=$?
  if [[ $status != 0 ]]; then
    for container in $(podman ps -aq --filter label=dbdatakit.host.self=dbdatakit) $(podman ps -aq --filter label=dbdatakit.host=dbdatakit); do
      echo "--- $(podman inspect -f '{{.Name}}' "$container")"; podman logs --tail 100 "$container" 2>&1 || true
    done
  fi
  [[ -z $server_pid ]] || kill "$server_pid" 2> /dev/null || true
  wait 2> /dev/null || true
  podman rm -f $(podman ps -aq --filter label=dbdatakit.host.self=dbdatakit) > /dev/null 2>&1 || true
  podman rm -f $(podman ps -aq --filter label=dbdatakit.host=dbdatakit) dbdatakit-check-registry > /dev/null 2>&1 || true
  podman network rm $(podman network ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  podman volume rm $(podman volume ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  [[ ! -e $profile ]] || apparmor_parser -R "$profile" > /dev/null 2>&1 || true
  rm -rf /etc/dbdatakit /usr/local/bin/dbdatakit "$profile" "$insecure" "$work"
  exit $status
}
trap cleanup EXIT
# a stop by a signal (a time limit) also cleans up
trap "exit 143" TERM INT

# The registry on this machine speaks plain HTTP; Podman, and the host through Podman's API, pull from it once it is listed as insecure
mkdir -p "$(dirname "$insecure")"
printf '[[registry]]\nlocation = "%s"\ninsecure = true\n' "$registry" > "$insecure"
podman run -d --name dbdatakit-check-registry -p "127.0.0.1:$registry_port:5000" "${DBDATAKIT_TEST_REGISTRY_IMAGE:-docker.io/library/registry:2}" > /dev/null
for _ in $(seq 1 30); do curl -sf "http://127.0.0.1:$registry_port/v2/" > /dev/null && break; sleep 1; done
declare -A images=()
entries=()
for given in "$@"; do
  name=${given%%=*}
  podman tag "${given#*=}" "$registry/dbdatakit-$name:$version"
  podman push -q --digestfile "$work/digest" "$registry/dbdatakit-$name:$version" > /dev/null
  images[$name]=$registry/dbdatakit-$name@$(cat "$work/digest")
  entries+=("$name=${images[$name]}")
  # the host's program trusts only its own build's releases, so each image is on the machine by its digest before the host starts
  podman pull -q "${images[$name]}" > /dev/null
done
[[ -n ${images[state]:-} && -n ${images[host]:-} ]] || { echo "the release needs the state database's image and the host image: state=<image> host=<image>" >&2; exit 2; }
packages=$work/packages/release-dbdatakit
mkdir -p "$packages"
cp "$release/dbdatakit-v$version-linux-x64.zip" "$packages/"
python3 -I dist/release_images.py write --version "$version" --commit "$commit" --out "$packages/images.json" "${entries[@]}"
(cd "$packages" && sha256sum -- * > SHA256SUMS)
image_args=()
for name in "${!images[@]}"; do image_args+=(--image "${images[$name]}"); done
python3 -I dist/tests/sign_release.py trust "$work/sigstore"
python3 -I dist/tests/sign_release.py sign "$work/sigstore" "$packages/release.sigstore.json" --commit "$commit" \
  --file "$packages/dbdatakit-v$version-linux-x64.zip" --file "$packages/images.json" --file "$packages/SHA256SUMS" "${image_args[@]}"
python3 -I dist/tests/fake_releases.py --packages "$work/packages" --version "$version" --repo "$repo" --port "$port" &
server_pid=$!
for _ in $(seq 1 30); do curl -sf "http://127.0.0.1:$port/repos/$repo/releases" > /dev/null && break; sleep 1; done
python3 -I dist/dist.py bind --meta DbDataHost/dist.json --out "$work/bound" --repo "$repo" --trust "$work/sigstore/trust.json" > /dev/null

echo "=== install.sh --system on rootful Podman with AppArmor"
bash "$work/bound/install.sh" --system --api-base "http://127.0.0.1:$port" --repo "$repo" --version "$version" 2>&1 | tee "$work/install.txt"
grep -q "Wrote and loaded the AppArmor profile $profile" "$work/install.txt" || { echo "the install did not say it loaded the AppArmor profile"; exit 1; }
[[ -f $profile ]] || { echo "the install did not write $profile"; exit 1; }
grep -q '^dbdatakit-container ' /sys/kernel/security/apparmor/profiles || { echo "the profile dbdatakit-container is not loaded"; exit 1; }
grep -qx "platform: /run/podman/podman.sock" /etc/dbdatakit/host.yaml || { cat /etc/dbdatakit/host.yaml; echo "host.yaml does not name Podman's socket"; exit 1; }
for _ in $(seq 1 100); do
  status=$(dbdatakit status 2>&1 || true)
  [[ $(grep -cE "^(console|gateway|runner|workspace) +running, healthy" <<< "$status") == 4 ]] && break
  sleep 3
done
echo "$status"
[[ $(grep -cE "^(console|gateway|runner|workspace) +running, healthy" <<< "$status") == 4 ]] || { echo "the four services did not all answer their health checks"; exit 1; }
echo "the install wrote and loaded the profile, and the host started the four services on Podman"

echo "=== each container the host started runs under the profile, and its processes signal each other"
signal='sleep 30 & pid=$!; kill $pid || exit 3; wait $pid; exit 0'
for container in dbdatakit-console dbdatakit-gateway dbdatakit-runner dbdatakit-workspace dbdatakit-state; do
  [[ $(podman inspect -f '{{.AppArmorProfile}}' "$container") == dbdatakit-container ]] \
    || { echo "$container runs under the AppArmor profile '$(podman inspect -f '{{.AppArmorProfile}}' "$container")', not dbdatakit-container"; exit 1; }
  label=$(podman exec "$container" cat /proc/self/attr/current 2> /dev/null || podman exec "$container" cat /proc/self/attr/apparmor/current)
  said=$(podman exec "$container" sh -c "$signal" 2>&1) || { echo "in $container (label $label) a process could not end another with a signal: $said"; exit 1; }
  echo "$container: label $label, a signal between two of its processes works"
done

echo "=== dbdatakit check with the profile loaded, and without it"
dbdatakit check 2>&1 | tee "$work/check.txt"
grep -q "uses AppArmor, and a container under the profile dbdatakit-container ends a process of its own with a signal" "$work/check.txt" \
  || { echo "dbdatakit check did not check the profile"; exit 1; }
apparmor_parser -R "$profile"
! dbdatakit check > "$work/check-unloaded.txt" 2>&1 || { cat "$work/check-unloaded.txt"; echo "dbdatakit check passed with the profile not loaded"; exit 1; }
cat "$work/check-unloaded.txt"
grep -q "could not start a container under the AppArmor profile dbdatakit-container" "$work/check-unloaded.txt" \
  || { echo "dbdatakit check did not say that Podman could not use the profile"; exit 1; }
apparmor_parser -r "$profile"
echo "dbdatakit check passes with the profile loaded and names Podman's error without it"

echo "=== the Runner cancels a running task and ends its process"
in_runner() { podman exec -i dbdatakit-runner "$@"; }
cat > "$work/package.yaml" <<'YAML'
schema: package/1
name: sample
launch: { kind: assembly, assembly: DbDataKit.Runner.TestPackage.dll }
built_against: { dotnet: "10.0", protocol: dbdatakit.runner.v1 }
tasks:
  - name: holds
    entry: { type: DbDataKit.Runner.TestPackage.Holds }
    capabilities: [hosted-connections]
YAML
in_runner sh -c 'rm -rf /volume/check-podman && mkdir -p /volume/check-podman/files'
in_runner sh -c 'cat > /volume/check-podman/package.yaml' < "$work/package.yaml"
tar -C "$sample" -c . | in_runner tar -x -C /volume/check-podman/files
in_runner dbdatakit-runner package install /volume/check-podman/package.yaml /volume/check-podman/files --channel dev > /dev/null
queued=$(in_runner dbdatakit-runner tasks run sample/dev/holds)
run=$(sed -n 's/.*(run \([0-9a-f-]\{36\}\)).*/\1/p' <<< "$queued")
[[ -n $run ]] || { echo "tasks run named no run: $queued"; exit 1; }
for _ in $(seq 1 90); do
  runs=$(in_runner dbdatakit-runner runs list --package sample --channel dev --task holds)
  [[ $runs == *"  running  "*"$run"* ]] && break
  [[ $runs == "No run yet." || $runs == *"  running  "* ]] || { echo "$runs"; echo "the task holds did not start"; exit 1; }
  sleep 2
done
[[ $runs == *"  running  "*"$run"* ]] || { echo "$runs"; echo "the task holds did not start within three minutes"; exit 1; }
# a task with hosted connections runs in a container the host starts for the run, under the profile too
for _ in $(seq 1 15); do runs_container=$(podman ps -q --filter label=dbdatakit.host.run | head -n 1); [[ -n $runs_container ]] && break; sleep 2; done
[[ -n $runs_container ]] || { podman ps -a; echo "the running task has no container of its own"; exit 1; }
[[ $(podman inspect -f '{{.AppArmorProfile}}' "$runs_container") == dbdatakit-container ]] \
  || { echo "the run's container runs under the AppArmor profile '$(podman inspect -f '{{.AppArmorProfile}}' "$runs_container")', not dbdatakit-container"; exit 1; }
# the task's process runs and ignores the stop request: the Runner ends it after the grace period of 30 seconds
sleep 5
asked=$(date +%s)
# The Runner's API takes only a signed-in person's call through the console, which a script has none of, so the check writes the request the API
# writes, on the run's row of the work queue in the state container; the Runner reads it and stops the run as after a call
requested=0
for table in $(podman exec -u postgres dbdatakit-state psql -d dbdatakit -tAc "SELECT format('%I.%I', table_schema, table_name) FROM information_schema.tables WHERE table_name LIKE '%work\_item'"); do
  wrote=$(podman exec -u postgres dbdatakit-state psql -d dbdatakit -v ON_ERROR_STOP=1 -tAc \
    "WITH asked AS (UPDATE $table SET cancel_requested_at = now() WHERE run_id::text = '$run' RETURNING 1) SELECT count(*) FROM asked")
  requested=$((requested + wrote))
done
[[ $requested == 1 ]] || { echo "the run $run is not on the Runner's work queue ($requested rows)"; exit 1; }
for _ in $(seq 1 60); do
  runs=$(in_runner dbdatakit-runner runs list --package sample --channel dev --task holds)
  [[ $runs != *"  running  "* ]] && break
  sleep 2
done
took=$(( $(date +%s) - asked ))
echo "$runs"
[[ $runs == *"  stopped  "*"$run"* ]] || { echo "the cancelled run did not end stopped within two minutes"; exit 1; }
for _ in $(seq 1 15); do [[ -z $(podman ps -q --filter label=dbdatakit.host.run) ]] && break; sleep 2; done
[[ -z $(podman ps -q --filter label=dbdatakit.host.run) ]] || { podman ps; echo "the run's container still runs after the cancel"; exit 1; }
echo "the Runner cancelled the running task and ended its process in $took s"
