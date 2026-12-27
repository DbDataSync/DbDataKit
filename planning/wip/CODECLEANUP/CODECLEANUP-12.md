# CODECLEANUP-12, work in progress

## Built

- (1) `scripts/check_decision_text.py` with its tests: decision tables, "Decided (owner", "(owner, <date>)" and "Default taken" under `docs/`
  (formats.json and the history left out); the same phrases and `13c D<n>` / `decision D<n>` in code (every file outside `docs/` that is not
  Markdown). The two decision tables under `docs/semantic/` renamed their column.
- (2) The comments that cited `13c D<n>` or `decision D<n>` now point at `Design: docs/...#...` or say the reason; the READMEs and DESIGN files
  that cited them too. The dated owner notes in code comments rewritten.
- `scripts/check_default_ports.py`: the docstring names `_SKIP_DIRS`.

## Not built yet

- (4) the command examples.
- (3) is the owner's file: text goes in the report, not in a commit.

## Choices

- The check also covers code for the three phrases, not only `docs/`: a comment such as `// QR6 (owner, 2026-11-12): ...` is refused, so a
  developer who copies an owner's answer into a comment sees the failure and writes the reason instead.
