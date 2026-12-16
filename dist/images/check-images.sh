#!/usr/bin/env bash
# Checks the images built from this folder, all with one tag: dbdatakit-base, the four services' images, dbdatakit-runtime and dbdatakit-egress. No image has a setuid
# or setgid file and every package and native part has its licence (check-image.sh, run in each); each service's image runs as its own user; the
# runtime image runs as 65534, has no entry point, has tar, a /work that 65534 owns and none of the services' programs; the egress image has its
# script, nftables and a dnsmasq that fills nftables sets. CI's images job and the
# release run it.
#   dist/images/check-images.sh dev          (after the builds the comments of Dockerfile.base show, which tag the images :dev)
# Run from the repository's root. Exits non-zero at the first image that fails.
set -euo pipefail
tag="${1:?usage: check-images.sh <tag>}"
check="$PWD/dist/images"
[ -f "$check/check-image.sh" ] || { echo "check-images.sh: run it from the repository's root" >&2; exit 2; }

docker run --rm --user 0 --entrypoint /bin/bash -v "$check:/check:ro" "dbdatakit-base:$tag" /check/check-image.sh /check/native-parts.txt
for image in console gateway runner workspace runtime egress; do
  docker run --rm --user 0 --entrypoint /bin/bash -v "$check:/check:ro" "dbdatakit-$image:$tag" /check/check-image.sh
done

user_of() { docker inspect -f '{{.Config.User}}' "$1"; }
expect_user() {
  local got
  got="$(user_of "$1")"
  [ "$got" = "$2" ] || { echo "check-images.sh: $1 runs as '$got', and must run as $2" >&2; exit 1; }
}
expect_user "dbdatakit-console:$tag" 10101:10101
expect_user "dbdatakit-gateway:$tag" 10102:10102
expect_user "dbdatakit-runner:$tag" 10103:10103
expect_user "dbdatakit-workspace:$tag" 10104:10104
# a run's command is the program that runs (wslc refuses an image with an entry point), as the run's own account, never root
expect_user "dbdatakit-runtime:$tag" 65534:65534
entrypoint="$(docker inspect -f '{{json .Config.Entrypoint}}' "dbdatakit-runtime:$tag")"
[ "$entrypoint" = null ] || { echo "check-images.sh: dbdatakit-runtime:$tag has the entry point $entrypoint, and must have none" >&2; exit 1; }
docker run --rm "dbdatakit-runtime:$tag" sh -c 'id -u; command -v tar; test "$(stat -c %u:%g /work)" = 65534:65534 || { echo "the runtime image has no /work owned by 65534"; exit 1; }; test ! -e /opt/dbdatakit/; found=$(find / -xdev -name "dbdatakit-*" -print -quit); test -z "$found" || { echo "the runtime image has $found"; exit 1; }'
# the egress sidecar's script, and a dnsmasq built with nftables sets: without them a service of the gateway network reaches nothing
docker run --rm "dbdatakit-egress:$tag" sh -c 'command -v dbdatakit-egress nft ip > /dev/null || { echo "the egress image lacks its script, nft or ip"; exit 1; }; dnsmasq --version | grep -qw nftset || { echo "the egress image has a dnsmasq without nftset"; exit 1; }'
echo "check-images.sh: the images :$tag passed"
