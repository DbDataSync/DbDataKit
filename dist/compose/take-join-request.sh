#!/bin/sh
# The entry point of a member of a compose file: takes the join request the console wrote for this member into the shared volume `join` (the console's
# settings list the member under setup.members) and moves it into the member's data folder, then runs the server, which joins the console at its start
# and deletes the request once joined. With no request waiting (the member joined already), it runs the server as it is.
# usage: take-join-request.sh <the member's folder in the join volume> <data folder> <command>...
set -eu
from=$1
data=$2
shift 2
if [ -f "$from/join-request.yaml" ]; then
  mv -f "$from/join-request.yaml" "$data/join-request.yaml"
fi
exec "$@"
