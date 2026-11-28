#!/usr/bin/env bash
# The development instance: the four services of the suite (the console, the Workspace, the Runner, the Gateway) built and run from this checkout.
#
# Usage: scripts/dev-instance.sh prepare [console|workspace|runner|gateway ...]
#   prepare   installs the web packages and builds what the instance runs: the four services, or the ones named. The console brings its web app
#             (Shared/web/console/dist), the Gateway the DuckDB engine its build copies (scripts/fetch-duckdb.sh). Each build runs through
#             scripts/build-slot.sh, so it waits for a free slot when other builds run. A step is skipped when it finished after the last change to its
#             inputs, and a prepare with nothing to do prints nothing. A failed step ends its service's steps; the other services are still built,
#             and the exit code is 1.
#
# A step's inputs are the files git sees under its paths (tracked, or untracked and not ignored), so outputs such as bin, obj, node_modules and dist
# never count. A step is up to date when its output exists, no input changed after the step started, and the list of inputs is the one it saw then (a
# deleted or renamed file changes the list). Its stamp, under .dev/prepare/ (gitignored), is written when the step starts and kept when it succeeds,
# so a file edited while the step ran makes the next prepare run it again.
set -u
set -f   # input paths are git pathspecs, never shell globs

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
STAMPS="$ROOT/.dev/prepare"
SLOT="$ROOT/scripts/build-slot.sh"
TFM=net10.0   # TargetFramework of the root Directory.Build.props

usage() {
  echo "usage: scripts/dev-instance.sh prepare [console|workspace|runner|gateway ...]" >&2
  exit 2
}

# The service's project folder, its program's assembly name and its product folder.
service() {
  case "$1" in
    console)   echo "DbDataKit/src/DbDataKit.Server dbdatakit DbDataKit" ;;
    workspace) echo "DbDataWorkspace/src/DbDataWorkspace.Server dbdataworkspace DbDataWorkspace" ;;
    runner)    echo "DbDataRunner/src/DbDataRunner.Server dbdatarunner DbDataRunner" ;;
    gateway)   echo "DbDataGateway/src/DbDataGateway.Server dbdatagateway DbDataGateway" ;;
    *) return 1 ;;
  esac
}

if git -C "$ROOT" rev-parse --is-inside-work-tree >/dev/null 2>&1; then in_git=true; else in_git=false; fi

inputs() { # pathspec... -> the input files, NUL-separated
  git -C "$ROOT" ls-files -z --cached --others --exclude-standard -- "$@"
}

fingerprint() { # pathspec... -> a checksum of the list of inputs; a file deleted but still in the index is listed a second time, so it counts
  { inputs "$@"; git -C "$ROOT" ls-files -z --deleted -- "$@"; } | cksum
}

up_to_date() { # stamp output pathspec...
  local stamp=$1 output=$2 newer
  shift 2
  [ "$in_git" = true ] && [ -e "$ROOT/$output" ] && [ -f "$stamp" ] || return 1
  [ "$(fingerprint "$@")" = "$(cat "$stamp")" ] || return 1
  newer="$(cd "$ROOT" && inputs "$@" | xargs -0 sh -c 'find "$@" -prune -newer "$0" -print 2>/dev/null' "$stamp" | head -n 1)"
  [ -z "$newer" ]
}

step() { # name output "pathspec..." -- command...
  local name=$1 output=$2 paths=$3 stamp rc started
  shift 4
  stamp="$STAMPS/$name"
  # shellcheck disable=SC2086  # the pathspecs are split on purpose
  if up_to_date "$stamp" "$output" $paths; then return 0; fi
  echo "dev-instance: $name"
  mkdir -p "$STAMPS"
  # shellcheck disable=SC2086
  fingerprint $paths > "$stamp.new"
  started=$SECONDS
  if "$@" 9>&-; then   # the build does not hold the prepare lock
    mv -f "$stamp.new" "$stamp"
    echo "dev-instance: $name done ($(( SECONDS - started )) s)"
  else
    rc=$?
    rm -f "$stamp.new"
    echo "dev-instance: $name failed (exit $rc)" >&2
    return "$rc"
  fi
}

in_web() { (cd "$ROOT/Shared/web" && "$@"); }

prepare_service() { # service
  local project assembly product
  read -r project assembly product <<EOF
$(service "$1")
EOF
  if [ "$1" = console ]; then
    step web-install Shared/web/node_modules "Shared/web/package.json Shared/web/package-lock.json Shared/web/*/package.json" -- \
      env DBDATAKIT_BUILD_POOL=node "$SLOT" "$ROOT/scripts/web-install.sh" || return
    step web-console Shared/web/console/dist/index.html "Shared/web" -- \
      in_web env DBDATAKIT_BUILD_POOL=node "$SLOT" npm run build -w @dbdatakit/console || return
  fi
  if [ "$1" = gateway ]; then
    # The Gateway's build copies the DuckDB engine of duckdb.pin into its output and stops when it is missing. A download, not a build: it does not
    # take a build slot.
    step duckdb .duckdb "duckdb.pin" -- "$ROOT/scripts/fetch-duckdb.sh" || return
  fi
  # A service's project references reach only its own product's src and Shared/src; the root files are the build settings and the pins that
  # libraries embed.
  step "$1" "$project/bin/Debug/$TFM/$assembly.dll" \
    "Shared/src $product/src $product/Directory.Build.props $product/Directory.Build.targets $product/Directory.Packages.props $product/global.json Directory.Build.props Directory.Packages.props global.json :(glob)*.pin" -- \
    env MSBUILDDISABLENODEREUSE=1 DBDATAKIT_TEST_SKIP_JDBC=true \
      "$SLOT" dotnet build "$ROOT/$project/$(basename "$project").csproj" -p:UseSharedCompilation=false -nologo -v:quiet
}

prepare() {
  local s lock failed
  [ $# -gt 0 ] || set -- console workspace runner gateway
  for s in "$@"; do service "$s" >/dev/null || usage; done
  mkdir -p "$ROOT/.dev"
  # One prepare at a time per checkout: two would build the same obj folders at once.
  lock="$ROOT/.dev/prepare.lock"
  exec 9>"$lock"
  if ! flock -n 9; then
    echo "dev-instance: waiting for another prepare of this checkout"
    flock 9
  fi
  # A failed step ends its service's steps; the other services are still built, and the exit code says something failed.
  failed=""
  for s in "$@"; do prepare_service "$s" || failed="$failed $s"; done
  if [ -n "$failed" ]; then
    echo "dev-instance: prepare failed for:$failed" >&2
    exit 1
  fi
}

[ $# -gt 0 ] || usage
command=$1
shift
case "$command" in
  prepare) prepare "$@" ;;
  *) usage ;;
esac
