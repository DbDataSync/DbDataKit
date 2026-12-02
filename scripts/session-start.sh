#!/usr/bin/env bash
# The SessionStart hook of Claude Code (.claude/settings.json): starts `scripts/dev-instance.sh prepare` in the background and returns at once, so a
# session finds the development instance built a few minutes later without having waited for it.
#
# Usage: scripts/session-start.sh         the hook: starts the background run, prints one line for the session and exits 0
#        scripts/session-start.sh --run   the background run: prepare, its output in .dev/prepare.log
#
# It runs in a Claude Code cloud session only (the harness sets CLAUDE_CODE_REMOTE=true there). DBDATAKIT_DEV_PREPARE_ON_START=1 runs it on any
# machine, DBDATAKIT_DEV_PREPARE_ON_START=0 never.
#
# In a cloud session it also removes the IKVM packages from the NuGet cache (`${NUGET_PACKAGES:-~/.nuget/packages}/ikvm*`, about 4 GB): they are
# the runtime of the JDBC test projects, which no build in a session builds (scripts/build-slot.sh sets DBDATAKIT_TEST_SKIP_JDBC=true), and a JDBC
# build downloads them again. It says how much it freed. DBDATAKIT_KEEP_IKVM=true keeps them, for a session that builds JDBC on purpose. The folders
# are renamed out of the cache at once and deleted in the background, so the hook does not wait for the disk.
#
# It never fails a session: every path exits 0, and a failed prepare shows only in its log. The hook does not wait for prepare: the run is detached
# (its own session, no terminal, standard streams away from the harness's pipes), so the harness sees the hook end as soon as it has started it.
# A resumed session runs prepare again, which skips each step whose inputs did not change. One background run at a time per checkout
# (.dev/session-start.lock): a second session start while one runs leaves it and its log alone. A prepare run by hand at the same time is serialised
# by prepare's own lock (.dev/prepare.lock).
set -u

ROOT="$(cd "$(dirname "$0")/.." && pwd)" || exit 0
DEV="$ROOT/.dev"

run() {
  trap '' HUP
  exec 8>"$DEV/session-start.lock" || exit 0
  flock -n 8 || exit 0   # an earlier session start's prepare still runs and writes the log
  exec >"$DEV/prepare.log" 2>&1 </dev/null
  echo "session-start: prepare started $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  "$ROOT/scripts/dev-instance.sh" prepare 8>&-   # the builds do not hold this lock
  rc=$?
  echo "session-start: prepare ended $(date -u +%Y-%m-%dT%H:%M:%SZ), exit $rc"
  exit 0
}

if [ "${1:-}" = "--run" ]; then
  run
fi

remove_ikvm() {
  local packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}" found=() d kb trash size
  [ "${DBDATAKIT_KEEP_IKVM:-}" = "true" ] && return 0
  for d in "$packages"/ikvm*; do
    [ -d "$d" ] && found+=("$d")
  done
  [ "${#found[@]}" -gt 0 ] || return 0
  kb="$(du -sk "${found[@]}" 2>/dev/null | awk '{ s += $1 } END { print s + 0 }')"
  # a folder beside the cache, on the same volume, so the move is a rename and the cache no longer holds the packages when the hook returns
  trash="$(dirname "$packages")/.ikvm-removed.$$"
  if mkdir -p "$trash" 2>/dev/null && mv "${found[@]}" "$trash"/ 2>/dev/null; then
    found=("$trash")
  fi
  if command -v setsid >/dev/null 2>&1; then
    setsid rm -rf "${found[@]}" </dev/null >/dev/null 2>&1 &
  else
    nohup rm -rf "${found[@]}" </dev/null >/dev/null 2>&1 &
  fi
  size="$(awk -v kb="$kb" 'BEGIN { if (kb >= 1048576) printf "%.1f GB", kb / 1048576; else printf "%d MB", kb / 1024 }')"
  # A SessionStart hook's standard output reaches the session's context: fixed wording and the size only.
  echo "The IKVM packages were removed from the NuGet cache ($size freed): no build in a session needs them; DBDATAKIT_KEEP_IKVM=true keeps them."
}

if [ "${CLAUDE_CODE_REMOTE:-}" = "true" ]; then
  remove_ikvm
fi

case "${DBDATAKIT_DEV_PREPARE_ON_START:-}" in
  1) ;;
  0) exit 0 ;;
  *) [ "${CLAUDE_CODE_REMOTE:-}" = "true" ] || exit 0 ;;
esac
# prepare takes its lock with flock (util-linux; not on macOS by default): without it there is nothing to start.
command -v flock >/dev/null 2>&1 || exit 0
mkdir -p "$DEV" 2>/dev/null || exit 0

if command -v setsid >/dev/null 2>&1; then
  setsid bash "$ROOT/scripts/session-start.sh" --run </dev/null >/dev/null 2>&1 &
else
  nohup bash "$ROOT/scripts/session-start.sh" --run </dev/null >/dev/null 2>&1 &
fi
# A SessionStart hook's standard output reaches the session's context: fixed wording only.
echo "The development instance's builds (scripts/dev-instance.sh prepare) run in the background; their log is .dev/prepare.log."
exit 0
