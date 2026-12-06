#!/usr/bin/env bash
# Builds the spike's four images with Docker and saves them to one file, which the spike's service loads into its wslc session:
#   build-images.sh <output file> [<repository root>]
# The base image builds the probe from the repository (Shared/tests/DbDataKit.Containers.Spike.Probe), so the build context is the repository's root.
# Each image is started once to show that it runs its probe as its own user.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
output="$1"
root="${2:-$(git -C "$here" rev-parse --show-toplevel)}"

docker build -f "$here/Dockerfile.base" -t dbdatakit-spike-base:1 "$root"
docker build -f "$here/Dockerfile.service-a" -t dbdatakit-spike-service-a:1 "$here"
docker build -f "$here/Dockerfile.service-b" -t dbdatakit-spike-service-b:1 "$here"
docker build -f "$here/Dockerfile.run" -t dbdatakit-spike-run:1 "$here"

for image in dbdatakit-spike-base:1 dbdatakit-spike-service-a:1 dbdatakit-spike-service-b:1 dbdatakit-spike-run:1; do
  echo "== $image (USER '$(docker image inspect -f '{{.Config.User}}' "$image")')"
  docker run --rm "$image" sh -c 'id; spike-probe time'
done
docker run --rm dbdatakit-spike-service-a:1 sh -c 'for tool in kinit ktutil kvno klist ldapsearch; do command -v $tool || echo "missing: $tool"; done'

mkdir -p "$(dirname "$output")"
docker save -o "$output" dbdatakit-spike-base:1 dbdatakit-spike-service-a:1 dbdatakit-spike-service-b:1 dbdatakit-spike-run:1
ls -l "$output"
