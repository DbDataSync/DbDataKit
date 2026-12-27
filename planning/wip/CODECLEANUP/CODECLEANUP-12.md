# CODECLEANUP-12, work in progress

## Built

- (1) `scripts/check_decision_text.py` with its tests.
- (2) The comments that cited `13c D<n>` or `decision D<n>` point at `Design: docs/...#...` or say the reason.
- (4) The examples a person types on an install use the host service's command (`sudo dbdatakit runner ...`, `sudo dbdatakit console ...`);
  `check_docs_commands.py` reads that form as the service's program. What is left is in the subject's row.
- `scripts/check_default_ports.py`: the docstring names `_SKIP_DIRS`.

## Not built

- (3) is the owner's file: text goes in the report, not in a commit.

## Choices (written into the docs)

- The console's commands are written `sudo dbdatakit console <command>`, never `sudo dbdatakit <command>`: the host has `state` and `release` of
  its own, and `check_program_names.py` refuses the console's old program name `dbdatakit` with a console command.
