#!/usr/bin/env bash
# `dbdatakit state reset <service>` on a host service that runs the state container (docs/host-service.md, "A state container the host starts").
# The Runner's store is given another password for its state login by hand, through its own `secret set` with the password piped in, and the Runner is started
# again: it stops at its state step with "password authentication failed". `dbdatakit state reset runner` then gives the login a new password
# and stores it in the Runner's store; the Runner starts with its login, answers its health check, and the short-lived container the reset
# stored the password from is gone.
#   DbDataHost/tests/check-state-reset.sh
# Run as root, once the host service runs the state container and the Runner (check-install.sh runs it).
set -euo pipefail
runner=dbdatakit-runner secret=dbdatakit:server:state:host
docker inspect dbdatakit-state "$runner" > /dev/null || { echo "the host service runs no state container and no Runner" >&2; exit 2; }

# the password changed by hand on one side: the store holds one the login does not take
head -c 24 /dev/urandom | base64 | tr -d '/+=' | docker exec -i "$runner" dbdatakit-runner secret set "$secret" > /dev/null
changed=$(date -u +%Y-%m-%dT%H:%M:%S)
docker restart "$runner" > /dev/null
refused=false
for _ in $(seq 1 60); do
  if docker logs --since "$changed" "$runner" 2>&1 | grep -q "password authentication failed"; then refused=true; break; fi
  sleep 2
done
[[ $refused == true ]] || { echo "the Runner did not stop at its state step with a password its login does not take:"; docker logs --since "$changed" --tail 40 "$runner"; exit 1; }
echo "with another password in its store, the Runner stops at its state step: password authentication failed"

dbdatakit state reset runner
healthy=false
for _ in $(seq 1 100); do
  # the status is read whole before grep: the machine's command streams it from the host's container, and a grep that stops at its match would
  # end that stream, which pipefail counts as a failure
  if grep -qE "^runner +running, healthy" <<< "$(dbdatakit status 2> /dev/null)"; then healthy=true; break; fi
  sleep 3
done
[[ $healthy == true ]] || { echo "the Runner did not answer its health check after the reset:"; dbdatakit status || true; docker logs --tail 60 "$runner"; exit 1; }
# the Runner's start since the reset: the host service may have started it once more, and failed, before the reset stopped it
started=$(docker inspect -f '{{.State.StartedAt}}' "$runner")
! docker logs --since "$started" "$runner" 2>&1 | grep -q "password authentication failed" || { echo "the Runner's login still refuses its password after the reset"; exit 1; }
[[ -z $(docker ps -aq --filter name=^/dbdatakit-runner-state-reset$) ]] || { echo "the reset left its container dbdatakit-runner-state-reset"; exit 1; }
echo "after dbdatakit state reset runner, the Runner starts with its login and the reset's own container is gone"
