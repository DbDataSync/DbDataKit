#!/usr/bin/env bash
# The runner's release package for one platform: dbdatakit-runner-v<version>-<rid>.zip, the program files at the zip root (dist/README.md).
#   DbDataRunner/scripts/package.sh <rid> <version> [outdir] [runtime image]      rid: win-x64 or linux-x64; outdir defaults to DbDataRunner/artifacts/dist
# Framework-dependent (it needs the .NET 10 runtime, `requiresDotnet` in dist.json), so every platform builds on one Linux machine. The task host the runner starts for a
# .NET package is published beside the program, in taskhost/ (the server project's targets do it); it is started through `dotnet` (its .dll), so no apphost of the build
# machine's kind is needed. Plan 28a R27.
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

dotnet publish src/DbDataRunner.Server -c Release -r "$RID" --self-contained false \
  -p:Version="${VERSION%%-*}" -p:InformationalVersion="$VERSION" \
  -p:DebugType=none -p:DebugSymbols=false -o "$STAGE"
[ -f "$STAGE/taskhost/dbdatakit-taskhost.dll" ] || { echo "the package has no task host (taskhost/dbdatakit-taskhost.dll)" >&2; exit 1; }
[ -f "$STAGE/sandbox/dbdatakit-sandbox.dll" ] || { echo "the package has no sandbox launcher (sandbox/dbdatakit-sandbox.dll)" >&2; exit 1; }
if [ -n "$RUNTIME_IMAGE" ]; then
  case "$RID" in
    win-*) RUNTIMES="$STAGE/sandbox/runtimes.wslc.yaml" ;;
    *)     RUNTIMES="$STAGE/sandbox/runtimes.yaml" ;;
  esac
  [ -f "$RUNTIMES" ] || { echo "the package has no ${RUNTIMES#"$STAGE/"} to name the runtime image in" >&2; exit 1; }
  python3 -I ../dist/release_images.py pin-runtime --file "$RUNTIMES" --image "$RUNTIME_IMAGE"
fi
# The polyglot-sql library (DbDataBuild/scripts/fetch-native.sh <rid>): the read-only check of a hosted database connection parses with it. The build copies
# every platform's copy it finds; the package keeps its own platform's only.
case "$RID" in
  win-*) POLYGLOT=polyglot_sql_ffi.dll ;;
  *)     POLYGLOT=libpolyglot_sql_ffi.so ;;
esac
[ -f "$STAGE/runtimes/$RID/native/$POLYGLOT" ] || { echo "the package has no polyglot-sql library (runtimes/$RID/native/$POLYGLOT): run DbDataBuild/scripts/fetch-native.sh $RID" >&2; exit 1; }
for other in "$STAGE"/runtimes/*/native/libpolyglot_sql_ffi.so "$STAGE"/runtimes/*/native/polyglot_sql_ffi.dll; do
  case "$other" in "$STAGE/runtimes/$RID/native/"*) ;; *) rm -f "$other" ;; esac
done
rm -f "$STAGE"/runtimes/*/native/.polyglot-commit
case "$RID" in
  win-*) [ -f "$STAGE/dbdatakit-runner.exe" ] || { echo "the package has no dbdatakit-runner.exe" >&2; exit 1; } ;;
  *)     [ -f "$STAGE/dbdatakit-runner" ] || { echo "the package has no dbdatakit-runner" >&2; exit 1; } ;;
esac
rm -f "$STAGE/web.config"
cp ../LICENSE README.md "$STAGE/"

zip="$OUT/dbdatakit-runner-v$VERSION-$RID.zip"
rm -f "$zip"
(cd "$STAGE" && zip -qr "$zip" .)
ls -l "$zip"
