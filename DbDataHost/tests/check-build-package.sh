#!/usr/bin/env bash
# A Build package runs as a task of the Runner the host service started (docs/host-service.md, "Joining the services"; DbDataBuild/docs/operations.md,
# "Publishing a project to a runner"). On the host's state container it makes two databases with a login each: cafe_source, whose table shop.orders
# holds three rows, and cafe_target. A Build project copies shop.orders from the connection `source` into `target`. The Runner gets the two
# connections as files of its catalog (/volume/connections), each login a reference to a secret of its own store, which `secret set` fills from what is piped in
# in its container; no login is in a variable of the Runner, its settings or its host folder. The project's target is deployed, the project is
# written as a package (`project publish --to runner --out`), the Runner's slots `source` and `target` are bound to its connections, the Build
# runtime package and the project's package are installed, a fourth row is added to the source after the deploy's own copy, and the task
# target-default runs; the four rows are then in the target.
# The Build command line that makes and deploys the project runs in a container of its own on the Runner's network to the state container, from
# the Runner's image, with the logins in that container's environment: that is the test's setup, not the Runner's. The command line is not part
# of the runtime package (whose program is dbdatabuild-runtime): it is the folder cli/ beside the package's files (scripts/publish.sh linux-x64 <folder>/cli).
#   DbDataHost/tests/check-build-package.sh <the Build runtime package's folder> <a folder to work in>
# Run as root, from the root of the repository, once the host service runs the state container and the Runner (check-install.sh runs it).
set -euo pipefail
runtime=$(cd "$1" && pwd) work=$2
[[ -x $runtime/files/bin/dbdatabuild-runtime && -f $runtime/package.yaml ]] || { echo "$runtime is not a Build runtime package (package.yaml and files/bin/dbdatabuild-runtime)" >&2; exit 2; }
[[ -x $runtime/cli/dbdatabuild ]] || { echo "$runtime/cli/dbdatabuild is missing: publish the command line beside the package (DbDataBuild/scripts/publish.sh linux-x64 $runtime/cli)" >&2; exit 2; }
mkdir -p "$work"
work=$(cd "$work" && pwd)
state=dbdatakit-state runner=dbdatakit-runner network=dbdatakit-state-runner
docker inspect "$state" "$runner" > /dev/null || { echo "the host service runs no state container and no Runner" >&2; exit 2; }
psql() { docker exec -i -u postgres "$state" psql -v ON_ERROR_STOP=1 -q "$@"; }
in_runner() { docker exec -i "$runner" "$@"; }
login() { echo "Host=state;Port=5432;Database=$1;Username=$2;Password=$3"; }

# the two databases and their logins, each password made here and given only to the Runner's store and the setup's container
source_password=$(head -c 24 /dev/urandom | base64 | tr -d '/+=') target_password=$(head -c 24 /dev/urandom | base64 | tr -d '/+=')
psql -d postgres <<SQL
CREATE ROLE cafe_reader LOGIN PASSWORD '$source_password';
CREATE ROLE cafe_writer LOGIN PASSWORD '$target_password';
CREATE DATABASE cafe_source;
CREATE DATABASE cafe_target OWNER cafe_writer;
SQL
psql -d cafe_source <<'SQL'
CREATE SCHEMA shop;
CREATE TABLE shop.orders (order_id bigint PRIMARY KEY, ordered_on date NOT NULL, amount numeric(12, 2) NOT NULL);
INSERT INTO shop.orders VALUES (1, DATE '2026-12-01', 12.50), (2, DATE '2026-12-02', 7.00), (3, DATE '2026-12-03', 30.25);
GRANT USAGE ON SCHEMA shop TO cafe_reader;
GRANT SELECT ON shop.orders TO cafe_reader;
SQL
source_login=$(login cafe_source cafe_reader "$source_password") target_login=$(login cafe_target cafe_writer "$target_password")

# The project: `source` is only read; `target` holds the copy and the records of what Build did there
project=$work/cafe
mkdir -p "$project/connections" "$project/models/shop" "$project/models/copies"
cat > "$project/dbdatabuild.yml" <<'YAML'
title: Cafe orders
defaults: {connections: [target]}
tracking: { connection: target }
string_semantics: { case: sensitive, trailing_space: significant, collations: { default: { duckdb: NFC, postgres: C } } }
YAML
# the state container has no TLS; the package carries the connection files to the Runner's task
printf 'schema: connection/1\nname: source\nengine: postgres\naccess: readonly\ntls:\n  encrypt: false\n' > "$project/connections/source.yaml"
printf 'schema: connection/1\nname: target\nengine: postgres\ntls:\n  encrypt: false\n' > "$project/connections/target.yaml"
cat > "$project/models/shop/orders.yml" <<'YAML'
name: shop.orders
kind: mapped
connections=: [source]
grain: [order_id]
columns:
  - {name: order_id, type: BIGINT, nullable: false}
  - {name: ordered_on, type: DATE, nullable: false}
  - {name: amount, type: "DECIMAL(12, 2)", nullable: false}
