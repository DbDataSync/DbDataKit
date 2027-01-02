#!/usr/bin/env bash
# The shared test engines (docs/ci-and-testing.md): start, stop, and print the connection variables every suite needs.
#
#   testenv/testenv.sh up mssql postgres         start the engines and wait until they are healthy (`up` alone: the seven everyday ones;
#                                                `up all`: also the slow ones, mssql2025 spark bigquery flight flight-tls, the file servers sftp ssh ftps, the object stores s3 azurite, the HTTP test API http-api, and the
#                                                previous releases mssql2022 postgres16, and the test domain samba-ad)
#   testenv/testenv.sh up state                  start the state engine of the test run, DBDATAKIT_TEST_STATE_ENGINE (postgres when it is not set,
#                                                mssql, or sqlite, which is a file and starts nothing); it may be named beside other engines
#   testenv/testenv.sh down                      stop and remove them (and their data)
#   testenv/testenv.sh status                    list the engines that are running
#   testenv/testenv.sh env [product] [--dotenv]  print the variables for what is running
#
# `env` prints the canonical DBDATAKIT_TEST_* variables (below). With a product name it also prints that product's own variable names,
# extended by testenv/env/<product>.map with the few names that suite reads and the canonical set does not have (every name starts DBDATAKIT_TEST_,
# docs/testing-environment.md):
#
#   eval "$(testenv/testenv.sh env dbdatakit-gateway)"                         in a shell
#   testenv/testenv.sh env dbdatakit-gateway --dotenv >> "$GITHUB_ENV"         in a GitHub Actions job, for the steps after it
#
# Canonical variables, each only when its engine is running:
#   mssql     DBDATAKIT_TEST_MSSQL            ADO.NET connection string (SqlClient)
#             DBDATAKIT_TEST_MSSQL_SERVER     host,port       DBDATAKIT_TEST_MSSQL_USER   DBDATAKIT_TEST_MSSQL_PASSWORD
#             DBDATAKIT_TEST_MSSQL_ODBC       ODBC connection string for "ODBC Driver 18 for SQL Server"
#   mssql-target  DBDATAKIT_TEST_MSSQL_TARGET   the same ADO.NET string for the second SQL Server (port 14331)
#             DBDATAKIT_TEST_MSSQL_TARGET_SERVER / _USER / _PASSWORD
#   postgres  DBDATAKIT_TEST_POSTGRES         Npgsql connection string
#             DBDATAKIT_TEST_POSTGRES_HOST / _PORT / _USER / _PASSWORD / _DB
#   postgres-logical  DBDATAKIT_TEST_POSTGRES_LOGICAL   Npgsql connection string for the wal_level=logical server (port 15433, user dbdatasync)
#             DBDATAKIT_TEST_POSTGRES_LOGICAL_HOST / _PORT / _USER / _PASSWORD / _DB / _JDBC_URL
#   mysql     DBDATAKIT_TEST_MYSQL            MySqlConnector connection string (root)
#   mariadb   DBDATAKIT_TEST_MARIADB          the same, for MariaDB
#             DBDATAKIT_TEST_MYSQL_HOST / _PORT / _USER / _PASSWORD / _DB (and DBDATAKIT_TEST_MARIADB_...)
#   oracle    DBDATAKIT_TEST_ORACLE           ODP.NET connection string (user dbkit, service FREEPDB1)
#             DBDATAKIT_TEST_ORACLE_HOST / _PORT / _SERVICE / _USER / _PASSWORD
#             DBDATAKIT_TEST_ORACLE_KV        the same as Host=...;Port=...;User Id=...;Password=...;Service=... (Build's probe reads this form)
# The previous release of each state engine (N-1, plan 29b U01; `up` with no engine named leaves them out):
#   mssql2022 DBDATAKIT_TEST_MSSQL2022        ADO.NET connection string for SQL Server 2022 (port 14333, user sa, the same password)
#             DBDATAKIT_TEST_MSSQL2022_SERVER / _USER / _PASSWORD
#   postgres16 DBDATAKIT_TEST_POSTGRES16      Npgsql connection string for PostgreSQL 16 with pgvector (port 15434, user postgres)
#             DBDATAKIT_TEST_POSTGRES16_HOST / _PORT / _USER / _PASSWORD / _DB
# The slow engines (DbDataBuild's conformance suite; `up` with no engine named leaves them out, `up all` starts everything):
#   mssql2025 DBDATAKIT_TEST_MSSQL2025        ADO.NET connection string for SQL Server 2025 (port 14332)
#   spark     DBDATAKIT_TEST_SPARK            Host=...;Port=10000
#   bigquery  DBDATAKIT_TEST_BIGQUERY         Host=...;Port=9050
#   flight    DBDATAKIT_TEST_FLIGHT           grpc://127.0.0.1:31337;user=sqlflite_username;password=...
#   flight-tls DBDATAKIT_TEST_FLIGHT_TLS      grpc+tls://localhost:31338;user=...;password=...
#             DBDATAKIT_TEST_FLIGHT_TLS_CA    the server's CA certificate, copied out of the container into $DBDATAKIT_TEST_CACHE (default ~/.cache/dbdatakit-testenv)
# The HTTP test API (`up http-api`; `up` with no engine named leaves it out):
#   http-api  DBDATAKIT_TEST_HTTP_API         http://127.0.0.1:13180/api/v3, the Swagger Petstore's base address (its description is openapi.json there)
# A test Active Directory domain (`up samba-ad`; `up` with no engine named leaves it out):
#   samba-ad  DBDATAKIT_TEST_SAMBA_AD_REALM   DBKIT.TEST      DBDATAKIT_TEST_SAMBA_AD_DOMAIN   dbkit.test
#             DBDATAKIT_TEST_SAMBA_AD_KDC     127.0.0.1:10088 (from the host, TCP only: udp_preference_limit = 1 in krb5.conf)    DBDATAKIT_TEST_SAMBA_AD_LDAP   ldap://127.0.0.1:10389
#             DBDATAKIT_TEST_SAMBA_AD_DC_NAME dc1.dbkit.test, its name for a container on DBDATAKIT_TEST_SAMBA_AD_NETWORK (dbkit-test_default)
#             DBDATAKIT_TEST_SAMBA_AD_SERVICE_ACCOUNT svc-dbdatakit, AES only, with the SPN HTTP/<DBDATAKIT_TEST_SAMBA_AD_SPN_HOST> (app.dbkit.test)
#             DBDATAKIT_TEST_SAMBA_AD_USER ana, in the group DBDATAKIT_TEST_SAMBA_AD_GROUP (dbkit-readers)
#             DBDATAKIT_TEST_SAMBA_AD_LONE_USER bo, in no group but their primary one (Domain Users)
#             DBDATAKIT_TEST_SAMBA_AD_PASSWORD every account's password (the testenv password; the administrator's too)
#             DBDATAKIT_TEST_SAMBA_AD_POSTGRES pg.dbkit.test:15436, the PostgreSQL testenv/samba-ad/postgres-gss.sh starts (GSSAPI only; the name in /etc/hosts)
#
# When DBDATAKIT_TEST_STATE_ENGINE is set, `env` also prints it and DBDATAKIT_TEST_REQUIRE_STATE_ENGINE=true, so a job that chose its state engine
# fails, rather than skips, the tests that need it when that engine does not answer (Shared/src/DbDataKit.Testing.State/README.md).
#
# Docker Hub images come through mirror.gcr.io, and from docker.io when the mirror does not serve one (images.sh);
# DBDATAKIT_TEST_DOCKER_HUB=docker.io pulls them from Docker Hub itself.
#
# Set TESTENV_ASSUME_RUNNING="mssql postgres mysql" to print variables without Docker (testenv/selftest.sh does).
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
compose=(docker compose -f "$here/docker-compose.yml")
password="${DBDATAKIT_TEST_PASSWORD:-DbKit_Test_Pw1}"
host=127.0.0.1
engines_all=(mssql mssql-target postgres postgres-logical mysql mariadb oracle mssql2025 spark bigquery flight flight-tls mssql2022 postgres16 sftp ssh ftps s3 azurite http-api samba-ad)
engines_default=(mssql mssql-target postgres postgres-logical mysql mariadb oracle)   # what `up` with no engine named starts
cache="${DBDATAKIT_TEST_CACHE:-$HOME/.cache/dbdatakit-testenv}"
# docker_hub (where a Docker Hub image is pulled from) and the pull that falls back to docker.io
source "$here/images.sh"

