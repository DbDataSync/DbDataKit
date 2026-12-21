#!/usr/bin/env bash
# The host service's release package: dbdatakit-v<version>-linux-x64.zip, the program files at the zip root (dist/README.md), with the relay the host
# runs in each service container in relay/ beside the program (docs/host-service.md, "The host API").
#   DbDataHost/scripts/package.sh <version> [outdir] [--release-trust <file>]      outdir defaults to DbDataHost/artifacts/dist
# --release-trust builds a test package whose program checks releases against another trust (release-trust/1), such as a test Sigstore's from
# dist/tests/sign_release.py, in place of dist/release-trust.json; the suite's releases never pass it.
# Linux only, self-contained: the program carries its .NET runtime, so a machine needs Docker or rootful Podman and nothing else. The relay is
# framework-dependent whatever the host is published as, since it runs with the dotnet of the service's image.
set -euo pipefail
VERSION="${1:?usage: package.sh <version> [outdir] [--release-trust <file>]}"
OUTDIR="${2:-artifacts/dist}"
TRUST=()
if [ $# -ge 3 ]; then
  [ "$3" = --release-trust ] && [ $# -eq 4 ] || { echo "usage: package.sh <version> [outdir] [--release-trust <file>]" >&2; exit 2; }
  TRUST=(-p:ReleaseTrustFile="$(cd "$(dirname "$4")" && pwd)/$(basename "$4")")
fi
RID=linux-x64
cd "$(dirname "$0")/.."
OUT="$(mkdir -p "$OUTDIR" && cd "$OUTDIR" && pwd)"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

dotnet publish src/DbDataHost -c Release -r "$RID" --self-contained true \
  -p:Version="${VERSION%%-*}" -p:InformationalVersion="$VERSION" \
  -p:DebugType=none -p:DebugSymbols=false ${TRUST[@]+"${TRUST[@]}"} -o "$STAGE"
[ -f "$STAGE/dbdatakit" ] || { echo "the package has no dbdatakit" >&2; exit 1; }
[ -f "$STAGE/relay/dbdatakit-relay.dll" ] || { echo "the package has no relay (relay/dbdatakit-relay.dll)" >&2; exit 1; }
cp ../LICENSE "$STAGE/"

zip="$OUT/dbdatakit-v$VERSION-$RID.zip"
rm -f "$zip"
(cd "$STAGE" && zip -qr "$zip" .)
ls -l "$zip"
