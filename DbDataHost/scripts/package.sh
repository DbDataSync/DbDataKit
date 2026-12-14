#!/usr/bin/env bash
# The host service's release package: dbdatakit-v<version>-linux-x64.zip, the program files at the zip root (dist/README.md), with the relay the host
# runs in each service container in relay/ beside the program (docs/host-service.md, "The host API").
#   DbDataHost/scripts/package.sh <version> [outdir]      outdir defaults to DbDataHost/artifacts/dist
# Linux only, self-contained: the program carries its .NET runtime, so a machine needs Docker or rootful Podman and nothing else. The relay is
# framework-dependent whatever the host is published as, since it runs with the dotnet of the service's image.
set -euo pipefail
VERSION="${1:?usage: package.sh <version> [outdir]}"
RID=linux-x64
cd "$(dirname "$0")/.."
OUT="$(mkdir -p "${2:-artifacts/dist}" && cd "${2:-artifacts/dist}" && pwd)"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

dotnet publish src/DbDataHost -c Release -r "$RID" --self-contained true \
  -p:Version="${VERSION%%-*}" -p:InformationalVersion="$VERSION" \
  -p:DebugType=none -p:DebugSymbols=false -o "$STAGE"
[ -f "$STAGE/dbdatakit" ] || { echo "the package has no dbdatakit" >&2; exit 1; }
[ -f "$STAGE/relay/dbdatakit-relay.dll" ] || { echo "the package has no relay (relay/dbdatakit-relay.dll)" >&2; exit 1; }
cp ../LICENSE "$STAGE/"

zip="$OUT/dbdatakit-v$VERSION-$RID.zip"
rm -f "$zip"
(cd "$STAGE" && zip -qr "$zip" .)
ls -l "$zip"
