# SANDBOX batch 1: SANDBOX-25, -26, -30, -32

## Built
- SANDBOX-25: `polyglot.pin`, `scripts/fetch-polyglot.sh` and `.polyglot/<rid>/` at the root; every workflow, the native cache action, its check,
  the base image, Build's scripts and the docs moved to them.

## Not built yet
- SANDBOX-26, SANDBOX-30, SANDBOX-32.

## Choices
- The CI cache folder keeps its name `.native-archives/` (it is not one of the paths the task moves).