running() {
  if [ -n "${TESTENV_ASSUME_RUNNING+x}" ]; then
    # shellcheck disable=SC2086
    printf '%s\n' $TESTENV_ASSUME_RUNNING
  else
    # --profile * makes compose consider every engine, not just the ones named.
    "${compose[@]}" --profile '*' ps --services --status running 2>/dev/null || true
  fi
}

# The engine `up state` starts for DBDATAKIT_TEST_STATE_ENGINE (postgres when it is not set); nothing for sqlite, which is a file.
state_engine() {
  case "${DBDATAKIT_TEST_STATE_ENGINE:-postgres}" in
    postgres|postgresql|Postgres) echo postgres ;;
    mssql|sqlserver|MsSql) echo mssql ;;
    sqlite|Sqlite) ;;
    *) echo "DBDATAKIT_TEST_STATE_ENGINE is '$DBDATAKIT_TEST_STATE_ENGINE', which is not a state engine: use postgres, sqlserver or sqlite" >&2; exit 2 ;;
  esac
}

# Sets PROFILES to the --profile arguments for the named engines; refuses an engine it does not know.
profiles_for() {
  PROFILES=()
  local e
  for e in "$@"; do
    case " ${engines_all[*]} " in
      *" $e "*) PROFILES+=(--profile "$e") ;;
      *) echo "unknown engine '$e' (known: ${engines_all[*]})" >&2; exit 2 ;;
    esac
  done
}

