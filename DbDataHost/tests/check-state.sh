#!/usr/bin/env bash
# The host service gives a service its state database on an external server: the host's settings name the engine and the server with no login and
# no password, the service asks for them through its endpoint at its first start and writes its state: section with its own login,
# dbdatakit_<service>[_<group>], and it starts once that login's password is in its own secret store. The login is made one of two ways, the
# check's last argument: `admin` has the host make it through an administrator's login given on standard input (`dbdatakit state logins`),
# check that a second run keeps it, and give it a new password with `dbdatakit state reset --admin`; `grants` (the default) has the administrator
# make it with the statements `dbdatakit state grants` prints and give its password once to `dbdatakit state password`. The
# database server is a SQL Server or PostgreSQL container that stands in for an external one: the service's container reaches it at this machine's
# address. The check also gives the host settings with a password in the connection, which the host refuses before it starts anything.
# Run as root (the host makes the host folder for the service's account), with the image built and the host's program published:
#   sudo DbDataHost/tests/check-state.sh <the dbdatakit program> postgres|sqlserver <service>=<image> [grants|admin]
# It uses the names the host gives on any machine (the container dbdatakit-<service>, its network and volume), so run it where no host service
# runs, and it removes them when it ends.
set -euo pipefail
program=$1 engine=$2 given=$3 way=${4:-grants}
[[ $(id -u) == 0 ]] || { echo "check-state.sh runs as root, as the host service does" >&2; exit 2; }
[[ $way == grants || $way == admin ]] || { echo "the login is made by grants or admin, not $way" >&2; exit 2; }
[[ $engine == postgres || $engine == sqlserver ]] || { echo "the engine is postgres or sqlserver, not $engine" >&2; exit 2; }
service=${given%%=*}
image=$(docker image inspect --format '{{.Id}}' "${given#*=}")
user=$(docker image inspect --format '{{.Config.User}}' "${given#*=}")
# the login the service names: the console's alone, every other service's with its group, main on a new install
login=dbdatakit_$service
[[ $service == console ]] || login=${login}_main
secret=dbdatakit:server:state:host
mssql_image=${DBDATAKIT_TEST_MSSQL_IMAGE:-mcr.microsoft.com/mssql/server:2025-latest@sha256:245f6b1c8903edae52cb20fa31419cefcde1a49938bb8c3447099011fc871ca3}

