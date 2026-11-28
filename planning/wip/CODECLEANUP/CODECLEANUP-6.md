# CODECLEANUP-6, work in progress

## Built so far

- Started: `scripts/check_old_plan_refs.py`, its baseline and tests (in progress).

## Defaults taken (proposals until the owner answers)

- A falling count warns, it does not fail (the session's brief). Example: a worker on another subject rewrites a comment that said
  `(plan 33 SC23)`; the file now has 2 references where the baseline says 3. The check prints a warning naming the file and passes; the
  baseline line is lowered by `--shrink-baseline` or by the folder task (CODECLEANUP-7 to -11).
- Out of scope: `planning/`, the release notes (`docs/releases.md`, `docs/release-notes-pending.md`, `docs/release-notes/`), the research notes
  (`DbDataBuild/docs/research/`), `docs/ci-lessons.md` (entries are never rewritten by others), the scripts of earlier renames and their tests.

## Open questions

- none yet
