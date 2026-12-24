#!/usr/bin/env bash
# The host service's release package: dbdatakit-v<version>-<rid>.zip, the program files at the zip root (dist/README.md), with the relay the host
# runs in each service container in relay/ beside the program (docs/host-service.md, "The host API"), and in the Linux zip gVisor's runsc and its
# licence in gvisor/ (runsc and its helpers), which the keeper puts on its VM's seed disk.
#   DbDataHost/scripts/package.sh <version> [outdir] [--rid linux-x64|win-x64] [--release-trust <file>]      outdir defaults to DbDataHost/artifacts/dist
# --rid chooses the platform (linux-x64 unless given). The Windows program runs the suite in the keeper's VM, which runs the Linux release, so a
# Windows machine installs both zips (docs/host-service.md, "On Windows, in the VM keeper's VM"); both build on one Linux machine.
# --release-trust builds a test package whose program checks releases against another trust (release-trust/1), such as a test Sigstore's from
# dist/tests/sign_release.py, in place of dist/release-trust.json; the suite's releases never pass it.
# Self-contained: the program carries its .NET runtime, so a Linux machine needs Docker or rootful Podman and a Windows machine the Hyper-V role,
# and nothing else. The relay is framework-dependent whatever the host is published as, since it runs with the dotnet of the service's image.
set -euo pipefail
USAGE="usage: package.sh <version> [outdir] [--rid linux-x64|win-x64] [--release-trust <file>]"
VERSION="${1:?$USAGE}"
shift
OUTDIR=artifacts/dist
RID=linux-x64
TRUST=()
if [ $# -gt 0 ] && [ "${1#--}" = "$1" ]; then OUTDIR="$1"; shift; fi
while [ $# -gt 0 ]; do
  case "$1" in
    --rid) [ $# -ge 2 ] || { echo "$USAGE" >&2; exit 2; }; RID="$2"; shift 2 ;;
    --release-trust) [ $# -ge 2 ] || { echo "$USAGE" >&2; exit 2; }; TRUST=(-p:ReleaseTrustFile="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"); shift 2 ;;
    *) echo "$USAGE" >&2; exit 2 ;;
  esac
done
case "$RID" in
  linux-x64) PROGRAM=dbdatakit ;;
  win-x64) PROGRAM=dbdatakit.exe ;;
  *) echo "package.sh: the host is released for linux-x64 and win-x64, not '$RID'" >&2; exit 2 ;;
esac
cd "$(dirname "$0")/.."
OUT="$(mkdir -p "$OUTDIR" && cd "$OUTDIR" && pwd)"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

dotnet publish src/DbDataHost -c Release -r "$RID" --self-contained true \
  -p:Version="${VERSION%%-*}" -p:InformationalVersion="$VERSION" \
  -p:DebugType=none -p:DebugSymbols=false ${TRUST[@]+"${TRUST[@]}"} -o "$STAGE"
[ -f "$STAGE/$PROGRAM" ] || { echo "the $RID package has no $PROGRAM" >&2; exit 1; }
if [ "$RID" = win-x64 ]; then
  # the PE header's machine field: 0x8664 for x64
  machine="$(python3 -I -c 'import struct,sys; d=open(sys.argv[1],"rb").read(4096); pe=struct.unpack_from("<I",d,0x3c)[0]; print("%x" % struct.unpack_from("<H",d,pe+4)[0])' "$STAGE/$PROGRAM")"
  [ "$machine" = 8664 ] || { echo "$PROGRAM has machine type 0x$machine, not 0x8664 for $RID" >&2; exit 1; }
fi
[ -f "$STAGE/relay/dbdatakit-relay.dll" ] || { echo "the package has no relay (relay/dbdatakit-relay.dll)" >&2; exit 1; }
cp ../LICENSE "$STAGE/"
if [ "$RID" = linux-x64 ]; then
  # the files Docker runs gVisor with (runsc and gvisor-bin/), checked against gvisor.pin, which the keeper puts on its VM's seed disk for the sandboxed runs (docs/vm-keeper.md, "gVisor");
  # DBDATAKIT_GVISOR_RELEASE_BASE names a folder or an address that holds the pinned archive, as for install-gvisor.sh
  bash ../DbDataSandbox/src/DbDataSandbox/install-gvisor.sh --files-to "$STAGE/gvisor"
  cp ../licenses/native/gvisor/LICENSE "$STAGE/gvisor/LICENSE"
fi

zip="$OUT/dbdatakit-v$VERSION-$RID.zip"
rm -f "$zip"
(cd "$STAGE" && zip -qr "$zip" .)
ls -l "$zip"
