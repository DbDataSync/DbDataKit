#!/usr/bin/env bash
# Puts the test engines' images on the machine. A Docker Hub image is pulled from the mirror (DBDATAKIT_TEST_DOCKER_HUB, mirror.gcr.io) first;
# when the mirror refuses it for quota or rate, or fails twice, the same image is pulled from docker.io and tagged with the mirror's name, which is
# the name the compose file and the Dockerfiles use. Says on stderr which registry served each image.
#
#   testenv/images.sh [--fresh] <image>...          pull each image that is not on the machine (--fresh: pull it even when it is)
#   testenv/images.sh [--fresh] --bases <Dockerfile>  the same for each ${DOCKER_HUB}/... image the Dockerfile names
#
# For each image it prints on stdout the reference the machine now has it under: the name asked for, or, for an image pinned by digest that came
# from docker.io, its docker.io reference (a digest cannot be tagged under another registry's name). testenv.sh sources this file.
# Design: docs/testing-environment.md#where-the-images-come-from

docker_hub="${DBDATAKIT_TEST_DOCKER_HUB:-mirror.gcr.io}"   # where a Docker Hub image is pulled from (docker-compose.yml)

# pull_once <reference>: one `docker pull`; what it said is left in PULL_SAID.
pull_once() { PULL_SAID="$(docker pull -q "$1" 2>&1)"; }

refused_for_quota() { grep -qiE 'quota|rate limit|toomanyrequests|too many requests|429' <<<"$PULL_SAID"; }

# pull_twice <reference>: a second try after a pause, unless the registry refused for quota or rate, which a pause of seconds does not outlast.
pull_twice() {
  pull_once "$1" && return 0
  refused_for_quota && return 1
  sleep 5
  pull_once "$1"
}

# ensure_image <fresh: true|false> <reference>
ensure_image() {
  local fresh=$1 image=$2 hub_image why
  if [ "$fresh" != true ] && docker image inspect "$image" >/dev/null 2>&1; then
    echo "testenv: $image is on this machine already" >&2
    echo "$image"; return 0
  fi
  if pull_twice "$image"; then
    echo "testenv: ${image%%/*} served $image" >&2
    echo "$image"; return 0
  fi
  why="$(tail -n 1 <<<"$PULL_SAID")"
  if [ "$docker_hub" = docker.io ] || [[ "$image" != "$docker_hub/"* ]]; then
    echo "testenv: could not pull $image: $why" >&2
    return 1
  fi
  hub_image="docker.io/${image#"$docker_hub/"}"
  echo "testenv: $docker_hub did not serve $image ($why); pulling $hub_image" >&2
  if ! pull_twice "$hub_image"; then
    echo "testenv: could not pull $hub_image either: $(tail -n 1 <<<"$PULL_SAID")" >&2
    return 1
  fi
  if [[ "$image" == *@* ]]; then
    echo "testenv: docker.io served $hub_image, used under that name" >&2
    echo "$hub_image"; return 0
  fi
  docker tag "$hub_image" "$image" >&2 || return 1
  echo "testenv: docker.io served $hub_image, tagged $image" >&2
  echo "$image"
}

# The Docker Hub images a Dockerfile builds from, as this run names them.
dockerfile_bases() {
  grep -o '\${DOCKER_HUB}/[^ }"]*' "$1" | sort -u | sed "s|^\${DOCKER_HUB}|$docker_hub|"
}

if [ "${BASH_SOURCE[0]}" = "$0" ]; then
  set -euo pipefail
  fresh=false
  if [ "${1:-}" = --fresh ]; then fresh=true; shift; fi
  if [ "${1:-}" = --bases ]; then
    bases="$(dockerfile_bases "$2" || true)"   # a Dockerfile that names none is not an error
    # shellcheck disable=SC2086
    set -- $bases
  fi
  status=0
  for image in "$@"; do ensure_image "$fresh" "$image" || status=1; done
  exit "$status"
fi
