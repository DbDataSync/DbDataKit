#!/usr/bin/env bash
# The server's release package for one platform: dbdatakit-workspace-v<version>-<rid>.zip, the program files at the zip root (dist/README.md).
#   DbDataWorkspace/scripts/package.sh <rid> <version> [outdir] [runtime image]      rid: win-x64 or linux-x64; outdir defaults to DbDataWorkspace/artifacts/dist
# Framework-dependent (it needs the .NET 10 runtime, `requiresDotnet` in dist.json), so every platform builds on one Linux machine. Plan 33 SC17.
# It carries the pinned Bun for the platform in bun/ (scripts/fetch-bun.sh: curl and unzip; it reads BUN_RELEASE_BASE first), and the DuckDB engine of
# duckdb.pin beside the program, which makes a store draft's sample rows and runs Build's engine (scripts/fetch-duckdb.sh; it reads DUCKDB_RELEASE_BASE first),
# and the polyglot library Build's engine parses SQL with, for a build project (scripts/fetch-polyglot.sh; it reads POLYGLOT_RELEASE_BASE first).
set -euo pipefail
RID="${1:?usage: package.sh <rid> <version> [outdir] [runtime image]}"
VERSION="${2:?usage: package.sh <rid> <version> [outdir] [runtime image]}"
# The runtime image a release publishes (ghcr.io/<owner>/dbdatakit-runtime@sha256:<digest>): the sandbox launcher's runtimes file in the
# package names it under `dotnet` (dist/release_images.py pin-runtime). Without one the package keeps the file of the repository.
RUNTIME_IMAGE="${4:-}"
cd "$(dirname "$0")/.."
OUT="$(mkdir -p "${3:-artifacts/dist}" && cd "${3:-artifacts/dist}" && pwd)"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

# The engine of the build machine (linux-x64) too: the Shared libraries the publish builds without a runtime identifier copy that one to their own
# output, and their build stops when it is missing. The package carries $RID's only.
../scripts/fetch-duckdb.sh "$RID" linux-x64
../scripts/fetch-polyglot.sh "$RID"

dotnet publish src/DbDataWorkspace.Server -c Release -r "$RID" --self-contained false \
  -p:Version="${VERSION%%-*}" -p:InformationalVersion="$VERSION" \
  -p:DebugType=none -p:DebugSymbols=false -o "$STAGE"
[ -f "$STAGE/sandbox/dbdatakit-sandbox.dll" ] || { echo "the package has no sandbox launcher (sandbox/dbdatakit-sandbox.dll)" >&2; exit 1; }
if [ -n "$RUNTIME_IMAGE" ]; then
  case "$RID" in
    win-*) RUNTIMES="$STAGE/sandbox/runtimes.wslc.yaml" ;;
    *)     RUNTIMES="$STAGE/sandbox/runtimes.yaml" ;;
  esac
  [ -f "$RUNTIMES" ] || { echo "the package has no ${RUNTIMES#"$STAGE/"} to name the runtime image in" >&2; exit 1; }
  python3 -I ../dist/release_images.py pin-runtime --file "$RUNTIMES" --image "$RUNTIME_IMAGE"
fi
case "$RID" in
  win-*) [ -f "$STAGE/dbdatakit-workspace.exe" ] || { echo "the package has no dbdatakit-workspace.exe" >&2; exit 1; }
         [ -f "$STAGE/duckdb.dll" ] || { echo "duckdb.dll is not in the published folder: the DuckDB engine would be missing from the package" >&2; exit 1; } ;;
  *)     [ -f "$STAGE/dbdatakit-workspace" ] || { echo "the package has no dbdatakit-workspace" >&2; exit 1; }
         [ -f "$STAGE/libduckdb.so" ] || { echo "libduckdb.so is not in the published folder: the DuckDB engine would be missing from the package" >&2; exit 1; } ;;
esac
# The polyglot-sql library: Build's engine parses a build project's SQL with it. The build copies every platform's copy it finds; the package keeps its own platform's only.
case "$RID" in
  win-*) POLYGLOT=polyglot_sql_ffi.dll ;;
  *)     POLYGLOT=libpolyglot_sql_ffi.so ;;
esac
[ -f "$STAGE/runtimes/$RID/native/$POLYGLOT" ] || { echo "the package has no polyglot-sql library (runtimes/$RID/native/$POLYGLOT): Build's engine could not check a build project" >&2; exit 1; }
for other in "$STAGE"/runtimes/*/native/libpolyglot_sql_ffi.so "$STAGE"/runtimes/*/native/polyglot_sql_ffi.dll; do
  case "$other" in "$STAGE/runtimes/$RID/native/"*) ;; *) rm -f "$other" ;; esac
done
rm -f "$STAGE"/runtimes/*/native/.polyglot-commit
rm -f "$STAGE/web.config"
cp ../LICENSE README.md "$STAGE/"

# The Bun every app build runs: the release bun.pin names, downloaded (BUN_RELEASE_BASE first: CI's bun-cache action) and checked, archive and program,
# against the hashes in the pin, then put in bun/ beside the program with a copy of the pin. The server checks it against the same pin before each build.
case "$RID" in win-*) BUN_EXE=bun.exe ;; *) BUN_EXE=bun ;; esac
BUN_FETCHED="$(mktemp -d)"
trap 'rm -rf "$STAGE" "$BUN_FETCHED"' EXIT
BUN_DEST="$BUN_FETCHED" ../scripts/fetch-bun.sh "$RID"
mkdir -p "$STAGE/bun"
install -m 755 "$BUN_FETCHED/$RID/$BUN_EXE" "$STAGE/bun/$BUN_EXE"
cp ../bun.pin "$STAGE/bun/bun.pin"
# Bun's licence files beside it, the ones the images carry: its own licence, the LGPL texts of the libraries it links statically and where their
# source is (dist/images/native-parts.txt names them and their SHA-256)
../dist/images/part-licences.sh copy /opt/dbdatakit/workspace/bun/bun "$STAGE/bun"

zip="$OUT/dbdatakit-workspace-v$VERSION-$RID.zip"
rm -f "$zip"
(cd "$STAGE" && zip -qr "$zip" .)
ls -l "$zip"