# name=value lines for every canonical variable whose engine is running.
canonical() {
  local up; up="$(running)"
  if grep -qx mssql <<<"$up"; then
    local server="$host,14330"
    echo "DBDATAKIT_TEST_MSSQL_SERVER=$server"
    echo "DBDATAKIT_TEST_MSSQL_USER=sa"
    echo "DBDATAKIT_TEST_MSSQL_PASSWORD=$password"
    echo "DBDATAKIT_TEST_MSSQL=Server=$server;User Id=sa;Password=$password;TrustServerCertificate=True;Encrypt=False"
    echo "DBDATAKIT_TEST_MSSQL_ODBC=Driver={ODBC Driver 18 for SQL Server};Server=$server;UID=sa;PWD=$password;TrustServerCertificate=Yes"
  fi
  if grep -qx mssql-target <<<"$up"; then
    local tserver="$host,14331"
    echo "DBDATAKIT_TEST_MSSQL_TARGET_SERVER=$tserver"
    echo "DBDATAKIT_TEST_MSSQL_TARGET_USER=sa"
    echo "DBDATAKIT_TEST_MSSQL_TARGET_PASSWORD=$password"
    echo "DBDATAKIT_TEST_MSSQL_TARGET=Server=$tserver;User Id=sa;Password=$password;TrustServerCertificate=True;Encrypt=False"
  fi
  if grep -qx postgres <<<"$up"; then
    echo "DBDATAKIT_TEST_POSTGRES_HOST=$host"
    echo "DBDATAKIT_TEST_POSTGRES_PORT=15432"
    echo "DBDATAKIT_TEST_POSTGRES_USER=postgres"
    echo "DBDATAKIT_TEST_POSTGRES_PASSWORD=$password"
    echo "DBDATAKIT_TEST_POSTGRES_DB=postgres"
    echo "DBDATAKIT_TEST_POSTGRES=Host=$host;Port=15432;Username=postgres;Password=$password;Database=postgres"
  fi
  if grep -qx postgres-logical <<<"$up"; then
    echo "DBDATAKIT_TEST_POSTGRES_LOGICAL_HOST=$host"
    echo "DBDATAKIT_TEST_POSTGRES_LOGICAL_PORT=15433"
    echo "DBDATAKIT_TEST_POSTGRES_LOGICAL_USER=dbdatasync"
    echo "DBDATAKIT_TEST_POSTGRES_LOGICAL_PASSWORD=$password"
    echo "DBDATAKIT_TEST_POSTGRES_LOGICAL_DB=postgres"
    echo "DBDATAKIT_TEST_POSTGRES_LOGICAL=Host=$host;Port=15433;Username=dbdatasync;Password=$password;Database=postgres"
    echo "DBDATAKIT_TEST_POSTGRES_LOGICAL_JDBC_URL=jdbc:postgresql://$host:15433/"
  fi
  local engine port
  for engine in mysql mariadb; do
    if grep -qx "$engine" <<<"$up"; then
      port=13306; [ "$engine" = mariadb ] && port=13307
      local name="${engine^^}"
      echo "DBDATAKIT_TEST_${name}_HOST=$host"
      echo "DBDATAKIT_TEST_${name}_PORT=$port"
      echo "DBDATAKIT_TEST_${name}_USER=root"
      echo "DBDATAKIT_TEST_${name}_PASSWORD=$password"
      echo "DBDATAKIT_TEST_${name}_DB=dbkit"
      echo "DBDATAKIT_TEST_${name}=Server=$host;Port=$port;User ID=root;Password=$password;AllowUserVariables=true"
    fi
  done
  if grep -qx oracle <<<"$up"; then
    echo "DBDATAKIT_TEST_ORACLE_HOST=$host"
    echo "DBDATAKIT_TEST_ORACLE_PORT=15210"
    echo "DBDATAKIT_TEST_ORACLE_SERVICE=FREEPDB1"
    echo "DBDATAKIT_TEST_ORACLE_USER=dbkit"
    echo "DBDATAKIT_TEST_ORACLE_PASSWORD=$password"
    echo "DBDATAKIT_TEST_ORACLE=Data Source=$host:15210/FREEPDB1;User Id=dbkit;Password=$password"
    echo "DBDATAKIT_TEST_ORACLE_KV=Host=$host;Port=15210;User Id=dbkit;Password=$password;Service=FREEPDB1"
  fi
  if grep -qx mssql2025 <<<"$up"; then
    echo "DBDATAKIT_TEST_MSSQL2025=Server=$host,14332;User Id=sa;Password=$password;TrustServerCertificate=True;Encrypt=False"
  fi
  if grep -qx mssql2022 <<<"$up"; then
    local server22="$host,14333"
    echo "DBDATAKIT_TEST_MSSQL2022_SERVER=$server22"
    echo "DBDATAKIT_TEST_MSSQL2022_USER=sa"
    echo "DBDATAKIT_TEST_MSSQL2022_PASSWORD=$password"
    echo "DBDATAKIT_TEST_MSSQL2022=Server=$server22;User Id=sa;Password=$password;TrustServerCertificate=True;Encrypt=False"
  fi
  if grep -qx postgres16 <<<"$up"; then
    echo "DBDATAKIT_TEST_POSTGRES16_HOST=$host"
    echo "DBDATAKIT_TEST_POSTGRES16_PORT=15434"
    echo "DBDATAKIT_TEST_POSTGRES16_USER=postgres"
    echo "DBDATAKIT_TEST_POSTGRES16_PASSWORD=$password"
    echo "DBDATAKIT_TEST_POSTGRES16_DB=postgres"
    echo "DBDATAKIT_TEST_POSTGRES16=Host=$host;Port=15434;Username=postgres;Password=$password;Database=postgres"
  fi
  if grep -qx sftp <<<"$up"; then
    echo "DBDATAKIT_TEST_SFTP_HOST=$host"
    echo "DBDATAKIT_TEST_SFTP_PORT=13022"
    echo "DBDATAKIT_TEST_SFTP_USER=foo"
    echo "DBDATAKIT_TEST_SFTP_PASSWORD=$password"
    echo "DBDATAKIT_TEST_SFTP_ROOT=/upload"
    echo "DBDATAKIT_TEST_SFTP_KEY_FILE=$cache/sftp/client_ed25519"
  fi
  if grep -qx ssh <<<"$up"; then
    echo "DBDATAKIT_TEST_SSH_HOST=$host"
    echo "DBDATAKIT_TEST_SSH_PORT=13023"
    echo "DBDATAKIT_TEST_SSH_USER=foo"
    echo "DBDATAKIT_TEST_SSH_PASSWORD=$password"
    echo "DBDATAKIT_TEST_SSH_ROOT=/config"
  fi
  if grep -qx s3 <<<"$up"; then
    echo "DBDATAKIT_TEST_S3_ENDPOINT=http://$host:13090"
    echo "DBDATAKIT_TEST_S3_ACCESS_KEY=dbkit-access-key"
    echo "DBDATAKIT_TEST_S3_SECRET_KEY=$password"
    echo "DBDATAKIT_TEST_S3_BUCKET=dbkit"
  fi
  if grep -qx azurite <<<"$up"; then
    # the emulator's well-known account (public, documented by Microsoft: it protects nothing)
    echo "DBDATAKIT_TEST_AZURITE_ENDPOINT=http://$host:13100/devstoreaccount1"
    echo "DBDATAKIT_TEST_AZURITE_ACCOUNT=devstoreaccount1"
    echo "DBDATAKIT_TEST_AZURITE_KEY=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw=="
    echo "DBDATAKIT_TEST_AZURITE_CONTAINER=dbkit"
  fi
  if grep -qx http-api <<<"$up"; then
    # the Swagger Petstore's base address, where its paths and its description (openapi.json) are
    echo "DBDATAKIT_TEST_HTTP_API=http://$host:13180/api/v3"
  fi
  if grep -qx ftps <<<"$up"; then
    echo "DBDATAKIT_TEST_FTPS_HOST=$host"
    echo "DBDATAKIT_TEST_FTPS_PORT=13021"
    echo "DBDATAKIT_TEST_FTPS_USER=foo"
    echo "DBDATAKIT_TEST_FTPS_PASSWORD=$password"
    # the certificate is made when the container starts: its SHA-256 (what `certificate_sha256` pins), only with a real container
    if [ -z "${TESTENV_ASSUME_RUNNING+x}" ]; then
      fp="$(docker exec dbkit-test-ftps openssl x509 -in /etc/ssl/private/pure-ftpd.pem -noout -fingerprint -sha256 2>/dev/null | sed 's/.*=//; s/://g')"
      [ -n "$fp" ] && echo "DBDATAKIT_TEST_FTPS_CERT_SHA256=$fp"
    fi
  fi
  if grep -qx samba-ad <<<"$up"; then
    echo "DBDATAKIT_TEST_SAMBA_AD_REALM=DBKIT.TEST"
    echo "DBDATAKIT_TEST_SAMBA_AD_DOMAIN=dbkit.test"
    echo "DBDATAKIT_TEST_SAMBA_AD_KDC=$host:10088"
    echo "DBDATAKIT_TEST_SAMBA_AD_LDAP=ldap://$host:10389"
    echo "DBDATAKIT_TEST_SAMBA_AD_DC_NAME=dc1.dbkit.test"
    echo "DBDATAKIT_TEST_SAMBA_AD_NETWORK=dbkit-test_default"
    echo "DBDATAKIT_TEST_SAMBA_AD_SERVICE_ACCOUNT=svc-dbdatakit"
    echo "DBDATAKIT_TEST_SAMBA_AD_SPN_HOST=app.dbkit.test"
    echo "DBDATAKIT_TEST_SAMBA_AD_USER=ana"
    echo "DBDATAKIT_TEST_SAMBA_AD_GROUP=dbkit-readers"
    echo "DBDATAKIT_TEST_SAMBA_AD_LONE_USER=bo"
    echo "DBDATAKIT_TEST_SAMBA_AD_PASSWORD=$password"
    echo "DBDATAKIT_TEST_SAMBA_AD_POSTGRES=pg.dbkit.test:15436"
  fi
  if grep -qx spark <<<"$up"; then echo "DBDATAKIT_TEST_SPARK=Host=$host;Port=10000"; fi
  if grep -qx bigquery <<<"$up"; then echo "DBDATAKIT_TEST_BIGQUERY=Host=$host;Port=9050"; fi
  if grep -qx flight <<<"$up"; then
    echo "DBDATAKIT_TEST_FLIGHT=grpc://$host:31337;user=sqlflite_username;password=$password"
  fi
  if grep -qx flight-tls <<<"$up"; then
    # `localhost`, not the address: the server's certificate is made for that name
    echo "DBDATAKIT_TEST_FLIGHT_TLS=grpc+tls://localhost:31338;user=sqlflite_username;password=$password"
    # The certificate is made when the container starts: copy its CA out (only with a real container), and name the file either way.
    if [ -n "${TESTENV_ASSUME_RUNNING+x}" ]; then
      echo "DBDATAKIT_TEST_FLIGHT_TLS_CA=$cache/flight-root-ca.pem"
    elif mkdir -p "$cache" && docker cp dbkit-test-flight-tls:/opt/sqlflite/tls/root-ca.pem "$cache/flight-root-ca.pem" >/dev/null 2>&1; then
      echo "DBDATAKIT_TEST_FLIGHT_TLS_CA=$cache/flight-root-ca.pem"
    fi
  fi
}

