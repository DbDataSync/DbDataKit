#!/usr/bin/env bash
# One self-contained file for a platform: the .NET runtime, the tool, and the native libraries (polyglot, DuckDB), which the runtime
# unpacks on first start into DOTNET_BUNDLE_EXTRACT_BASE_DIR (default ~/.net).
#   scripts/publish.sh [rid] [outdir] [--no-dependencies]      rid defaults to linux-x64, outdir to ./publish/<rid>
# --no-dependencies compiles only the tool: the projects it references must already be built in Release (a `dotnet build -c Release` of a project
# that references them, as the CI job of the runtime package does first), which saves walking and checking every one of them again. Their .pdb
# files are left out (their .xml documentation stays), as in a full publish; their assemblies keep the debug entry of that build, so a release is published without the option.
# PROJECT=src/DbDataBuild.Runtime publishes the program of the runtime package instead of the command line (scripts/publish-runtime.sh does).
# The polyglot library for the rid must exist in ../.polyglot/<rid>/ (../scripts/fetch-polyglot.sh); the DuckDB engine is fetched from the repository's pin. VERSION=1.2.3 stamps the build.
set -euo pipefail
cd "$(dirname "$0")/.."
RID="${1:-linux-x64}"
OUT="${2:-publish/$RID}"
NODEPS=""
case "${3:-}" in
  "") ;;
  # `dotnet publish --no-dependencies` only restores the tool alone; BuildProjectReferences=false is what skips building the references
  --no-dependencies) NODEPS="--no-dependencies -p:BuildProjectReferences=false -p:AllowedReferenceRelatedFileExtensions=.xml" ;;
  *) echo "publish: unknown option '$3'." >&2; exit 2 ;;
esac
[ $# -le 3 ] || { echo "publish: too many arguments." >&2; exit 2; }
[ -d "../.polyglot/$RID" ] || { echo "../.polyglot/$RID is missing: run ../scripts/fetch-polyglot.sh $RID first." >&2; exit 1; }
# The DuckDB engine of the pin (duckdb.pin at the repository root), which the publish bundles with the executable.
../scripts/fetch-duckdb.sh "$RID"
dotnet publish "${PROJECT:-src/DbDataBuild.Cli}" -c Release -r "$RID" --self-contained \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true \
  ${VERSION:+-p:Version=$VERSION} -p:DebugType=none -p:DebugSymbols=false $NODEPS -o "$OUT"
ls -l "$OUT"
