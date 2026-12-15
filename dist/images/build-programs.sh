#!/usr/bin/env bash
# Builds the programs of the base image (dist/images/Dockerfile.base) into a folder, laid out as that image takes them:
#   <folder>/out/<service>   each service's program (console, gateway, runner, workspace), framework-dependent for linux-x64, with what it needs
#                            beside it: the console's web app in wwwroot, the Gateway's app of views in apps-views, the DuckDB engine beside the
#                            Gateway and the Workspace, the polyglot-sql library beside the Runner, the pinned Bun in the Workspace's bun/
#   <folder>/licenses        the licences of the parts no package of the distribution installs, and the suite's own
# The stage `build` of Dockerfile.base and the stages `web` and `bun` it reads run this script, each its own part, with the folder /. On a machine
# whose image builds cannot download (a cloud session, docs/cloud-dev.md), run it whole there and give the folder to the base image's build:
#   dist/images/build-programs.sh /tmp/dbdatakit-images
#   docker build -f dist/images/Dockerfile.base --build-context build=/tmp/dbdatakit-images -t dbdatakit-base:dev .
# Parts, in the order a whole run takes them (--part <name> runs one):
#   programs  the DuckDB engine and the polyglot-sql library (checked against their pins), then the four programs (dotnet publish) and the licences
#   web       the console's web app and the Gateway's app of views (npm ci in Shared/web, then their builds); needs node and npm
#   bun       the pinned Bun (scripts/fetch-bun.sh, checked against bun.pin)
# The downloads read DUCKDB_RELEASE_BASE, POLYGLOT_RELEASE_BASE and BUN_RELEASE_BASE as their fetch scripts do (the image's build points them at the
# build context's archives). Run it from anywhere in the repository; the folder is made when missing, and is best kept outside the checkout, since
# the base image's build reads the whole checkout.
set -euo pipefail

usage() { echo "usage: dist/images/build-programs.sh [--part web|bun|programs] <folder>" >&2; exit 2; }
part=all
if [ "${1:-}" = "--part" ]; then
  [ $# -ge 2 ] || usage
  part="$2"; shift 2
fi
case "$part" in all|web|bun|programs) ;; *) usage ;; esac
[ $# -eq 1 ] || usage
mkdir -p "$1"
folder="$(cd "$1" && pwd)"
folder="${folder%/}"
cd "$(dirname "$0")/../.."
out="$folder/out"

say() { echo "build-programs: $*"; }

# Copies the contents of a folder into another, merging with what is there (as a Dockerfile's COPY of a folder does).
copy_into() { mkdir -p "$2" && cp -r "$1/." "$2/"; }

build_web() {
  say "the web apps"
  (cd Shared/web && npm ci && npm run build -w @dbdatakit/console && npm run build -w @dbdatakit/view-app)
  copy_into Shared/web/console/dist "$out/console/wwwroot"
  copy_into Shared/web/view-app/dist "$out/gateway/apps-views"
}

# The Workspace's app builds run the pinned Bun from bun/ beside the program, checked against the copy of bun.pin there (as its release package has it).
build_bun() {
  say "Bun"
  scripts/fetch-bun.sh linux-x64
  mkdir -p "$out/workspace/bun"
  cp .bun/linux-x64/bun "$out/workspace/bun/bun"
  cp bun.pin "$out/workspace/bun/bun.pin"
}

build_programs() {
  say "the DuckDB engine and the polyglot-sql library"
  scripts/fetch-duckdb.sh linux-x64
  DbDataBuild/scripts/fetch-native.sh linux-x64
  local service
  for service in console:DbDataKit/src/DbDataKit.Server gateway:DbDataGateway/src/DbDataGateway.Server \
      runner:DbDataRunner/src/DbDataRunner.Server workspace:DbDataWorkspace/src/DbDataWorkspace.Server; do
    say "the ${service%%:*}"
    # the web apps are built by the part web
    dotnet publish "${service#*:}" -c Release -r linux-x64 --self-contained false -p:SkipWebBuild=true -p:DebugType=none -p:DebugSymbols=false \
      -o "$out/${service%%:*}"
  done
  rm -f "$out"/*/web.config "$out"/*/runtimes/*/native/.polyglot-commit
  # The licences of the parts that no package of the distribution installs (dist/images/native-parts.txt), and the suite's own
  copy_into licenses/native "$folder/licenses"
  mkdir -p "$folder/licenses/DbDataKit"
  cp LICENSE "$folder/licenses/DbDataKit/LICENSE"
  local program
  for program in console/dbdatakit-console gateway/dbdatakit-gateway runner/dbdatakit-runner workspace/dbdatakit-workspace; do
    [ -x "$out/$program" ] || { echo "build-programs: $out has no $program" >&2; exit 1; }
  done
  [ -f "$out/gateway/libduckdb.so" ] && [ -f "$out/workspace/libduckdb.so" ] \
    || { echo "build-programs: the DuckDB engine is missing beside the Gateway or the Workspace" >&2; exit 1; }
  [ -f "$out/runner/runtimes/linux-x64/native/libpolyglot_sql_ffi.so" ] \
    || { echo "build-programs: the polyglot-sql library is missing beside the Runner" >&2; exit 1; }
}

case "$part" in
  web) build_web ;;
  bun) build_bun ;;
  programs) build_programs ;;
  all) build_programs; build_web; build_bun ;;
esac
say "done: ${folder:-/}"