# The key pair sftp's tests sign in with: made once in the cache folder, by the ssh-keygen of the sftp image itself (nothing to install), and mounted by the compose file.
prepare() {
  local e
  for e in "$@"; do
    case "$e" in
      sftp)
        mkdir -p "$cache/sftp"
        if [ ! -f "$cache/sftp/client_ed25519" ]; then
          docker run --rm -v "$cache/sftp:/k" --entrypoint sh "${DBDATAKIT_TEST_SFTP_IMAGE:-$docker_hub/atmoz/sftp:alpine}" -c 'ssh-keygen -q -t ed25519 -N "" -C dbdatakit-test -f /k/client_ed25519 && chmod 644 /k/client_ed25519 /k/client_ed25519.pub'
        fi
        export DBDATAKIT_TEST_SFTP_KEYS="$cache/sftp"
        ;;
    esac
  done
}

# Pulls what the named engines need before `compose up` does, all at once, so a mirror that refuses an image is answered from docker.io
# (images.sh). A pull that fails both ways is left to `compose up`, which fails and reports. An image that compose must name otherwise (pinned by
# digest, from docker.io) goes into a compose override file, and a built image's base is not resolved again by the build.
pull_images() {
  local work e image bases_fresh=true bases_here=true built=false i=0 got
  local -a services=() wanted=() pids=()
  [ "${DBDATAKIT_TEST_PULL:-true}" = false ] && bases_fresh=false
  work="$(mktemp -d)"
  for e in "$@"; do
    if [ -f "$here/$e/Dockerfile" ]; then   # a built engine: its bases
      built=true
      while IFS= read -r image; do
        services+=(""); wanted+=("$image")
        ensure_image "$bases_fresh" "$image" > "$work/$i" & pids+=($!); i=$((i+1))
      done < <(dockerfile_bases "$here/$e/Dockerfile")
    else
      image="$("${compose[@]}" --profile "$e" config --images "$e")"
      services+=("$e"); wanted+=("$image")
      ensure_image false "$image" > "$work/$i" & pids+=($!); i=$((i+1))
    fi
  done
  : > "$work/override.yml"
  for i in "${!pids[@]}"; do
    if ! wait "${pids[$i]}"; then
      [ -z "${services[$i]}" ] && bases_here=false
      continue
    fi
    got="$(cat "$work/$i")"
    if [ -n "${services[$i]}" ] && [ "$got" != "${wanted[$i]}" ]; then
      printf '  %s:\n    image: %s\n' "${services[$i]}" "$got" >> "$work/override.yml"
    fi
  done
  # the bases are on the machine now: a build that resolved them again would ask the registry that may just have refused
  if [ "$built" = true ] && [ "$bases_here" = true ]; then export DBDATAKIT_TEST_PULL=false; fi
  if [ -s "$work/override.yml" ]; then
    override="$work/override.yml"
    sed -i '1i services:' "$override"
    compose+=(-f "$override")
  else
    rm -rf "$work"
  fi
}

