# CLOUDDEV-6: the session-start hook (work in progress)

## Built so far

- `scripts/session-start.sh`, its tests `scripts/tests/test_session_start.py` (9 tests), the `SessionStart` entry in `.claude/settings.json`.
- Run by hand the way the harness runs it: returns in 0.04 s, prepare runs detached with its log in `.dev/prepare.log`.

## Not built

- Nothing. A new cloud session cannot be started from a worker; the session's first start after merge is the remaining by-hand check.

## Open questions

None.

## Defaults taken

- When it runs: cloud sessions only (`CLAUDE_CODE_REMOTE=true`), at startup and resume; `DBDATAKIT_DEV_PREPARE_ON_START=1`/`0` overrides. Example: a
  laptop session builds nothing; a planning-only cloud session builds unless its environment sets `0`. Goes to CLOUDDEV-P5.