root=$(mktemp -d /tmp/dbdatakit-host-state.XXXXXX)
chmod 0755 "$root"
state=dbdatakit-check-state
# a password for the administrator and one for the service's login, made for this run; the login's never goes into a file or a variable
admin_password=Check-$RANDOM$RANDOM-Aa1
password=Login-$RANDOM$RANDOM-Bb2
host_pid=
cleanup() {
  status=$?
  [[ -z $host_pid ]] || kill "$host_pid" 2> /dev/null || true
  wait 2> /dev/null || true
  echo "--- the host service's output"; cat "$root/host.log" 2> /dev/null || true
  if [[ $status != 0 ]]; then
    for container in $(docker ps -aq --filter label=dbdatakit.host=dbdatakit); do
      echo "--- $(docker inspect -f '{{.Name}}' "$container")"; docker logs --tail 60 "$container" 2>&1 || true
    done
    echo "--- the host folder"; find "$root/etc" -type f -exec sh -c 'echo "## $1"; cat "$1"' _ {} \; 2> /dev/null || true
  fi
  docker rm -f $(docker ps -aq --filter label=dbdatakit.host=dbdatakit) "$state" > /dev/null 2>&1 || true
  docker network rm $(docker network ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  docker volume rm $(docker volume ls -q --filter label=dbdatakit.host=dbdatakit) > /dev/null 2>&1 || true
  rm -rf "$root"
  exit $status
}
trap cleanup EXIT

# The database server, published on this machine's address, with the database the host's settings name
address=$(hostname -I | awk '{ print $1 }')
if [[ $engine == postgres ]]; then
  docker run -d --name "$state" -p "$address::5432" -e POSTGRES_PASSWORD="$admin_password" postgres:17 > /dev/null
  for _ in $(seq 1 60); do docker exec "$state" pg_isready -h 127.0.0.1 -U postgres > /dev/null 2>&1 && break; sleep 1; done
  sql() { docker exec -i "$state" psql -v ON_ERROR_STOP=1 -qtA -U postgres -d "${1:-postgres}"; }
  sql <<< "CREATE DATABASE dbdatakit"
  port=$(docker port "$state" 5432/tcp | head -1 | sed 's/.*://')
  connection="Host=$address;Port=$port;Database=dbdatakit"
else
  docker run -d --name "$state" -p "$address::1433" -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD="$admin_password" "$mssql_image" > /dev/null
  sql() { docker exec -i "$state" /opt/mssql-tools18/bin/sqlcmd -C -b -h -1 -W -S localhost -U sa -P "$admin_password" -d "${1:-master}"; }
  for _ in $(seq 1 90); do sql <<< "SELECT 1" > /dev/null 2>&1 && break; sleep 2; done
  sql <<< "CREATE DATABASE dbdatakit"
  port=$(docker port "$state" 1433/tcp | head -1 | sed 's/.*://')
  connection="Server=$address,$port;Database=dbdatakit;TrustServerCertificate=true"
fi

mkdir -m 0755 "$root/etc"
host_settings() {
  printf 'schema: host/1\nfolders: %s\nwatch_seconds: 2\nservices:\n  %s:\n    image: %s\n    publish: []\nstate:\n  engine: %s\n  connection: "%s"\n' \
    "$root/etc" "$service" "$image" "$engine" "$1"
}

# A password in the host's settings is refused, naming the line, before anything starts
host_settings "$connection;Password=$password" > "$root/host.yaml"
if "$program" check --settings "$root/host.yaml" > "$root/refused.txt" 2>&1; then
  echo "the host took a state connection with a password in it"; cat "$root/refused.txt"; exit 1
fi
grep -q 'has a password in it' "$root/refused.txt" || { echo "the host's refusal does not say why:"; cat "$root/refused.txt"; exit 1; }
! grep -q -- "$password" "$root/refused.txt" || { echo "the host's refusal repeats the password"; exit 1; }
echo "the host refuses a state connection with a password in it"

host_settings "$connection" > "$root/host.yaml"
"$program" check --settings "$root/host.yaml"

if [[ $way == grants ]]; then
# The administrator makes the login with the statements the host prints, putting in a password of their own where the statements ask for one
"$program" state grants "$service" --settings "$root/host.yaml" > "$root/grants.sql"
cat "$root/grants.sql"
grep -q "$login" "$root/grants.sql" || { echo "the host's statements do not name the $service's login $login"; exit 1; }
while IFS= read -r line; do
  case $line in
    '\password '*) echo "ALTER ROLE ${line#'\password '} PASSWORD '$password';" ;;
    *"N'<the $service''s password>'"*) echo "${line/"N'<the $service''s password>'"/"N'$password'"}" ;;
    *) echo "$line" ;;
  esac
done < "$root/grants.sql" > "$root/grants-run.sql"
if [[ $engine == postgres ]]; then sql dbdatakit < "$root/grants-run.sql"; else sql < "$root/grants-run.sql"; fi
fi
admin=postgres; [[ $engine == postgres ]] || admin=sa

"$program" serve --settings "$root/host.yaml" > "$root/host.log" 2>&1 &
host_pid=$!

case $service in
  console) settings=$root/etc/console/settings.yaml ;;
  gateway) settings=$root/etc/gateway/config/server.yaml ;;
  *) settings=$root/etc/$service/server.yaml ;;
esac
# The service writes its state: section from what the host gave, then waits for its login's password
for _ in $(seq 1 90); do grep -q "secret:$secret" "$settings" 2> /dev/null && break; sleep 1; done
grep -q "secret:$secret" "$settings" 2> /dev/null || { echo "the $service did not write its state section from the host's settings"; exit 1; }
user_key=Username; [[ $engine == postgres ]] || user_key="User ID"
grep -q "$user_key=$login;Password=secret:$secret" "$settings" || { echo "the $service's state section does not name its login $login:"; cat "$settings"; exit 1; }
grep -q "schema: \"\\?${login}_registry" "$settings" || { echo "the $service's state section does not name its own registry:"; cat "$settings"; exit 1; }
! grep -q -- "$password" "$settings" || { echo "the $service's settings hold the password"; exit 1; }
echo "the $service wrote its state section with its login $login and no password"

