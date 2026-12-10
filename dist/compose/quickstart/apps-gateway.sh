#!/bin/sh
# The Gateway container's entry point when the apps host is on (quickstart-apps.yml): register the apps host as a client of the identity home once, then start the server.
set -eu
program=${DBDATAKIT_GATEWAY_PROGRAM:-/opt/dbdatakit/gateway/dbdatakit-gateway}
data=${DBDATAKIT_DATA_GATEWAY:-/data}
if [ ! -s "$data/apps-client-id" ]; then
  "$program" identity client-add --name "Apps host" --public --redirect "https://localhost:7824/apps/-/callback" --format json \
    | sed -n 's/.*"client_id": *"\([^"]*\)".*/\1/p' | head -n 1 > "$data/apps-client-id"
  [ -s "$data/apps-client-id" ] || { echo "apps-gateway.sh: identity client-add gave no client id" >&2; rm -f "$data/apps-client-id"; exit 1; }
fi
DBDATAKIT_Gateway__Apps__Home__ClientId="$(cat "$data/apps-client-id")"
export DBDATAKIT_Gateway__Apps__Home__ClientId
exec "$program" server run
