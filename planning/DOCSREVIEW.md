# DOCSREVIEW: reference docs the owner approves, and every doc and plan checked against them
<!-- reviewed: 2026-11-20 -->

## Goal

A small set of reference docs says how the suite works, each approved by the owner and changed only with the owner's approval (`planning/ROLES.md`,
"Files only the owner changes"): the architecture and services, the processes, the feature areas, the document types and how they fit together.
Every other doc and every planning subject agrees with them, and says plainly what is built, in progress or planned.

## What exists today

- `docs/architecture.md`, reviewed in full (terms, the four services, who calls whom, what runs where, sign-in, state, screens, risky actions,
  agents, command lines, how our code calls our code, planned changes, where the conventions live).
- `docs/formats.md`: how versioned files are read, refused and written, and how upgrades work (approved by the owner).
- `docs/security.md`: the risks the design answers (approved by the owner).
- The writing rules: the `writing` skill.
- Known contradiction: `docs/authoring-metadata.md` line 20 says the console and the Workspace are one place ("Control").

## Tasks

Each task is written as a short draft for the owner, in small batches, and checked by hand: the owner approves it.

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| DOCSREVIEW-1 | Processes: how work is run, from `planning/ROLES.md` | none | S | the owner approves it |
| DOCSREVIEW-2 | Feature areas: apps, semantic models, build models, master data, sync, integrations, agents, dashboards | none | M | the owner approves it |
| DOCSREVIEW-3 | Document types: each feature's files, where they are authored, built, deployed and run (from `docs/formats.json` and `docs/ui-editors.md`) | DOCSREVIEW-2 | M | the owner approves it |
| DOCSREVIEW-4 | How it fits together: one walkthrough from authoring to running | DOCSREVIEW-3 | S | the owner approves it |
| DOCSREVIEW-8 | Every page under `docs/` and every README that CLI-6 does not delete reviewed: checked against `docs/architecture.md` and the skill, contradictions fixed in small batches, each statement marked built, in progress or planned, and the review date set when the owner approves the whole file (`planning/ROLES.md`, "Review dates") | CODECLEANUP-12, CLI-6 | L | `python3 -I scripts/review_dates.py --missing` lists no page under `docs/` and no README |
| DOCSREVIEW-9 | Every subject in `planning/` reviewed the same way | none | M | `python3 -I scripts/review_dates.py --missing` lists no file in `planning/` |
| DOCSREVIEW-10 | **Text that names what changed** (owner, 2026-12-24, a trial): a script, `scripts/stale_text.py`, reads a range of commits, finds the names the change added, renamed or removed (classes, files, settings, routes, commands, operations, formats) and prints every line of a doc, a README, a planning subject, an agent or skill file and a code comment that mentions one, with the commit that changed it. It never fails a build: a mention is not always wrong. Two uses: a worker runs it on its branch before its pull request merges and fixes what it lists (`.claude/agents/worker.md`, `docs/agent-workflow.md`); and the session's twice-daily scheduled check runs it over what merged since the commit recorded in `scripts/stale-text-checked.txt`, starts one `plan-reviewer` on the lines it prints, fixes planning and docs, gives code comments to a worker, and records the newest commit it checked. No agent runs in CI. | | S | The script's tests pass (a rename found in a doc, a comment and a subject; a removed setting found; an unrelated line not listed), and a first run over the last day's merges is reported to the owner. |

## Needs from other subjects

- CODECLEANUP-12: the dated owner entries left in other docs rewritten as description, before DOCSREVIEW-8 reviews those docs.

## Shared areas touched

`docs/` (every page), the READMEs, `planning/` (every subject), `CLAUDE.md` and `planning/ROLES.md` when a reference doc is added to the protected list.
