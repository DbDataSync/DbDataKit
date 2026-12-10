#!/bin/sh
# Runs a Build refresh as a task of the Runner this runs beside: run inside the Runner's container, as its user, by dist/compose/check.sh after the
# Runner joined. It makes the starter project of dbdatabuild for PostgreSQL, builds it on the database the login names (sample data, tracking, a
# deploy), installs the Build runtime package and a package of the project's committed files into the Runner, runs the project's refresh plan
# `default` as the task cafe/dev/refresh and waits for the run to succeed. The task gets the logins from the Runner's environment
# (DBDATAKIT_RUNNER_TASK_ENVIRONMENT names them): the test gives the Runner no connection of its catalog and binds no slot.
# usage: build-refresh.sh <the Build runtime package: package.yaml and files/> <a folder to work in>
#   the environment names the logins: DBDATAKIT_BUILD_POSTGRES_READ and DBDATAKIT_BUILD_POSTGRES_WRITE
set -eu
runtime=$1
work=$2
build="$runtime/files/bin/dbdatabuild"
mkdir -p "$work"
cd "$work"
"$build" project create starter cafe
cd cafe
# the starter project is made for SQL Server; its dbdatabuild.yml says what to change for PostgreSQL. The test's PostgreSQL has no TLS, so the
# connection's file says so (the package carries it to the Runner's task).
rm connections/sqlserver.yaml
printf 'schema: connection/1\nname: postgres\nengine: postgres\ntls:\n  encrypt: false\n' > connections/postgres.yaml
sed -i -e 's/^defaults: {connections: \[sqlserver\]}/defaults: {connections: [postgres]}/' \
       -e 's/^tracking: { connection: sqlserver }/tracking: { connection: postgres }/' \
       -e '/^string_semantics:$/,/^    default: { duckdb: NFC, sqlserver: Latin1_General_100_CS_AS }$/d' dbdatabuild.yml
echo 'string_semantics: { case: sensitive, trailing_space: significant, collations: { default: { duckdb: NFC, postgres: C } } }' >> dbdatabuild.yml
"$build" project compile
"$build" connection sample-data --apply
"$build" connection init --apply
"$build" connection deploy --write-plan
"$build" connection deploy --apply-plan plans/postgres/*.plan.yml
"$build" project publish --to runner --out ../package
cd ..
# The package the command wrote has a task per plan with a connection slot, which the Runner binds to a connection of its catalog; the test keeps
# its head (name, launch and the runtime's range) and gives it one task with no slot, as the logins come from the Runner's environment.
sed '/^tasks:$/q' package/package.yaml > definition.yaml
cat >> definition.yaml <<'TASK'
  - name: refresh
    inputs:
      - { name: connection, default: "postgres" }
      - { name: plan, default: "default" }
    limits: { timeout: 5m, concurrency: 1 }
TASK
dbdatakit-runner package install "$runtime/package.yaml" "$runtime/files" --channel dev
dbdatakit-runner package install definition.yaml package/files --channel dev
dbdatakit-runner tasks run cafe/dev/refresh
# a run is listed once the server took it from the queue; it is "running" until it ends
for _ in $(seq 1 90); do
  runs=$(dbdatakit-runner runs list --package cafe --channel dev --task refresh)
  case "$runs" in
    *"  succeeded  "*) echo "$runs"; echo "the Build refresh ran as a task of the Runner"; exit 0 ;;
    "No run yet."|*"  running  "*) sleep 2 ;;
    *) echo "$runs"; echo "the Build refresh did not succeed on the Runner"; exit 1 ;;
  esac
done
echo "$runs"
echo "the Build refresh did not end within three minutes"
exit 1
