#!/usr/bin/env bash
# Installs Debian or Ubuntu packages from a folder of saved packages when it can, and from the package mirror (with retries) when it cannot.
# CI's image builds and jobs install packages through this script instead of apt-get, so an outage of the distribution's servers does not fail them
# (docs/ci-lessons.md, "Package mirror outages"). The folder holds the package lists and the .deb files that --fill saved on a machine of the same
# release; CI's action .github/actions/apt-cache fills it inside the image's own base and keeps it in the Actions cache.
#
#   scripts/apt-install.sh [--archives DIR] [--t64] [--clean] PACKAGE...   installs the packages
#   scripts/apt-install.sh --fill DIR [--t64] PACKAGE...                   saves the lists and the .deb files this machine lacks for them into DIR
#
#   --archives DIR  a folder --fill made. When it is missing, empty, saved on another release, or cannot install the packages, the mirror is used,
#                   and the script says which source it used in one line starting `apt-install:`.
#   --t64           installs a package by its t64 name where the distribution has one (libasound2 is libasound2t64 on Ubuntu 24.04; the old name
#                   is virtual there with more than one provider, which apt refuses).
#   --clean         removes the package lists and the .deb files afterwards (an image build; a runner keeps its lists).
# Environment: APT_INSTALL_ROUNDS (default 3) rounds against the mirror, each with apt's own retries, with growing waits between rounds
# (APT_INSTALL_WAIT seconds first, default 10). Runs as root (sudo on a runner).
set -euo pipefail

mode=install dir="" t64=false clean=false
pkgs=()
while [ $# -gt 0 ]; do
  case "$1" in
    --archives) [ $# -ge 2 ] || { echo "apt-install: --archives needs a folder" >&2; exit 2; }; dir=$2; shift 2 ;;
    --fill) [ $# -ge 2 ] || { echo "apt-install: --fill needs a folder" >&2; exit 2; }; mode=fill; dir=$2; shift 2 ;;
    --t64) t64=true; shift ;;
    --clean) clean=true; shift ;;
    --) shift; pkgs+=("$@"); break ;;
    -*) echo "apt-install: unknown option $1" >&2; exit 2 ;;
    *) pkgs+=("$1"); shift ;;
  esac
