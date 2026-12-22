#!/usr/bin/env bash
# The suite in a VM the keeper runs (`dbdatakit vm`, docs/vm-keeper.md): the keeper boots the vendor's image of the operating system under a qcow2
# overlay, with the data disk, the seed disk and the Ignition config it writes; the Linux host service inside starts the console, the Gateway and the
# Runner from the images on the seed disk, on its own state container, and joins them to the console. The check runs a sandboxed task of the sample
# package on the Runner, upgrades the operating system to the next pinned release, checks that the services kept their data and still run a
# sandboxed task, rolls back to the first release and checks it again. With the host service's own image (host=<image>), the check then moves the
# host into a container of that image (docs/host-service.md, "The host in its own image"): it finds which SELinux label lets a container use the
# platform's socket and the host's folders, stops the host's units, installs the host from its image with the keeper's channel in its container, and
# reaches that channel with `vm run`. It prints the time of each part, and adds it to the job's summary.
# Run as a user who can open /dev/kvm and /dev/vhost-vsock, with the images built, the host's release packaged and the sample package published:
#   DbDataHost/tests/check-vm.sh <the dbdatakit program> <the release's zip> <a folder for the OS images> <the sample package's folder> \
#     console=<image> gateway=<image> runner=<image> runtime=<image> state=<image> [host=<image>]
# The check boots the first release of Fedora CoreOS pinned for QEMU and upgrades to the second
# (Shared/src/DbDataKit.VmKeeper/os-images.json). The folder of the OS images may hold them already, from a cache: a file with the pinned hash is kept.
set -euo pipefail
[[ $# -ge 5 ]] || { sed -n '2,12p' "$0" >&2; exit 2; }
program=$(readlink -f "$1") release=$(readlink -f "$2") os_images=$3 package=$(readlink -f "$4"); shift 4
os=fedora-coreos
here=$(cd "$(dirname "$0")" && pwd)

work=$(mktemp -d "${RUNNER_TEMP:-/tmp}/dbdatakit-vm-check.XXXXXX")
vm=$work/vm
cleanup() {
  status=$?
  if [[ $status != 0 && -d $vm ]]; then
    echo "--- the guest's journal of the seed"
    guest sudo journalctl --no-pager -n 40 -u dbdatakit-seed.service 2>&1 || true
    echo "--- the guest's images"
    guest sudo docker images --no-trunc 2>&1 || true
    echo "--- the guest's journal of the host service"
    guest sudo journalctl --no-pager -n 100 -u dbdatakit.service 2>&1 || true
    echo "--- the guest's containers"
    guest sudo docker ps -a 2>&1 || true
    for name in dbdatakit-console dbdatakit-runner dbdatakit-gateway; do
      echo "--- $name"; guest sudo docker logs --tail 40 "$name" 2>&1 || true
    done
    echo "--- the end of the serial console"; tail -n 80 "$vm/console.log" 2>/dev/null || true
  fi
  [[ ! -f $vm/vm.json ]] || "$program" vm stop --folder "$vm" > /dev/null 2>&1 || true
  rm -rf "$work"
  exit $status
}
trap cleanup EXIT

declare -A images=()
for given in "$@"; do images[${given%%=*}]=${given#*=}; done
for needed in console gateway runner runtime state; do
  [[ -n ${images[$needed]:-} ]] || { echo "name the image $needed=<image>" >&2; exit 2; }
done

# the two pinned releases of the system: the first boots, the second is the upgrade
mapfile -t versions < <(python3 -I -c 'import json,sys; print("\n".join(i["version"] for i in json.load(open(sys.argv[1]))["images"] if i["os"] == sys.argv[2] and i["platform"] == "qemu"))' \
  "$here/../../Shared/src/DbDataKit.VmKeeper/os-images.json" "$os")
[[ ${#versions[@]} -ge 2 ]] || { echo "$os has fewer than two pinned releases" >&2; exit 2; }
from=${versions[0]} to=${versions[1]}

declare -A took=()
clock() { date +%s; }
mark=$(clock)
from_image=$(python3 -I "$here/fetch_os_image.py" "$os" "$from" "$os_images")
to_image=$(python3 -I "$here/fetch_os_image.py" "$os" "$to" "$os_images")
took[fetch]=$(( $(clock) - mark ))

mark=$(clock)
docker save -o "$work/images.tar" "${images[console]}" "${images[gateway]}" "${images[runner]}" "${images[runtime]}" "${images[state]}"
took[save]=$(( $(clock) - mark ))

# An image's id is the one the guest's Docker gives it when it loads the archive: Fedora CoreOS's Docker keeps its images in containerd's store,
# which names an image by the digest of the manifest or index the archive's OCI index.json names for its tag, whatever store this machine's Docker uses
tar -xOf "$work/images.tar" index.json > "$work/index.json"
id_of() {
  python3 -I -c 'import json,sys
name = sys.argv[2] if ":" in sys.argv[2].rsplit("/", 1)[-1] else sys.argv[2] + ":latest"
first = name.split("/")[0]
full = name if "/" in name and ("." in first or ":" in first) else ("docker.io/" + name if "/" in name else "docker.io/library/" + name)
found = [m["digest"] for m in json.load(open(sys.argv[1]))["manifests"] if (m.get("annotations") or {}).get("io.containerd.image.name") == full]
if len(found) != 1: sys.exit(f"the archive index.json names {full} {len(found)} times, not once")
print(found[0])' "$work/index.json" "${images[$1]}"
}

# the host's settings inside: the three services and the state container from the images on the seed disk, by their ids, with the runtime image of
# the sandboxed runs; the console publishes 7800 inside, and the keeper forwards it to the machine's loopback
{
  echo "schema: host/1"
  echo "runtime: $(id_of runtime)"
  echo "services:"
  for service in console gateway runner; do
    echo "  $service:"
    echo "    image: $(id_of "$service")"
  done
  echo "state:"
  echo "  engine: postgres"
  echo "  image: $(id_of state)"
} > "$work/host.yaml"

# the check signs in to the guest over SSH to read the Runner's runs; the vendor's own user core gets the check's key by the extra Ignition config
ssh-keygen -q -t ed25519 -N '' -f "$work/id"
printf '{"ignition":{"version":"3.3.0"},"passwd":{"users":[{"name":"core","sshAuthorizedKeys":["%s"]}]}}\n' "$(cat "$work/id.pub")" > "$work/extra.ign"
guest() {
  ssh -i "$work/id" -p 2222 -o StrictHostKeyChecking=no -o UserKnownHostsFile=/dev/null -o LogLevel=ERROR -o ConnectTimeout=10 -o BatchMode=yes \
    core@127.0.0.1 "$(printf '%q ' "$@")"
}
in_runner() { guest sudo docker exec -i dbdatakit-runner "$@"; }

# the release's SHA256SUMS and attestation beside its zip, which the keeper checks before it puts the zip on the seed disk
"$program" vm create --folder "$vm" --os "$os" --os-version "$from" --image "$from_image" --release "$release" --host-settings "$work/host.yaml" \
  --release-file "$(dirname "$release")/SHA256SUMS" --release-file "$(dirname "$release")/release.sigstore.json" --load-images "$work/images.tar" --ignition "$work/extra.ign" --publish 2222:22 --publish 7800 --cpus 2 --memory-mib 6144 --data-gib 20
rm -f "$work/images.tar"

# The services are up when the console lists the Gateway and the Runner as ready; the host's commands reach the guest over the channel
joined() {
  local listed
  for _ in $(seq 1 150); do
    listed=$("$program" vm run --folder "$vm" --wait 5 -- instance list --format json < /dev/null 2> /dev/null || true)
    if jq -e '[.data.instances[]? | select(.ready == true) | .url | capture("^https://(?<s>[a-z]+):").s] | (index("gateway") != null and index("runner") != null)' \
      <<< "$listed" > /dev/null 2>&1; then return 0; fi
    sleep 2
  done
  echo "the Gateway and the Runner are not both listed as ready by the console: $listed"
  return 1
}

# a run of the sample task that succeeds only in the sandbox; the number of its succeeded runs is the Runner's data that must be kept
sandboxed_run() {
  local expected=$1 runs
  in_runner dbdatakit-runner tasks run sample/dev/sandboxed > /dev/null
  for _ in $(seq 1 90); do
    runs=$(in_runner dbdatakit-runner runs list --package sample --channel dev --task sandboxed)
    if [[ $(grep -c '  succeeded  ' <<< "$runs") == "$expected" ]]; then return 0; fi
    case "$runs" in *"  failed  "*|*"  interrupted  "*|*"  timed"*) echo "$runs"; echo "the sandboxed task did not succeed on the Runner"; return 1 ;; esac
    sleep 2
  done
  echo "$runs"; echo "the Runner does not list $expected succeeded runs of the sandboxed task within three minutes"; return 1
}

# the release the guest booted: Fedora CoreOS's VERSION_ID is its major version and IMAGE_VERSION the release
system_version() { guest sh -c '. /etc/os-release && echo "$IMAGE_VERSION"'; }

mark=$(clock)
"$program" vm start --folder "$vm"
"$program" vm run --folder "$vm" --wait 300 -- --help < /dev/null > /dev/null
took[boot]=$(( $(clock) - mark ))
joined
took[services]=$(( $(clock) - mark - took[boot] ))
curl -skf https://127.0.0.1:7800/version | grep -q '"product":"dbdatakit-console"' || { echo "the console does not answer on the forwarded port 7800"; exit 1; }
[[ $(system_version) == "$from" ]] || { echo "the guest runs $(system_version), not $from"; exit 1; }
echo "the VM booted $os $from in ${took[boot]} s; the console, the Gateway and the Runner joined ${took[services]} s later"

# the sample package, installed on the Runner's dev channel as its own account's files
cat > "$work/package.yaml" <<'YAML'
schema: package/1
name: sample
launch: { kind: assembly, assembly: DbDataKit.Runner.TestPackage.dll }
built_against: { dotnet: "10.0", protocol: dbdatakit.runner.v1 }
tasks:
  - name: sandboxed
    entry: { type: DbDataKit.Runner.TestPackage.Sandboxed }
    capabilities: [hosted-connections]
YAML
in_runner sh -c 'rm -rf /volume/check-vm && mkdir -p /volume/check-vm/files'
in_runner sh -c 'cat > /volume/check-vm/package.yaml' < "$work/package.yaml"
tar -C "$package" -c . | in_runner tar -x -C /volume/check-vm/files
in_runner dbdatakit-runner package install /volume/check-vm/package.yaml /volume/check-vm/files --channel dev > /dev/null
mark=$(clock)
sandboxed_run 1
took[task]=$(( $(clock) - mark ))
echo "the Runner ran the sample task in the sandbox (as the account 65534, with no network) in ${took[task]} s"

kept() {
  local when=$1 expected=$2
  joined
  sandboxed_run "$expected"
  [[ -z $(guest sudo find /etc/dbdatakit -name join-request.yaml) ]] || { echo "the host wrote a join request again $when"; exit 1; }
  echo "$when the services kept their data: they are joined with no new request, and the Runner lists its earlier runs and ran the task again"
}

mark=$(clock)
"$program" vm upgrade --folder "$vm" --os-version "$to" --image "$to_image"
"$program" vm run --folder "$vm" --wait 300 -- --help < /dev/null > /dev/null
took[upgrade]=$(( $(clock) - mark ))
[[ $(system_version) == "$to" ]] || { echo "after the upgrade the guest runs $(system_version), not $to"; exit 1; }
kept "after the upgrade to $to" 2

mark=$(clock)
"$program" vm rollback --folder "$vm"
"$program" vm run --folder "$vm" --wait 300 -- --help < /dev/null > /dev/null
took[rollback]=$(( $(clock) - mark ))
[[ $(system_version) == "$from" ]] || { echo "after the rollback the guest runs $(system_version), not $from"; exit 1; }
kept "after the rollback to $from" 3
"$program" vm status --folder "$vm"

# The host from its own image, in the VM: the SELinux label that lets its container use the platform's socket and the host's folders, then the host's
# container in place of its units, with the keeper's channel in it
took[host]="not run" selinux="not checked"
if [[ -n ${images[host]:-} ]]; then
  mark=$(clock)
  docker save "${images[host]}" | guest sudo docker load > /dev/null
  host_image=$(docker image inspect --format '{{.Id}}' "${images[host]}")
  [[ $(guest getenforce) == Enforcing ]] || { echo "SELinux is $(guest getenforce) in the guest, not enforcing"; exit 1; }
  # each label: the platform's version through its socket, and a file written in the host's folders and the keeper's key read
  probe() {
    guest sudo docker run --rm "$@" --volume /var/run/docker.sock:/var/run/docker.sock "$host_image" container platform > /dev/null 2>&1 && echo -n socket || echo -n "no socket"
    guest sudo docker run --rm "$@" --volume /etc/dbdatakit:/etc/dbdatakit --volume /etc/dbdatakit-vm:/etc/dbdatakit-vm:ro --entrypoint /bin/sh "$host_image" \
      -c 'touch /etc/dbdatakit/.label-probe && rm /etc/dbdatakit/.label-probe && test -r /etc/dbdatakit-vm/channel.key' > /dev/null 2>&1 && echo ", folders" || echo ", no folders"
  }
  declare -A labels=()
  labels[default]=$(probe)
  labels[container_engine_t]=$(probe --security-opt label=type:container_engine_t)
  labels[spc_t]=$(probe --security-opt label=type:spc_t)
  labels[disable]=$(probe --security-opt label=disable)
  for label in default container_engine_t spc_t disable; do echo "SELinux label $label: ${labels[$label]}"; done
  denied=$( { guest sudo ausearch -m avc -ts recent 2> /dev/null; guest sudo journalctl -k --no-pager -n 400 2> /dev/null; } | grep -o 'avc:  denied  { [a-z_ ]* } for .* scontext=[^ ]* tcontext=[^ ]* tclass=[a-z_]*' | sed 's/ pid=[0-9]*//; s/ ino=[0-9]*//; s/ dev="[^"]*"//' | sort -u | head -n 10 || true)
  [[ -z $denied ]] || { echo "the denials SELinux logged:"; echo "$denied"; }
  [[ ${labels[disable]} == "socket, folders" ]] || { echo "with label=disable, the host's container cannot use the socket and its folders: ${labels[disable]}"; exit 1; }
  selinux="default: ${labels[default]}; container_engine_t: ${labels[container_engine_t]}; spc_t: ${labels[spc_t]}; disable: ${labels[disable]}"

  # the host's units stop, and the host's container takes over the services and the keeper's channel
  guest sudo sh -c 'printf "channel:\n  listen: vsock\n" >> /etc/dbdatakit/host.yaml'
  guest sudo systemctl stop dbdatakit-channel.service dbdatakit.service
  guest sudo docker run --rm --security-opt label=disable --volume /var/run/docker.sock:/var/run/docker.sock --volume /etc/dbdatakit:/etc/dbdatakit \
    "$host_image" container install --wait 300
  # `container health` answers 0 only in the host's container: the command ran there, through the channel the container listens on
  "$program" vm run --folder "$vm" --wait 60 -- container health < /dev/null || { echo "vm run did not reach the channel in the host's container"; exit 1; }
  [[ $(guest sudo docker inspect -f '{{.Image}} {{.HostConfig.RestartPolicy.Name}}' dbdatakit) == "$host_image unless-stopped" ]] \
    || { echo "the host's container in the guest is $(guest sudo docker inspect -f '{{.Image}} {{.HostConfig.RestartPolicy.Name}}' dbdatakit)"; exit 1; }
  joined
  took[host]="$(( $(clock) - mark )) s"
  echo "the host runs from its image in the guest, the keeper's channel in its container answers vm run, and the services are joined (${took[host]})"
fi

summary="| $os | ${took[fetch]} s | ${took[save]} s | ${took[boot]} s | ${took[services]} s | ${took[task]} s | ${took[upgrade]} s | ${took[rollback]} s | ${took[host]} |"
echo "fetch, save, boot, services, task, upgrade, rollback, host from its image: $summary"
if [[ -n ${GITHUB_STEP_SUMMARY:-} ]]; then
  {
    echo "### The suite in a VM ($os $from, upgraded to $to and rolled back)"
    echo
    echo "| System | Fetch the images | Save the images | Boot to the channel | Services joined | Sandboxed task | Upgrade to the channel | Rollback to the channel | Host from its image |"
    echo "| --- | --- | --- | --- | --- | --- | --- | --- | --- |"
    echo "$summary"
    echo
    echo "SELinux labels of the host's container (the platform's socket; the host's folders and the keeper's key): $selinux"
  } >> "$GITHUB_STEP_SUMMARY"
fi
