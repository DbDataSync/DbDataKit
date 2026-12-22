#!/usr/bin/env bash
# Which restart policy brings a container of rootful Podman back after the machine starts (docs/host-service.md, "The host in its own image"):
# Podman has no daemon that outlives a restart, and its unit podman-restart.service starts the containers at the machine's start. The check prints
# whether the distribution enables that unit and what it starts, then plays a machine's restart: two containers run, one with the policy `always`
# and one with `unless-stopped`; every process of theirs is killed, conmon first, as a power cut leaves them, and Podman's mark that the machine
# has not restarted (`alive` in its folder under /run, a tmpfs a real restart empties) is removed with the runtime's records and Podman's locks,
# so its next command resets every container's state as it does at the machine's start; podman-restart.service starts. The
# container with `always` runs again and the one with `unless-stopped` does not, which is why the host's own container has `always` on Podman.
# Run as root on a machine with Podman under systemd, with an image whose entrypoint can run `sleep`:
#   sudo DbDataHost/tests/check-podman-restart.sh <image>
set -euo pipefail
[[ $# == 1 ]] || { sed -n '2,9p' "$0" >&2; exit 2; }
[[ $(id -u) == 0 ]] || { echo "check-podman-restart.sh runs as root, as rootful Podman does" >&2; exit 2; }
image=$1
unit=podman-restart.service
cleanup() {
  status=$?
  podman rm -f dbdatakit-check-always dbdatakit-check-unless-stopped > /dev/null 2>&1 || true
  exit $status
}
trap cleanup EXIT

echo "Podman $(podman version --format '{{.Client.Version}}')"
enabled=$(systemctl is-enabled "$unit" 2> /dev/null || true)
echo "$unit as the distribution installs it: ${enabled:-not installed}"
systemctl cat "$unit" | grep -E '^Exec(Start|Stop)=' || { echo "$unit has no ExecStart"; exit 1; }

systemctl enable "$unit" > /dev/null 2>&1
for policy in always unless-stopped; do
  podman run -d --name "dbdatakit-check-$policy" --network none --restart "$policy" --entrypoint sleep "$image" infinity > /dev/null
done
for policy in always unless-stopped; do
  [[ $(podman inspect -f '{{.State.Status}} {{.HostConfig.RestartPolicy.Name}}' "dbdatakit-check-$policy") == "running $policy" ]] \
    || { podman inspect -f '{{.State.Status}} {{.HostConfig.RestartPolicy.Name}}' "dbdatakit-check-$policy"; echo "the container with $policy does not run"; exit 1; }
done

# a power cut: conmon first, so nothing starts the containers again, then the containers' own processes
for policy in always unless-stopped; do
  pid=$(podman inspect -f '{{.State.Pid}}' "dbdatakit-check-$policy")
  conmon=$(podman inspect -f '{{.State.ConmonPid}}' "dbdatakit-check-$policy")
  kill -9 "$conmon" "$pid"
done
# without this, Podman still records both as running, since no process of its own saw them end
alive=/run/libpod/alive
[[ -e $alive ]] || { echo "Podman keeps no $alive here; the check does not know how this Podman tells a machine's restart"; exit 1; }
# what else a restart empties: the OCI runtime's record of each container under /run and Podman's locks in /dev/shm
ids=$(podman ps --all --quiet --no-trunc --filter name=dbdatakit-check-)
rm -f "$alive"
for id in $ids; do
  # the runtime keeps each container's record in a folder named by its id, under a folder crun or runc somewhere in /run
  find /run -maxdepth 4 -type d -name "$id" \( -path '*/crun/*' -o -path '*/runc/*' \) -prune -print -exec rm -rf {} + | sed 's/^/removed the runtime record /'
done
rm -f /dev/shm/libpod_lock
podman ps --all > /dev/null
echo "after the power cut: always $(podman inspect -f '{{.State.Status}}' dbdatakit-check-always), unless-stopped $(podman inspect -f '{{.State.Status}}' dbdatakit-check-unless-stopped)"

# the machine starts: the unit starts what it starts
# the unit's start fails when a container it starts fails; its log says which and why
if ! systemctl restart "$unit"; then
  journalctl --unit "$unit" --no-pager --lines 30 || true
  find /run -maxdepth 4 -type d \( -path '*/crun/*' -o -path '*/runc/*' \) -name '[0-9a-f]*' 2> /dev/null | sed 's/^/a runtime record left: /' || true
  echo "$unit failed"
fi
sleep 2
always=$(podman inspect -f '{{.State.Status}}' dbdatakit-check-always)
unless=$(podman inspect -f '{{.State.Status}}' dbdatakit-check-unless-stopped)
echo "after $unit: always $always, unless-stopped $unless"
[[ $always == running ]] || { echo "$unit did not start the container with the policy always"; exit 1; }
[[ $unless != running ]] || { echo "$unit started the container with unless-stopped as well: the host's container could keep Docker's policy on Podman"; exit 1; }
echo "on Podman, $unit brings back a container with the policy always, and not one with unless-stopped"
if [[ -n ${GITHUB_STEP_SUMMARY:-} ]]; then
  {
    echo "### Rootful Podman at the machine's start"
    echo
    echo "Podman $(podman version --format '{{.Client.Version}}'); $unit as installed: ${enabled:-not installed}. After a power cut and the unit's start: \`always\` $always, \`unless-stopped\` $unless."
  } >> "$GITHUB_STEP_SUMMARY"
fi