if [[ $way == grants ]]; then
  # The administrator gives the password once to the host, which stores it in the service's own store through the service's command in its container
  for _ in $(seq 1 30); do
    "$program" state password "$service" --settings "$root/host.yaml" <<< "$password" > "$root/secret.txt" 2>&1 && break
    sleep 2
  done
  grep -q "$secret" "$root/secret.txt" || { echo "the password could not be stored in the $service's store:"; cat "$root/secret.txt"; exit 1; }
else
  # The host makes the login itself through the administrator's login, given once on standard input; the login's password is never shown
  "$program" state logins "$service" --admin "$admin" --settings "$root/host.yaml" <<< "$admin_password" > "$root/logins.txt" 2>&1 ||
    { echo "the host did not make the $service's login:"; cat "$root/logins.txt"; exit 1; }
  cat "$root/logins.txt"
  grep -q "$login: made on the server" "$root/logins.txt" || { echo "the host does not say it made the $service's login $login"; exit 1; }
  ! grep -q -- "$admin_password" "$root/logins.txt" "$root/host.yaml" "$settings" || { echo "the administrator's password was written somewhere"; exit 1; }
fi

# The service starts with its login: it answers its health check, and its sessions and schemas on the server are its login's
for _ in $(seq 1 90); do docker exec "dbdatakit-$service" "dbdatakit-$service" health check > /dev/null 2>&1 && break; sleep 2; done
docker exec "dbdatakit-$service" "dbdatakit-$service" health check || { echo "the $service did not start on the host's state database"; exit 1; }
if [[ $engine == postgres ]]; then
  sessions=$(sql <<< "SELECT DISTINCT usename FROM pg_stat_activity WHERE datname = 'dbdatakit' AND usename IS NOT NULL")
  schemas=$(sql dbdatakit <<< "SELECT nspname || ' ' || pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname LIKE 'dbdatakit%' ORDER BY 1")
else
  sessions=$(sql <<< "SET NOCOUNT ON; SELECT DISTINCT login_name FROM sys.dm_exec_sessions WHERE database_id = DB_ID('dbdatakit')")
  schemas=$(sql dbdatakit <<< "SET NOCOUNT ON; SELECT s.name + ' ' + p.name FROM sys.schemas s JOIN sys.database_principals p ON p.principal_id = s.principal_id WHERE s.name LIKE 'dbdatakit%' ORDER BY 1")
fi
[[ $sessions == "$login" ]] || { echo "the sessions on the state database are not the $service's login alone: $sessions"; exit 1; }
[[ -n $schemas ]] || { echo "the $service made no schemas"; exit 1; }
while read -r schema owner; do
  [[ $schema == "${login}_"* && $owner == "$login" ]] || { echo "the schema $schema (owner $owner) is not the $service's own:"; echo "$schemas"; exit 1; }
done <<< "$schemas"
echo "the $service started on $engine with its login $login, and its schemas are its own:"
echo "$schemas" | sed 's/^/  /'

if [[ $way == admin ]]; then
  # A second run finds the login and the password in the running service's store, and changes nothing
  "$program" state logins "$service" --admin "$admin" --settings "$root/host.yaml" <<< "$admin_password" > "$root/logins.txt" 2>&1 ||
    { echo "the second state logins failed:"; cat "$root/logins.txt"; exit 1; }
  grep -q "$login: kept" "$root/logins.txt" || { echo "a second state logins did not keep the $service's login:"; cat "$root/logins.txt"; exit 1; }
  # A reset gives the login a new password through the administrator's login, stores it, and the service starts again with it
  "$program" state reset "$service" --admin "$admin" --settings "$root/host.yaml" <<< "$admin_password" > "$root/reset.txt" 2>&1 ||
    { echo "the reset of the $service's login failed:"; cat "$root/reset.txt"; exit 1; }
  grep -q "has a new password" "$root/reset.txt" || { echo "the reset does not say what it did:"; cat "$root/reset.txt"; exit 1; }
  sleep 5
  for _ in $(seq 1 90); do docker exec "dbdatakit-$service" "dbdatakit-$service" health check > /dev/null 2>&1 && break; sleep 2; done
  docker exec "dbdatakit-$service" "dbdatakit-$service" health check || { echo "the $service did not start again with its new password"; exit 1; }
  echo "the host made the $service's login through the administrator's login, kept it when asked again, and gave it a new password"
fi
