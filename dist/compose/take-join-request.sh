#!/bin/sh
# Hands a member of a compose file the join request the console wrote for it into the shared volume `join` (the console's settings list the member
# under setup.members): it moves the request into the member's data folder, owned by the member's user and readable by it alone. The compose files
# run it as root in a one-off container of the member's image before the member starts, because each image runs as its own user and the console
# writes the request readable by the console's user only. The member's server then joins the console at its start and deletes the request. With no
# request waiting (the member joined already), it does nothing.
# usage: take-join-request.sh <the member's folder in the join volume> <the member's data folder> <the member's user:group>
set -eu
from=$1
data=$2
owner=$3
if [ -f "$from/join-request.yaml" ]; then
  cp "$from/join-request.yaml" "$data/join-request.yaml.taking"
  chown "$owner" "$data/join-request.yaml.taking"
  chmod 0600 "$data/join-request.yaml.taking"
  mv -f "$data/join-request.yaml.taking" "$data/join-request.yaml"
  rm -f "$from/join-request.yaml"
  echo "take-join-request: the join request in $from is now $data/join-request.yaml, owned by $owner"
fi
