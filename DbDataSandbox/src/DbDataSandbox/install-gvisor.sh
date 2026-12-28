#!/usr/bin/env bash
# Installs gVisor's runsc from its own release, pinned and hash-checked (gvisor.pin beside this script), and registers it with Docker as the
# container runtime runsc: on the ptrace platform, with gVisor's own network off (a sandboxed container has none), able to open a Unix socket of
# the host that a container's mounts show it (the Runner's socket in a run's folder) and, where Docker drives cgroups through systemd, told so.
# Docker restarts at the end, which stops the containers it runs.
#   install-gvisor.sh [--dest <folder>]     (default /opt/dbdatakit-sandbox/gvisor-<release>; run as root)
#   install-gvisor.sh --archives <folder>   puts the checked archive in the folder and registers nothing (CI's cache of the archive)
# The archive is checked against the pin's sha512.
# DBDATAKIT_GVISOR_RELEASE_BASE: a folder (file://...) or an address holding the archive under its file name, read before the release's address.
# Ubuntu's own runsc package is not used: the one in Ubuntu 26.04 (20240729, built with Go 1.25) panics at random when a container starts.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
pin="$here/gvisor.pin"
die() { echo "install-gvisor.sh: $*" >&2; exit 1; }
[ -f "$pin" ] || die "the pin file $pin is not there."
value() { sed -n "s/^$1=//p" "$pin" | head -n 1; }
release="$(value release)"
arch="$(uname -m)"
url="$(value "$arch.url")"
sha="$(value "$arch.sha512")"
[ -n "$url" ] && [ -n "$sha" ] || die "gvisor.pin has no release for this machine's architecture ($arch)."
dest="/opt/dbdatakit-sandbox/gvisor-$release"
archives=
while [ $# -gt 0 ]; do
  case "$1" in
    --dest) [ $# -ge 2 ] || die "--dest needs a folder"; dest="$2"; shift 2 ;;
    --archives) [ $# -ge 2 ] || die "--archives needs a folder"; archives="$2"; shift 2 ;;
    *) die "'$1' is not an option; it takes --dest <folder> or --archives <folder>." ;;
  esac
done
if [ -z "$archives" ]; then
  command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1 || die "Docker does not answer on this machine; gVisor is registered with Docker only."
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
archive="$work/$(basename "$url")"
fetched=0
if [ -n "$archives" ] && [ -f "$archives/$(basename "$url")" ]; then
  cp "$archives/$(basename "$url")" "$archive" && fetched=1
fi
if [ "$fetched" = 0 ] && [ -n "${DBDATAKIT_GVISOR_RELEASE_BASE:-}" ]; then
  case "$DBDATAKIT_GVISOR_RELEASE_BASE" in
    file://*) cp "${DBDATAKIT_GVISOR_RELEASE_BASE#file://}/$(basename "$url")" "$archive" 2>/dev/null && fetched=1 || true ;;
    *) curl -fsSL --retry 5 --retry-all-errors -o "$archive" "$DBDATAKIT_GVISOR_RELEASE_BASE/$(basename "$url")" && fetched=1 || true ;;
  esac
fi
[ "$fetched" = 1 ] || curl -fsSL --retry 5 --retry-all-errors -o "$archive" "$url" || die "could not download $url."
echo "$sha  $archive" | sha512sum -c --quiet - || die "the archive $url does not match the sha512 in gvisor.pin; nothing was installed."
if [ -n "$archives" ]; then
  mkdir -p "$archives"
  cp "$archive" "$archives/$(basename "$url")"
  echo "gVisor $release's archive is in $archives ($(basename "$url"))."
  exit 0
fi

mkdir -p "$dest"
tar -xjf "$archive" -C "$dest"
# sed reads the whole answer: head would close the pipe early, and under pipefail runsc ending on SIGPIPE stops the script without a word
"$dest/runsc" --version | sed -n 1p
# the pin's runtime_args: --host-uds=open lets a container connect to a socket file in a folder mounted into it, and nothing more: it cannot
# create a socket on the host, and sees no socket of the host that is not in its mounts. Design: docs/sandbox.md#gvisor
read -ra args <<< "$(value runtime_args)"
[ "${#args[@]}" -gt 0 ] || die "gvisor.pin has no runtime_args."
[ "$(docker info --format '{{.CgroupDriver}}')" = systemd ] && args+=(--systemd-cgroup)
"$dest/runsc" install --runtime runsc -- "${args[@]}"
if command -v systemctl >/dev/null 2>&1 && [ -d /run/systemd/system ]; then
  systemctl restart docker
else
  echo "Restart Docker so that it reads the runtime runsc." >&2
fi
echo "gVisor $release is registered with Docker as the runtime runsc ($dest/runsc)."
