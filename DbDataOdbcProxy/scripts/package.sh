#!/usr/bin/env bash
# The ODBC proxy's release package for one platform: <program>-v<version>-<rid>.zip, the program files at the zip root (dist/README.md).
#   DbDataOdbcProxy/scripts/package.sh <rid> <version> [outdir]      rid: win-x64 (dbdatakit-proxy-x64) or win-x86 (dbdatakit-proxy-x32);
#                                                                    outdir defaults to DbDataOdbcProxy/artifacts/dist
# Self-contained, so the machine needs no .NET runtime of either bitness; both build on one Linux machine. The package is refused when its program
# is not a Windows program of the platform's machine type, since a driver loads only into a process of its own bitness.
set -euo pipefail
RID="${1:?usage: package.sh <rid> <version> [outdir]}"
VERSION="${2:?usage: package.sh <rid> <version> [outdir]}"
case "$RID" in
  win-x64) PROGRAM=dbdatakit-proxy-x64 MACHINE=8664 ;;
  win-x86) PROGRAM=dbdatakit-proxy-x32 MACHINE=14c ;;
  *) echo "package.sh: the proxy is built for win-x64 and win-x86, not '$RID'" >&2; exit 2 ;;
esac
cd "$(dirname "$0")/.."
OUT="$(mkdir -p "${3:-artifacts/dist}" && cd "${3:-artifacts/dist}" && pwd)"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

dotnet publish src/DbDataOdbcProxy -c Release -r "$RID" --self-contained true \
  -p:Version="${VERSION%%-*}" -p:InformationalVersion="$VERSION" \
  -p:DebugType=none -p:DebugSymbols=false -o "$STAGE"
EXE="$STAGE/$PROGRAM.exe"
[ -f "$EXE" ] || { echo "the $RID package has no $PROGRAM.exe" >&2; exit 1; }
# the PE header's machine field: 0x8664 for x64, 0x14c for x86
machine="$(python3 -I -c 'import struct,sys; d=open(sys.argv[1],"rb").read(4096); pe=struct.unpack_from("<I",d,0x3c)[0]; print("%x" % struct.unpack_from("<H",d,pe+4)[0])' "$EXE")"
[ "$machine" = "$MACHINE" ] || { echo "$PROGRAM.exe has machine type 0x$machine, not 0x$MACHINE for $RID" >&2; exit 1; }
cp ../LICENSE "$STAGE/"

zip="$OUT/$PROGRAM-v$VERSION-$RID.zip"
rm -f "$zip"
(cd "$STAGE" && zip -qr "$zip" .)
ls -l "$zip"