# What an engine that did not start left behind, for the log of the run. A SQL Server that ends writes a core dump, and the dump collector
# that runs then prints its own lines (`find: '/proc/...': Permission denied`, `Capturing program information`) after the server's, so the
# last lines of the container's log are the collector's: the server's own lines (the fatal error, its reason, the assertion or the last
# errno) are the ones before `Capturing program information`, printed here from the whole log. The collector also moves the log folder into
# the dump's folder (`core.sqlservr.<time>.d/log/`), so the error log is looked for there as well as in its own place. Then what the
# machine had that can stop a server: the processor and its topology (SQL Server 2025 asserts at its start when the processors it sees do
# not fit the sockets and cores it detects), memory, and kernel AIO contexts (SQL Server, MySQL, MariaDB and Oracle each reserve some,
# from one limit per machine).
explain_failed_start() {
  "${compose[@]}" "${PROFILES[@]}" ps -a >&2 || true
  "${compose[@]}" "${PROFILES[@]}" logs --tail 40 2>&1 | grep -v "find: '/proc/" >&2 || true
  local c folder
  for c in $(docker ps -a --filter status=exited --filter "name=^dbkit-test-mssql" --format '{{.Names}}'); do
    echo "testenv: $c's own lines, before its dump collector's" >&2
    docker logs "$c" 2>&1 | grep -v "find: '/proc/" | grep -v '^[[:space:]]*$' | sed '/Capturing program information/,$d' | tail -n 60 >&2 || true
    folder=$(mktemp -d)
    if docker cp "$c:/var/opt/mssql/log" "$folder" >/dev/null 2>&1 && [ -n "$(find "$folder" -name errorlog -type f)" ]; then
      while IFS= read -r f; do
        echo "testenv: the end of $c's SQL Server error log (${f#"$folder"/})" >&2
        tail -n 40 "$f" >&2 || true
      done < <(find "$folder" -name errorlog -type f)
    else
      echo "testenv: $c has no error log in /var/opt/mssql/log or in a dump's folder there" >&2
    fi
    rm -rf "$folder"
  done
  machine
}

