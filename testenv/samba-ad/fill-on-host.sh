#!/usr/bin/env bash
# Fills .apt-archives/samba-ad, the saved packages the samba-ad image installs from, with this machine's own apt, for a machine where apt is refused
# inside Docker builds (a cloud session's proxy) but works on the machine itself. The machine must run the image's base release (Ubuntu 24.04), and
# Docker must have the base image, whose list of installed packages says which packages the image lacks. Run as root, from anywhere:
#   testenv/samba-ad/fill-on-host.sh && DBDATAKIT_TEST_PULL=false testenv/testenv.sh up samba-ad
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
base="${DBDATAKIT_TEST_SAMBA_AD_BASE:-${DBDATAKIT_TEST_DOCKER_HUB:-mirror.gcr.io}/library/ubuntu:24.04}"
dir="$root/.apt-archives/samba-ad"
packages="$(sed -n 's/^ARG APT_PACKAGES="\(.*\)"$/\1/p' "$here/Dockerfile")"
base="$("$here/../images.sh" "$base")"
here_release="$(. /etc/os-release && printf '%s-%s-%s' "$ID" "${VERSION_CODENAME:-$VERSION_ID}" "$(dpkg --print-architecture)")"
image_release="$(docker run --rm "$base" sh -c '. /etc/os-release && printf "%s-%s-%s" "$ID" "${VERSION_CODENAME:-$VERSION_ID}" "$(dpkg --print-architecture)"')"
[ "$here_release" = "$image_release" ] || { echo "fill-on-host: this machine is $here_release, the image's base is $image_release" >&2; exit 1; }

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
docker run --rm "$base" cat /var/lib/dpkg/status > "$work/status"
mkdir -p "$work/archives/partial"
apt-get update -q
# what the base image lacks, downloaded as if this machine were the image
apt-get -o Dir::State::status="$work/status" -o Dir::Cache::archives="$work/archives" -y -q --no-install-recommends --download-only install $packages
rm -rf "$dir.new" && mkdir -p "$dir.new/lists" "$dir.new/debs"
find /var/lib/apt/lists -maxdepth 1 -type f ! -name lock -exec cp {} "$dir.new/lists/" \;
cp "$work"/archives/*.deb "$dir.new/debs/"
echo "$image_release" > "$dir.new/release"
printf '%s\n' $packages > "$dir.new/packages"
rm -rf "$dir" && mv "$dir.new" "$dir"
echo "fill-on-host: saved $(find "$dir/debs" -name '*.deb' | wc -l) .deb files for $packages ($image_release) in $dir"
