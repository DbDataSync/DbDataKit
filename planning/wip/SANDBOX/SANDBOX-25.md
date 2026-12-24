# SANDBOX batch 1: SANDBOX-25, -26, -30, -32

## Built
- SANDBOX-25: `polyglot.pin`, `scripts/fetch-polyglot.sh` and `.polyglot/<rid>/` at the root.
- SANDBOX-26: `built_against.jobs`; the former key refused naming the file and the new key.
- SANDBOX-30: ceiling 3600; a sandboxed task over the time ceiling is refused, naming task, program, machine, setting.
- SANDBOX-32: Bun's four licence files in the images and the Workspace zip; proposal SANDBOX-P75.

## Left
- Local test runs of the Runner execution, Sandbox and Runner.Abstractions suites.

## Choices
- The CI cache folder keeps its name `.native-archives/`.
- The launcher and the host service name their machine in the limits answer (`machine`), since a Runner in a container cannot learn it.