YAML
cat > "$project/models/copies/orders.yml" <<'YAML'
name: copies.orders
kind:
  copy:
    from: shop.orders
grain: [order_id]
YAML
git -C "$project" init -q
image=$(docker inspect -f '{{.Config.Image}}' "$runner")
build() {
  docker run --rm --network "$network" --user 0 --entrypoint /rt/cli/dbdatabuild -v "$runtime:/rt:ro" -v "$project:/cafe" -w /cafe \
    -e HOME=/tmp -e DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/.net -e DBDATAKIT_BUILD_SOURCE_READ="$source_login" \
    -e DBDATAKIT_BUILD_TARGET_READ="$target_login" -e DBDATAKIT_BUILD_TARGET_WRITE="$target_login" "$image" "$@"
}
build project compile
build connection init --apply
build connection deploy --write-plan
plan=$(cd "$project" && ls plans/target/*.plan.yml)
build connection deploy --apply-plan "$plan"
# the deploy loaded the copy once; a fourth order is the row only the Runner's run can bring
psql -d cafe_source -c "INSERT INTO shop.orders VALUES (4, DATE '2026-12-04', 3.75)"
git -C "$project" add -A && git -C "$project" -c user.name=check -c user.email=check@example.invalid commit -qm cafe
build project publish --to runner --out /cafe/package
grep -q "name: target-default" "$project/package/package.yaml" || { cat "$project/package/package.yaml"; echo "the package has no task target-default"; exit 1; }

# The Runner's catalog and store: a connection file per connection, its logins references to the store
in_runner sh -c 'mkdir -p /volume/connections && cat > /volume/connections/cafe_source.yaml' <<'YAML'
schema: connection/1
name: cafe_source
engine: postgres
access: readonly
read_login: { connection_string_secret: "secret:dbdatakit:runner:connection:cafe_source:read" }
YAML
in_runner sh -c 'cat > /volume/connections/cafe_target.yaml' <<'YAML'
schema: connection/1
name: cafe_target
engine: postgres
read_login: { connection_string_secret: "secret:dbdatakit:runner:connection:cafe_target:read" }
write_login: { connection_string_secret: "secret:dbdatakit:runner:connection:cafe_target:write" }
YAML
in_runner dbdatakit-runner secret set dbdatakit:runner:connection:cafe_source:read <<< "$source_login" > /dev/null
in_runner dbdatakit-runner secret set dbdatakit:runner:connection:cafe_target:read <<< "$target_login" > /dev/null
in_runner dbdatakit-runner secret set dbdatakit:runner:connection:cafe_target:write <<< "$target_login" > /dev/null

# the packages, carried into the Runner's volume as its own account's files, installed, bound and run
in_runner sh -c 'rm -rf /volume/check-build && mkdir -p /volume/check-build/runtime /volume/check-build/cafe'
tar -C "$runtime" -c . | in_runner tar -x -C /volume/check-build/runtime
tar -C "$project/package" -c . | in_runner tar -x -C /volume/check-build/cafe
in_runner dbdatakit-runner package install /volume/check-build/runtime/package.yaml /volume/check-build/runtime/files --channel dev
in_runner dbdatakit-runner package bind cafe source=cafe_source target=cafe_target --channel dev
in_runner dbdatakit-runner package install /volume/check-build/cafe/package.yaml /volume/check-build/cafe/files --channel dev
in_runner dbdatakit-runner tasks run cafe/dev/target-default
# a run is listed once the server took it from the queue; it is "running" until it ends
for _ in $(seq 1 90); do
  runs=$(in_runner dbdatakit-runner runs list --package cafe --channel dev --task target-default)
  case "$runs" in
    *"  succeeded  "*) break ;;
    "No run yet."|*"  running  "*) sleep 2 ;;
    *) echo "$runs"; echo "the Build package's task did not succeed on the Runner"; exit 1 ;;
  esac
done
echo "$runs"
[[ $runs == *"  succeeded  "* ]] || { echo "the Build package's task did not end within three minutes"; exit 1; }
rows=$(psql -d cafe_target -tA -c 'SELECT count(*) FROM copies.orders')
[[ $rows == 4 ]] || { echo "the target holds $rows rows of copies.orders, not the source's 4"; exit 1; }
# the logins are only in the Runner's store: not in its container's variables, its settings or its catalog's files
for password in "$source_password" "$target_password"; do
  ! docker inspect "$runner" | grep -qF "$password" || { echo "a login's password is in the Runner's container settings"; exit 1; }
  ! in_runner grep -rqF "$password" /data /volume/connections || { echo "a login's password is in a file of the Runner's host folder or catalog"; exit 1; }
done
echo "the Build package copied the source's 4 rows into the target as a task of the Runner, with its connections in the Runner's catalog and their logins in its store"
