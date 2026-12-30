#!/usr/bin/env bash
# The suite in a VM the keeper runs (`dbdatakit vm`, docs/vm-keeper.md): the keeper boots the vendor's image of the operating system under a qcow2
# overlay, with the data disk, the seed disk and the Ignition config it writes; the Linux host service inside starts the console, the Gateway and the
# Runner from the images on the seed disk, on its own state container, and joins them to the console; with vault=<image>, OpenBao's image, it also
# runs the zone main's one node on the console's machine, sets its cluster up with no person, and `dbdatakit status` in the guest says the cluster
# is healthy and lists a snapshot. The host runs in a container of the host image
# the release's images.json names (docs/host-service.md, "The host in its own image"), which the seed installs, with the keeper's channel in it. The
# check runs a sandboxed task of the sample package on the Runner on gVisor, which the seed installs from gVisor's archive, upgrades the operating system to the next pinned release, checks that the
# services kept their data and still run a sandboxed task, rolls back to the first release and checks it again, and checks that the host still runs
# in its container. Last, a second VM, made with `vm create ... -- join`, joins a console this machine runs: it starts the Runner of the token alone and
# no console. It prints the time of each part, and adds it to the job's summary.
# Run as a user who can open /dev/kvm and /dev/vhost-vsock, use Docker and run `sudo` with no password, with the images saved in one archive, the host's release packaged beside its images.json,
# SHA256SUMS and attestation, and the sample package published:
#   DbDataHost/tests/check-vm.sh <the dbdatakit program> <the release's zip> <a folder for the OS images> <the sample package's folder> \
#     <the images' archive> <gVisor's archive> console=<image> gateway=<image> runner=<image> runtime=<image> state=<image> [vault=<image>]
# The archive is `docker save` of those images and the host image the release's images.json names. gVisor's archive is the one gvisor.pin pins.
# The check boots the first release of Fedora CoreOS pinned for QEMU and upgrades to the second
# (Shared/src/DbDataKit.VmKeeper/os-images.json). The folder of the OS images may hold them already, from a cache: a file with the pinned hash is kept.
set -euo pipefail
[[ $# -ge 7 ]] || { sed -n '2,16p' "$0" >&2; exit 2; }
program=$(readlink -f "$1") release=$(readlink -f "$2") os_images=$3 package=$(readlink -f "$4") archive=$(readlink -f "$5") gvisor=$(readlink -f "$6"); shift 6
os=fedora-coreos
here=$(cd "$(dirname "$0")" && pwd)

work=$(mktemp -d "${RUNNER_TEMP:-/tmp}/dbdatakit-vm-check.XXXXXX")
vm=$work/vm
second= console_pid= relay_pid=
cleanup() {
  status=$?
  if [[ $status != 0 && -d $vm ]]; then
    echo "--- the guest's journal of the seed"
    guest sudo journalctl --no-pager -n 40 -u dbdatakit-seed.service 2>&1 || true
    echo "--- the guest's images"
    guest sudo docker images --no-trunc 2>&1 || true
    echo "--- the host's container"
    guest sh -c 'sudo docker logs --tail 100 $(sudo docker ps -aq --filter label=dbdatakit.host.self | head -n 1)' 2>&1 || true
    echo "--- the guest's containers"
    guest sudo docker ps -a 2>&1 || true
    for name in dbdatakit-console dbdatakit-runner dbdatakit-gateway; do
      echo "--- $name"; guest sudo docker logs --tail 40 "$name" 2>&1 || true
    done
    echo "--- the end of the serial console"; tail -n 80 "$vm/console.log" 2>/dev/null || true
  fi
  [[ ! -f $vm/vm.json ]] || "$program" vm stop --folder "$vm" > /dev/null 2>&1 || true
  if [[ -n $second ]]; then
    if [[ $status != 0 ]]; then
      guest_port=2223
      echo "--- the second VM's journal of the seed"; guest sudo journalctl --no-pager -n 40 -u dbdatakit-seed.service 2>&1 || true
      echo "--- the second VM's containers"; guest sudo docker ps -a 2>&1 || true
      echo "--- the second VM's host"; guest sh -c 'sudo docker logs --tail 60 $(sudo docker ps -aq --filter label=dbdatakit.host.self | head -n 1)' 2>&1 || true
      echo "--- the end of the second VM's serial console"; tail -n 80 "$second/console.log" 2>/dev/null || true
    fi
    [[ ! -f $second/vm.json ]] || "$program" vm stop --folder "$second" > /dev/null 2>&1 || true
  fi
  [[ -z $relay_pid ]] || kill "$relay_pid" 2>/dev/null || true
  if [[ -n $console_pid ]]; then
    [[ $status == 0 ]] || { echo "--- the console of the second VM's join"; cat "$work/console.log" 2>/dev/null || true; }
    sudo kill "$console_pid" 2>/dev/null || true
    docker rm -f $(docker ps -aq --filter label=dbdatakit.host=ddk1) > /dev/null 2>&1 || true
  fi
  sudo rm -rf "$work" 2>/dev/null || rm -rf "$work"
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

# An image's id is the one the guest's Docker gives it when it loads the archive: Fedora CoreOS's Docker keeps its images in containerd's store,
# which names an image by the digest of the manifest or index the archive's OCI index.json names for its tag, whatever store this machine's Docker uses
tar -xOf "$archive" index.json > "$work/index.json"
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
# the sandboxed runs, and the vault node's image with a folder for its snapshots; the console publishes 7800 inside, and the keeper forwards it to
# the machine's loopback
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
  if [[ -n ${images[vault]:-} ]]; then
    echo "vault:"
    echo "  image: $(id_of vault)"
    echo "  backup_directory: /var/lib/dbdatakit-vault-snapshots"
  fi
} > "$work/host.yaml"

# the check signs in to the guest over SSH to read the Runner's runs; the vendor's own user core gets the check's key by the extra Ignition config
ssh-keygen -q -t ed25519 -N '' -f "$work/id"
printf '{"ignition":{"version":"3.3.0"},"passwd":{"users":[{"name":"core","sshAuthorizedKeys":["%s"]}]}}\n' "$(cat "$work/id.pub")" > "$work/extra.ign"
guest_port=2222
guest() {
  ssh -i "$work/id" -p "$guest_port" -o StrictHostKeyChecking=no -o UserKnownHostsFile=/dev/null -o LogLevel=ERROR -o ConnectTimeout=10 -o BatchMode=yes \
    core@127.0.0.1 "$(printf '%q ' "$@")"
}
in_runner() { guest sudo docker exec -i dbdatakit-runner "$@"; }

# the release's images.json (which names the host image), SHA256SUMS and attestation beside its zip, which the keeper checks before it puts them on
# the seed disk
"$program" vm create --folder "$vm" --os "$os" --os-version "$from" --image "$from_image" --release "$release" --host-settings "$work/host.yaml" \
  --release-file "$(dirname "$release")/images.json" --release-file "$(dirname "$release")/SHA256SUMS" --release-file "$(dirname "$release")/release.sigstore.json" \
  --load-images "$archive" --gvisor "$gvisor" --ignition "$work/extra.ign" --publish 2222:22 --publish 7800 --cpus 2 --memory-mib 6144 --data-gib 20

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

# the host runs its sandboxed runs on gVisor: the seed registered runsc from gVisor's archive, and each boot registers it again, a fresh system
# disk's included
on_gvisor() {
  local said
  said=$("$program" vm run --folder "$vm" --wait 5 -- status < /dev/null)
  grep -q '^runs .*sandboxed runs on gVisor' <<< "$said" || { echo "$said"; echo "$1 the host in the VM does not run its sandboxed runs on gVisor"; exit 1; }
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

# the vault node: with no zone in the policy, the zone main has one node on the console's machine; the host gets the node's certificate and the
# seal key from the signer through the console, starts the node, sets the cluster up with no person and keeps a snapshot
if [[ -n ${images[vault]:-} ]]; then
  mark=$(clock)
  vault_ready=
  while (( $(clock) - mark < 480 )); do
    status_text=$("$program" vm run --folder "$vm" --wait 10 -- status < /dev/null 2>&1 || true)
    if grep -q "^raft .*cluster is healthy" <<< "$status_text" && grep -q "^snapshots  *of the zone main's cluster" <<< "$status_text"; then
      vault_ready=yes; break
    fi
    sleep 10
  done
  echo "$status_text"
  if [[ -z $vault_ready ]]; then
    echo "status in the guest does not say the vault's cluster is healthy with a snapshot within 8 minutes; what the host said of it:"
    guest sh -c 'sudo docker logs $(sudo docker ps -aq --filter label=dbdatakit.host.self | head -n 1)' 2>&1 | grep -i -E 'vault|seal|openbao' | tail -n 40 || true
    exit 1
  fi
  echo "the host ran the zone main's vault node, set its cluster up, and kept a snapshot in $(( $(clock) - mark )) s"
fi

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
on_gvisor "at the first boot"
mark=$(clock)
sandboxed_run 1
took[task]=$(( $(clock) - mark ))
echo "the Runner ran the sample task in the sandbox (on gVisor, as the account 65534, with no network) in ${took[task]} s"

kept() {
  local when=$1 expected=$2
  joined
  on_gvisor "$when"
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

# The host runs in its container of the release's host image, restarted by the platform at each boot, and `vm run` reaches the channel in it
# (`container health` answers 0 only in the host's container)
host_image=$(python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1]))["images"]["host"])' "$(dirname "$release")/images.json")
"$program" vm run --folder "$vm" --wait 60 -- container health < /dev/null || { echo "vm run did not reach the channel in the host's container"; exit 1; }
seen=$(guest sudo docker inspect -f '{{.Config.Image}} {{.HostConfig.RestartPolicy.Name}}' "$(guest sudo cat /etc/dbdatakit/host-container/name)")
[[ $seen == "$host_image unless-stopped" ]] || { echo "the host's container in the guest is $seen, not $host_image unless-stopped"; exit 1; }
[[ -z $(guest sh -c 'ls /etc/systemd/system/dbdatakit.service /etc/systemd/system/dbdatakit-channel.service 2> /dev/null' || true) ]] \
  || { echo "the guest has a unit of the host"; exit 1; }
echo "the host runs in its container of $host_image through the upgrade and the rollback, and the keeper's channel in it answers vm run"

summary="| $os | ${took[fetch]} s | ${took[boot]} s | ${took[services]} s | ${took[task]} s | ${took[upgrade]} s | ${took[rollback]} s |"
echo "fetch, boot, services, task, upgrade, rollback: $summary"
if [[ -n ${GITHUB_STEP_SUMMARY:-} ]]; then
  {
    echo "### The suite in a VM ($os $from, upgraded to $to and rolled back)"
    echo
    echo "| System | Fetch the images | Boot to the channel | Services joined | Sandboxed task | Upgrade to the channel | Rollback to the channel |"
    echo "| --- | --- | --- | --- | --- | --- | --- |"
    echo "$summary"
  } >> "$GITHUB_STEP_SUMMARY"
fi

# A second machine joins a console with one command and nothing to edit: this machine runs a console alone, and `vm create ... -- join` makes a
# second VM with a token for the Runner of the group eu. The VM has no settings but those its host writes from the release, so host.yaml in it
# comes to name the Runner of group eu alone, no console runs in it, and the Runner joins the console here. The first VM is stopped first, to free
# its memory.
"$program" vm stop --folder "$vm"
docker load -i "$archive" > /dev/null
machine=$(hostname -I | awk '{ print $1 }')
sudo mkdir -m 0755 "$work/console-machine"
chmod 0755 "$work"
cat > "$work/console.yaml" <<YAML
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
YAML
as_root() { sudo -E env "PATH=$PATH" "$@"; }
as_root "$program" serve --settings "$work/console.yaml" > "$work/console.log" 2>&1 &
console_pid=$!
for _ in $(seq 1 90); do curl --noproxy "*" -skf "https://$machine:7800/version" > /dev/null && break; sleep 2; done
made=$(as_root "$program" setup invite host runner:eu --machine "$machine" --url "https://$machine:7800" --format json --settings "$work/console.yaml")
second=$work/vm-second
# The console's container calls the Runner from a Docker address of this machine, which QEMU's user network would give the guest as the source, and
# the guest answers such an address into its own Docker networks. A console on another machine calls from that machine's address, so the call goes
# through a relay here: the guest sees it come from QEMU's gateway.
cat > "$work/relay.py" <<'PY'
import asyncio, sys

async def copy(reader, writer):
    try:
        while data := await reader.read(65536):
            writer.write(data)
            await writer.drain()
    finally:
        writer.close()

async def serve(reader, writer):
    inner_reader, inner_writer = await asyncio.open_connection("127.0.0.1", int(sys.argv[2]))
    await asyncio.gather(copy(reader, inner_writer), copy(inner_reader, writer), return_exceptions=True)

async def main():
    async with await asyncio.start_server(serve, sys.argv[1], 7840) as server:
        await server.serve_forever()

asyncio.run(main())
PY
python3 -I "$work/relay.py" "$machine" 7841 &
relay_pid=$!
mark=$(clock)
# the keeper waits longer for a host than this job may run, so the check stops it first and shows the guest's logs
jq -r .data.token <<< "$made" | timeout 420 "$program" vm create --folder "$second" --os "$os" --os-version "$from" --image "$from_image" --release "$release" \
  --release-file "$(dirname "$release")/images.json" --release-file "$(dirname "$release")/SHA256SUMS" --release-file "$(dirname "$release")/release.sigstore.json" \
  --load-images "$archive" --gvisor "$gvisor" --ignition "$work/extra.ign" --publish 2223:22 --publish 127.0.0.1:7841:7840 --cpus 2 --memory-mib 4096 --data-gib 20 \
  -- join --console "https://$machine:7802" --token - --suite-root "$(jq -r .data.suite_root <<< "$made")" --machine "$machine"
guest_port=2223
settings=$(guest sudo cat /etc/dbdatakit/host.yaml)
[[ $(sed -n '/^services:/,/^[a-z]*:/p' <<< "$settings" | grep -E '^  [a-z]') == "  runner:" ]] && grep -qx "    group: eu" <<< "$settings" \
  || { echo "$settings"; echo "services: in the second VM does not name the Runner of group eu alone"; exit 1; }
[[ -z $(guest sudo docker ps -aq --filter name=dbdatakit-console) ]] || { echo "a console container runs in the second VM"; exit 1; }
for _ in $(seq 1 150); do
  listed=$(docker exec ddk1-console dbdatakit-console instance list --format json 2> /dev/null || true)
  if jq -e --arg u "https://$machine:7840" '.data.instances[]? | select((.url | startswith($u)) and .ready == true)' <<< "$listed" > /dev/null 2>&1; then break; fi
  sleep 2
done
jq -e --arg u "https://$machine:7840" '.data.instances[]? | select((.url | startswith($u)) and .ready == true)' <<< "$listed" > /dev/null \
  || { echo "the second VM's Runner did not join the console at https://$machine:7840: $listed"; exit 1; }
echo "a second VM joined the console with one command in $(( $(clock) - mark )) s: the Runner of group eu alone runs in it, and no console"