done
[ ${#pkgs[@]} -gt 0 ] || { echo "apt-install: name at least one package" >&2; exit 2; }

export DEBIAN_FRONTEND=noninteractive
rounds="${APT_INSTALL_ROUNDS:-3}"
first_wait="${APT_INSTALL_WAIT:-10}"
# apt's own retries for each file, and a time limit on a connection that hangs
mirror=(-o Acquire::Retries=5 -o Acquire::http::Timeout=60 -o Acquire::https::Timeout=60)
lists=/var/lib/apt/lists
debs=/var/cache/apt/archives

release() { (. /etc/os-release && printf '%s-%s-%s' "$ID" "${VERSION_CODENAME:-$VERSION_ID}" "$(dpkg --print-architecture)"); }

# the names to install: with --t64, a package's t64 name where the lists have one
names=()
resolve_names() {
  local p
  names=()
  for p in "${pkgs[@]}"; do
    if $t64 && apt-cache show "${p}t64" >/dev/null 2>&1; then names+=("${p}t64"); else names+=("$p"); fi
  done
}

# rounds <what> <command...>: runs the command up to $rounds times, waiting longer after each failure
rounds() {
  local what=$1 i wait=$first_wait
  shift
  for ((i = 1; i <= rounds; i++)); do
    if "$@"; then return 0; fi
    if [ "$i" -lt "$rounds" ]; then
      echo "apt-install: $what failed (round $i of $rounds); trying again in ${wait} s" >&2
      sleep "$wait"; wait=$((wait * 3))
    fi
  done
  echo "apt-install: $what failed $rounds times; the package mirror is not reachable or does not have the packages" >&2
  return 1
}

# an index that cannot be fetched is an error (Error-Mode=any), not a warning that leaves the old lists, or none, in place
update_from_mirror() {
  rounds "apt-get update" apt-get "${mirror[@]}" -o APT::Update::Error-Mode=any update -q
  if add_ubuntu_source; then
    rounds "apt-get update" apt-get "${mirror[@]}" -o APT::Update::Error-Mode=any update -q
  fi
}

# add_ubuntu_source: on Ubuntu, when apt has no source for Ubuntu's own archive, writes one and returns true (the caller updates again).
# A runner of GitHub's image ubuntu-26.04 20261207.23 started with Microsoft's source alone, so `apt-get update` fetched nothing from Ubuntu and
# every Ubuntu package was "Unable to locate" (docs/ci-lessons.md, "Package mirror outages"). An image whose sources are in place is left as it is.
add_ubuntu_source() {
  local id codename arch uri file=/etc/apt/sources.list.d/apt-install-ubuntu.sources
  id="$(. /etc/os-release && printf '%s' "$ID")"
  codename="$(. /etc/os-release && printf '%s' "${VERSION_CODENAME:-}")"
  [ "$id" = ubuntu ] && [ -n "$codename" ] || return 1
  # a release line of Ubuntu's archive reads "release v=26.04,o=Ubuntu,a=resolute,..."
  if apt-cache policy | grep -q 'o=Ubuntu,'; then return 1; fi
  if [ -f "$file" ]; then return 1; fi
  arch="$(dpkg --print-architecture)"
  case "$arch" in amd64|i386) uri=http://archive.ubuntu.com/ubuntu ;; *) uri=http://ports.ubuntu.com/ubuntu-ports ;; esac
  echo "apt-install: apt has no source for Ubuntu's archive on this machine; adding $uri ($codename) in $file" >&2
  for f in /etc/apt/sources.list /etc/apt/sources.list.d/*; do
    [ -f "$f" ] && echo "apt-install: the sources it has: $f: $(grep -v '^#' "$f" | grep -E '^(deb|URIs:|Suites:)' | tr '\n' ' ')" >&2
  done
  cat > "$file" <<SOURCES
Types: deb
URIs: $uri
Suites: $codename $codename-updates $codename-security
Components: main universe
Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg
SOURCES
  return 0
}

from_mirror() {
  update_from_mirror
  resolve_names
  rounds "downloading ${names[*]}" apt-get "${mirror[@]}" install -y -q --no-install-recommends --download-only "${names[@]}"
  apt-get install -y -q --no-install-recommends --no-download "${names[@]}"
  echo "apt-install: installed ${names[*]} from the package mirror"
}

# from_archives: true when the packages were installed from $dir alone
from_archives() {
  if [ -z "$dir" ]; then return 1; fi
  if [ ! -f "$dir/release" ]; then
    echo "apt-install: no saved packages in $dir; using the package mirror"
    return 1
  fi
  local saved here
  saved="$(cat "$dir/release")"; here="$(release)"
  if [ "$saved" != "$here" ]; then
    echo "apt-install: the packages in $dir were saved on $saved, this is $here; using the package mirror"
    return 1
  fi
  mkdir -p "$lists/partial" "$debs/partial"
  cp "$dir"/lists/* "$lists/"
  if compgen -G "$dir/debs/*.deb" >/dev/null; then cp "$dir"/debs/*.deb "$debs/"; fi
  resolve_names
  if apt-get install -y -q --no-install-recommends --no-download "${names[@]}"; then
    echo "apt-install: installed ${names[*]} from the saved packages in $dir (saved on $saved), nothing downloaded"
    return 0
  fi
  echo "apt-install: the saved packages in $dir cannot install ${names[*]} (the list above says why); using the package mirror"
  return 1
}

fill() {
  local tmp="$dir.new"
  rm -rf "$tmp"
  # this machine's own .deb files are not wanted: only what the packages bring
  apt-get clean
  update_from_mirror
  resolve_names
  rounds "downloading ${names[*]}" apt-get "${mirror[@]}" install -y -q --no-install-recommends --download-only "${names[@]}"
  mkdir -p "$tmp/lists" "$tmp/debs"
  find "$lists" -maxdepth 1 -type f ! -name lock -exec cp {} "$tmp/lists/" \;
  if compgen -G "$debs/*.deb" >/dev/null; then cp "$debs"/*.deb "$tmp/debs/"; fi
  echo "$(release)" > "$tmp/release"
  printf '%s\n' "${names[@]}" > "$tmp/packages"
  # an older folder (last week's, restored from the cache) is replaced only once the new one is complete
  rm -rf "$dir"; mv "$tmp" "$dir"
  apt-get clean
  echo "apt-install: saved $(find "$dir/debs" -name '*.deb' | wc -l) .deb files for ${names[*]} ($(cat "$dir/release")) in $dir"
}

if [ "$mode" = fill ]; then
  fill
  exit 0
fi
from_archives || from_mirror
if $clean; then
  apt-get clean
  rm -rf "${lists:?}"/*
fi