# The machine, printed at every start and with every failed one: which runners a failure comes on is read from the starts that went well too.
machine() {
  echo "testenv: the machine: $(grep -m1 'model name' /proc/cpuinfo 2>/dev/null | cut -d: -f2-); $(nproc 2>/dev/null) processors ($(lscpu 2>/dev/null | grep -E '^(Socket\(s\)|Core\(s\) per socket|Thread\(s\) per core|NUMA node\(s\)):' | sed 's/  */ /g' | paste -sd ';' -)); $(free -m 2>/dev/null | awk '/^Mem:/ {print $7 " MB of " $2 " MB available"}'); kernel AIO contexts $(cat /proc/sys/fs/aio-nr 2>/dev/null) of $(cat /proc/sys/fs/aio-max-nr 2>/dev/null)" >&2
}

# Readiness of the engines that have no compose healthcheck: wait_ready <engine> returns when it answers, or exits 1 after its timeout.
wait_until() {   # wait_until <seconds> <description> <command...>
  local seconds=$1 what=$2; shift 2
  for _ in $(seq 1 "$seconds"); do "$@" >/dev/null 2>&1 && return 0; sleep 1; done
  echo "timed out waiting for $what" >&2; return 1
}
logged() { "${compose[@]}" --profile "$1" logs "$1" 2>&1 | grep -q "$2"; }
wait_ready() {
  case "$1" in
    spark) wait_until 180 "Spark's Thrift server" logged spark "Started ThriftHttpCLIService" ;;
    bigquery) wait_until 60 "the BigQuery emulator" curl -fs "http://$host:9050/bigquery/v2/projects/ddb/datasets" ;;
    flight) wait_until 90 "Flight SQL" logged flight "SQLFlite server - started" ;;
    flight-tls) wait_until 90 "Flight SQL (TLS)" logged flight-tls "SQLFlite server - started" ;;
    s3) wait_until 90 "the S3 mock" curl -fs "http://$host:13090/" ;;
    azurite) wait_until 60 "Azurite" curl -s -o /dev/null "http://$host:13100/" ;;
    http-api) wait_until 120 "the HTTP test API" curl -fs "http://$host:13180/api/v3/openapi.json" ;;
  esac
}

