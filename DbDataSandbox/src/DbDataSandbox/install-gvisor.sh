#!/usr/bin/env bash
# Installs gVisor's runsc from its own release, pinned and hash-checked (gvisor.pin beside this script), and registers it with Docker as the
# container runtime runsc: on the ptrace platform, with gVisor's own network off (a sandboxed container has none), able to open a Unix socket of
# the host that a container's mounts show it (the Runner's socket in a run's folder) and, where Docker drives cgroups through systemd, told so.
# Docker restarts at the end, which stops the containers it runs.
#   install-gvisor.sh [--dest <folder>]     (default /opt/dbdatakit-sandbox/gvisor-<release>; run as root)
#   install-gvisor.sh --files-to <folder>   puts the checked files Docker runs gVisor with (runsc, gvisor-bin/) in the folder, with their
#                                           SHA512SUMS and the options runsc is registered with (runtime-args), and registers nothing: the
#                                           host's Linux release zip carries them for the VM keeper (docs/vm-keeper.md, "gVisor")
#   install-gvisor.sh --archives <folder>   puts the checked archive in the folder and registers nothing (CI's cache of the archive)
# The archive is checked against the pin's sha512, and with --files-to each file against its file.<path> line.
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
files_to=
archives=
while [ $# -gt 0 ]; do
  case "$1" in
    --dest) [ $# -ge 2 ] || die "--dest needs a folder"; dest="$2"; shift 2 ;;
    --files-to) [ $# -ge 2 ] || die "--files-to needs a folder"; files_to="$2"; shift 2 ;;
    --archives) [ $# -ge 2 ] || die "--archives needs a folder"; archives="$2"; shift 2 ;;
    *) die "'$1' is not an option; it takes --dest <folder>, --files-to <folder> or --archives <folder>." ;;
  esac
done
if [ -z "$files_to$archives" ]; then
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
if [ -n "$files_to" ]; then
  # the pin's file.<path> lines, each extracted and checked
  paths=()
  sums="$work/SHA512SUMS"
  : > "$sums"
  while IFS='=' read -r key file_sha; do
    case "$key" in "$arch.file."*) paths+=("${key#"$arch.file."}"); echo "$file_sha  ${key#"$arch.file."}" >> "$sums" ;; esac
  done < "$pin"
  [ "${#paths[@]}" -gt 0 ] || die "gvisor.pin lists no file.<path> for this machine's architecture ($arch)."
  mkdir -p "$work/unpacked"
  tar -xjf "$archive" -C "$work/unpacked" "${paths[@]}"
  (cd "$work/unpacked" && sha512sum -c --quiet "$sums") || die "a file of $url does not match its file.<path> line in gvisor.pin; nothing was put in $files_to."
  mkdir -p "$files_to"
  for path in "${paths[@]}"; do install -D -m 0755 "$work/unpacked/$path" "$files_to/$path"; done
  install -m 0644 "$sums" "$files_to/SHA512SUMS"
  value runtime_args > "$files_to/runtime-args"
  [ -s "$files_to/runtime-args" ] || die "gvisor.pin has no runtime_args."
  echo "gVisor $release's files are in $files_to."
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
