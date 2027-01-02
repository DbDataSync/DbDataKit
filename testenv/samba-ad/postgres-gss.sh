#!/usr/bin/env bash
# Starts a PostgreSQL 17 that signs people in with Kerberos from the samba-ad profile's domain controller, beside it on the network
# dbkit-test_default as pg.dbkit.test (the plain `postgres` profile stays as every other suite tests it):
#   - the DC gets an account svc-postgres with the SPN postgres/pg.dbkit.test, and its keytab is exported into the PostgreSQL container;
#   - pg_hba.conf lets the role svc-dbdatakit (the service account, realm left out) in with GSSAPI, and only with it;
#   - the host reaches it on 127.0.0.1:15436 by the name pg.dbkit.test (the SPN's name), once /etc/hosts says `127.0.0.1 pg.dbkit.test`.
#   testenv/samba-ad/postgres-gss.sh          start it (after `testenv/testenv.sh up samba-ad`)
#   testenv/samba-ad/postgres-gss.sh down     remove it
set -euo pipefail
name=dbkit-test-samba-ad-postgres
dc=dbkit-test-samba-ad
if [ "${1:-}" = down ]; then docker rm -f "$name" >/dev/null 2>&1 || true; exit 0; fi
image="${DBDATAKIT_TEST_SAMBA_AD_POSTGRES_IMAGE:-${DBDATAKIT_TEST_DOCKER_HUB:-mirror.gcr.io}/library/postgres:17}"
image="$("$(dirname "${BASH_SOURCE[0]}")/../images.sh" "$image")"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

docker exec "$dc" sh -c 'samba-tool user show svc-postgres >/dev/null 2>&1 || {
    samba-tool user create svc-postgres "$SAMBA_AD_PASSWORD" --description="the test PostgreSQL" >/dev/null &&
    samba-tool user setexpiry svc-postgres --noexpiry >/dev/null &&
    samba-tool spn add postgres/pg.dbkit.test svc-postgres; }
  rm -f /tmp/postgres.keytab && samba-tool domain exportkeytab /tmp/postgres.keytab --principal=postgres/pg.dbkit.test'
docker cp "$dc:/tmp/postgres.keytab" "$work/postgres.keytab"
cat > "$work/10-gss.sh" <<'INIT'
#!/bin/sh
set -e
psql -v ON_ERROR_STOP=1 -U postgres -c 'CREATE ROLE "svc-dbdatakit" LOGIN'
sed -i '1i host all svc-dbdatakit all gss include_realm=0 krb_realm=DBKIT.TEST' "$PGDATA/pg_hba.conf"
INIT

docker rm -f "$name" >/dev/null 2>&1 || true
docker create --name "$name" --network dbkit-test_default --network-alias pg.dbkit.test -p 15436:5432 -e POSTGRES_PASSWORD="${DBDATAKIT_TEST_PASSWORD:-DbKit_Test_Pw1}" \
  "$image" postgres -c krb_server_keyfile=/etc/postgres.keytab >/dev/null
docker cp "$work/postgres.keytab" "$name:/etc/postgres.keytab"
docker cp "$work/10-gss.sh" "$name:/docker-entrypoint-initdb.d/10-gss.sh"
docker start "$name" >/dev/null
docker exec -u root "$name" sh -c 'chown postgres /etc/postgres.keytab && chmod 600 /etc/postgres.keytab'
for _ in $(seq 1 60); do
  if docker exec "$name" pg_isready -U postgres -h 127.0.0.1 >/dev/null 2>&1 && docker exec "$name" sh -c 'grep -q gss "$PGDATA/pg_hba.conf"'; then
    echo "postgres-gss: pg.dbkit.test is ready on dbkit-test_default and on 127.0.0.1:15436 (role svc-dbdatakit, GSSAPI only)"
    getent hosts pg.dbkit.test >/dev/null || echo "postgres-gss: from this machine, add '127.0.0.1 pg.dbkit.test' to /etc/hosts (a ticket is for the server's name)"
    exit 0
  fi
  sleep 1
done
docker logs "$name" 2>&1 | tail -30 >&2
echo "postgres-gss: PostgreSQL did not get ready" >&2
exit 1