# Translate with testenv/env/<product>.map. Two line forms (blank lines and # comments are ignored):
#   TARGET <- SOURCE              TARGET gets SOURCE's value, when SOURCE is set
#   TARGET = literal if SOURCE    TARGET gets the literal, when SOURCE is set
mapped() {
  local product="$1" map="$here/env/$1.map"
  [ -f "$map" ] || { echo "no mapping for '$product' (looked for $map)" >&2; return 2; }
  local -A vars=()
  local line k v
  while IFS= read -r line; do k="${line%%=*}"; v="${line#*=}"; vars["$k"]="$v"; done < <(canonical)
  local target rest
  while IFS= read -r line; do
    line="${line%%#*}"; line="${line#"${line%%[![:space:]]*}"}"; line="${line%"${line##*[![:space:]]}"}"
    [ -z "$line" ] && continue
    if [[ "$line" =~ ^([A-Za-z0-9_]+)[[:space:]]*\<-[[:space:]]*([A-Za-z0-9_]+)$ ]]; then
      target="${BASH_REMATCH[1]}"; rest="${BASH_REMATCH[2]}"
      if [ -n "${vars[$rest]+x}" ]; then echo "$target=${vars[$rest]}"; fi
    elif [[ "$line" =~ ^([A-Za-z0-9_]+)[[:space:]]*=[[:space:]]*(.*)[[:space:]]+if[[:space:]]+([A-Za-z0-9_]+)$ ]]; then
      target="${BASH_REMATCH[1]}"
      if [ -n "${vars[${BASH_REMATCH[3]}]+x}" ]; then echo "$target=${BASH_REMATCH[2]}"; fi
    else
      echo "$map: cannot read line: $line" >&2; return 2
    fi
  done < "$map"
}

# The run's state engine, when the job chose one, and that it is required.
state_variables() {
  if [ -n "${DBDATAKIT_TEST_STATE_ENGINE:-}" ]; then
    state_engine > /dev/null
    echo "DBDATAKIT_TEST_STATE_ENGINE=$DBDATAKIT_TEST_STATE_ENGINE"
    echo "DBDATAKIT_TEST_REQUIRE_STATE_ENGINE=true"
  fi
}

emit() {  # name=value lines on stdin -> shell exports, or dotenv lines
  local format="$1" line k v
  while IFS= read -r line; do
    k="${line%%=*}"; v="${line#*=}"
    if [ "$format" = dotenv ]; then printf '%s=%s\n' "$k" "$v"
    else printf "export %s='%s'\n" "$k" "${v//\'/\'\\\'\'}"; fi
  done
}

cmd="${1:-}"; shift || true
case "$cmd" in
  up)
    if [ "$#" -eq 0 ]; then set -- "${engines_default[@]}"; elif [ "$1" = all ]; then set -- "${engines_all[@]}"; fi
    named=()
    for e in "$@"; do
      if [ "$e" = state ]; then
        state_engine > /dev/null
        e="$(state_engine)"
        [ -n "$e" ] && named+=("$e")
      else
        named+=("$e")
      fi
    done
    if [ "${#named[@]}" -eq 0 ]; then echo "testenv: the state engine is sqlite, a file: nothing to start"; exit 0; fi
    set -- "${named[@]}"
    profiles_for "$@"
    override=""
    trap '[ -z "$override" ] || rm -rf "$(dirname "$override")"' EXIT
    pull_images "$@"
    prepare "$@"
    machine
    # --build: postgres-logical is built from testenv/postgres-logical (a no-op for the engines that are pulled).
    # One retry: a container that exits at start before answering (SQL Server 2025 in CI, docs/ci-lessons.md) is removed and started again.
    if ! "${compose[@]}" "${PROFILES[@]}" up -d --build --wait --wait-timeout 240; then
      echo "testenv: an engine did not start; the failed containers' logs, then one more try" >&2
      explain_failed_start
      "${compose[@]}" "${PROFILES[@]}" down --remove-orphans >&2 || true
      if ! "${compose[@]}" "${PROFILES[@]}" up -d --build --wait --wait-timeout 240; then
        echo "testenv: an engine did not start the second time either" >&2
        explain_failed_start
        exit 1
      fi
    fi
    # The slow engines have no healthcheck in their (minimal) images: wait for them from here.
    for e in "$@"; do wait_ready "$e"; done
    ;;
  down)
    "${compose[@]}" --profile '*' down -v --remove-orphans
    ;;
  status)
    running
    ;;
  env)
    product=""; format=shell
    for a in "$@"; do case "$a" in --dotenv) format=dotenv ;; -*) echo "unknown option $a" >&2; exit 2 ;; *) product="$a" ;; esac; done
    { canonical; state_variables; if [ -n "$product" ]; then mapped "$product"; fi; } | emit "$format"
    ;;
  *)
    sed -n '2,13p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//' >&2
    exit 2
    ;;
esac
